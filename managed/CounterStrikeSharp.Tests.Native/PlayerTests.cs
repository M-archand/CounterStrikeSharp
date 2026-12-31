using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace NativeTestsPlugin;

// Not xUnit tests: css_smoke_test also runs with bots only, and must never wait for a player.
internal sealed class PlayerTests(NativeTestsPlugin plugin)
{
    private const string BotAddress = "127.0.0.1";
    private const double ActionSeconds = 60;
    private const double JoinSeconds = 180;
    private const int MaxTimeoutsInARow = 3;

    private readonly List<object> _tests = new();
    private int _passed, _failed, _skipped, _timeoutsInARow;
    private CCSPlayerController? _player;
    private string? _abortReason;
    private bool? _answer;

    private bool IsHere => _player is { IsValid: true, Connected: PlayerConnectedState.Connected } && IsHuman(_player.IpAddress);

    private bool IsAlive => IsHere && _player!.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist &&
        _player.PlayerPawn.Value is { IsValid: true, LifeState: (byte)LifeState_t.LIFE_ALIVE };

    public async Task RunAsync(CCSPlayerController? caller)
    {
        (string Name, Func<Task> Body)[] steps =
        [
            ("Reconnect", Reconnect),
            ("Chat_All", async () => Assert.False(await WaitForChat("Type this in the all chat: red apple", "red apple"), "The message came as team chat.")),
            ("Chat_Team", async () => Assert.True(await WaitForChat("Type this in the team chat: green apple", "green apple"), "The message came as all chat.")),
            ("Command_Public", () => ChatCommand("!", "Do you see your message in the chat?")),
            ("Command_Silent", () => ChatCommand("/", "Is your message hidden from the chat?")),
            ("Buttons", Buttons),
            ("Menu_Chat", () => Menu(new ChatMenu("Chat menu"), "Open the chat. Do you see the 'Chat menu' there?")),
            ("Menu_CenterHtml", () => Menu(new CenterHtmlMenu("Center menu", plugin), "Do you see the 'Center menu' in the center of the screen?")),
            ("Menu_Console", () => Menu(new ConsoleMenu("Console menu"), "Open your console. Do you see the 'Console menu' there?"))
        ];

        try
        {
            plugin.AddCommand("css_yes", "Answers a question of css_player_test.", OnAnswer);
            plugin.AddCommand("css_no", "Answers a question of css_player_test.", OnAnswer);
            _player = caller;
            if (caller == null) await FindPlayer();
            for (var i = 0; i < steps.Length; i++) await RunStep(steps[i].Name, steps[i].Body, $"Step {i + 1} of {steps.Length}");
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            _abortReason = e.Message;
        }

        try
        {
            plugin.RemoveCommand("css_yes", OnAnswer);
            plugin.RemoveCommand("css_no", OnAnswer);
            WriteReport(Path.Combine(plugin.ModuleDirectory, "player-results.json"));
            if (IsHere) Say($"All steps are done: {_passed} passed, {_failed} failed, {_skipped} skipped. Thank you!");
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            _abortReason ??= e.Message;
        }

        PrintResult(Status, $"{_passed} passed, {_failed} failed, {_skipped} skipped. {_abortReason}".TrimEnd());
    }

    private string Status => _abortReason != null ? "ABORTED" : _failed > 0 ? "FAILED" : "PASSED";

    // Scripts wait for this line, so every way to end a run must print it once, after the report.
    public static void PrintResult(string status, string details) =>
        Console.WriteLine($"PLAYER TEST RESULT: {status}, {details.ReplaceLineEndings(" ")}");

    private async Task RunStep(string name, Func<Task> body, string title)
    {
        var time = Stopwatch.StartNew();
        var outcome = "skipped";
        var reason = _abortReason;
        if (_abortReason == null)
        {
            try
            {
                await WaitForSpawn();
                Say(title);
                await body();
                outcome = "passed";
                _timeoutsInARow = 0;
            }
            catch (Exception e)
            {
                outcome = "failed";
                reason = e.ToString();
                _timeoutsInARow = e is TimeoutException ? _timeoutsInARow + 1 : 0;
                if (!IsHere) _abortReason = "The player is not in the server.";
                else if (_timeoutsInARow == MaxTimeoutsInARow) _abortReason = $"The player did not react in {MaxTimeoutsInARow} steps.";
            }
        }

        if (outcome == "passed") _passed++;
        else if (outcome == "failed") _failed++;
        else _skipped++;
        _tests.Add(new { name, outcome, durationSeconds = time.Elapsed.TotalSeconds, reason });
        Console.WriteLine($"[PLAYER TEST] {name}: {outcome}. {reason}");
        if (outcome != "skipped" && IsHere) Say($"{title}: {outcome}.");
    }

    // A client that still loads has an address, but no connected controller.
    private async Task FindPlayer()
    {
        try
        {
            await WaitUntilAsync(() => Enumerable.Range(0, Server.MaxPlayers).Any(slot => IsHuman(NativeAPI.GetPlayerIpAddress(slot))),
                "a human player", 5);
            await WaitUntilAsync(() => (_player = FindHuman()) != null, "the player to load", JoinSeconds);
        }
        catch (TimeoutException e)
        {
            _abortReason = e.Message;
        }
    }

    private async Task Reconnect()
    {
        var host = Host(_player!.IpAddress!);
        var slot = _player.Slot;
        var name = "";
        var events = new List<string>();
        void Add(int eventSlot, string text) { if (eventSlot == slot) events.Add(text); }

        Listeners.OnClientDisconnect disconnect = s => Add(s, "Disconnect");
        Listeners.OnClientDisconnectPost disconnectPost = s =>
        {
            Add(s, "DisconnectPost");
            // A bot can take the slot before the player is back.
            if (s == slot) slot = -1;
        };
        Listeners.OnClientConnect connect = (s, clientName, address) =>
        {
            if (!IsHuman(address) || Host(address) != host) return;
            (slot, name) = (s, clientName);
            Add(s, "Connect");
        };
        Listeners.OnClientConnected connected = s => Add(s, "Connected");
        Listeners.OnClientPutInServer putInServer = s => Add(s, "PutInServer");

        try
        {
            plugin.RegisterListener(disconnect);
            plugin.RegisterListener(disconnectPost);
            plugin.RegisterListener(connect);
            plugin.RegisterListener(connected);
            plugin.RegisterListener(putInServer);

            Say("Disconnect from the server, join it again within 3 minutes, and pick a team.");
            await WaitUntilAsync(() => !IsHere, "the player to disconnect", ActionSeconds);
            await WaitUntilAsync(() => (_player = FindHuman(host)) != null, "the player to join again", JoinSeconds);
            await WaitForSpawn();
        }
        finally
        {
            plugin.RemoveListener(disconnect);
            plugin.RemoveListener(disconnectPost);
            plugin.RemoveListener(connect);
            plugin.RemoveListener(connected);
            plugin.RemoveListener(putInServer);
        }

        Assert.Equal("Disconnect, DisconnectPost, Connect, Connected, PutInServer", string.Join(", ", events));
        Assert.Equal(_player!.Slot, slot);
        Assert.Equal(_player.PlayerName, name);
    }

    private async Task ChatCommand(string trigger, string question)
    {
        CommandCallingContext? context = null;
        var argument = "";
        CommandInfo.CommandCallback handler = (player, command) =>
        {
            if (player == _player) (context, argument) = (command.CallingContext, command.GetArg(1));
        };

        plugin.AddCommand("css_hello", "Used by css_player_test.", handler);
        try
        {
            await WaitForChat($"Type this in the all chat: {trigger}hello world", $"{trigger}hello world");
        }
        finally
        {
            plugin.RemoveCommand("css_hello", handler);
        }

        Assert.Equal(CommandCallingContext.Chat, context);
        Assert.Equal("world", argument);
        await Ask(question);
    }

    private async Task Buttons()
    {
        bool isPressed = false, isReleased = false;
        Listeners.OnPlayerButtonsChanged handler = (player, pressed, released) =>
        {
            if (player != _player) return;
            isPressed |= pressed.HasFlag(PlayerButtons.Use);
            isReleased |= isPressed && released.HasFlag(PlayerButtons.Use);
        };

        plugin.RegisterListener(handler);
        try
        {
            Say("Hold down your use key (E).");
            await WaitFor(() => isPressed, "the use key to be pressed");
            Say("Now release the key.");
            await WaitFor(() => isReleased, "the use key to be released");
        }
        finally
        {
            plugin.RemoveListener(handler);
        }
    }

    private async Task Menu(BaseMenu menu, string question)
    {
        var prefix = menu is ConsoleMenu ? "css_" : "!";
        string? picked = null;
        for (var i = 1; i <= 7; i++) menu.AddMenuOption($"Option {i}", (_, option) => picked = option.Text);
        menu.ExitButton = true;
        menu.PostSelectAction = PostSelectAction.Nothing;

        menu.Open(_player!);
        var instance = (BaseMenuInstance)MenuManager.GetActiveMenu(_player!)!;
        try
        {
            await Ask(question, prefix);
            Say($"Type {prefix}8 to open the next page.");
            await WaitFor(() => instance.Page == 1, "the second page");
            picked = null;
            Say("Pick 'Option 7' in the menu.");
            await WaitFor(() => picked != null, "a menu option");
            Assert.Equal("Option 7", picked);
            Say($"Type {prefix}9 to close the menu.");
            await WaitFor(() => MenuManager.GetActiveMenu(_player!) == null, "the menu to close");
            if (menu is CenterHtmlMenu) await Ask("Is the menu gone?");
        }
        finally
        {
            // CloseActiveMenu keeps the OnTick listener. Close removes it, and then throws if the player left.
            try { instance.Close(); } catch (InvalidOperationException) { }
        }
    }

    // Returns whether the message came as team chat.
    private async Task<bool> WaitForChat(string prompt, string text)
    {
        bool? isTeamChat = null;
        Listeners.OnPlayerChat handler = (player, message, teamChat) =>
        {
            if (player == _player && message.Trim().Equals(text, StringComparison.OrdinalIgnoreCase)) isTeamChat ??= teamChat;
        };

        plugin.RegisterListener(handler);
        try
        {
            Say(prompt);
            await WaitFor(() => isTeamChat != null, $"OnPlayerChat with '{text}'");
            return isTeamChat!.Value;
        }
        finally
        {
            plugin.RemoveListener(handler);
        }
    }

    private async Task Ask(string question, string prefix = "!")
    {
        _answer = null;
        Say($"{question} Type {prefix}yes or {prefix}no.");
        await WaitFor(() => _answer != null, $"the answer to '{question}'");
        Assert.True(_answer, $"The player answered no: {question}");
    }

    private void OnAnswer(CCSPlayerController? player, CommandInfo command)
    {
        if (player == _player) _answer = command.GetArg(0).Equals("css_yes", StringComparison.OrdinalIgnoreCase);
    }

    private async Task WaitForSpawn()
    {
        if (IsAlive) return;
        if (IsHere) Say("Join a team and wait until you spawn.");
        await WaitFor(() => IsAlive, "the player to spawn", JoinSeconds);
    }

    // Await only WaitUntilAsync in this class: it continues on the game thread, Task.Delay does not.
    private Task WaitFor(Func<bool> condition, string description, double seconds = ActionSeconds) => WaitUntilAsync(() =>
    {
        if (!IsHere) throw new InvalidOperationException($"The player left during the wait for {description}.");
        return condition();
    }, description, seconds);

    private void Say(string message)
    {
        Console.WriteLine($"[PLAYER TEST] {message}");
        _player!.PrintToChat($" {ChatColors.Green}[Test]{ChatColors.Default} {message}");
        _player.PrintToConsole($"[Test] {message}");
    }

    private void WriteReport(string path)
    {
        var report = new
        {
            status = Status, reason = _abortReason, total = _tests.Count,
            passed = _passed, failed = _failed, skipped = _skipped, tests = _tests
        };
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(report));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static CCSPlayerController? FindHuman(string? host = null) => Utilities.GetPlayers()
        .FirstOrDefault(p => p.IpAddress is { } address && IsHuman(address) && (host == null || Host(address) == host));

    // The address of a real client contains the port, also on the same machine.
    private static bool IsHuman(string? address) => !string.IsNullOrEmpty(address) && address != BotAddress;

    private static string Host(string address) => address.Split(':')[0];
}
