using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using CounterStrikeSharp.API.Core.Capabilities;

namespace CounterStrikeSharp.API.Tests;

public class CapabilityTests
{
    [Fact]
    public void PluginCapability_WithoutProvider_ReturnsNull()
    {
        Assert.Null(new PluginCapability<string>("test:plugin_absent").Get());
    }

    [Fact]
    public void PlayerCapability_WithoutProvider_ReturnsNull()
    {
        Assert.Null(new PlayerCapability<string>("test:player_absent").Get(null!));
    }

    [Fact]
    public void PluginCapability_RegisteredAgain_UsesTheNewestProvider()
    {
        var consumer = new PluginCapability<string>("test:plugin_reloaded");

        Capabilities.RegisterPluginCapability(new PluginCapability<string>("test:plugin_reloaded"), () => "old");
        Assert.Equal("old", consumer.Get());

        Capabilities.RegisterPluginCapability(new PluginCapability<string>("test:plugin_reloaded"), () => "new");
        Assert.Equal("new", consumer.Get());
    }

    [Fact]
    public void PlayerCapability_RegisteredAgain_UsesTheNewestProvider()
    {
        var consumer = new PlayerCapability<string>("test:player_reloaded");

        Capabilities.RegisterPlayerCapability(new PlayerCapability<string>("test:player_reloaded"), _ => "old");
        Assert.Equal("old", consumer.Get(null!));

        Capabilities.RegisterPlayerCapability(new PlayerCapability<string>("test:player_reloaded"), _ => "new");
        Assert.Equal("new", consumer.Get(null!));
    }

    [Fact]
    public void RemoveProviders_UsesTheOlderProviderAgain_AndThenReturnsNull()
    {
        const string name = "test:unloaded";
        var pluginConsumer = new PluginCapability<string>(name);
        var playerConsumer = new PlayerCapability<string>(name);
        var older = LoadProviders(name, "older");
        var newer = LoadProviders(name, "newer");
        Assert.Equal(("newer", "newer"), (pluginConsumer.Get(), playerConsumer.Get(null!)));

        Capabilities.RemoveProviders(newer);
        Assert.Equal(("older", "older"), (pluginConsumer.Get(), playerConsumer.Get(null!)));

        Capabilities.RemoveProviders(older);
        Assert.Equal((null, null), (pluginConsumer.Get(), playerConsumer.Get(null!)));
    }

    [Fact]
    public void RemoveProviders_ReleasesTheLoadContext()
    {
        var context = LoadAndUnload();

        for (var attempt = 0; attempt < 10 && context.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(context.IsAlive, "A provider must not keep an unloaded plugin in memory");
    }

    // Not inlined, so that no local of the test keeps the load context alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadAndUnload()
    {
        var context = LoadProviders("test:released", "value");
        Capabilities.RemoveProviders(context);
        context.Unload();
        return new WeakReference(context);
    }

    // A copy of this assembly in its own load context registers the providers, like a plugin.
    private static AssemblyLoadContext LoadProviders(string name, string value)
    {
        var context = new AssemblyLoadContext(value, isCollectible: true);
        context.LoadFromAssemblyPath(typeof(CapabilityTests).Assembly.Location).GetType(typeof(CapabilityTests).FullName!)!
            .GetMethod(nameof(RegisterProviders), BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [name, value]);
        return context;
    }

    private static void RegisterProviders(string name, string value)
    {
        Capabilities.RegisterPluginCapability(new PluginCapability<string>(name), () => value);
        Capabilities.RegisterPlayerCapability(new PlayerCapability<string>(name), _ => value);
    }
}
