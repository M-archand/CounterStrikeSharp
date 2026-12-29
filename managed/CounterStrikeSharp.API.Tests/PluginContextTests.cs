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
using Microsoft.Extensions.Logging.Abstractions;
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
    public void Unload_LogsTheExceptionOfThePlugin()
    {
        using var plugin = new RunningPlugin(hotReload: false);
        var logger = new Mock<ILogger>();
        typeof(PluginContext).GetField("_logger", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin.Context, logger.Object);

        plugin.Context.Unload();

        var error = logger.Invocations.First(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Error));
        Assert.Equal("bad unload", Assert.IsType<InvalidOperationException>(error.Arguments[3]).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TerminateSelf_OutsideTheGameThread_UnloadsInTheNextWorldUpdate(bool threadPool)
    {
        using var plugin = new RunningPlugin(hotReload: false);
        Exception? error = null;
        using var finished = new ManualResetEventSlim();
        void Terminate()
        {
            error = Record.Exception(() => ((ISelfPluginControl)plugin.Context).TerminateSelf("done"));
            finished.Set();
        }

        // This thread must block, because the thread pool can reuse it after an await.
        if (threadPool) ThreadPool.UnsafeQueueUserWorkItem(_ => Terminate(), null);
        else new Thread(Terminate).Start();
        finished.Wait();

        Assert.Equal("done", Assert.IsType<PluginTerminationException>(error).TerminationReason);
        Assert.Equal(["load"], plugin.Events);
        Assert.Equal(PluginState.Loaded, plugin.Context.State);

        Server.OnWorldUpdate();
        Assert.Equal(["load", "plugin unload", "command removal", "context unload"], plugin.Events);
        Assert.Equal("done", plugin.Context.TerminationReason);
    }

    [Theory]
    [InlineData("bad map")]
    [InlineData("")]
    public void Load_UnloadsThePlugin_WhenItHoldsBackTheTermination(string reason)
    {
        using var plugin = new RunningPlugin(hotReload: false);
        plugin.Context.Unload();

        // An async void method would report the exception to xunit instead.
        AppContext.SetData(InvalidConfigPlugin.LoadCallback,
            () => { Record.Exception(() => ((ISelfPluginControl)plugin.Context).TerminateSelf(reason)); });
        try
        {
            plugin.Context.Load();
        }
        finally
        {
            AppContext.SetData(InvalidConfigPlugin.LoadCallback, null);
        }

        Assert.Equal(PluginState.Unloaded, plugin.Context.State);
        Assert.Equal(reason, plugin.Context.TerminationReason);
        Assert.Equal("command removal", plugin.Events.Last());
    }

    [Fact]
    public async Task ReplacedDll_WithHotReloadDisabled_IsUsedOnlyAfterManualReload()
    {
        using var plugin = new RunningPlugin(hotReload: false);
        var assembly = plugin.Context.Plugin.GetType().Assembly;

        var newVersion = plugin.ReplaceDll();
        await Task.Delay(1000);

        Assert.Equal(["load"], plugin.Events);
        // A path here means that the file is mapped, and replacing it changes the running plugin.
        Assert.Empty(assembly.Location);

        plugin.Context.Unload();
        Assert.Equal(["load", "plugin unload", "command removal", "context unload"], plugin.Events);
        plugin.Context.Load();
        Assert.Equal(newVersion, plugin.LoadedVersion);
    }

    [Fact]
    public async Task ReplacedDll_WithHotReload_ReloadsOnceAndUnloadsThePluginBeforeItsContext()
    {
        using var plugin = new RunningPlugin(hotReload: true);

        plugin.ReplaceDll();
        plugin.ReplaceDll();
        var newVersion = plugin.ReplaceDll();
        await Task.Delay(1000);

        // The reload waits for the game thread, and the running plugin still needs its load context.
        Assert.Equal(["load"], plugin.Events);

        await plugin.RunWorldUpdatesUntil(() => plugin.LoadedVersion == newVersion);
        Assert.Equal(["load", "plugin unload", "command removal", "context unload", "load"], plugin.Events);
        Assert.Equal(PluginState.Loaded, plugin.Context.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedDll_WithHotReload_LoadsAnUnloadedPlugin(bool deleted)
    {
        using var plugin = new RunningPlugin(hotReload: true);

        if (deleted) File.Delete(plugin.DllPath);
        else plugin.Context.Unload();
        await plugin.RunWorldUpdatesUntil(() => plugin.Context.State == PluginState.Unloaded);
        Assert.Equal(["load", "plugin unload", "command removal", "context unload"], plugin.Events);

        var newVersion = plugin.ReplaceDll();
        await plugin.RunWorldUpdatesUntil(() => plugin.Context.State == PluginState.Loaded);
        Assert.Equal(newVersion, plugin.LoadedVersion);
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

    // Loads a copy of this assembly from its own directory, and records what happens to the plugin.
    private sealed class RunningPlugin : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("css-hot-reload-");
        private readonly byte[] _dll = File.ReadAllBytes(typeof(InvalidConfigPlugin).Assembly.Location);
        private readonly int _versionOffset;

        public PluginContext Context { get; }
        public string DllPath { get; }
        public List<string> Events { get; } = new();
        public Guid LoadedVersion => Context.Plugin.GetType().Module.ModuleVersionId;

        public RunningPlugin(bool hotReload)
        {
            // World updates log through Application.Instance.
            _ = new Application(NullLoggerFactory.Instance, null!, null!, null!, null!, null!, null!, null!, null!);
            _versionOffset = _dll.AsSpan().IndexOf(typeof(InvalidConfigPlugin).Module.ModuleVersionId.ToByteArray());
            DllPath = Path.Combine(_directory.FullName, InvalidConfigPlugin.ValidCopyName);
            File.WriteAllBytes(DllPath, _dll);

            var host = new Mock<IScriptHostConfiguration>();
            host.SetupGet(x => x.RootPath).Returns(_directory.FullName);
            var commandManager = new Mock<ICommandManager>();
            commandManager.Setup(x => x.RegisterCommand(It.IsAny<CommandDefinition>())).Callback(() => Events.Add("load"));
            commandManager.Setup(x => x.RemoveCommand(It.IsAny<CommandDefinition>())).Callback(() => Events.Add("command removal"));

            var coreConfig = typeof(CoreConfig).GetField("_coreConfig", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var hotReloadEnabled = coreConfig.GetType().GetProperty(nameof(CoreConfig.PluginHotReloadEnabled))!;
            var previousValue = hotReloadEnabled.GetValue(coreConfig);
            try
            {
                hotReloadEnabled.SetValue(coreConfig, hotReload);
                Context = new PluginContext(Mock.Of<IServiceProvider>(), commandManager.Object, host.Object, DllPath, 1);
            }
            finally
            {
                hotReloadEnabled.SetValue(coreConfig, previousValue);
            }

            Context.Load();
            // The plugin logs only in its Unload.
            var logger = new Mock<ILogger>();
            logger.Setup(x => x.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>())).Callback(() => Events.Add("plugin unload"));
            Context.Plugin.Logger = logger.Object;
            AssemblyLoadContext.GetLoadContext(Context.Plugin.GetType().Assembly)!.Unloading += _ => Events.Add("context unload");
        }

        // A different module version ID makes the copy a new build of the same plugin.
        public Guid ReplaceDll()
        {
            var newVersion = Guid.NewGuid();
            newVersion.ToByteArray().CopyTo(_dll, _versionOffset);
            File.WriteAllBytes(DllPath, _dll);
            return newVersion;
        }

        public async Task RunWorldUpdatesUntil(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 200 && !condition(); attempt++)
            {
                await Task.Delay(50);
                Server.OnWorldUpdate();
            }

            Assert.True(condition());
        }

        public void Dispose()
        {
            Context.Unload();
            _directory.Delete(true);
        }
    }
}

public class InvalidConfigPlugin : IPlugin
{
    // Only a copy of the DLL with this name has a valid config.
    public const string ValidCopyName = "ValidConfigPlugin.dll";
    // The copy has its own statics, but it shares AppContext with the test.
    public const string LoadCallback = "InvalidConfigPlugin.Load";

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
    public void InitializeConfig(object instance, Type pluginType)
    {
        if (Path.GetFileName(((IPlugin)instance).ModulePath) == ValidCopyName) return;
        throw new TargetInvocationException(new InvalidOperationException("bad config"));
    }
    public void Load(bool hotReload) => (AppContext.GetData(LoadCallback) as Action)?.Invoke();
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
