using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Utils;
using Moq;
using Xunit;

namespace NativeTestsPlugin;

public class EntityIOTests
{
    [Fact]
    public void GetDesignerName_ReturnsCorrectName()
    {
        var world = Utilities.FindAllEntitiesByDesignerName<CWorld>("worldent").FirstOrDefault();

        Assert.NotNull(world);
        Assert.Equal("worldent", world.DesignerName);
    }

    [Fact]
    public void GetEntityFromIndex_ReturnsValidPointer()
    {
        var world = Utilities.GetEntityFromIndex<CWorld>(0);
        Assert.NotNull(world);

        Assert.NotNull(world);
        Assert.Equal("worldent", world.DesignerName);
    }

    [Fact]
    public void GetEntityFromHandle_Works()
    {
        var world = Utilities.FindAllEntitiesByDesignerName<CWorld>("worldent").FirstOrDefault();

        Assert.NotNull(world);

        var worldFromHandle = world.EntityHandle.Get().As<CWorld>();

        Assert.Equal(world.Handle, worldFromHandle.Handle);
    }

    [Fact]
    public async Task AcceptInput_DoesNotThrow()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var mock = new Mock<Action>();
        var callback = FunctionReference.Create(mock.Object);
        var isHooked = false;

        try
        {
            NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", callback, HookMode.Pre);
            isHooked = true;
            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            await WaitOneFrame();

            Assert.Single(mock.Invocations);

            // Test unhook
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", callback, HookMode.Pre);
            isHooked = false;
            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);

            await WaitOneFrame();
            Assert.Single(mock.Invocations);
        }
        finally
        {
            if (isHooked)
            {
                NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", callback, HookMode.Pre);
            }

            FunctionReference.Remove(callback.Identifier);
            entity.Remove();
        }
    }

    [Fact]
    public async Task HookEntityOutput_OneHandlerOnTwoOutputs_UnhooksEachOnItsOwn()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var plugin = new HookOwner();
        var fired = new List<string>();
        EntityIO.EntityOutputHandler handler = (_, name, _, _, _, _) =>
        {
            fired.Add(name);
            return HookResult.Continue;
        };

        try
        {
            plugin.HookEntityOutput("prop_dynamic", "OnUser1", handler);
            plugin.HookEntityOutput("prop_dynamic", "OnUser2", handler);
            plugin.UnhookEntityOutput("prop_dynamic", "OnUser1", handler);
            await FireBothOutputs(entity);

            Assert.Equal("OnUser2", Assert.Single(fired));

            plugin.Dispose();
            await FireBothOutputs(entity);

            Assert.Single(fired);
        }
        finally
        {
            plugin.Dispose();
            entity.Remove();
        }
    }

    private static async Task FireBothOutputs(CBaseModelEntity entity)
    {
        NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
        NativeAPI.AcceptInput(entity.Handle, "FireUser2", IntPtr.Zero, IntPtr.Zero, "", 0);
        await WaitOneFrame();
    }

    // Not public, because the plugin loader takes the first exported IPlugin type.
    private sealed class HookOwner : BasePlugin
    {
        public override string ModuleName => "HookOwner";
        public override string ModuleVersion => "1.0.0";
    }

    [Fact]
    public void NestedDispatch_EntityOutput_KeepsTheArguments()
    {
        var outer = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        var inner = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(outer);
        Assert.NotNull(inner);

        var plugin = new HookOwner();
        var callers = new List<IntPtr>();
        EntityIO.EntityOutputHandler nesting = (_, _, _, caller, _, _) =>
        {
            if (caller.Handle == outer.Handle)
                NativeAPI.AcceptInput(inner.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            return HookResult.Continue;
        };
        EntityIO.EntityOutputHandler recording = (_, _, _, caller, _, _) =>
        {
            callers.Add(caller.Handle);
            return HookResult.Continue;
        };

        try
        {
            plugin.HookEntityOutput("prop_dynamic", "OnUser1", nesting);
            plugin.HookEntityOutput("prop_dynamic", "OnUser1", recording);

            NativeAPI.AcceptInput(outer.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);

            Assert.Equal(new[] { inner.Handle, outer.Handle }, callers);
        }
        finally
        {
            plugin.Dispose();
            outer.Remove();
            inner.Remove();
        }
    }

    [Fact]
    public void HandlerRemovedDuringDispatch_IsNotCalled()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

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
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", removed, HookMode.Pre);
            return HookResult.Continue;
        });

        NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", remover, HookMode.Pre);
        NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", removed, HookMode.Pre);
        NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", last, HookMode.Pre);
        try
        {
            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            Assert.Equal(new[] { "remover", "last" }, calls);
        }
        finally
        {
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", remover, HookMode.Pre);
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", removed, HookMode.Pre);
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", last, HookMode.Pre);
            entity.Remove();
        }
    }

    [Theory]
    [InlineData(HookMode.Pre, false)]
    [InlineData(HookMode.Pre, true)]
    [InlineData(HookMode.Post, false)]
    [InlineData(HookMode.Post, true)]
    public void OnlyHandler_RemovesItselfDuringDispatch(HookMode mode, bool nested)
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var calls = 0;
        FunctionReference handler = null!;
        handler = FunctionReference.Create(() =>
        {
            calls++;
            if (nested && calls == 1)
                NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            else
                // No handler is left after this, but the dispatch still reads the hook of this output.
                NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", handler, mode);
            return HookResult.Continue;
        });

        NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", handler, mode);
        try
        {
            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            Assert.Equal(nested ? 2 : 1, calls);

            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            Assert.Equal(nested ? 2 : 1, calls);
        }
        finally
        {
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", handler, mode);
            entity.Remove();
        }
    }

    [Theory]
    [InlineData(HookMode.Pre)]
    [InlineData(HookMode.Post)]
    public void LastHandlerOfALaterKey_RemovedDuringDispatch(HookMode mode)
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var calls = new List<string>();
        var removed = FunctionReference.Create(() =>
        {
            calls.Add("removed");
            return HookResult.Continue;
        });
        var remover = FunctionReference.Create(() =>
        {
            calls.Add("remover");
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", removed, mode);
            return HookResult.Continue;
        });

        // The dispatch calls the handlers of "*" before those of the class name.
        NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", removed, mode);
        NativeAPI.HookEntityOutput("*", "OnUser1", remover, mode);
        try
        {
            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            Assert.Equal("remover", Assert.Single(calls));
        }
        finally
        {
            NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", removed, mode);
            NativeAPI.UnhookEntityOutput("*", "OnUser1", remover, mode);
            entity.Remove();
        }
    }

    [Fact]
    public async Task HookAndUnhook_ManyTimes_DoesNotLeak()
    {
        InputArgument callback = FunctionReference.Create(() => HookResult.Continue);
        long before = 0;

        // One batch per frame, because a long frame delays the console commands of the next tests.
        for (var batch = 0; batch <= 40; batch++)
        {
            if (batch == 1) before = Environment.WorkingSet;
            for (var i = 0; i < 5_000; i++)
            {
                NativeAPI.HookEntityOutput("prop_dynamic", "OnUser1", callback, HookMode.Pre);
                NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser1", callback, HookMode.Pre);
            }

            await WaitOneFrame();
        }

        // A leak of the native hook costs about 0.9 KB per cycle, which is 180 MB here.
        var grownMb = (Environment.WorkingSet - before) / (1024 * 1024);
        Assert.True(grownMb < 30, $"The working set grew by {grownMb} MB.");
    }

    [Fact]
    public async Task AddEntityIOEvent_WithLegacyOutputId_FiresOutput()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var mock = new Mock<Action>();
        var callback = FunctionReference.Create(mock.Object);
        var isHooked = false;

        try
        {
            NativeAPI.HookEntityOutput("prop_dynamic", "OnUser2", callback, HookMode.Pre);
            isHooked = true;
            entity.AddEntityIOEvent("FireUser2", outputId: 12345);
            await WaitOneFrame();

            Assert.Single(mock.Invocations);
        }
        finally
        {
            if (isHooked)
            {
                NativeAPI.UnhookEntityOutput("prop_dynamic", "OnUser2", callback, HookMode.Pre);
            }

            FunctionReference.Remove(callback.Identifier);
            entity.Remove();
        }
    }

    [Fact]
    public async Task HookEntityOutput_WithWildcardOutputName_IsCalled()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var mock = new Mock<Action>();
        var callback = FunctionReference.Create(mock.Object);
        var isHooked = false;

        try
        {
            NativeAPI.HookEntityOutput("prop_dynamic", "*", callback, HookMode.Pre);
            isHooked = true;
            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            await WaitOneFrame();

            Assert.NotEmpty(mock.Invocations);
        }
        finally
        {
            if (isHooked)
            {
                NativeAPI.UnhookEntityOutput("prop_dynamic", "*", callback, HookMode.Pre);
            }

            FunctionReference.Remove(callback.Identifier);
            entity.Remove();
        }
    }

    [Fact]
    public async Task FireOutput_WithoutHooks_StillReachesItsConnections()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var handle = new CHandle<CBaseModelEntity>(entity.EntityHandle.Raw);

        try
        {
            NativeAPI.AcceptInput(entity.Handle, "AddOutput", IntPtr.Zero, IntPtr.Zero, "OnUser1>!self>Kill>>0>-1", 0);
            await WaitOneFrame();
            Assert.NotNull(handle.Value);

            NativeAPI.AcceptInput(entity.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            await WaitUntilAsync(() => handle.Value == null, "the output to kill its entity");
        }
        finally
        {
            handle.Value?.Remove();
        }
    }
}
