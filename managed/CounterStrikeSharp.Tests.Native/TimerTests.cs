using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using Moq;
using Xunit;

namespace NativeTestsPlugin;

public class TimerTests
{
    [Fact]
    public async Task CreateTimer_ExecutesCallback()
    {
        await WaitOneFrame();

        var callCount = 0;
        var callback = FunctionReference.Create(() => { callCount++; });

        var timerPtr = NativeAPI.CreateTimer(0.1f, callback, 0);

        try
        {
            Assert.NotEqual(IntPtr.Zero, timerPtr);

            // Wait for the timer to fire (0.1 seconds + some buffer)
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            Assert.True(callCount >= 1, $"Timer callback should have been called at least once, got {callCount}");
        }
        finally
        {
            NativeAPI.KillTimer(timerPtr);
        }
    }

    [Fact]
    public async Task CreateTimer_RepeatsWithFlag()
    {
        await WaitOneFrame();

        var callCount = 0;
        var callback = FunctionReference.Create(() => { callCount++; });

        var timerPtr = NativeAPI.CreateTimer(0.05f, callback, (int)TimerFlags.REPEAT);

        try
        {
            Assert.NotEqual(IntPtr.Zero, timerPtr);

            await WaitForSeconds(0.250f);
            await WaitOneFrame();

            Assert.True(callCount >= 2, $"Repeating timer should have been called multiple times, got {callCount}");
        }
        finally
        {
            NativeAPI.KillTimer(timerPtr);
        }
    }

    [Fact]
    public async Task CreateTimer_TickBased()
    {
        var startTick = Server.TickCount;
        var tickCounts = new List<int>();
        int timesTicked = 0;

        // Run every 4 ticks
        var timer = new Timer(4 * Server.TickInterval, () =>
        {
            timesTicked++;
            tickCounts.Add(Server.TickCount);
        }, TimerFlags.REPEAT);

        await Server.RunOnTickAsync(startTick + 16, () => { });
        timer.Kill();

        Assert.Equal(4, timesTicked);
        for (int i = 0; i < tickCounts.Count; i++)
        {
            var expectedTick = startTick + (i + 1) * 4;
            Assert.Equal(expectedTick, tickCounts[i]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timer_DueJustAfterATick_DoesNotFireEarly(bool repeat)
    {
        await WaitOneFrame();

        // A due time rounded to float loses this last bit and fires one tick early.
        var interval = MathF.BitIncrement(4 * Server.TickInterval);
        var elapsed = new List<double>();
        var start = Server.TickedTime;
        var timer = new Timer(interval, () => { elapsed.Add(Server.TickedTime - start); }, repeat ? TimerFlags.REPEAT : null);

        try
        {
            await WaitForSeconds(0.3f);
            await WaitOneFrame();

            Assert.True(elapsed.Count >= (repeat ? 3 : 1), $"Timer fired {elapsed.Count} times");
            for (int i = 0; i < elapsed.Count; i++)
            {
                Assert.True(elapsed[i] >= (i + 1) * (double)interval, $"Call {i + 1} came after {elapsed[i]:R} s");
            }
        }
        finally
        {
            timer.Kill();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timers_DueInTheSameFrame_FireInCreationOrder(bool repeat)
    {
        await WaitOneFrame();

        const int count = 8;
        var order = new List<int>();
        TimerFlags? flags = repeat ? TimerFlags.REPEAT : null;
        var timers = Enumerable.Range(0, count).Select(i => new Timer(0.05f, () => { order.Add(i); }, flags)).ToList();

        try
        {
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            Assert.True(order.Count >= (repeat ? 2 : 1) * count, $"Timers fired {order.Count} times");
            Assert.Equal(Enumerable.Range(0, order.Count).Select(i => i % count), order);
        }
        finally
        {
            timers.ForEach(timer => timer.Kill());
        }
    }

    [Fact]
    public async Task KillTimer_StopsExecution()
    {
        await WaitOneFrame();

        var callCount = 0;
        var callback = FunctionReference.Create(() => { callCount++; });

        var timerPtr = NativeAPI.CreateTimer(0.05f, callback, (int)TimerFlags.REPEAT);

        // Wait for at least one call
        await WaitForSeconds(0.10f);
        await WaitOneFrame();

        var countBeforeKill = callCount;

        // Kill the timer
        NativeAPI.KillTimer(timerPtr);

        // Wait a bit more
        await WaitForSeconds(0.15f);
        await WaitOneFrame();

        var countAfterKill = callCount;

        Assert.True(countAfterKill <= countBeforeKill + 1,
            $"Timer should stop after kill. Before: {countBeforeKill}, After: {countAfterKill}");
    }

    [Fact]
    public async Task Timer_HighLevelApi_Works()
    {
        await WaitOneFrame();

        var callCount = 0;
        var timer = new Timer(0.1f, () => { callCount++; });

        try
        {
            // Wait for the timer to fire
            await WaitForSeconds(0.3f);
            await WaitOneFrame();

            Assert.True(callCount >= 1, $"Timer callback should have been called, got {callCount}");
        }
        finally
        {
            timer.Kill();
        }
    }

    [Fact]
    public async Task PluginDispose_CommandRemovalFails_StillKillsTimers()
    {
        await WaitOneFrame();

        var callCount = 0;
        var commandManager = new Mock<ICommandManager>();
        commandManager.Setup(x => x.RemoveCommand(It.IsAny<CommandDefinition>())).Throws<InvalidOperationException>();
        var plugin = new TimerOwner { CommandManager = commandManager.Object };
        plugin.AddCommand("css_test_failing_removal", "", (_, _) => { });
        var timer = plugin.AddTimer(0.05f, () => { callCount++; }, TimerFlags.REPEAT);

        try
        {
            plugin.Dispose();
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            commandManager.Verify(x => x.RemoveCommand(It.IsAny<CommandDefinition>()), Times.Once);
            Assert.Equal(0, callCount);
        }
        finally
        {
            timer.Kill();
        }
    }

    // Not public, because the plugin loader takes the first exported IPlugin type.
    private sealed class TimerOwner : BasePlugin
    {
        public override string ModuleName => "TimerOwner";
        public override string ModuleVersion => "1.0.0";
    }

    [Fact]
    public async Task OnceOff_KillsOlderOnceOff_FromCallback_KeepsNewerTimer()
    {
        await WaitOneFrame();

        var olderFired = 0;
        var killerFired = 0;
        var newerFired = 0;

        // Creation order matters: the killer sits between its victim and a newer, not-yet-due timer.
        Timer? older = null;
        older = new Timer(0.5f, () => { olderFired++; });
        var killer = new Timer(0.1f, () => { killerFired++; older!.Kill(); });
        var newer = new Timer(0.3f, () => { newerFired++; });

        try
        {
            await WaitForSeconds(0.7f);
            await WaitOneFrame();

            Assert.Equal(1, killerFired);
            Assert.Equal(0, olderFired);
            Assert.Equal(1, newerFired);
        }
        finally
        {
            older.Kill();
            killer.Kill();
            newer.Kill();
        }
    }

    [Fact]
    public async Task OnceOff_KillsOlderOnceOff_FromCallback_WhenKillerIsLast()
    {
        await WaitOneFrame();

        var olderFired = 0;
        var killerFired = 0;

        Timer? older = null;
        older = new Timer(0.5f, () => { olderFired++; });
        var killer = new Timer(0.1f, () => { killerFired++; older!.Kill(); });

        try
        {
            await WaitForSeconds(0.7f);
            await WaitOneFrame();

            Assert.Equal(1, killerFired);
            Assert.Equal(0, olderFired);
        }
        finally
        {
            older.Kill();
            killer.Kill();
        }
    }

    [Fact]
    public async Task Repeat_KillsOlderRepeatAndSelf_FromCallback_KeepsNewerTimer()
    {
        await WaitOneFrame();

        var olderFired = 0;
        var killerFired = 0;
        var newerFired = 0;

        Timer? older = null;
        Timer? killer = null;
        older = new Timer(0.05f, () => { olderFired++; }, TimerFlags.REPEAT);
        killer = new Timer(0.05f, () =>
        {
            killerFired++;
            older!.Kill();
            killer!.Kill();
        }, TimerFlags.REPEAT);
        var newer = new Timer(0.1f, () => { newerFired++; }, TimerFlags.REPEAT);

        try
        {
            await WaitForSeconds(0.5f);
            await WaitOneFrame();

            Assert.Equal(1, killerFired);
            Assert.True(olderFired <= 1, $"Older repeat timer should stop once killed, fired {olderFired} times");
            Assert.True(newerFired >= 3, $"Newer repeat timer must keep running, fired {newerFired} times");
        }
        finally
        {
            older.Kill();
            killer.Kill();
            newer.Kill();
        }
    }

    [Fact]
    public async Task Repeat_KillsOlderRepeat_FromCallback_DoesNotDoubleFire()
    {
        await WaitOneFrame();

        var olderFired = 0;
        var killerTicks = new List<int>();

        Timer? older = null;
        older = new Timer(0.05f, () => { olderFired++; }, TimerFlags.REPEAT);
        var killer = new Timer(0.05f, () =>
        {
            killerTicks.Add(Server.TickCount);
            older!.Kill();
        }, TimerFlags.REPEAT);

        try
        {
            await WaitForSeconds(0.5f);
            await WaitOneFrame();

            Assert.True(olderFired <= 1, $"Older repeat timer should stop once killed, fired {olderFired} times");
            Assert.True(killerTicks.Count >= 3, $"Killer should keep repeating, fired {killerTicks.Count} times");
            Assert.Equal(killerTicks.Count, killerTicks.Distinct().Count());
        }
        finally
        {
            older.Kill();
            killer.Kill();
        }
    }

    [Fact]
    public async Task Timer_CreatedInsideCallback_FiresOnLaterFrame()
    {
        await WaitOneFrame();

        var outerTick = -1;
        var innerTick = -1;
        Timer? inner = null;

        var outer = new Timer(0.1f, () =>
        {
            outerTick = Server.TickCount;
            inner = new Timer(0.0f, () => { innerTick = Server.TickCount; });
        });

        try
        {
            await WaitForSeconds(0.3f);
            await WaitOneFrame();

            Assert.NotEqual(-1, outerTick);
            Assert.NotEqual(-1, innerTick);
            Assert.True(innerTick > outerTick, $"Inner timer fired on tick {innerTick}, outer on {outerTick}");
        }
        finally
        {
            outer.Kill();
            inner?.Kill();
        }
    }

    [Fact]
    public async Task KillTimer_OfTheNextOnceOffTimerFromACallback_KeepsTheOtherTimers()
    {
        await WaitOneFrame();

        var killerFired = false;
        var nextFired = false;
        var laterFired = false;
        Timer? next = null;
        var killer = new Timer(0.05f, () =>
        {
            killerFired = true;
            next!.Kill();
        });
        next = new Timer(0.05f, () => { nextFired = true; });
        var later = new Timer(0.3f, () => { laterFired = true; });

        await WaitForSeconds(0.5f);
        await WaitOneFrame();

        Assert.True(killerFired);
        Assert.False(nextFired);
        Assert.True(laterFired, "The timer after the killer in the list must still fire");
    }

    [Fact]
    public async Task KillTimer_OfTheNextRepeatingTimerAndItselfFromACallback_KeepsTheOtherTimers()
    {
        await WaitOneFrame();

        var killerCalls = 0;
        var nextCalls = 0;
        var laterCalls = 0;
        Timer? killer = null;
        Timer? next = null;
        killer = new Timer(0.05f, () =>
        {
            killerCalls++;
            next!.Kill();
            killer!.Kill();
        }, TimerFlags.REPEAT);
        next = new Timer(0.05f, () => { nextCalls++; }, TimerFlags.REPEAT);
        var later = new Timer(0.2f, () => { laterCalls++; }, TimerFlags.REPEAT);

        try
        {
            await WaitForSeconds(0.5f);
            await WaitOneFrame();

            Assert.Equal(1, killerCalls);
            Assert.Equal(0, nextCalls);
            Assert.True(laterCalls >= 1, $"The timer after the killer in the list must keep firing, fired {laterCalls} times");
        }
        finally
        {
            later.Kill();
        }
    }

    [Fact]
    public async Task KillTimer_OfTheNextTwoTimersFromACallback_DoesNotRunPastTheList()
    {
        await WaitOneFrame();

        var fired = 0;
        Timer? first = null;
        Timer? second = null;
        var killer = new Timer(0.05f, () =>
        {
            fired++;
            first!.Kill();
            second!.Kill();
        });
        first = new Timer(0.05f, () => { fired++; });
        second = new Timer(0.05f, () => { fired++; });

        await WaitForSeconds(0.2f);
        await WaitOneFrame();

        Assert.Equal(1, fired);
    }

    [Fact]
    public async Task KillTimer_OfAnEarlierTimerFromASurvivingRepeatingCallback_RunsItOncePerFrame()
    {
        await WaitOneFrame();

        var ticks = new List<int>();
        var earlier = new Timer(0.001f, () => { }, TimerFlags.REPEAT);
        var killer = new Timer(0.001f, () =>
        {
            ticks.Add(Server.TickCount);
            if (ticks.Count == 1) earlier.Kill();
        }, TimerFlags.REPEAT);

        try
        {
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            Assert.NotEmpty(ticks);
            Assert.Equal(ticks.Count, ticks.Distinct().Count());
        }
        finally
        {
            killer.Kill();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EndedTimer_ReleasesItsCallback(bool repeat, bool kill)
    {
        await WaitOneFrame();

        var calls = 0;
        var pendingOnceOff = kill && !repeat;
        TimerFlags? flags = repeat ? TimerFlags.REPEAT : null;
        var (timer, closure) = StartTracked(callback => new Timer(pendingOnceOff ? 60f : 0.05f, callback, flags), () => { calls++; });

        await WaitForSeconds(0.2f);
        await WaitOneFrame();
        if (kill) timer.Kill();
        ForceGc();

        Assert.Equal(pendingOnceOff, calls == 0);
        Assert.False(closure.IsAlive, "The callback must not outlive its timer");
        GC.KeepAlive(timer);
    }

    [Fact]
    public async Task Kill_AfterAOnceOffTimerFired_DoesNotReachNativeCode()
    {
        await WaitOneFrame();

        var fired = false;
        var timer = new Timer(0.05f, () => { fired = true; });
        await WaitForSeconds(0.2f);
        await WaitOneFrame();
        Assert.True(fired);

        // Every native call throws off the game thread, so an error means that Kill still made one.
        var error = await Task.Run(() => Record.Exception(timer.Kill));
        await WaitOneFrame();
        Assert.Null(error);
    }

    [Fact]
    public async Task Kill_ThatFails_KeepsTheTimerUntilALaterKill()
    {
        await WaitOneFrame();

        var calls = 0;
        var timer = new Timer(0.05f, () => { calls++; }, TimerFlags.REPEAT);

        try
        {
            var error = await Task.Run(() => Record.Exception(timer.Kill));
            await WaitOneFrame();
            Assert.IsType<NativeException>(error);
            ForceGc();
            var callsBefore = calls;
            await WaitForSeconds(0.2f);
            await WaitOneFrame();
            Assert.True(calls > callsBefore, "The timer must keep firing after a failed Kill");
        }
        finally
        {
            timer.Kill();
        }

        var callsAtKill = calls;
        await WaitForSeconds(0.2f);
        await WaitOneFrame();
        Assert.Equal(callsAtKill, calls);
    }

    [Fact]
    public async Task Kill_OfOneOfTwoTimersWithTheSameCallback_KeepsTheOther()
    {
        await WaitOneFrame();

        var calls = 0;
        Action callback = () => { calls++; };
        var killed = new Timer(0.05f, callback, TimerFlags.REPEAT);
        var other = new Timer(0.05f, callback, TimerFlags.REPEAT);

        try
        {
            killed.Kill();
            ForceGc();
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            Assert.True(calls >= 2, $"The other timer must keep firing, fired {calls} times");
        }
        finally
        {
            other.Kill();
        }
    }

    [Fact]
    public async Task Repeat_KillsItselfAndCollectsGarbage_FromCallback()
    {
        await WaitOneFrame();

        var calls = 0;
        var laterFired = false;
        Timer? timer = null;
        timer = new Timer(0.05f, () =>
        {
            calls++;
            timer!.Kill();
            ForceGc();
        }, TimerFlags.REPEAT);
        _ = new Timer(0.2f, () => { laterFired = true; });

        await WaitForSeconds(0.4f);
        await WaitOneFrame();

        Assert.Equal(1, calls);
        Assert.True(laterFired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginMapEnd_KillsOnlyTheMapTimers(bool direct)
    {
        await WaitOneFrame();

        var mapCalls = 0;
        var pendingCalls = 0;
        var otherCalls = 0;
        var plugin = new TimerOwner();
        var timers = new List<Timer>();

        Timer Start(float interval, Action callback, TimerFlags flags)
        {
            var timer = direct ? new Timer(interval, callback, flags) : plugin.AddTimer(interval, callback, flags);
            timers.Add(timer);
            return timer;
        }

        try
        {
            var (_, closure) = StartTracked(
                callback => Start(0.05f, callback, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE), () => { mapCalls++; });
            Start(0.3f, () => { pendingCalls++; }, TimerFlags.STOP_ON_MAPCHANGE);
            Start(0.05f, () => { otherCalls++; }, TimerFlags.REPEAT);
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            // Calls the listener directly, so the test needs no map change. Ends the map timers of all plugins.
            Assert.IsType<Listeners.OnMapEnd>(Assert.Single(plugin.Listeners.Keys))();
            ForceGc();
            Assert.False(closure.IsAlive, "The callback must not outlive the map");

            var (mapCallsAtEnd, otherCallsAtEnd) = (mapCalls, otherCalls);
            await WaitForSeconds(0.3f);
            await WaitOneFrame();
            Assert.True(mapCallsAtEnd >= 2);
            Assert.Equal(mapCallsAtEnd, mapCalls);
            Assert.Equal(0, pendingCalls);
            Assert.True(otherCalls > otherCallsAtEnd, "A timer without STOP_ON_MAPCHANGE must keep firing");
        }
        finally
        {
            timers.ForEach(timer => timer.Kill());
            plugin.Dispose();
        }
    }

    [Theory]
    [InlineData(0.3f, (TimerFlags)0)]
    [InlineData(0.05f, TimerFlags.REPEAT)]
    [InlineData(0.05f, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE)]
    public async Task PluginDispose_KillsTimersFromTheConstructor(float interval, TimerFlags flags)
    {
        await WaitOneFrame();

        var calls = 0;
        var plugin = new TimerOwner();
        var (timer, closure) = StartTracked(callback => new Timer(interval, callback, flags), () => { calls++; });

        try
        {
            if (flags.HasFlag(TimerFlags.REPEAT)) await WaitUntilAsync(() => calls > 0, "the timer to fire");

            plugin.Dispose();
            var callsAtDispose = calls;
            ForceGc();
            var outlivesPlugin = closure.IsAlive;

            await WaitForSeconds(0.5f);
            await WaitOneFrame();
            Assert.Equal(callsAtDispose, calls);
            Assert.False(outlivesPlugin, "The callback must not outlive the plugin");
        }
        finally
        {
            timer.Kill();
            plugin.Dispose();
        }
    }

    [Fact]
    public async Task PluginDispose_KeepsTheTimerOfAnotherLoadContext()
    {
        await WaitOneFrame();

        var calls = 0;
        Action inner = () => { calls++; };
        // The method of this delegate is Action.Invoke, which belongs to the default load context.
        var callback = new Action(inner.Invoke);
        Assert.NotSame(AssemblyLoadContext.GetLoadContext(typeof(TimerOwner).Assembly),
            AssemblyLoadContext.GetLoadContext(callback.Method.Module.Assembly));
        var timer = new Timer(0.05f, callback, TimerFlags.REPEAT);

        try
        {
            new TimerOwner().Dispose();
            ForceGc();

            await WaitUntilAsync(() => calls > 0, "the timer of another plugin to fire");
        }
        finally
        {
            timer.Kill();
        }
    }

    [Fact]
    public async Task KillTimer_WithTheHandlesOfEndedTimers_KeepsTheNewTimers()
    {
        await WaitOneFrame();

        const int count = 64;
        var calls = 0;
        var unused = FunctionReference.Create(() => { });
        var staleHandles = Enumerable.Range(0, count).Select(_ => NativeAPI.CreateTimer(60f, unused, 0)).ToList();
        staleHandles.ForEach(NativeAPI.KillTimer);
        // Native code deletes killed timers at the end of a frame.
        await WaitOneFrame();
        await WaitOneFrame();
        var timers = Enumerable.Range(0, count).Select(_ => new Timer(0.05f, () => { calls++; })).ToList();

        try
        {
            staleHandles.ForEach(NativeAPI.KillTimer);
            await WaitForSeconds(0.2f);
            await WaitOneFrame();

            Assert.Equal(count, calls);
        }
        finally
        {
            timers.ForEach(timer => timer.Kill());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddTimer_DropsEndedTimersFromTheList(bool tickTimer)
    {
        await WaitOneFrame();

        var fired = false;
        var plugin = new TimerOwner();
        Timer Start(float interval, Action callback) => tickTimer
            ? plugin.AddTickTimer((int)(interval / Server.TickInterval), callback)
            : plugin.AddTimer(interval, callback);

        try
        {
            var running = Start(60f, () => { });
            Start(0.05f, () => { fired = true; });
            Start(60f, () => { }).Kill();
            await WaitUntilAsync(() => fired, "the timer to fire");

            var added = Start(60f, () => { });

            Assert.Equal(new[] { running, added }, plugin.Timers);
            // Plugins kill their timers in such a loop, so Kill must not change the list.
            foreach (var timer in plugin.Timers) timer.Kill();
        }
        finally
        {
            plugin.Dispose();
        }
    }

    // Not inlined, so that no local of the test keeps the closure alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Timer Timer, WeakReference Closure) StartTracked(Func<Action, Timer> start, Action onCall)
    {
        var closure = new object();
        var timer = start(() =>
        {
            GC.KeepAlive(closure);
            onCall();
        });
        return (timer, new WeakReference(closure));
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
