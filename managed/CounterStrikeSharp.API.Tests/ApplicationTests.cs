using System.Reflection;
using CounterStrikeSharp.API.Core;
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
        var logger = new Mock<ILogger>();
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(logger.Object);
        var application = new Application(factory.Object, null!, null!, null!, null!, null!, null!, null!, null!);

        // .NET allows one handler per process, so the second call always fails.
        application.HandlePluginTerminations();
        application.HandlePluginTerminations();

        // Without the handler, this exception ends the test process.
        var thread = new Thread(() => throw new PluginTerminationException("done"));
        thread.Start();
        thread.Join();

        Assert.Contains(logger.Invocations, x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Warning));
    }
}
