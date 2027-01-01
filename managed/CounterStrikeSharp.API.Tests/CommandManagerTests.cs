using System.Reflection;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CounterStrikeSharp.API.Tests;

public class CommandManagerTests
{
    private readonly Action<int, IntPtr> _handleCommand = typeof(CommandManager)
        .GetMethod("HandleCommandInternal", BindingFlags.NonPublic | BindingFlags.Instance)!
        .CreateDelegate<Action<int, IntPtr>>(new CommandManager(NullLogger<CommandManager>.Instance));

    // These slots are outside the entity list, so the lookup finds no controller without calling a native.
    [Theory]
    [InlineData(40000)]
    [InlineData(-2)]
    public void HandleCommand_ClientWithoutController_IsIgnored(int slot)
    {
        Assert.Null(Record.Exception(() => _handleCommand(slot, IntPtr.Zero)));
    }

    [Fact]
    public void HandleCommand_ServerConsole_ReadsTheCommand()
    {
        // Reading the command needs the native library, which unit tests do not have.
        Assert.Throws<DllNotFoundException>(() => _handleCommand(-1, IntPtr.Zero));
    }

    private const string ClientsOnly = "[CSS] This command can only be executed by clients.";
    private const string ServerOnly = "[CSS] This command can only be executed by the server.";

    [Theory]
    [InlineData(CommandUsage.CLIENT_AND_SERVER, true, null)]
    [InlineData(CommandUsage.CLIENT_AND_SERVER, false, null)]
    [InlineData(CommandUsage.CLIENT_ONLY, true, null)]
    [InlineData(CommandUsage.CLIENT_ONLY, false, ClientsOnly)]
    [InlineData(CommandUsage.SERVER_ONLY, true, ServerOnly)]
    [InlineData(CommandUsage.SERVER_ONLY, false, null)]
    public void GetRejection_ExecutableBy_IsEnforcedFromDefinitionAndAttribute(CommandUsage usage, bool isClient, string? expected)
    {
        var definition = new CommandDefinition("css_test", "", (_, _) => { }) { ExecutableBy = usage };
        var attribute = new CommandDefinition("css_test", "", usage switch
        {
            CommandUsage.CLIENT_ONLY => [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)] (_, _) => { },
            CommandUsage.SERVER_ONLY => [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)] (_, _) => { },
            _ => [CommandHelper] (_, _) => { },
        });

        Assert.Equal(expected, CommandManager.GetRejection(definition, isClient, "css_test", 0));
        Assert.Equal(expected, CommandManager.GetRejection(attribute, isClient, "css_test", 0));
    }

    [Fact]
    public void GetRejection_DefinitionAndAttributeDisagree_BothApply()
    {
        var command = new CommandDefinition("css_test", "", [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)] (_, _) => { })
            { ExecutableBy = CommandUsage.SERVER_ONLY };

        Assert.Equal(ServerOnly, CommandManager.GetRejection(command, true, "css_test", 0));
        Assert.Equal(ClientsOnly, CommandManager.GetRejection(command, false, "css_test", 0));
    }

    [Fact]
    public void GetRejection_MinArgs_TheStricterValueApplies()
    {
        var definition = new CommandDefinition("css_test", "", (_, _) => { }) { MinArgs = 1, UsageHint = "[a]" };
        Assert.Equal("[CSS] Expected usage: \"!test [a]\".", CommandManager.GetRejection(definition, true, "css_test", 0));
        Assert.Null(CommandManager.GetRejection(definition, true, "css_test", 1));

        var attribute = new CommandDefinition("css_test", "", [CommandHelper(2, "[a] [b]")] (_, _) => { });
        Assert.Equal("[CSS] Expected usage: \"!test [a] [b]\".", CommandManager.GetRejection(attribute, true, "css_test", 1));
        Assert.Null(CommandManager.GetRejection(attribute, true, "css_test", 2));

        var both = new CommandDefinition("css_test", "", [CommandHelper(2, "[a] [b]")] (_, _) => { }) { MinArgs = 1 };
        Assert.Equal("[CSS] Expected usage: \"!test [a] [b]\".", CommandManager.GetRejection(both, true, "css_test", 1));
    }

    [Fact]
    public void RegisterCommand_InvalidPermissions_AreLogged()
    {
        var logger = new Mock<ILogger<CommandManager>>();
        var command = new CommandDefinition("css_invalid", "",
            [RequiresPermissions("@css/ban", "css/ban", "#css/admin")] [RequiresPermissionsOr("@css", "#nodomain")] (_, _) => { });

        // The last step of the registration needs the native library, which unit tests do not have.
        Assert.Throws<DllNotFoundException>(() => new CommandManager(logger.Object).RegisterCommand(command));

        Assert.Equal(new[] { AdminTests.InvalidPermission("css_invalid", "css/ban"), AdminTests.InvalidPermission("css_invalid", "@css") },
            logger.Invocations
                .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Warning))
                .Select(x => x.Arguments[2].ToString()));
    }

    [Fact]
    public void RegisterCommand_PermissionAttributeThrows_StillRegisters()
    {
        var logger = new Mock<ILogger<CommandManager>>();
        var command = new CommandDefinition("css_throws", "", [RequiresPermissions(null!)] (_, _) => { });

        Assert.Throws<DllNotFoundException>(() => new CommandManager(logger.Object).RegisterCommand(command));

        var warning = Assert.Single(logger.Invocations,
            x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Warning));
        Assert.Equal("Failed to read the permissions of command css_throws.", warning.Arguments[2].ToString());
        Assert.IsType<ArgumentNullException>(warning.Arguments[3]);
    }

    [Fact]
    public void RemoveCommand_NotRegistered_DoesNothing()
    {
        var manager = new CommandManager(NullLogger<CommandManager>.Instance);

        Assert.Null(Record.Exception(() => manager.RemoveCommand(new CommandDefinition("css_missing", "", (_, _) => { }))));
    }

    [Fact]
    public void DecoratorDispose_OneRemovalFails_RemovesTheOthers()
    {
        var first = new CommandDefinition("css_first", "", (_, _) => { });
        var failing = new CommandDefinition("css_failing", "", (_, _) => { });
        var last = new CommandDefinition("css_last", "", (_, _) => { });
        var inner = new Mock<ICommandManager>();
        inner.Setup(x => x.RemoveCommand(failing)).Throws<InvalidOperationException>();
        var context = Mock.Of<IPluginContext>(x => x.Plugin == new InvalidConfigPlugin());
        var decorator = new PluginCommandManagerDecorator(inner.Object, context, NullLogger<PluginCommandManagerDecorator>.Instance);
        decorator.RegisterCommand(first);
        decorator.RegisterCommand(failing);
        decorator.RegisterCommand(last);

        decorator.Dispose();

        inner.Verify(x => x.RemoveCommand(first), Times.Once);
        inner.Verify(x => x.RemoveCommand(last), Times.Once);
    }
}
