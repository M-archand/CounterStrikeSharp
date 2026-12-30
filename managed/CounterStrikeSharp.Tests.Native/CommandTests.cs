using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Commands;
using Moq;
using Xunit;

namespace NativeTestsPlugin;

public class CommandTests
{
    private readonly Mock<Action> _mock;
    private readonly FunctionReference _methodCallback;

    public CommandTests()
    {
        _mock = new Mock<Action>();
        _methodCallback = FunctionReference.Create(() => { _mock.Object.Invoke(); });
    }

    [Fact]
    public async Task AddCommandHandler()
    {
        NativeAPI.AddCommand("css_test_native", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, _methodCallback);
        NativeAPI.IssueServerCommand("css_test_native");
        await WaitOneFrame();
        _mock.Verify(s => s(), Times.Once);

        NativeAPI.RemoveCommand("css_test_native", _methodCallback);
        NativeAPI.IssueServerCommand("css_test_native");
        await WaitOneFrame();
        _mock.Verify(s => s(), Times.Once);
        NativeAPI.RemoveCommand("css_test_native", _methodCallback);
    }

    [Fact]
    public async Task CanTriggerCommandsWithPublicChatTrigger()
    {
        var mock = new Mock<Action<int, IntPtr>>();
        var methodCallback = FunctionReference.Create((int playerSlot, IntPtr commandInfo) =>
        {
            var cmdInfo = new CommandInfo(commandInfo, null);
            Assert.Equal("css_test_public_chat", cmdInfo.GetArg(0));
            Assert.Equal(4, cmdInfo.ArgCount);
            Assert.Equal("1", cmdInfo.GetArg(1));
            Assert.Equal("2", cmdInfo.GetArg(2));
            Assert.Equal("3", cmdInfo.GetArg(3));
            mock.Object.Invoke(playerSlot, commandInfo);
        });

        NativeAPI.AddCommand("css_test_public_chat", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, methodCallback);
        NativeAPI.IssueServerCommand("css_test_public_chat 1 2 3");
        await WaitOneFrame();
        mock.Verify(s => s(It.IsAny<int>(), It.IsAny<IntPtr>()), Times.Once);
    }

    [Fact]
    public async Task CanTriggerCommandsWithSilentChatTrigger()
    {
        NativeAPI.AddCommand("css_test_silent_chat", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, _methodCallback);
        NativeAPI.IssueServerCommand("css_test_silent_chat");
        await WaitOneFrame();
        _mock.Verify(s => s(), Times.Once);

        NativeAPI.IssueServerCommand("say \"!test_silent_chat\"");
        await WaitOneFrame();
        _mock.Verify(s => s(), Times.Exactly(2));
        NativeAPI.RemoveCommand("css_test_silent_chat", _methodCallback);
    }

    [Theory]
    [InlineData("say !test_chat_args a b")]
    [InlineData("say /test_chat_args a b")]
    [InlineData("say \"!test_chat_args a b\"")]
    [InlineData("say \"/test_chat_args a b\"")]
    public async Task ChatTriggerPassesExactArguments(string command)
    {
        var received = new List<string>();
        var callback = FunctionReference.Create((int playerSlot, IntPtr commandInfo) =>
        {
            var info = new CommandInfo(commandInfo, null);
            received.Add($"{info.GetArg(0)}|{info.ArgCount}|{info.ArgString}");
        });

        NativeAPI.AddCommand("css_test_chat_args", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, callback);
        try
        {
            NativeAPI.IssueServerCommand(command);
            await WaitOneFrame();
        }
        finally
        {
            NativeAPI.RemoveCommand("css_test_chat_args", callback);
        }

        Assert.Equal(new[] { "css_test_chat_args|3|a b" }, received);
    }

    [Theory]
    [InlineData("say !test_chat_no_controller")]
    [InlineData("say /test_chat_no_controller")]
    [InlineData("say \"!test_chat_no_controller\"")]
    [InlineData("say \"/test_chat_no_controller\"")]
    public async Task ChatTriggerFromClientWithoutControllerIsIgnored(string command)
    {
        var emptySlot = Enumerable.Range(0, Server.MaxPlayers).Last(slot => Utilities.GetPlayerFromSlot(slot) == null);
        var callerSlots = new List<int>();
        var callback = FunctionReference.Create((int playerSlot, IntPtr commandInfo) => { callerSlots.Add(playerSlot); });

        NativeAPI.AddCommand("css_test_chat_no_controller", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, callback);
        try
        {
            NativeAPI.IssueClientCommandFromServer(emptySlot, command);
            Assert.Empty(callerSlots);

            // The server console has no controller either and must keep working.
            NativeAPI.IssueServerCommand(command);
            await WaitOneFrame();
        }
        finally
        {
            NativeAPI.RemoveCommand("css_test_chat_no_controller", callback);
        }

        Assert.Equal(new[] { -1 }, callerSlots);
    }

    [Theory]
    [InlineData("css_test_late_info a b", CommandCallingContext.Console)]
    [InlineData("say !test_late_info a b", CommandCallingContext.Chat)]
    public async Task CommandInfo_OneFrameLater_KeepsOnlyTheContext(string command, CommandCallingContext context)
    {
        await WaitOneFrame();

        var received = new List<(CommandInfo Info, int ArgCount)>();
        CommandInfo.CommandCallback first = (_, info) => received.Add((info, info.ArgCount));
        CommandInfo.CommandCallback second = (_, info) =>
        {
            received.Add((info, info.ArgCount));
            // Unlike other exceptions, this one is not logged.
            throw new PluginTerminationException("test");
        };

        NativeTestsPlugin.Instance.AddCommand("css_test_late_info", "description", first);
        NativeTestsPlugin.Instance.AddCommand("css_test_late_info", "description", second);
        try
        {
            NativeAPI.IssueServerCommand(command);
            await WaitUntilAsync(() => received.Count > 0, "the command");
        }
        finally
        {
            NativeTestsPlugin.Instance.RemoveCommand("css_test_late_info", first);
            NativeTestsPlugin.Instance.RemoveCommand("css_test_late_info", second);
        }

        // Both handlers get the same object, so it must stay valid until the last one returns.
        Assert.Equal(new[] { 3, 3 }, received.Select(x => x.ArgCount));
        await WaitOneFrame();
        AssertExpired(received[0].Info, context);
    }

    [Fact]
    public async Task CommandListenerInfo_OneFrameLater_KeepsOnlyTheContext()
    {
        await WaitOneFrame();

        CommandInfo? received = null;
        var argString = "";
        CommandInfo.CommandListenerCallback handler = (_, info) =>
        {
            (received, argString) = (info, info.ArgString);
            return HookResult.Continue;
        };

        NativeTestsPlugin.Instance.AddCommandListener("say", handler);
        try
        {
            NativeAPI.IssueServerCommand("say late listener");
            await WaitUntilAsync(() => received != null, "the command listener");
        }
        finally
        {
            NativeTestsPlugin.Instance.RemoveCommandListener("say", handler, HookMode.Pre);
        }

        Assert.Equal("late listener", argString);
        await WaitOneFrame();
        AssertExpired(received!, CommandCallingContext.Console);
    }

    [Fact]
    public async Task GlobalListenerStop_RemovesTheContextOfAChatTrigger()
    {
        await WaitOneFrame();

        var args = IntPtr.Zero;
        CommandCallingContext? context = null;
        CommandInfo.CommandListenerCallback handler = (_, info) =>
        {
            if (info.GetArg(0) != "test_global_stop") return HookResult.Continue;
            (args, context) = (info.Handle, info.CallingContext);
            return HookResult.Stop;
        };

        NativeTestsPlugin.Instance.AddCommandListener(null, handler);
        try
        {
            NativeAPI.IssueServerCommand("say !test_global_stop");
            await WaitUntilAsync(() => context != null, "the global listener");
        }
        finally
        {
            NativeTestsPlugin.Instance.RemoveCommandListener(null!, handler, HookMode.Pre);
        }

        Assert.Equal(CommandCallingContext.Chat, context);
        // Console is the answer for a command that is not running any more.
        Assert.Equal(CommandCallingContext.Console, NativeAPI.CommandGetCallingContext(args));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("css_test_nested", false)]
    [InlineData("css_test_nested", true)]
    public void NestedDispatch_Command_KeepsTheArguments(string? listenedName, bool post)
    {
        const int outerSlot = 1;
        const int innerSlot = 2;
        var outerArgs = IntPtr.Zero;
        var innerArgs = IntPtr.Zero;
        var received = new List<(int Slot, IntPtr Args)>();

        var nesting = FunctionReference.Create((int slot, IntPtr info) =>
        {
            if (slot == outerSlot)
            {
                outerArgs = info;
                NativeAPI.IssueClientCommandFromServer(innerSlot, "css_test_nested");
            }
            else if (slot == innerSlot)
            {
                innerArgs = info;
            }

            return HookResult.Continue;
        });
        // Do not read from info here: if the test fails, it can point to a dead stack frame.
        var recording = FunctionReference.Create((int slot, IntPtr info) =>
        {
            received.Add((slot, info));
            return HookResult.Continue;
        });

        NativeAPI.AddCommand("css_test_nested", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, _methodCallback);
        NativeAPI.AddCommandListener(listenedName!, nesting, post);
        NativeAPI.AddCommandListener(listenedName!, recording, post);
        try
        {
            NativeAPI.IssueClientCommandFromServer(outerSlot, "css_test_nested");
            Assert.Equal(new[] { (innerSlot, innerArgs), (outerSlot, outerArgs) }, received);
        }
        finally
        {
            NativeAPI.RemoveCommandListener(listenedName!, nesting, post);
            NativeAPI.RemoveCommandListener(listenedName!, recording, post);
            NativeAPI.RemoveCommand("css_test_nested", _methodCallback);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("css_test_removed", false)]
    [InlineData("css_test_removed", true)]
    public void ListenerRemovedDuringDispatch_IsNotCalled(string? listenedName, bool post)
    {
        var calls = new List<string>();
        var removed = FunctionReference.Create(() =>
        {
            calls.Add("removed");
            return HookResult.Continue;
        });
        var last = FunctionReference.Create(() =>
        {
            calls.Add("last");
            return HookResult.Continue;
        });
        var remover = FunctionReference.Create(() =>
        {
            calls.Add("remover");
            NativeAPI.RemoveCommandListener(listenedName!, removed, post);
            return HookResult.Continue;
        });

        NativeAPI.AddCommand("css_test_removed", "description", true, (int)ConCommandFlags.FCVAR_LINKED_CONCOMMAND, _methodCallback);
        NativeAPI.AddCommandListener(listenedName!, remover, post);
        NativeAPI.AddCommandListener(listenedName!, removed, post);
        NativeAPI.AddCommandListener(listenedName!, last, post);
        try
        {
            NativeAPI.IssueClientCommandFromServer(1, "css_test_removed");
            Assert.Equal(new[] { "remover", "last" }, calls);
        }
        finally
        {
            NativeAPI.RemoveCommandListener(listenedName!, remover, post);
            NativeAPI.RemoveCommandListener(listenedName!, removed, post);
            NativeAPI.RemoveCommandListener(listenedName!, last, post);
            NativeAPI.RemoveCommand("css_test_removed", _methodCallback);
        }
    }

    private static void AssertExpired(CommandInfo info, CommandCallingContext context)
    {
        Assert.Throws<ObjectDisposedException>(() => info.ArgCount);
        Assert.Throws<ObjectDisposedException>(() => info.GetArg(0));
        Assert.Equal(context, info.CallingContext);
        Assert.Null(info.CallingPlayer);
        Assert.Null(Record.Exception(() => info.ReplyToCommand("late reply")));
    }

    [Fact]
    public async Task DumpSchemaIgnoresClients()
    {
        var schemaPath = Path.Combine(Application.RootDirectory, "gamedata", "schema.json");
        File.Delete(schemaPath);

        NativeAPI.IssueClientCommandFromServer(0, "css_dump_schema");
        Assert.False(File.Exists(schemaPath));

        NativeAPI.IssueServerCommand("css_dump_schema");
        await WaitUntilAsync(() => File.Exists(schemaPath), "the schema dump");

        using var schema = JsonDocument.Parse(File.ReadAllText(schemaPath));
        Assert.True(schema.RootElement.GetProperty("classes").TryGetProperty("CBaseEntity", out _));

        // The dump blocks the server for about 100 ms, so let it catch up before tests that wait one frame.
        await WaitForSeconds(0.25f);
    }

    [Fact]
    public async Task IssueServerCommand()
    {
        bool called = false;
        NativeAPI.AddCommandListener("say", FunctionReference.Create(() => { called = true; }), true);

        NativeAPI.IssueServerCommand("say Hello, world!");
        await WaitOneFrame();

        Assert.True(called, "The 'say' command handler was not called.");
    }
}