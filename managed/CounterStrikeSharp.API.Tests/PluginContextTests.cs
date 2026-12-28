using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Core.Hosting;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task ReplacedDll_WithHotReloadDisabled_IsUsedOnlyAfterManualReload()
    {
        var coreConfig = typeof(CoreConfig).GetField("_coreConfig", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var hotReloadEnabled = coreConfig.GetType().GetProperty(nameof(CoreConfig.PluginHotReloadEnabled))!;
        var previousValue = hotReloadEnabled.GetValue(coreConfig);
        var directory = Directory.CreateTempSubdirectory("css-hot-reload-");
        var host = new Mock<IScriptHostConfiguration>();
        host.SetupGet(x => x.RootPath).Returns(TestUtils.GetTestPath(""));

        try
        {
            hotReloadEnabled.SetValue(coreConfig, false);
            var path = Path.Combine(directory.FullName, "ReplacedPlugin.dll");
            var dll = File.ReadAllBytes(typeof(InvalidConfigPlugin).Assembly.Location);
            File.WriteAllBytes(path, dll);

            var context = new PluginContext(Mock.Of<IServiceProvider>(), Mock.Of<ICommandManager>(), host.Object, path, 1);
            Assert.Throws<TargetInvocationException>(() => context.Load());
            var assembly = context.Plugin.GetType().Assembly;
            var contextUnloaded = false;
            AssemblyLoadContext.GetLoadContext(assembly)!.Unloading += _ => contextUnloaded = true;

            // A different module version ID makes the copy a new build of the same plugin.
            var newVersion = Guid.NewGuid();
            var versionOffset = dll.AsSpan().IndexOf(typeof(InvalidConfigPlugin).Module.ModuleVersionId.ToByteArray());
            newVersion.ToByteArray().CopyTo(dll, versionOffset);
            File.WriteAllBytes(path, dll);
            await Task.Delay(1000);

            Assert.False(contextUnloaded);
            // A path here means that the file is mapped, and replacing it changes the running plugin.
            Assert.Empty(assembly.Location);

            Assert.Throws<TargetInvocationException>(() => context.Load());
            Assert.Equal(newVersion, context.Plugin.GetType().Module.ModuleVersionId);
        }
        finally
        {
            hotReloadEnabled.SetValue(coreConfig, previousValue);
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unload_ClosesTheLogFile_WhenCleanupThrows(bool scopeThrows)
    {
        var commandManager = new Mock<ICommandManager>();
        // The service scope of the plugin also disposes the command manager.
        if (scopeThrows)
            commandManager.As<IDisposable>().Setup(x => x.Dispose()).Throws(new InvalidOperationException("bad scope"));

        var log = LoadTwice(commandManager.Object);

        Assert.Equal(2, Regex.Matches(log, "before cleanup").Count);
        Assert.DoesNotContain("after cleanup", log);
    }

    [Fact]
    public void Unload_DisposesTheServicesOfThePlugin()
    {
        var log = LoadTwice(Mock.Of<ICommandManager>());

        Assert.Equal(2, Regex.Matches(log, "service disposed").Count);
    }

    [Fact]
    public void Load_IgnoresAnotherAssemblyThatCannotLoadItsTypes()
    {
        // Like an assembly of an unloaded plugin, which cannot load its dependencies any more.
        var missing = new PersistedAssemblyBuilder(new AssemblyName("Missing"), typeof(object).Assembly);
        var missingType = missing.DefineDynamicModule("Missing").DefineType("Missing", TypeAttributes.Public).CreateType();
        var broken = new PersistedAssemblyBuilder(new AssemblyName("Broken"), typeof(object).Assembly);
        broken.DefineDynamicModule("Broken").DefineType("Broken", TypeAttributes.Public, missingType).CreateType();
        using var dll = new MemoryStream();
        broken.Save(dll);
        dll.Position = 0;
        var assembly = new AssemblyLoadContext(null, isCollectible: true).LoadFromStream(dll);
        Assert.Throws<ReflectionTypeLoadException>(assembly.GetTypes);

        var log = LoadTwice(Mock.Of<ICommandManager>());

        // The service collection of the plugin itself is still used.
        Assert.Equal(2, Regex.Matches(log, "service disposed").Count);
        GC.KeepAlive(assembly);
    }

    // The config error makes each Load call Unload. Returns the text of the plugin log.
    private static string LoadTwice(ICommandManager commandManager)
    {
        var directory = Directory.CreateTempSubdirectory("css-plugin-log-");
        var host = new Mock<IScriptHostConfiguration>();
        host.SetupGet(x => x.RootPath).Returns(directory.FullName);

        try
        {
            var context = new PluginContext(Mock.Of<IServiceProvider>(), commandManager, host.Object,
                typeof(InvalidConfigPlugin).Assembly.Location, 1);

            for (var attempt = 0; attempt < 2; attempt++)
            {
                Assert.Throws<TargetInvocationException>(() => context.Load());
                context.Plugin.Logger.LogInformation("after cleanup");
            }

            return string.Concat(Directory.GetFiles(Path.Combine(directory.FullName, "logs")).Select(File.ReadAllText));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}

public class InvalidConfigPlugin : IPlugin
{
    private readonly CommandDefinition _command = new("css_invalid_config", "", (_, _) => { });

    public InvalidConfigPlugin() { }
    // With a logger here, the provider never reaches the log objects when Dispose throws.
    public InvalidConfigPlugin(ILogger<InvalidConfigPlugin> logger) => Logger = logger;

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
    public void Unload(bool hotReload)
    {
        Logger.LogInformation("before cleanup");
        throw new InvalidOperationException("bad unload");
    }
    public void OnAllPluginsLoaded(bool hotReload) { }
    // Unload must still remove the command, and Load must still report the config error.
    public void Dispose() => throw new InvalidOperationException("bad dispose");
}

public class InvalidConfigPluginServices : IPluginServiceCollection<InvalidConfigPlugin>
{
    public void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IStringLocalizerFactory, DisposableLocalizerFactory>();
}

// Load creates it after the plugin, so the provider disposes it before the plugin throws.
public class DisposableLocalizerFactory(ILogger<DisposableLocalizerFactory> logger) : IStringLocalizerFactory, IDisposable
{
    public IStringLocalizer Create(Type resourceSource) => Mock.Of<IStringLocalizer>();
    public IStringLocalizer Create(string baseName, string location) => Mock.Of<IStringLocalizer>();
    public void Dispose() => logger.LogInformation("service disposed");
}
