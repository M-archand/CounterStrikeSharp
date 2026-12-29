using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Events;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class FunctionReferenceTests
{
    private readonly Mock<ILogger> _logger = new();

    public FunctionReferenceTests()
    {
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(_logger.Object);
        _ = new Application(factory.Object, null!, null!, null!, null!, null!, null!, null!, null!);
    }

    private object?[] LoggedErrors => _logger.Invocations
        .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Error))
        .Select(x => x.Arguments[3]).ToArray();

    // The limits are about twice the measured value; the reflection path needed 1700 to 2500 bytes.
    [Fact]
    public void Dispatch_AllocatesLittle()
    {
        Assert.InRange(BytesPerCall(new Func<int, IntPtr, HookResult>((_, _) => HookResult.Continue), 1, 2), 0, 500);
        Assert.InRange(BytesPerCall(new BasePlugin.GameEventHandler<EventPlayerDeath>((_, _) => HookResult.Continue), 64, 64), 0, 500);
        Assert.InRange(BytesPerCall(BasePlugin.WrapListener<Listeners.OnEntitySpawned>(_ => { }), 0), 0, 1000);
    }

    [Fact]
    public void ExpressionTree_Runs()
    {
        var number = Expression.Parameter(typeof(int));
        var handler = Expression.Lambda<Func<int, int>>(Expression.Add(number, Expression.Constant(1)), number).Compile();

        Assert.Equal(6, Invoke(handler, 5));
        Assert.Empty(LoggedErrors);
    }

    [Fact]
    public void HandlerWithABaseParameter_GetsTheTypeOfTheDelegate()
    {
        GameEvent? received = null;
        HookResult OnAnyEvent(GameEvent @event, GameEventInfo info)
        {
            received = @event;
            return HookResult.Handled;
        }

        Assert.Equal((int)HookResult.Handled, Invoke((BasePlugin.GameEventHandler<EventPlayerDeath>)OnAnyEvent, 64, 64));
        Assert.IsType<EventPlayerDeath>(received);
        Assert.Empty(LoggedErrors);
    }

    [Fact]
    public void Listener_DoesNotLogPluginTermination()
    {
        Invoke(BasePlugin.WrapListener<Listeners.OnTick>(() => throw new PluginTerminationException("done")));
        Assert.Empty(LoggedErrors);
    }

    [Fact]
    public void Listener_LogsTheExceptionOfTheHandler()
    {
        var error = new InvalidOperationException("boom");
        Invoke(BasePlugin.WrapListener<Listeners.OnTick>(() => throw error));
        Assert.Same(error, Assert.Single(LoggedErrors));
    }

    [Fact]
    public void Listener_ConvertsCastFromParameters()
    {
        SteamID? steamId = null;
        Invoke(BasePlugin.WrapListener<Listeners.OnClientAuthorized>((_, id) => steamId = id), 1, unchecked((IntPtr)76561197960265729));
        Assert.Equal(76561197960265729UL, steamId!.SteamId64);
    }

    [Fact]
    public void Listener_ExpiresItsArguments()
    {
        CTakeDamageInfo? received = null;
        var during = IntPtr.Zero;
        Invoke(BasePlugin.WrapListener<Action<CTakeDamageInfo>>(info => (received, during) = (info, info.Handle)), 64);

        Assert.Equal(64, during);
        Assert.Throws<ObjectDisposedException>(() => received!.Handle);
    }

    [Fact]
    public void DelegateType_CanUnload()
    {
        var type = CallDelegateOfACollectibleType();
        for (var i = 0; type.IsAlive && i < 10; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(type.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CallDelegateOfACollectibleType()
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("plugin"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("plugin");

        var argument = module.DefineType("Argument", TypeAttributes.Public, typeof(NativeObject));
        var constructor = argument.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(IntPtr)]).GetILGenerator();
        constructor.Emit(OpCodes.Ldarg_0);
        constructor.Emit(OpCodes.Ldarg_1);
        constructor.Emit(OpCodes.Call, typeof(NativeObject).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IntPtr)])!);
        constructor.Emit(OpCodes.Ret);

        var builder = module.DefineType("Handler", TypeAttributes.Sealed | TypeAttributes.Public, typeof(MulticastDelegate));
        builder.DefineConstructor(MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.RTSpecialName,
            CallingConventions.Standard, [typeof(object), typeof(IntPtr)]).SetImplementationFlags(MethodImplAttributes.Runtime);
        builder.DefineMethod("Invoke", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.NewSlot,
            typeof(int), [argument.CreateType()]).SetImplementationFlags(MethodImplAttributes.Runtime);
        var type = builder.CreateType();
        var handler = typeof(FunctionReferenceTests).GetMethod(nameof(Increment), BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate(type);

        // The invoker emits its stub after the first calls.
        for (var i = 0; i < 10; i++) Assert.Equal(6, Invoke(handler, 5));
        return new WeakReference(type);
    }

    private static int Increment(NativeObject value) => (int)value.Handle + 1;

    private static unsafe long BytesPerCall(Delegate callback, params IntPtr[] arguments)
    {
        const int calls = 1000;
        var reference = FunctionReference.CreateUnshared(callback);
        var pointer = (delegate* unmanaged[Cdecl]<fxScriptContext*, void>)reference.GetFunctionPointer();
        var context = new fxScriptContext();
        for (var i = 0; i < arguments.Length; i++) *(IntPtr*)(context.functionData + i * 8) = arguments[i];

        // The first calls fill the caches and emit the stubs.
        for (var i = 0; i < 100; i++) pointer(&context);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < calls; i++) pointer(&context);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        FunctionReference.Remove(reference.Identifier);
        return allocated / calls;
    }

    private static unsafe int Invoke(Delegate callback, params IntPtr[] arguments)
    {
        var reference = FunctionReference.CreateUnshared(callback);
        var context = new fxScriptContext();
        for (var i = 0; i < arguments.Length; i++) *(IntPtr*)(context.functionData + i * 8) = arguments[i];
        ((delegate* unmanaged[Cdecl]<fxScriptContext*, void>)reference.GetFunctionPointer())(&context);
        FunctionReference.Remove(reference.Identifier);
        return *(int*)context.result;
    }
}
