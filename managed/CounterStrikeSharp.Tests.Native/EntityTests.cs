using System.Linq;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Xunit;

namespace NativeTestsPlugin;

public class EntityTests
{
    [Fact]
    public void FindEntityAndAccessSchemaMembers()
    {
        var world = Utilities.FindAllEntitiesByDesignerName<CWorld>("worldent").FirstOrDefault();

        Assert.NotNull(world);
        Assert.Equal("worldent", world.DesignerName);
        Assert.Equal((uint)0, world.Index);

        Assert.Multiple(() =>
        {
            Assert.Equal(0, world.AbsOrigin.X);
            Assert.Equal(0, world.AbsOrigin.Y);
            Assert.Equal(0, world.AbsOrigin.Z);
        });
    }

    [Fact]
    public void CreateEntityByName_UnknownName_ReturnsNull()
    {
        Assert.Null(Utilities.CreateEntityByName<CBaseEntity>("css_does_not_exist"));
    }

    // AuthorizedSteamID only recognizes "not authorized" as a 64-bit -1.
    [Fact]
    public void GetPlayerAuthorizedSteamid_UnknownSlot_ReturnsAll64Bits()
    {
        Assert.Equal(ulong.MaxValue, NativeAPI.GetPlayerAuthorizedSteamid(-1));
    }

}