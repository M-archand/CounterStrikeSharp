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
}
