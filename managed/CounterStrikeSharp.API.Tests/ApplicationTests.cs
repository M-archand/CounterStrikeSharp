using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Logging;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Admin;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class ApplicationTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "css");
    private static readonly string Plugins = Path.Combine(Root, "plugins");
    private static readonly string StartupPath = Path.Combine(Plugins, "TestPlugin", "TestPlugin.dll");

    [Fact]
    public void PluginCommand_RequiresRoot()
    {
        var handler = typeof(Application).GetMethod("OnCSSPluginCommand", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var attribute = Assert.Single(handler.GetCustomAttributes<BaseRequiresPermissions>());
        Assert.Equal("@css/root", Assert.Single(attribute.Permissions));
    }

    [Theory]
    [InlineData("TestPlugin")]
    [InlineData("plugins/TestPlugin/TestPlugin.dll")]
    [InlineData("plugins//disabled/../TestPlugin/./TestPlugin.dll")]
    public void ResolvePluginPath_InsidePlugins_MatchesTheStartupPath(string argument)
    {
        Assert.Equal(StartupPath, Application.ResolvePluginPath(Root, Plugins, argument));
    }

    [Fact]
    public void ResolvePluginPath_AbsoluteOrNestedInsidePlugins_IsAllowed()
    {
        Assert.Equal(StartupPath, Application.ResolvePluginPath(Root, Plugins, StartupPath));
        Assert.Equal(Path.Combine(Plugins, "disabled", "TestPlugin", "TestPlugin.dll"),
            Application.ResolvePluginPath(Root, Plugins, "disabled/TestPlugin"));
    }

    [Theory]
    [InlineData("/evil/evil.dll")]
    [InlineData("../evil/evil.dll")]
    [InlineData("plugins/../evil/evil.dll")]
    [InlineData("plugins/TestPlugin/../../evil.dll")]
    [InlineData("plugins-old/evil/evil.dll")]
    [InlineData("../evil")]
    [InlineData("../../evil")]
    [InlineData("../plugins-old")]
    [InlineData("..")]
    public void ResolvePluginPath_OutsidePlugins_ReturnsNull(string argument)
    {
        Assert.Null(Application.ResolvePluginPath(Root, Plugins, argument));
    }

    [Fact]
    public void PluginTermination_OnAnotherThread_DoesNotEndTheProcess()
    {
        var (application, logger) = CreateApplication();

        // .NET allows one handler per process, so the second call always fails.
        application.HandleUncaughtExceptions();
        application.HandleUncaughtExceptions();
        Assert.Contains(logger.Invocations, x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Warning));

        // Without the handler, these exceptions end the test process.
        foreach (var exception in new Exception[] { new PluginTerminationException("done"), new AggregateException(new PluginTerminationException("done")) })
        {
            var thread = new Thread(() => throw exception);
            thread.Start();
            thread.Join();
        }

        Assert.Empty(LoggedErrors(logger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AsyncVoidException_IsLoggedOnceAndDoesNotEndTheProcess(bool afterAwait)
    {
        const string title = "Uncaught exception, for example from an async void method";
        var (application, logger) = CreateApplication();
        application.HandleUncaughtExceptions();
        application.CallbackErrors.ReportRepeats(1);

        ThrowInAsyncVoid(afterAwait);
        Assert.True(SpinWait.SpinUntil(() => LoggedErrors(logger).Length == 1, 10_000));

        foreach (var customContext in new[] { false, true })
        {
            // Nothing else shows that a repeat was handled. This also checks that the log does not keep the exception.
            var repeat = ThrowInAsyncVoid(afterAwait, customContext);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                GC.Collect();
                return !repeat.IsAlive;
            }, 10_000));
        }

        application.CallbackErrors.ReportRepeats(1 + CallbackErrorLog.ReportIntervalMs);
        Assert.Collection(LoggedErrors(logger),
            x =>
            {
                Assert.Equal(title, x.Message);
                Assert.Contains(nameof(AsyncVoidHandler), Assert.IsType<InvalidOperationException>(x.Exception).StackTrace);
            },
            x =>
            {
                Assert.Null(x.Exception);
                Assert.Matches($"^{title}: System.InvalidOperationException in .*{nameof(AsyncVoidHandler)}.* repeated 2 times since the last report$", x.Message);
            });
    }

    // xunit sets a SynchronizationContext that would catch the exception. A new thread has none.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ThrowInAsyncVoid(bool afterAwait, bool customContext = false)
    {
        var exception = new InvalidOperationException("escaped");
        var thread = new Thread(() =>
        {
            // The runtime then rethrows the exception through other methods of its own.
            if (customContext) new AsyncLocal<bool>().Value = true;
            AsyncVoidHandler(exception, afterAwait);
        });
        thread.UnsafeStart();
        thread.Join();
        return new WeakReference(exception);
    }

    private static async void AsyncVoidHandler(Exception exception, bool afterAwait)
    {
        if (afterAwait) await Task.Yield();
        throw exception;
    }

    private static (Application Application, Mock<ILogger> Logger) CreateApplication()
    {
        var logger = new Mock<ILogger>();
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(logger.Object);
        return (new Application(factory.Object, null!, null!, null!, null!, null!, null!, null!, null!), logger);
    }

    private static (Exception? Exception, string Message)[] LoggedErrors(Mock<ILogger> logger) => logger.Invocations
        .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Error))
        .Select(x => ((Exception?)x.Arguments[3], x.Arguments[2].ToString()!)).ToArray();
}
