using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Logging;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class CallbackErrorLogTests
{
    private readonly Mock<ILogger> _logger = new();
    private readonly CallbackErrorLog _errors;
    private long _now = 1;

    public CallbackErrorLogTests()
    {
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(_logger.Object);
        _errors = new Application(factory.Object, null!, null!, null!, null!, null!, null!, null!, null!).CallbackErrors;
        _errors.ReportRepeats(_now);
    }

    [Fact]
    public void RepeatedError_IsLoggedOnceThenCounted()
    {
        for (var i = 0; i < 100; i++) Fail(HandlerA);

        var (exception, _) = Assert.Single(TakeLogged());
        Assert.IsType<InvalidOperationException>(exception);

        _errors.ReportRepeats(_now + CallbackErrorLog.ReportIntervalMs - 1);
        Assert.Empty(TakeLogged());

        Assert.Equal($"Error invoking callback: System.InvalidOperationException in {typeof(CallbackErrorLogTests).FullName}.HandlerA " +
                     "repeated 99 times since the last report", Assert.Single(Report()).Message);
    }

    [Fact]
    public void ErrorThatStopped_IsLoggedInFullAgain()
    {
        Fail(HandlerA);
        Assert.Empty(Report().Where(x => x.Exception == null));

        Fail(HandlerA);
        Assert.NotNull(Assert.Single(TakeLogged()).Exception);
    }

    [Fact]
    public void ErrorsOfDifferentHandlersOrLines_AreLoggedSeparately()
    {
        Fail(HandlerA);
        Fail(HandlerB);
        Fail(() => HandlerC(true));
        Fail(() => HandlerC(false));

        Assert.Equal(4, TakeLogged().Count(x => x.Exception != null));
    }

    [Fact]
    public void SameErrorWithAnotherTitle_IsLoggedSeparately()
    {
        var error = Record.Exception(HandlerA);
        _errors.Log(error);
        _errors.Log(error, "Uncaught exception");

        Assert.Equal(["Error invoking callback", "Uncaught exception"], TakeLogged().Select(x => x.Message));
    }

    [Fact]
    public void ManyDifferentErrors_AreLimited()
    {
        for (var path = 0; path < CallbackErrorLog.MaxErrors * 2; path++)
        {
            var current = path;
            Fail(() => Left(current, 10));
        }

        // The extra entry is the first error over the limit.
        Assert.Equal(CallbackErrorLog.MaxErrors + 1, TakeLogged().Length);
        Assert.Equal($"Error invoking callback: Other errors repeated {CallbackErrorLog.MaxErrors - 1} times since the last report",
            Assert.Single(Report()).Message);
    }

    // BasePlugin wraps every listener and event in a delegate like this one.
    [Fact]
    public void FunctionReference_SeparatesHandlersBehindTheSameWrapper()
    {
        for (var i = 0; i < 10; i++)
        {
            InvokeNative(Wrap(HandlerA));
            InvokeNative(Wrap(HandlerB));
        }

        Assert.Equal(2, TakeLogged().Count(x => x.Exception != null));
        Assert.Collection(Report().Select(x => x.Message).Order(),
            x => Assert.Contains("HandlerA repeated 9 times", x),
            x => Assert.Contains("HandlerB repeated 9 times", x));
    }

    [Fact]
    public void FrameTask_IsLoggedOnceAndReportedByWorldUpdate()
    {
        for (var i = 0; i < 10; i++)
        {
            Server.NextFrame(HandlerA);
            Server.NextFrame(HandlerA);
            Server.OnTick();
        }

        Assert.Single(TakeLogged());
        Server.OnWorldUpdate();
        Assert.Contains("HandlerA repeated 19 times", Assert.Single(TakeLogged()).Message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HandlerA() => throw new InvalidOperationException("a");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HandlerB() => throw new InvalidOperationException("b");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HandlerC(bool first)
    {
        if (first) throw new InvalidOperationException("c");
        throw new InvalidOperationException("c");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Left(int path, int depth) => Next(path, depth);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Right(int path, int depth) => Next(path, depth);

    private static void Next(int path, int depth)
    {
        if (depth == 0) throw new InvalidOperationException("path");
        if ((path & 1) == 0) Left(path >> 1, depth - 1);
        else Right(path >> 1, depth - 1);
    }

    private void Fail(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            _errors.Log(e);
        }
    }

    private static Action<ScriptContext> Wrap(Action handler) => _ => handler.DynamicInvoke();

    private static unsafe void InvokeNative(Delegate callback)
    {
        var reference = FunctionReference.CreateUnshared(callback);
        var context = new fxScriptContext();
        ((delegate* unmanaged[Cdecl]<fxScriptContext*, void>)reference.GetFunctionPointer())(&context);
        FunctionReference.Remove(reference.Identifier);
    }

    private (Exception? Exception, string Message)[] Report()
    {
        _now += CallbackErrorLog.ReportIntervalMs;
        _errors.ReportRepeats(_now);
        return TakeLogged();
    }

    private (Exception? Exception, string Message)[] TakeLogged()
    {
        var logged = _logger.Invocations
            .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Error))
            .Select(x => ((Exception?)x.Arguments[3], x.Arguments[2].ToString()!)).ToArray();
        _logger.Invocations.Clear();
        return logged;
    }
}
