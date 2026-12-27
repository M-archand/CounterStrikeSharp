using System.Reflection;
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
