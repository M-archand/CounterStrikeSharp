using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class CallbackObjectTests
{
    private static readonly IntPtr Pointer = 0x12345678;

    private readonly Mock<ILogger> _logger = new();

    public CallbackObjectTests()
    {
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(_logger.Object);
        _ = new Application(factory.Object, null!, null!, null!, null!, null!, null!, null!, null!);
    }

    [Fact]
    public unsafe void Event_LateUse_Throws()
    {
        EventPlayerDeath? @event = null;
        GameEventInfo? info = null;
        var during = IntPtr.Zero;
        var dontBroadcast = false;
        BasePlugin.GameEventHandler<EventPlayerDeath> handler = (e, i) =>
        {
            (@event, info, during) = (e, i, e.Handle);
            i.DontBroadcast = true;
            return HookResult.Continue;
        };

        InvokeNative(handler, Pointer, (IntPtr)(&dontBroadcast));

        Assert.Equal(Pointer, during);
        Assert.True(dontBroadcast);
        var error = Assert.Throws<ObjectDisposedException>(() => @event!.Handle);
        Assert.Equal(nameof(EventPlayerDeath), error.ObjectName);
        Assert.Contains("only valid during the callback", error.Message);
        Assert.Throws<ObjectDisposedException>(() => @event!.Weapon);
        Assert.Throws<ObjectDisposedException>(() => @event!.Weapon = "x");
        Assert.Throws<ObjectDisposedException>(() => info!.DontBroadcast);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(PluginTerminationException))]
    public void DynamicHook_LateUse_Throws(Type? error)
    {
        DynamicHook? hook = null;
        Vector? vector = null;
        var during = IntPtr.Zero;
        Action<DynamicHook, Vector> handler = (h, v) =>
        {
            (hook, vector, during) = (h, v, h.Handle);
            if (error != null) throw (Exception)Activator.CreateInstance(error, "boom")!;
        };

        InvokeNative(handler, Pointer, Pointer);

        Assert.Equal(Pointer, during);
        Assert.Throws<ObjectDisposedException>(() => hook!.GetReturn<int>());
        Assert.Equal(Pointer, vector!.Handle);
    }

    [Fact]
    public void DamageAndOutputValue_LateUse_Throws()
    {
        NativeObject[] received = [];
        IntPtr[] during = [];
        Action<CTakeDamageInfo, CTakeDamageResult, CVariant, CEntityIOOutput> handler = (info, result, value, output) =>
        {
            received = [info, result, value, output];
            during = received.Select(x => x.Handle).ToArray();
        };

        InvokeNative(handler, Pointer, Pointer, Pointer, Pointer);

        Assert.Equal(Enumerable.Repeat(Pointer, 4), during);
        Assert.All(received[..3], x => Assert.Throws<ObjectDisposedException>(() => x.Handle));
        // The output is a member of its entity, so it lives longer than the callback.
        Assert.Equal(Pointer, received[3].Handle);
    }

    [Fact]
    public void CheckTransmitList_LateUse_Throws()
    {
        // The constructor needs the game data.
        var list = (CCheckTransmitInfoList)RuntimeHelpers.GetUninitializedObject(typeof(CCheckTransmitInfoList));
        list.Handle = Pointer;

        FunctionReference.ExpireArguments([list]);

        Assert.Throws<ObjectDisposedException>(() => list.Count);
        Assert.Throws<ObjectDisposedException>(() => list.ToArray());
    }

    [Fact]
    public void ObjectOfThePlugin_StaysUsable()
    {
        var own = new GameEvent(Pointer);
        var missing = new GameEvent(IntPtr.Zero);

        InvokeNative((GameEvent _) => { }, Pointer);

        Assert.Equal(Pointer, own.Handle);
        Assert.Equal(IntPtr.Zero, missing.Handle);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void UserMessageDispose_SkipsTheNativeDeleteOnlyForAHookedMessage(bool hooked, int nativeCalls)
    {
        // The constructor calls natives.
        var message = (UserMessage)RuntimeHelpers.GetUninitializedObject(typeof(UserMessage));
        message.Handle = Pointer;

        message.Dispose();
        if (hooked) message.Expire();
        Server.OnTick();

        var errors = _logger.Invocations
            .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Error))
            .Select(x => x.Arguments[3]).ToArray();
        Assert.Equal(nativeCalls, errors.Length);
        Assert.All(errors, x => Assert.IsType<DllNotFoundException>(x));
    }

    [Fact]
    public void CommandInfo_LateUse_KeepsOnlyTheContextAndThePlayer()
    {
        var info = new CommandInfo(Pointer, null);
        Assert.Equal(Pointer, info.Handle);
        // Reading the context needs the native library.
        typeof(CommandInfo).GetField("_callingContext", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(info, CommandCallingContext.Chat);

        info.Expire();

        Assert.Equal(CommandCallingContext.Chat, info.CallingContext);
        Assert.Null(info.CallingPlayer);
        Assert.Throws<ObjectDisposedException>(() => info.Handle);
        Assert.Throws<ObjectDisposedException>(() => info.ArgCount);
        Assert.Throws<ObjectDisposedException>(() => info.ArgString);
        Assert.Throws<ObjectDisposedException>(() => info.GetCommandString);
        Assert.Throws<ObjectDisposedException>(() => info.ArgByIndex(0));
        Assert.Throws<ObjectDisposedException>(() => info.GetArg(0));
    }

    private static unsafe void InvokeNative(Delegate callback, params IntPtr[] arguments)
    {
        var reference = FunctionReference.CreateUnshared(callback);
        var context = new fxScriptContext();
        for (var i = 0; i < arguments.Length; i++) *(IntPtr*)(context.functionData + i * 8) = arguments[i];
        ((delegate* unmanaged[Cdecl]<fxScriptContext*, void>)reference.GetFunctionPointer())(&context);
        FunctionReference.Remove(reference.Identifier);
    }
}
