using System.Collections.Generic;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace NativeTestsPlugin;

public class NativeObjectsTests
{
    [Fact]
    public async Task EnsureNativeHandle_IsFreed_Vector3()
    {
        await Server.NextFrameAsync(() =>
        {
            var entryCount = NativeHandleTracker._entries.Count;
            var vector = new Vector(0, 0, 500);
            Assert.Equal(IntPtr.Zero, vector.RawHandle);
            Assert.Equal(500, NativeAPI.VectorGetZ(vector.Handle));
            Assert.Equal(entryCount + 1, NativeHandleTracker._entries.Count);
        });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Task.Delay(1000);
        Assert.Empty(NativeHandleTracker._entries);
    }

    [Fact]
    public void UnknownNative_ThrowsNativeException()
    {
        var context = ScriptContext.GlobalScriptContext;
        var tickInterval = NativeAPI.GetTickInterval();

        // Native names hash to 32 bits, so no native can have this identifier.
        context.Reset();
        context.SetIdentifier(0xFFFFFFFFFF);
        context.Invoke();

        var error = Assert.Throws<NativeException>(context.CheckErrors);
        Assert.Contains("0xFFFFFFFFFF", error.Message);
        Assert.Equal(tickInterval, NativeAPI.GetTickInterval());
    }

    // Never add a native that crashes on a null string (AddListener, ClientPrint, GetSchemaOffset): it ends the server.
    private static readonly Dictionary<string, Action<IntPtr, FunctionReference, UserMessage>> RejectedNullStrings = new()
    {
        ["UsermessageFindmessageidbyname"] = (_, _, _) => NativeAPI.UsermessageFindmessageidbyname(null!),
        ["SetHasClass panel"] = (hud, _, _) => NativeAPI.SetHasClass(hud, null!, "class", true),
        ["SetHasClass class"] = (hud, _, _) => NativeAPI.SetHasClass(hud, "panel", null!, true),
        ["SetDialogVariableString panel"] = (hud, _, _) => NativeAPI.SetDialogVariableString(hud, null!, "name", "value"),
        ["SetDialogVariableString name"] = (hud, _, _) => NativeAPI.SetDialogVariableString(hud, "panel", null!, "value"),
        ["SetDialogVariableString value"] = (hud, _, _) => NativeAPI.SetDialogVariableString(hud, "panel", "name", null!),
        ["HookEntityOutput class"] = (_, callback, _) => NativeAPI.HookEntityOutput(null!, "output", callback, HookMode.Pre),
        ["HookEntityOutput output"] = (_, callback, _) => NativeAPI.HookEntityOutput("class", null!, callback, HookMode.Pre),
        ["UnhookEntityOutput class"] = (_, callback, _) => NativeAPI.UnhookEntityOutput(null!, "output", callback, HookMode.Pre),
        ["UnhookEntityOutput output"] = (_, callback, _) => NativeAPI.UnhookEntityOutput("class", null!, callback, HookMode.Pre),
        ["HookEvent"] = (_, callback, _) => NativeAPI.HookEvent(null!, callback, false),
        ["UnhookEvent"] = (_, callback, _) => NativeAPI.UnhookEvent(null!, callback, false),
        ["CreateVirtualFunctionBySignature binary"] = (_, _, _) => NativeAPI.CreateVirtualFunctionBySignature(0, null!, "AB", 0, 0, []),
        ["CreateVirtualFunctionBySymbol binary"] = (_, _, _) => NativeAPI.CreateVirtualFunctionBySymbol(null!, "CCSGameRules", 0, 0, 0, []),
        ["CreateVirtualFunctionBySymbol symbol"] = (_, _, _) => NativeAPI.CreateVirtualFunctionBySymbol(Addresses.ServerPath, null!, 0, 0, 0, []),
        ["FindSignature module"] = (_, _, _) => NativeAPI.FindSignature(null!, "AB"),
        ["FindVirtualTable module"] = (_, _, _) => NativeAPI.FindVirtualTable(null!, "CCSGameRules"),
        ["FindVirtualTable name"] = (_, _, _) => NativeAPI.FindVirtualTable(Addresses.ServerPath, null!),
        ["PbHasfield"] = (_, _, message) => NativeAPI.PbHasfield(message, null!),
        ["PbReadstring"] = (_, _, message) => NativeAPI.PbReadstring(message, null!, -1),
        ["PbAddint"] = (_, _, message) => NativeAPI.PbAddint(message, null!, 1)
    };

    public static TheoryData<string> RejectedNullStringNames => new(RejectedNullStrings.Keys);

    [Theory]
    [MemberData(nameof(RejectedNullStringNames))]
    public void NativeCall_RejectedNullString_ThrowsNativeException(string name)
    {
        // std::string(nullptr) throws only on Linux. On Windows it reads the null pointer.
        if (OperatingSystem.IsWindows()) return;

        var tickInterval = NativeAPI.GetTickInterval();
        using var message = UserMessage.FromPartialName("TextMsg");
        var hud = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout")!;
        var callback = FunctionReference.Create(() => { });
        try
        {
            var error = Assert.Throws<NativeException>(() => RejectedNullStrings[name](hud.Handle, callback, message));

            // Some of these natives also throw for an empty text, but for another reason.
            Assert.Contains("null", error.Message);
            Assert.Equal(tickInterval, NativeAPI.GetTickInterval());
        }
        finally
        {
            FunctionReference.Remove(callback.Identifier);
            hud.Remove();
        }
    }

    private static readonly Dictionary<string, (object? Expected, Func<IntPtr, IntPtr, object?> Call)> AcceptedNullStrings = new()
    {
        ["IsMapValid"] = (false, (_, _) => NativeAPI.IsMapValid(null!)),
        ["FindConvar"] = (IntPtr.Zero, (_, _) => NativeAPI.FindConvar(null!)),
        ["CreateEvent"] = (IntPtr.Zero, (_, _) => NativeAPI.CreateEvent(null!, true)),
        ["MetaFactory"] = (IntPtr.Zero, (_, _) => NativeAPI.MetaFactory(null!)),
        ["FindSignature signature"] = (IntPtr.Zero, (_, _) => NativeAPI.FindSignature(Addresses.ServerPath, null!)),
        ["GetSchemaChainOffset"] = ((short)0, (_, _) => NativeAPI.GetSchemaChainOffset(null!)),
        ["GetSchemaClassSize"] = (-1, (_, _) => NativeAPI.GetSchemaClassSize(null!)),
        ["EntityKeyValuesHasValue"] = (false, (_, keyValues) => NativeAPI.EntityKeyValuesHasValue(keyValues, null!)),
        ["EntityKeyValuesGetValue"] = (0, (_, keyValues) => NativeAPI.EntityKeyValuesGetValue<int>(keyValues, null!, (uint)KeyValuesType.TYPE_INT)),
        ["GetEventBool"] = (false, (gameEvent, _) => NativeAPI.GetEventBool(gameEvent, null!)),
        ["GetEventInt"] = (0, (gameEvent, _) => NativeAPI.GetEventInt(gameEvent, null!)),
        ["GetEventFloat"] = (0f, (gameEvent, _) => NativeAPI.GetEventFloat(gameEvent, null!)),
        ["GetEventString"] = ("", (gameEvent, _) => NativeAPI.GetEventString(gameEvent, null!)),
        ["GetEventUint64"] = (0ul, (gameEvent, _) => NativeAPI.GetEventUint64(gameEvent, null!)),
        ["GetEventPlayerController"] = (IntPtr.Zero, (gameEvent, _) => NativeAPI.GetEventPlayerController(gameEvent, null!)),
        ["GetEventPlayerPawn"] = (IntPtr.Zero, (gameEvent, _) => NativeAPI.GetEventPlayerPawn(gameEvent, null!)),
        ["GetCommandParamValue param"] = (7, (_, _) => NativeAPI.GetCommandParamValue<int>(null!, DataType.DATA_TYPE_INT, 7)),
        ["GetCommandParamValue default"] =
            (null, (_, _) => NativeAPI.GetCommandParamValue<string>("-css_itest_missing", DataType.DATA_TYPE_STRING, null!)),
        ["GetClientConvarValue"] = ("", (_, _) => NativeAPI.GetClientConvarValue(0, null!)),
        ["SetEventString value"] = ("", (gameEvent, _) =>
        {
            NativeAPI.SetEventString(gameEvent, "weapon", "old");
            NativeAPI.SetEventString(gameEvent, "weapon", null!);
            return NativeAPI.GetEventString(gameEvent, "weapon");
        }),
        ["SetConvarValueAsString value"] =
            ("", (_, _) => ChangeStringConVar(conVar => NativeAPI.SetConvarValueAsString(conVar.AccessIndex, null!))),
        ["SetConvarStringValue value"] =
            ("", (_, _) => ChangeStringConVar(conVar => NativeAPI.SetConvarStringValue(NativeAPI.FindConvar(conVar.Name), null!))),
        ["CEntityKeyValues.SetString value"] = ("", (_, pointer) =>
        {
            var keyValues = new CEntityKeyValues(pointer);
            keyValues.SetString("key", "old");
            keyValues.SetString("key", null!);
            return keyValues.GetString("key");
        }),
        ["AddCommand description"] = (null, (_, _) => RunWithCallback(callback =>
        {
            NativeAPI.AddCommand("css_itest_null_description", null!, false, 0, callback);
            NativeAPI.RemoveCommand("css_itest_null_description", callback);
        })),
        ["RemoveCommand name"] = (null, (_, _) => RunWithCallback(callback => NativeAPI.RemoveCommand(null!, callback)))
    };

    public static TheoryData<string> AcceptedNullStringNames => new(AcceptedNullStrings.Keys);

    [Theory]
    [MemberData(nameof(AcceptedNullStringNames))]
    public void NativeCall_AcceptedNullString_ReturnsTheExpectedResult(string name)
    {
        // Not checked on Windows: most of these results come from the engine.
        if (OperatingSystem.IsWindows()) return;

        var (expected, call) = AcceptedNullStrings[name];
        var gameEvent = NativeAPI.CreateEvent("player_death", true);
        var keyValues = NativeAPI.EntityKeyValuesNew();
        try
        {
            // This result is not zero, so a native that keeps the previous result fails below.
            Assert.NotEmpty(NativeAPI.GetMapName());
            Assert.Equal(expected, call(gameEvent, keyValues));
        }
        finally
        {
            NativeAPI.EntityKeyValuesRelease(keyValues);
            NativeAPI.FreeEvent(gameEvent);
        }
    }

    private static string ChangeStringConVar(Action<ConVar<string>> change)
    {
        var conVar = new ConVar<string>($"css_itest_cvar_{Guid.NewGuid():N}", "Null string test", "old");
        try
        {
            Assert.Equal("old", conVar.Value);
            change(conVar);
            return conVar.Value;
        }
        finally
        {
            conVar.Delete();
        }
    }

    private static object? RunWithCallback(Action<FunctionReference> action)
    {
        var callback = FunctionReference.Create(() => { });
        try
        {
            action(callback);
            return null;
        }
        finally
        {
            FunctionReference.Remove(callback.Identifier);
        }
    }
}