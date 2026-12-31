using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace NativeTestsPlugin;

public class GameEventTests
{
    private static readonly List<string> _loadHookCalls = [];

    // On a cold server start, Load runs before the game loop, so native code queues these hooks.
    internal static void HookEventsOnLoad()
    {
        BasePlugin.GameEventHandler<EventSurvivalTeammateRespawn> Record(string call) => (_, _) =>
        {
            _loadHookCalls.Add(call);
            return HookResult.Continue;
        };

        var removed = FunctionReference.Create(Record("removed"));

        NativeTestsPlugin.Instance.RegisterEventHandler(Record("pre 1"), HookMode.Pre);
        NativeAPI.HookEvent("survival_teammate_respawn", removed, false);
        NativeTestsPlugin.Instance.RegisterEventHandler(Record("pre 2"), HookMode.Pre);
        NativeTestsPlugin.Instance.RegisterEventHandler(Record("post 1"), HookMode.Post);
        NativeTestsPlugin.Instance.RegisterEventHandler(Record("post 2"), HookMode.Post);

        NativeAPI.UnhookEvent("survival_teammate_respawn", removed, false);
    }

    [Fact]
    public async Task HooksMadeDuringLoad_KeepTheirOrder_AndCanBeRemoved()
    {
        await WaitOneFrame();

        _loadHookCalls.Clear();
        new EventSurvivalTeammateRespawn(true).FireEvent(true);

        Assert.Equal(["pre 1", "pre 2", "post 1", "post 2"], _loadHookCalls);
    }

    [Fact]
    public async Task CanRegisterAndDeregisterEventHandlers()
    {
        // The game can add more bots than bot_add asks for, for example while a human is on the server.
        var joined = new List<string>();
        var callback = FunctionReference.Create((EventPlayerConnect @event) =>
        {
            Assert.NotNull(@event);
            Assert.NotEmpty(@event.Name);
            Assert.True(@event.Bot);
            joined.Add(@event.Name);
        });
        int witnessCount = 0;
        var witness = FunctionReference.Create((EventPlayerConnect @event) => { witnessCount++; });

        try
        {
            NativeAPI.IssueServerCommand("bot_quota 0; bot_quota_mode normal");
            await WaitOneFrame();

            NativeAPI.HookEvent("player_connect", callback, true);

            // Test hooking
            NativeAPI.IssueServerCommand("bot_kick");
            NativeAPI.IssueServerCommand("bot_add");
            await WaitUntilAsync(() => joined.Count > 0, "player_connect of a new bot");

            Assert.Equal(joined.Distinct(), joined);
            NativeAPI.UnhookEvent("player_connect", callback, true);
            var joinedBeforeUnhook = joined.Count;

            // Test unhooking
            NativeAPI.HookEvent("player_connect", witness, true);
            NativeAPI.IssueServerCommand("bot_kick");
            NativeAPI.IssueServerCommand("bot_add");
            await WaitUntilAsync(() => witnessCount > 0, "player_connect after the unhook");
            Assert.Equal(joinedBeforeUnhook, joined.Count);
        }
        finally
        {
            NativeAPI.UnhookEvent("player_connect", callback, true);
            NativeAPI.UnhookEvent("player_connect", witness, true);
            NativeAPI.IssueServerCommand("bot_quota 5");
        }
    }

    [Theory]
    [InlineData(HookMode.Pre)]
    [InlineData(HookMode.Post)]
    public async Task HookedEvent_OneFrameLater_Throws(HookMode mode)
    {
        await WaitOneFrame();

        EventHideDeathpanel? received = null;
        GameEventInfo? receivedInfo = null;
        var name = "";
        var dontBroadcast = false;
        BasePlugin.GameEventHandler<EventHideDeathpanel> handler = (@event, info) =>
        {
            (received, receivedInfo, name, dontBroadcast) = (@event, info, @event.EventName, info.DontBroadcast);
            return HookResult.Continue;
        };

        NativeTestsPlugin.Instance.RegisterEventHandler(handler, mode);
        try
        {
            new EventHideDeathpanel(true).FireEvent(true);
        }
        finally
        {
            NativeTestsPlugin.Instance.DeregisterEventHandler(handler, mode);
        }

        Assert.Equal("hide_deathpanel", name);
        Assert.True(dontBroadcast);
        await WaitOneFrame();
        Assert.Throws<ObjectDisposedException>(() => received!.EventName);
        Assert.Throws<ObjectDisposedException>(() => received!.Set("late", 1));
        Assert.Throws<ObjectDisposedException>(() => receivedInfo!.DontBroadcast);
    }

    [Theory]
    [InlineData(HookResult.Continue)]
    [InlineData(HookResult.Handled)]
    public async Task PostHandlerAddedByAPreHandler_GetsACopyOfTheChangedEvent(HookResult preResult)
    {
        await WaitOneFrame();

        var (preHandle, postHandle) = (IntPtr.Zero, IntPtr.Zero);
        long duration = 0;
        BasePlugin.GameEventHandler<EventShowSurvivalRespawnStatus> post = (@event, _) =>
        {
            (postHandle, duration) = (@event.Handle, @event.Duration);
            return HookResult.Continue;
        };
        BasePlugin.GameEventHandler<EventShowSurvivalRespawnStatus> pre = (@event, _) =>
        {
            preHandle = @event.Handle;
            @event.Duration = 42;
            NativeTestsPlugin.Instance.RegisterEventHandler(post, HookMode.Post);
            return preResult;
        };

        NativeTestsPlugin.Instance.RegisterEventHandler(pre, HookMode.Pre);
        try
        {
            new EventShowSurvivalRespawnStatus(true) { Duration = 1 }.FireEvent(true);
        }
        finally
        {
            NativeTestsPlugin.Instance.DeregisterEventHandler(pre, HookMode.Pre);
            NativeTestsPlugin.Instance.DeregisterEventHandler(post, HookMode.Post);
        }

        Assert.Equal(42, duration);
        Assert.NotEqual(IntPtr.Zero, postHandle);
        Assert.NotEqual(preHandle, postHandle);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HandlerRemovedDuringDispatch_IsNotCalled(bool post, bool hookAgain)
    {
        await WaitOneFrame();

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
        FunctionReference remover = null!;
        remover = FunctionReference.Create(() =>
        {
            calls.Add("remover");
            // Native code deletes the callback list when its last handler is removed.
            NativeAPI.UnhookEvent("hide_deathpanel", remover, post);
            NativeAPI.UnhookEvent("hide_deathpanel", removed, post);
            NativeAPI.UnhookEvent("hide_deathpanel", last, post);
            if (hookAgain) NativeAPI.HookEvent("hide_deathpanel", last, post);
            return HookResult.Continue;
        });

        NativeAPI.HookEvent("hide_deathpanel", remover, post);
        NativeAPI.HookEvent("hide_deathpanel", removed, post);
        NativeAPI.HookEvent("hide_deathpanel", last, post);
        try
        {
            new EventHideDeathpanel(true).FireEvent(true);
            Assert.Equal(hookAgain ? new[] { "remover", "last" } : new[] { "remover" }, calls);
        }
        finally
        {
            NativeAPI.UnhookEvent("hide_deathpanel", remover, post);
            NativeAPI.UnhookEvent("hide_deathpanel", removed, post);
            NativeAPI.UnhookEvent("hide_deathpanel", last, post);
        }
    }

    [Fact]
    public void CreateEvent_ReturnsValidPointer()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void GetEventName_ReturnsCorrectName()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);

            var eventName = NativeAPI.GetEventName(eventPtr);

            Assert.Equal("player_hurt", eventName);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void SetAndGetEventBool_Works()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);

            NativeAPI.SetEventBool(eventPtr, "blind", true);
            var result = NativeAPI.GetEventBool(eventPtr, "blind");

            Assert.True(result);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void SetAndGetEventInt_Works()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);

            var testValue = 42;
            NativeAPI.SetEventInt(eventPtr, "health", testValue);
            var result = NativeAPI.GetEventInt(eventPtr, "health");

            Assert.Equal(testValue, result);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void SetAndGetEventFloat_Works()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);

            var testValue = 3.14f;
            NativeAPI.SetEventFloat(eventPtr, "dmg_health", testValue);
            var result = NativeAPI.GetEventFloat(eventPtr, "dmg_health");

            Assert.Equal(testValue, result, 3);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void SetAndGetEventString_Works()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);

            var testValue = "test_weapon";
            NativeAPI.SetEventString(eventPtr, "weapon", testValue);
            var result = NativeAPI.GetEventString(eventPtr, "weapon");

            Assert.Equal(testValue, result);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void SetAndGetEventUint64_Works()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        try
        {
            Assert.NotEqual(IntPtr.Zero, eventPtr);

            ulong testValue = 76561198012345678UL;
            NativeAPI.SetEventUint64(eventPtr, "attacker_pawn", testValue);
            var result = NativeAPI.GetEventUint64(eventPtr, "attacker_pawn");

            Assert.Equal(testValue, result);
        }
        finally
        {
            if (eventPtr != IntPtr.Zero)
            {
                NativeAPI.FreeEvent(eventPtr);
            }
        }
    }

    [Fact]
    public void FreeEvent_DoesNotThrow()
    {
        var eventPtr = NativeAPI.CreateEvent("player_hurt", true);

        Assert.NotEqual(IntPtr.Zero, eventPtr);

        var exception = Record.Exception(() => NativeAPI.FreeEvent(eventPtr));

        Assert.Null(exception);
    }

    [Fact]
    public void GameEvent_HighLevelApi_Works()
    {
        var gameEvent = new GameEvent("player_hurt", true);

        try
        {
            Assert.NotNull(gameEvent);
            Assert.NotEqual(IntPtr.Zero, gameEvent.Handle);

            gameEvent.Set("health", 75);
            var health = gameEvent.Get<int>("health");

            Assert.Equal(75, health);

            gameEvent.Set<short>("health", -5);
            Assert.Equal((short)-5, gameEvent.Get<short>("health"));
        }
        finally
        {
            gameEvent.Free();
        }
    }
}
