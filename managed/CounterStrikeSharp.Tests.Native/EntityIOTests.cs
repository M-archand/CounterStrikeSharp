using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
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

    [Fact]
    public async Task HookSingleEntityOutput_MapEnd_RemovesEveryHook()
    {
        var first = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        var second = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(first);
        Assert.NotNull(second);

        var plugin = new HookOwner();
        var fired = new List<(uint Entity, string Output)>();
        var handler = Record(fired);

        try
        {
            plugin.HookSingleEntityOutput(first, "OnUser1", handler);
            plugin.HookSingleEntityOutput(first, "OnUser1", handler);
            plugin.HookSingleEntityOutput(first, "OnUser2", handler);
            plugin.HookSingleEntityOutput(second, "OnUser1", handler);
            plugin.HookEntityOutput("prop_dynamic", "OnUser2", handler);
            await FireBothOutputs(second);

            Assert.Equal(new[] { (second.Index, "OnUser1"), (second.Index, "OnUser2") }, fired);
            fired.Clear();

            // Calls the listener directly, so the test needs no map change.
            Assert.IsType<Listeners.OnMapEnd>(Assert.Single(plugin.Listeners.Keys))();
            await FireBothOutputs(first);
            await FireBothOutputs(second);

            // Only the hook of HookEntityOutput survives the map.
            Assert.Equal(new[] { (first.Index, "OnUser2"), (second.Index, "OnUser2") }, fired);
            Assert.Single(plugin.EntityOutputHooks);
            Assert.Empty(plugin.EntitySingleOutputHooks);

            // A hook of the next map works and ends with the plugin.
            fired.Clear();
            plugin.HookSingleEntityOutput(first, "OnUser1", handler);
            NativeAPI.AcceptInput(first.Handle, "FireUser1", IntPtr.Zero, IntPtr.Zero, "", 0);
            plugin.Dispose();
            await FireBothOutputs(first);

            Assert.Equal((first.Index, "OnUser1"), Assert.Single(fired));
        }
        finally
        {
            plugin.Dispose();
            first.Remove();
            second.Remove();
        }
    }

    [Fact]
    public async Task UnhookSingleEntityOutput_RemovesOnlyTheMatchingHook()
    {
        var first = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        var second = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(first);
        Assert.NotNull(second);

        var plugin = new HookOwner();
        var fired = new List<(uint Entity, string Output)>();
        var handler = Record(fired);

        try
        {
            plugin.HookSingleEntityOutput(first, "OnUser1", handler);
            plugin.HookSingleEntityOutput(second, "OnUser1", handler);

            plugin.UnhookSingleEntityOutput(first, "OnUser2", handler);
            await FireBothOutputs(first);
            Assert.Equal((first.Index, "OnUser1"), Assert.Single(fired));
            fired.Clear();

            plugin.UnhookSingleEntityOutput(first, "OnUser1", handler);
            await FireBothOutputs(first);
            await FireBothOutputs(second);
            Assert.Equal((second.Index, "OnUser1"), Assert.Single(fired));
            fired.Clear();

            plugin.UnhookSingleEntityOutput(second, "OnUser1", handler);
            await FireBothOutputs(second);
            Assert.Empty(fired);
        }
        finally
        {
            plugin.Dispose();
            first.Remove();
            second.Remove();
        }
    }

    [Fact]
    public async Task UnhookSingleEntityOutput_RemovedEntity_RemovesTheHook()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var plugin = new HookOwner();
        var handler = Record([]);

        try
        {
            plugin.HookSingleEntityOutput(entity, "OnUser1", handler);
            Assert.Single(plugin.EntityOutputHooks);

            entity.Remove();
            await WaitUntilAsync(() => entity.EntityHandle.Value == null, "the entity to be removed", 2);
            plugin.UnhookSingleEntityOutput(entity, "OnUser1", handler);

            Assert.Empty(plugin.EntityOutputHooks);
        }
        finally
        {
            plugin.Dispose();
            entity.EntityHandle.Value?.Remove();
        }
    }

    private static EntityIO.EntityOutputHandler Record(List<(uint Entity, string Output)> fired) => (_, name, _, caller, _, _) =>
    {
        fired.Add((caller.Index, name));
        return HookResult.Continue;
    };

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

    [Theory]
    [InlineData("0", false)]
    [InlineData("0", true)]
    [InlineData("0.1", false)]
    [InlineData("0.1", true)]
    public Task OutputValue_Text_ReachesTheTarget(string delay, bool change) =>
        CheckOutputValue("logic_case", "OnDefault", "InValue", delay, "Original Text", "Original Text",
            change ? "Changed Text" : "Original Text");

    [Theory]
    [InlineData("0", false)]
    [InlineData("0", true)]
    [InlineData("0.1", false)]
    [InlineData("0.1", true)]
    public Task OutputValue_Number_ReachesTheTarget(string delay, bool change) =>
        CheckOutputValue("math_counter", "OutValue", "SetValue", delay, "3.5", 3.5f, change ? 7.25f : 3.5f);

    private static async Task CheckOutputValue<T>(string classname, string output, string input, string delay, string sent,
        T original, T expected)
    {
        var target = SpawnNamed(classname, "css_output_target");
        var source = SpawnNamed(classname, "css_output_source");
        var plugin = new HookOwner();
        var seen = new List<T>();
        EntityIO.EntityOutputHandler changing = (_, _, _, caller, value, _) =>
        {
            if (caller.Handle != source.Handle) return HookResult.Continue;

            seen.Add(value.Get<T>());
            if (!Equals(original, expected)) value.Set(expected);
            return HookResult.Continue;
        };
        EntityIO.EntityOutputHandler recording = (_, _, _, caller, value, _) =>
        {
            if (caller.Handle == source.Handle || caller.Handle == target.Handle) seen.Add(value.Get<T>());
            return HookResult.Continue;
        };

        try
        {
            plugin.HookEntityOutput(classname, output, changing);
            plugin.HookEntityOutput(classname, output, recording);
            plugin.HookEntityOutput(classname, output, recording, HookMode.Post);
            source.AcceptInput("AddOutput", value: $"{output}>css_output_target>{input}>>{delay}>-1");

            // The event queue starts the chain, because inside AcceptInput the text of Set would not be freed at once.
            source.AddEntityIOEvent(input, value: sent);
            await WaitUntilAsync(() => seen.Count >= 5, "the value to reach the target", 2);

            // Source: changing, recording, recording after the output. Target: recording before and after its output.
            Assert.Equal(new[] { original, expected, expected, expected, expected }, seen);
        }
        finally
        {
            plugin.Dispose();
            source.Remove();
            target.Remove();
        }
    }

    private static CBaseEntity SpawnNamed(string classname, string name)
    {
        var entity = Utilities.CreateEntityByName<CBaseEntity>(classname);
        Assert.NotNull(entity);

        using var keyValues = new CEntityKeyValues();
        keyValues.SetString("targetname", name);
        entity.DispatchSpawn(keyValues);
        return entity;
    }

    [Fact]
    public async Task OutputWithoutValue_GivesAnEmptyVariant()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        var plugin = new HookOwner();
        var seen = new List<(fieldtype_t Type, long Data)>();

        try
        {
            plugin.HookEntityOutput("prop_dynamic", "OnUser1", (_, _, _, caller, value, _) =>
            {
                if (caller.Handle == entity.Handle) seen.Add((value.FieldType, Marshal.ReadInt64(value.Handle)));
                return HookResult.Continue;
            });
            entity.AddEntityIOEvent("FireUser1");
            await WaitUntilAsync(() => seen.Count > 0, "the output", 2);

            Assert.Equal((fieldtype_t.FIELD_VOID, 0L), Assert.Single(seen));
        }
        finally
        {
            plugin.Dispose();
            entity.Remove();
        }
    }
}
