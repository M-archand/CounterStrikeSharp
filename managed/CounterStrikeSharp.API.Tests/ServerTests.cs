using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Plugin;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class ServerTests
{
    private readonly Mock<ILogger> _logger = new();

    public ServerTests()
    {
        // Frame tasks log through Application.Instance.
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(_logger.Object);
        _ = new Application(factory.Object, null!, null!, null!, null!, null!, null!, null!, null!);
    }

    private object?[] LoggedErrors => _logger.Invocations
        .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Error))
        .Select(x => x.Arguments[3]).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VoidOverload_LogsTheExceptionAndRunsTheNextTask(bool nextFrame)
    {
        var error = new InvalidOperationException("boom");
        var ran = false;

        Queue(nextFrame, () => throw error);
        Queue(nextFrame, () => ran = true);
        RunQueue(nextFrame);

        Assert.Same(error, Assert.Single(LoggedErrors));
        Assert.True(ran);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VoidOverload_DoesNotLogPluginTermination(bool nextFrame)
    {
        Queue(nextFrame, () => throw new PluginTerminationException("done"));
        Queue(nextFrame, () => throw new TargetInvocationException(new PluginTerminationException("done")));
        RunQueue(nextFrame);

        Assert.Empty(LoggedErrors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsyncOverload_PassesTheExceptionToTheCallerWithoutLogging(bool nextFrame)
    {
        Action fail = () => throw new InvalidOperationException("boom");

        var task = nextFrame ? Server.NextFrameAsync(fail) : Server.NextWorldUpdateAsync(fail);
        RunQueue(nextFrame);

        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Empty(LoggedErrors);
    }

    [Fact]
    public async Task SingleUseCallback_LogsTheExceptionAndPassesItToTheTask()
    {
        var error = new InvalidOperationException("boom");

        var task = RunSingleUse(() => throw error);

        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => task));
        Assert.Same(error, Assert.IsType<TargetInvocationException>(Assert.Single(LoggedErrors)).InnerException);
    }

    [Fact]
    public async Task SingleUseCallback_PassesPluginTerminationToTheTaskWithoutLogging()
    {
        var task = RunSingleUse(() => throw new PluginTerminationException("done"));

        await Assert.ThrowsAsync<PluginTerminationException>(() => task);
        Assert.Empty(LoggedErrors);
    }

    [Fact]
    public void SingleUseCallback_WithIgnoredTask_DoesNotRaiseUnobservedTaskException()
    {
        var unobserved = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            lock (unobserved) unobserved.AddRange(e.Exception.InnerExceptions);
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            FailAndIgnoreTask();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }

        Assert.DoesNotContain(unobserved, x => x.Message == "ignored");
    }

    // Not inlined, so that no local keeps the task alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailAndIgnoreTask() => RunSingleUse(() => throw new InvalidOperationException("ignored"));

    // Calls the callback as native code does for RunOnTickAsync.
    private static unsafe Task RunSingleUse(Action callback)
    {
        var reference = FunctionReference.Create(callback, FunctionLifetime.SingleUse);
        var context = new fxScriptContext();
        ((delegate* unmanaged[Cdecl]<fxScriptContext*, void>)reference.GetFunctionPointer())(&context);
        GC.KeepAlive(reference);
        return reference.CompletionTask;
    }

    private static void Queue(bool nextFrame, Action task)
    {
        if (nextFrame) Server.NextFrame(task);
        else Server.NextWorldUpdate(task);
    }

    private static void RunQueue(bool nextFrame)
    {
        if (nextFrame) Server.OnTick();
        else Server.OnWorldUpdate();
    }
}
