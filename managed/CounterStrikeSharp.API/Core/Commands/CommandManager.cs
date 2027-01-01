using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;

namespace CounterStrikeSharp.API.Core.Commands;

public class CommandManager : ICommandManager
{
    private readonly Dictionary<string, IList<CommandDefinition>> _commandDefinitions =
        new(StringComparer.InvariantCultureIgnoreCase);

    private readonly ILogger<CommandManager> _logger;
    private readonly FunctionReference _internalFunctionReference;

    public CommandManager(ILogger<CommandManager> logger)
    {
        _logger = logger;
        _internalFunctionReference = FunctionReference.Create(HandleCommandInternal);
    }

    public void RegisterCommand(CommandDefinition definition)
    {
        // The constructor of an attribute can throw, and this must not stop the plugin load.
        try
        {
            foreach (var attribute in definition.Callback?.GetMethodInfo().GetCustomAttributes<BaseRequiresPermissions>() ?? [])
            {
                PermissionCharacters.LogInvalid(_logger, definition.Name, attribute.Permissions);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read the permissions of command {Command}.", definition.Name);
        }

        bool isRegistered = true;
        if (!_commandDefinitions.ContainsKey(definition.Name))
        {
            _commandDefinitions.Add(definition.Name, new List<CommandDefinition>());
            isRegistered = false;
        }

        _commandDefinitions[definition.Name].Add(definition);

        _logger.LogDebug("Registering command {Command}", definition.Name);

        if (!isRegistered)
        {
            NativeAPI.AddCommand(definition.Name, definition.Description,
                definition.ExecutableBy == CommandUsage.SERVER_ONLY,
                (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, _internalFunctionReference);
        }
    }

    public void RemoveCommand(CommandDefinition definition)
    {
        _logger.LogDebug("Removing command {Command}", definition.Name);

        if (!_commandDefinitions.TryGetValue(definition.Name, out var commandDefinition)) return;

        commandDefinition.Remove(definition);

        if (commandDefinition.Count == 0)
        {
            NativeAPI.RemoveCommand(definition.Name, _internalFunctionReference);
            _commandDefinitions.Remove(definition.Name);
        }
    }

    private void HandleCommandInternal(int playerSlot, IntPtr commandInfo)
    {
        var caller = (playerSlot != -1) ? Utilities.GetPlayerFromSlot(playerSlot) : null;
        // Only slot -1 is the server console. A client without a controller must not skip the permission checks.
        if (caller == null && playerSlot != -1) return;
        var info = new CommandInfo(commandInfo, caller);

        try
        {
            ExecuteCommand(caller, info);
        }
        finally
        {
            info.Expire();
        }
    }

    private void ExecuteCommand(CCSPlayerController? caller, CommandInfo info)
    {
        var name = info.GetArg(0).ToLower();

        using var temporaryCulture = new WithTemporaryCulture(caller.GetLanguage());

        if (_commandDefinitions.TryGetValue(name, out var handler))
        {
            foreach (var command in handler.ToList())
            {
                if (!handler.Contains(command))
                {
                    continue;
                }

                var methodInfo = command.Callback?.GetMethodInfo();

                // We do not need to do permission checks on commands executed from the server console.
                // The server will always be allowed to execute commands (unless marked as client only like above)
                if (caller != null)
                {
                    // Do not execute command if we do not have the correct permissions.
                    var adminData = AdminManager.GetPlayerAdminData(caller!.AuthorizedSteamID);
                    var permissionsToCheck = new List<BaseRequiresPermissions>();


                    // If our command is overriden, we dynamically create a new permissions attribute
                    // based on the data that is stored in admin_overrides.json.
                    if (AdminManager.CommandIsOverriden(name))
                    {
                        var data = AdminManager.GetCommandOverrideData(name);
                        if (data != null)
                        {
                            var attrType = (data.CheckType == "all") ? typeof(RequiresPermissions) : typeof(RequiresPermissionsOr);
                            var attr = (BaseRequiresPermissions)Activator.CreateInstance(attrType, args: AdminManager.GetPermissionOverrides(name));

                            if (attr != null) permissionsToCheck.Add(attr);
                        }
                    }
                    // The permissions for this command are not being overriden here, so we
                    // grab the permissions to check straight from the attribute.
                    else
                    {
                        var permissions = methodInfo?.GetCustomAttributes<BaseRequiresPermissions>();
                        if (permissions != null) permissionsToCheck.AddRange(permissions);
                    }

                    foreach (var attr in permissionsToCheck)
                    {
                        if (attr.Permissions.Count == 0)
                        {
                            continue;
                        }

                        attr.Command = name;
                        if (!attr.CanExecuteCommand(caller))
                        {
                            var responseStr = (attr.GetType() == typeof(RequiresPermissions)) ?
                                Application.Localizer["Missing permissions"] :
                                Application.Localizer["Missing one permission"];

                            var flags = attr.Permissions.Except(adminData?.GetAllFlags() ?? new HashSet<string>());
                            flags = flags.Except(adminData?.Groups ?? new HashSet<string>());
                            info.ReplyToCommand(Application.Localizer["Command permission denied", responseStr, string.Join(", ", flags)]);

                            return;
                        }
                    }
                }

                // Do not execute if we shouldn't be calling this command.
                // Technically the command itself counts as the first argument, 
                // but we'll just ignore that for this check.
                var rejection = GetRejection(command, caller is { IsValid: true }, info.ArgByIndex(0), info.ArgCount - 1);
                if (rejection != null)
                {
                    info.ReplyToCommand(rejection);
                    return;
                }

                command.Callback?.Invoke(caller, info);
            }
        }
    }

    // Returns the reply for a caller that may not run the command, or null. The definition and the attribute must both allow it.
    internal static string? GetRejection(CommandDefinition command, bool isClient, string commandCalled, int argCount)
    {
        var helperAttribute = command.Callback?.GetMethodInfo().GetCustomAttribute<CommandHelperAttribute>();
        foreach (var usage in new[] { command.ExecutableBy, helperAttribute?.WhoCanExcecute ?? CommandUsage.CLIENT_AND_SERVER })
        {
            switch (usage)
            {
                case CommandUsage.CLIENT_AND_SERVER: break; // Allow command through.
                case CommandUsage.CLIENT_ONLY:
                    if (!isClient) return "[CSS] This command can only be executed by clients.";
                    break;
                case CommandUsage.SERVER_ONLY:
                    if (isClient) return "[CSS] This command can only be executed by the server.";
                    break;
                default: throw new ArgumentException($"Unrecognised CommandUsage value {usage} for command {command.Name}.");
            }
        }

        if (argCount >= Math.Max(command.MinArgs ?? 0, helperAttribute?.MinArgs ?? 0)) return null;

        // Remove the "css_" from the beginning of the command name if it's present.
        // Most of the time, users will be calling commands from chat.
        var properCommandName = commandCalled.StartsWith("css_") ? commandCalled.Replace("css_", "") : commandCalled;
        var usageHint = string.IsNullOrEmpty(command.UsageHint) ? helperAttribute?.Usage : command.UsageHint;
        return $"[CSS] Expected usage: \"!{properCommandName} {usageHint}\".";
    }
}