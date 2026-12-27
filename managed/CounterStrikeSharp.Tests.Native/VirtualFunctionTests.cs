using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Timers;
using Moq;
using Xunit;

namespace NativeTestsPlugin;

public class VirtualFunctionTests
{
    [Fact]
    public async Task ShouldHook()
    {
        var mock = new Mock<Action>();

        var hookHandler = (DynamicHook hook) =>
        {
            mock.Object.Invoke();
            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(hookHandler, HookMode.Pre);

            // Verify hook
            await WaitOneFrame();
            await WaitOneFrame();
            mock.Verify(s => s(), Times.AtLeastOnce);
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(hookHandler, HookMode.Pre);
            mock.Reset();

            // Verify unhook
            await WaitOneFrame();
            await WaitOneFrame();
            mock.Verify(s => s(), Times.Never);
        }
    }

    [Fact]
    public async Task ShouldPreventPostHooks()
    {
        var mock = new Mock<Action>();

        var preHookHandler = (DynamicHook hook) => { return HookResult.Stop; };

        var postHookHandler = (DynamicHook hook) =>
        {
            mock.Object.Invoke();
            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(preHookHandler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(postHookHandler, HookMode.Post);

            await WaitOneFrame();
            mock.Verify(s => s(), Times.Never, "Post hook should not be called if pre hook returns Stop.");
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(preHookHandler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(postHookHandler, HookMode.Post);
        }
    }

    [Fact]
    public void MemoryFunction_SameSignatureDifferentArguments_CreatesSeparateFunctions()
    {
#pragma warning disable CS0618
        var twoFlags = VirtualFunctions.CBasePlayerController_SetPawnFunc;
#pragma warning restore CS0618
        var fourFlags = VirtualFunctions.CBasePlayerController_SetPawnFullFunc;
        var fourFlagsAgain =
            new MemoryFunctionVoid<CBasePlayerController, CBasePlayerPawn, bool, bool, bool, bool>(
                GameData.GetSignature("CBasePlayerController_SetPawn"));

        Assert.NotEqual(IntPtr.Zero, twoFlags.Handle);
        Assert.NotEqual(twoFlags.Handle, fourFlags.Handle);
        Assert.Equal(fourFlags.Handle, fourFlagsAgain.Handle);
    }

    [Fact]
    public async Task MemoryHook_PluginDispose_RemovesTheHooksAndReleasesTheHandlers()
    {
        await WaitOneFrame();

        var preCalls = 0;
        var postCalls = 0;
        var plugin = new HookOwner();
        var pre = HookTracked(() => { preCalls++; }, HookMode.Pre);
        var post = HookTracked(() => { postCalls++; }, HookMode.Post);

        try
        {
            await WaitUntilAsync(() => preCalls > 0 && postCalls > 0, "both hooks to fire");

            plugin.Dispose();
            var (preCallsAtDispose, postCallsAtDispose) = (preCalls, postCalls);
            ForceGc();
            Assert.False(pre.IsAlive || post.IsAlive, "The handlers must not outlive the plugin");

            await WaitOneFrame();
            await WaitOneFrame();
            Assert.Equal((preCallsAtDispose, postCallsAtDispose), (preCalls, postCalls));
        }
        finally
        {
            UnhookTracked(pre, HookMode.Pre);
            UnhookTracked(post, HookMode.Post);
            plugin.Dispose();
        }
    }

    [Fact]
    public async Task MemoryHook_PluginDispose_KeepsTheHandlerOfAnotherLoadContext()
    {
        await WaitOneFrame();

        var calls = 0;
        Func<DynamicHook, HookResult> inner = _ =>
        {
            calls++;
            return HookResult.Continue;
        };
        // The method of this delegate is Func.Invoke, which belongs to the default load context.
        var handler = new Func<DynamicHook, HookResult>(inner.Invoke);
        Assert.NotSame(AssemblyLoadContext.GetLoadContext(typeof(HookOwner).Assembly),
            AssemblyLoadContext.GetLoadContext(handler.Method.Module.Assembly));

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, HookMode.Pre);
            new HookOwner().Dispose();
            ForceGc();

            await WaitUntilAsync(() => calls > 0, "the hook of another plugin to fire");
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Pre);
        }
    }

    [Fact]
    public async Task MemoryHook_Unhook_ReleasesTheHandler()
    {
        await WaitOneFrame();

        var calls = 0;
        var handler = HookTracked(() => { calls++; }, HookMode.Pre);

        try
        {
            await WaitUntilAsync(() => calls > 0, "the hook to fire");
        }
        finally
        {
            UnhookTracked(handler, HookMode.Pre);
        }

        ForceGc();
        Assert.False(handler.IsAlive, "The handler must not outlive its hook");
    }

    [Fact]
    public async Task MemoryHook_OneHandlerForPreAndPost_KeepsPostAfterPreIsRemoved()
    {
        await WaitOneFrame();

        var calls = 0;
        Func<DynamicHook, HookResult> handler = _ =>
        {
            calls++;
            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, HookMode.Post);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Pre);
            ForceGc();

            await WaitUntilAsync(() => calls > 0, "the post hook to fire");
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Post);
        }
    }

    // Not public, because the plugin loader takes the first exported IPlugin type.
    private sealed class HookOwner : BasePlugin
    {
        public override string ModuleName => "HookOwner";
        public override string ModuleVersion => "1.0.0";
    }

    // Not inlined, so that no local of the test keeps the handler alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference HookTracked(Action onCall, HookMode mode)
    {
        Func<DynamicHook, HookResult> handler = _ =>
        {
            onCall();
            return HookResult.Continue;
        };
        VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, mode);
        return new WeakReference(handler);
    }

    // A collected handler has no hook left, because each hook keeps its handler alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UnhookTracked(WeakReference tracked, HookMode mode)
    {
        if (tracked.Target is Func<DynamicHook, HookResult> handler)
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, mode);
        }
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // Can abort the server when the native library is older than this test.
    [Fact]
    public async Task HandlerRemovedDuringDispatch_IsNotCalled()
    {
        await WaitOneFrame();

        var removerCalls = 0;
        var removedCalls = 0;
        Func<DynamicHook, HookResult> removed = _ =>
        {
            removedCalls++;
            return HookResult.Continue;
        };
        Func<DynamicHook, HookResult> remover = _ =>
        {
            if (removerCalls++ == 0)
            {
                VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(removed, HookMode.Pre);
                ForceGc();
            }

            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(remover, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(removed, HookMode.Pre);

            await WaitUntilAsync(() => removerCalls > 0, "the first hook to fire");
            Assert.Equal(0, removedCalls);
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(remover, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(removed, HookMode.Pre);
        }
    }
}