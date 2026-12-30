using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using Xunit;

namespace NativeTestsPlugin;

public class CapabilityTests
{
    [Fact]
    public async Task PluginDispose_RemovesTheCapabilityProviders()
    {
        await WaitOneFrame();

        var plugin = new ProviderOwner();
        var pluginCapability = new PluginCapability<string>("native_tests:dispose");
        var playerCapability = new PlayerCapability<string>("native_tests:dispose");

        try
        {
            Capabilities.RegisterPluginCapability(pluginCapability, () => "plugin");
            Capabilities.RegisterPlayerCapability(playerCapability, _ => "player");
            Assert.Equal("plugin", pluginCapability.Get());
            Assert.Equal("player", playerCapability.Get(null!));

            plugin.Dispose();

            Assert.Null(pluginCapability.Get());
            Assert.Null(playerCapability.Get(null!));
        }
        finally
        {
            plugin.Dispose();
        }
    }

    // Not public, because the plugin loader takes the first exported IPlugin type.
    private sealed class ProviderOwner : BasePlugin
    {
        public override string ModuleName => "ProviderOwner";
        public override string ModuleVersion => "1.0.0";
    }
}
