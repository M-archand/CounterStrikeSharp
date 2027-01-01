using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace NativeTestsPlugin;

public class UserMessageTests
{
    [Fact]
    public void FindMessageIdByName_ReturnsValidId()
    {
        var messageId = UserMessage.FindIdByName("TextMsg");

        Assert.True(messageId > 0, $"TextMsg message ID should be positive, got {messageId}");
    }

    [Fact]
    public void CreateUserMessage_ReturnsValidPointer()
    {
        var messagePtr = NativeAPI.UsermessageCreate("TextMsg");

        try
        {
            Assert.NotEqual(IntPtr.Zero, messagePtr);
        }
        finally
        {
            if (messagePtr != IntPtr.Zero)
            {
                NativeAPI.UsermessageDelete(new UserMessage(messagePtr));
            }
        }
    }

    [Fact]
    public void CreateUserMessageById_ReturnsValidPointer()
    {
        var messageId = UserMessage.FindIdByName("TextMsg");
        var messagePtr = NativeAPI.UsermessageCreatebyid(messageId);

        try
        {
            Assert.NotEqual(IntPtr.Zero, messagePtr);
        }
        finally
        {
            if (messagePtr != IntPtr.Zero)
            {
                NativeAPI.UsermessageDelete(new UserMessage(messagePtr));
            }
        }
    }

    [Fact]
    public void GetUsermessageId_ReturnsCorrectId()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        var id = userMessage.Id;
        var expectedId = UserMessage.FindIdByName("TextMsg");

        Assert.Equal(expectedId, id);
    }

    [Fact]
    public void GetUsermessageName_ReturnsCorrectName()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        var name = userMessage.Name;

        Assert.NotNull(name);
        Assert.Contains("TextMsg", name);
    }

    [Fact]
    public void GetUsermessageType_ReturnsValidType()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        var type = userMessage.Type;

        Assert.NotNull(type);
        Assert.NotEmpty(type);
    }

    [Fact]
    public void PbHasField_ReturnsFalseForMissingField()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        var hasField = userMessage.HasField("nonexistent_field_xyz");

        Assert.False(hasField);
    }

    [Fact]
    public void PbSetAndReadInt_Works()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        // TextMsg has a "dest" field which is an int
        var testValue = 3;
        userMessage.SetInt("dest", testValue);
        var result = userMessage.ReadInt("dest");

        Assert.Equal(testValue, result);
    }

    [Fact]
    public void PbSetAndReadBool_Works()
    {
        // Use a message with a bool field - SayText2 has chat field
        using var userMessage = UserMessage.FromPartialName("SayText2");

        var testValue = true;
        userMessage.SetBool("chat", testValue);
        var result = userMessage.ReadBool("chat");

        Assert.Equal(testValue, result);
    }

    [Fact]
    public void PbSetAndReadString_Works()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        // TextMsg has a "param" repeated string field
        var testValue = "test_string";
        userMessage.AddString("param", testValue);
        var result = userMessage.ReadString("param", 0);

        Assert.Equal(testValue, result);
    }

    [Fact]
    public void PbGetRepeatedFieldCount_ReturnsZeroInitially()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        var count = userMessage.GetRepeatedFieldCount("param");

        Assert.Equal(0, count);
    }

    [Fact]
    public void PbAddString_IncreasesFieldCount()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        // Add strings to param (repeated field)
        var initialCount = userMessage.GetRepeatedFieldCount("param");
        userMessage.AddString("param", "test1");
        var newCount = userMessage.GetRepeatedFieldCount("param");

        Assert.Equal(initialCount + 1, newCount);
    }

    [Fact]
    public void UsermessageDelete_CleansUpMessage()
    {
        var userMessage = UserMessage.FromPartialName("TextMsg");

        // Should not throw
        var exception = Record.Exception(() => userMessage.Dispose());

        Assert.Null(exception);
    }

    [Fact]
    public void UserMessage_HighLevelApi_FromPartialName_Works()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        Assert.NotNull(userMessage);
        Assert.NotEqual(IntPtr.Zero, userMessage.Handle);
    }

    [Fact]
    public void GetDebugString_ReturnsValidString()
    {
        using var userMessage = UserMessage.FromPartialName("TextMsg");

        // Set some values first
        userMessage.SetInt("dest", 1);

        var debugString = userMessage.DebugString;

        Assert.NotNull(debugString);
        // Debug string should contain something about the message
        Assert.True(debugString.Length > 0, "Debug string should not be empty");
    }

    [Fact]
    public async Task HookedUserMessage_OneFrameLater_Throws()
    {
        await WaitOneFrame();

        var id = UserMessage.FindIdByName("TextMsg");
        UserMessage? received = null;
        UserMessage.UserMessageHandler handler = message =>
        {
            // The game can send other messages of this type.
            if (message.GetRepeatedFieldCount("param") == 1 && message.ReadString("param", 0) == "css_late_use") received = message;
            return HookResult.Continue;
        };

        using var sent = UserMessage.FromPartialName("TextMsg");
        sent.SetInt("dest", 2);
        sent.AddString("param", "css_late_use");
        sent.Recipients.AddAllPlayers();

        NativeTestsPlugin.Instance.HookUserMessage(id, handler);
        try
        {
            sent.Send();
            await WaitUntilAsync(() => received != null, "the hooked user message");
        }
        finally
        {
            NativeTestsPlugin.Instance.UnhookUserMessage(id, handler);
        }

        await WaitOneFrame();
        Assert.Throws<ObjectDisposedException>(() => received!.Id);
        Assert.Throws<ObjectDisposedException>(() => received!.ReadString("param", 0));
        Assert.Throws<ObjectDisposedException>(() => received!.SetInt("dest", 1));
        Assert.Throws<ObjectDisposedException>(() => received!.Send());

        // The message of the plugin is not affected.
        Assert.Equal(id, sent.Id);
    }

    [Fact]
    public void NestedDispatch_UserMessage_KeepsTheArguments()
    {
        var plugin = NativeTestsPlugin.Instance;
        var id = UserMessage.FindIdByName("TextMsg");
        var texts = new List<string>();

        using var outer = CreateTextMessage("css_nested_outer");
        using var inner = CreateTextMessage("css_nested_inner");

        UserMessage.UserMessageHandler nesting = message =>
        {
            if (ReadMarker(message) == "css_nested_outer") inner.Send();
            return HookResult.Continue;
        };
        UserMessage.UserMessageHandler recording = message =>
        {
            if (ReadMarker(message) is { } text) texts.Add(text);
            return HookResult.Continue;
        };

        plugin.HookUserMessage(id, nesting);
        plugin.HookUserMessage(id, recording);
        try
        {
            outer.Send();
            Assert.Equal(new[] { "css_nested_inner", "css_nested_outer" }, texts);
        }
        finally
        {
            plugin.UnhookUserMessage(id, nesting);
            plugin.UnhookUserMessage(id, recording);
        }
    }

    [Theory]
    [InlineData(HookResult.Continue, false, false)]
    [InlineData(HookResult.Continue, true, true)]
    [InlineData(HookResult.Stop, true, false)]
    public void UnhookingDuringDispatch_StillCountsTheResult(HookResult result, bool hookAgain, bool lastRuns)
    {
        var id = UserMessage.FindIdByName("TextMsg");
        var calls = new List<string>();

        using var sent = CreateTextMessage("css_unhook");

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
        FunctionReference remover = null!;
        remover = FunctionReference.Create(() =>
        {
            calls.Add("remover");
            // Native code deletes the callback list when its last handler is removed.
            NativeAPI.UnhookUsermessage(id, remover, HookMode.Pre);
            NativeAPI.UnhookUsermessage(id, removed, HookMode.Pre);
            NativeAPI.UnhookUsermessage(id, last, HookMode.Pre);
            if (hookAgain) NativeAPI.HookUsermessage(id, last, HookMode.Pre);
            return result;
        });

        NativeAPI.HookUsermessage(id, remover, HookMode.Pre);
        NativeAPI.HookUsermessage(id, removed, HookMode.Pre);
        NativeAPI.HookUsermessage(id, last, HookMode.Pre);
        try
        {
            sent.Send();
            // With Stop, `last` is hooked again, so only the Stop keeps it from being called.
            Assert.Equal(lastRuns ? new[] { "remover", "last" } : new[] { "remover" }, calls);

            calls.Clear();
            sent.Send();
            Assert.Equal(hookAgain ? new[] { "last" } : Array.Empty<string>(), calls);
        }
        finally
        {
            NativeAPI.UnhookUsermessage(id, remover, HookMode.Pre);
            NativeAPI.UnhookUsermessage(id, removed, HookMode.Pre);
            NativeAPI.UnhookUsermessage(id, last, HookMode.Pre);
        }
    }

    [Fact]
    public void NullMessage_Throws()
    {
        Assert.Throws<NativeException>(() => NativeAPI.UsermessageSetrecipients(null!, 1));
        Assert.Throws<NativeException>(() => NativeAPI.UsermessageSend(null!));
    }

    [Fact]
    public void MessageWithoutRecipientMask_RejectsRecipientChanges()
    {
        // The engine can post a message without a recipient mask. Zeroed memory looks the same to the natives.
        var memory = GCHandle.Alloc(new byte[256], GCHandleType.Pinned);
        try
        {
            var message = new UserMessage(memory.AddrOfPinnedObject());
            GC.SuppressFinalize(message);

            Assert.Empty(message.Recipients);
            Assert.Throws<NativeException>(() => NativeAPI.UsermessageSetrecipients(message, 1));
            Assert.Throws<NativeException>(() => message.Recipients.Clear());
            Assert.Throws<NativeException>(() => message.Recipients = new RecipientFilter());
        }
        finally
        {
            memory.Free();
        }
    }

    [Fact]
    public void HookedUserMessage_KeepsARecipientWithoutController()
    {
        var id = UserMessage.FindIdByName("TextMsg");
        var player = Utilities.GetPlayers().First();
        var emptySlot = Enumerable.Range(0, Server.MaxPlayers).Last(slot => Utilities.GetPlayerFromSlot(slot) == null);
        var mask = 1UL << emptySlot | 1UL << player.Slot;
        var masks = new List<ulong>();

        using var sent = CreateTextMessage("css_recipients");
        NativeAPI.UsermessageSetrecipients(sent, mask);

        UserMessage.UserMessageHandler handler = message =>
        {
            if (ReadMarker(message) != "css_recipients") return HookResult.Continue;
            masks.Add(NativeAPI.UsermessageGetrecipients(message));
            message.Recipients.Remove(null!);
            masks.Add(NativeAPI.UsermessageGetrecipients(message));
            message.Recipients.Clear();
            masks.Add(NativeAPI.UsermessageGetrecipients(message));
            // No client is in the empty slot, so do not let the engine send the message.
            return HookResult.Handled;
        };

        NativeTestsPlugin.Instance.HookUserMessage(id, handler);
        try
        {
            sent.Send();
        }
        finally
        {
            NativeTestsPlugin.Instance.UnhookUserMessage(id, handler);
        }

        Assert.Equal(new[] { mask, mask, 0UL }, masks);
    }

    [Fact]
    public void ReplacedRecipients_StillUpdateTheMessage()
    {
        var player = Utilities.GetPlayers().First();
        var filter = new RecipientFilter();
        using var first = UserMessage.FromPartialName("TextMsg");
        using var second = UserMessage.FromPartialName("TextMsg");

        first.Recipients = filter;
        second.Recipients = filter;
        first.Recipients.Add(player);
        Assert.Equal(1UL << player.Slot, NativeAPI.UsermessageGetrecipients(first));

        // The assigned filter and the other message keep their own list.
        Assert.Empty(filter);
        Assert.Equal(0UL, NativeAPI.UsermessageGetrecipients(second));
        filter.Add(player);
        Assert.Empty(second.Recipients);
        Assert.Equal(0UL, NativeAPI.UsermessageGetrecipients(second));

        first.Recipients = first.Recipients;
        Assert.Equal(player, Assert.Single(first.Recipients));
        first.Recipients.Clear();
        Assert.Equal(0UL, NativeAPI.UsermessageGetrecipients(first));
    }

    [Fact]
    public void CppExceptionInNative_ThrowsNativeException()
    {
        var message = CreateTextMessage("css_text");

        // A negative size throws std::length_error with every compiler.
        Assert.Throws<NativeException>(() => NativeAPI.PbAddbytes(message, "param", message.Handle, -1));
        Assert.Equal(1, message.GetRepeatedFieldCount("param"));
        Assert.Equal("css_text", message.ReadString("param", 0));
    }

    [Fact]
    public void NullStringInNative_ThrowsNativeException()
    {
        // std::string(nullptr) throws only on Linux. On Windows it reads the null pointer.
        if (OperatingSystem.IsWindows()) return;

        var message = CreateTextMessage("css_text");
        Assert.Throws<NativeException>(() => UserMessage.FromPartialName(null!));
        Assert.Throws<NativeException>(() => message.AddString("param", null!));
        Assert.Throws<NativeException>(() => message.SetString("param", null!, 0));
        Assert.Throws<NativeException>(() => message.SetInt(null!, 1));
        Assert.Throws<NativeException>(() => Server.ExecuteCommand(null!));
        Assert.Equal("css_text", message.ReadString("param", 0));
    }

    private static UserMessage CreateTextMessage(string text)
    {
        var message = UserMessage.FromPartialName("TextMsg");
        message.SetInt("dest", 2);
        message.AddString("param", text);
        message.Recipients.AddAllPlayers();
        return message;
    }

    // Returns null for a message of the game, which can send this type too.
    private static string? ReadMarker(UserMessage message)
    {
        if (message.GetRepeatedFieldCount("param") != 1) return null;
        var text = message.ReadString("param", 0);
        return text.StartsWith("css_") ? text : null;
    }

    [Fact]
    public void ThrowNativeError_WithAPercentSignInThePassedString_ReportsItLiterally()
    {
        var message = UserMessage.FromPartialName("TextMsg");
        var field = "nonexistent_%s_%n_%x_field";

        var ex = Assert.Throws<NativeException>(() => message.ReadInt(field));
        Assert.Contains(field, ex.Message);
    }
}
