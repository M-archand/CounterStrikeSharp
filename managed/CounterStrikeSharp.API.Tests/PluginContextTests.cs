using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Core.Hosting;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class PluginContextTests
{
    [Fact]
    public void Load_ConfigFailure_RemovesRegistrationsAndRethrows()
    {
        var active = new List<CommandDefinition>();
        var commandManager = new Mock<ICommandManager>();
        commandManager.Setup(x => x.RegisterCommand(It.IsAny<CommandDefinition>())).Callback<CommandDefinition>(active.Add);
        commandManager.Setup(x => x.RemoveCommand(It.IsAny<CommandDefinition>())).Callback<CommandDefinition>(x => active.Remove(x));
        var host = new Mock<IScriptHostConfiguration>();
        host.SetupGet(x => x.RootPath).Returns(TestUtils.GetTestPath(""));

        var context = new PluginContext(Mock.Of<IServiceProvider>(), commandManager.Object, host.Object,
            typeof(InvalidConfigPlugin).Assembly.Location, 1);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Throws<TargetInvocationException>(() => context.Load());
            Assert.Empty(active);
            Assert.Equal(PluginState.Unloaded, context.State);
            Assert.Equal("bad config", context.TerminationReason);
        }

        commandManager.Verify(x => x.RegisterCommand(It.IsAny<CommandDefinition>()), Times.Exactly(2));
    }

    [Fact]
    public async Task TerminateSelf_OnThreadPool_ThrowsTerminationAndDefersTheRest()
    {
        var context = new PluginContext(Mock.Of<IServiceProvider>(), Mock.Of<ICommandManager>(), Mock.Of<IScriptHostConfiguration>(),
            typeof(InvalidConfigPlugin).Assembly.Location, 1);

        var error = await Assert.ThrowsAsync<PluginTerminationException>(() =>
            Task.Run(() => ((ISelfPluginControl)context).TerminateSelf("done")));

        Assert.Equal("done", error.TerminationReason);
        Assert.Null(context.TerminationReason);
        Server.OnTick();
        Assert.Equal("done", context.TerminationReason);
    }
}

public class InvalidConfigPlugin : IPlugin
{
    private readonly CommandDefinition _command = new("css_invalid_config", "", (_, _) => { });

    public string ModuleName => "InvalidConfigPlugin";
    public string ModuleVersion => "1.0.0";
    public string ModuleAuthor => "";
    public string ModuleDescription => "";
    string IPlugin.ModulePath { get; set; } = "";
    public ILogger Logger { get; set; } = null!;
    public IStringLocalizer Localizer { get; set; } = null!;
    public ICommandManager CommandManager { get; set; } = null!;

    public void RegisterAllAttributes(object instance) => CommandManager.RegisterCommand(_command);
    public void InitializeConfig(object instance, Type pluginType) =>
        throw new TargetInvocationException(new InvalidOperationException("bad config"));
    public void Load(bool hotReload) { }
    public void Unload(bool hotReload) { }
    public void OnAllPluginsLoaded(bool hotReload) { }
    // Unload must still remove the command, and Load must still report the config error.
    public void Dispose() => throw new InvalidOperationException("bad dispose");
}
