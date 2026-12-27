using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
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