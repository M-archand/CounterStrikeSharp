using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using Xunit;

namespace NativeTestsPlugin;

public class SchemaTests
{
    private static int _observerServicesOffsetOnLoad;

    internal static void CacheOffsetsOnLoad()
    {
        // On a cold server start, Load runs before the network serializer database exists.
        _observerServicesOffsetOnLoad = Schema.GetSchemaOffset("CBasePlayerPawn", "m_pObserverServices");
        // Repeated lookups before map load must leave network flags eligible for resolution.
        _ = Schema.IsSchemaFieldNetworked("CBasePlayerPawn", "m_pObserverServices");
        _ = Schema.IsSchemaFieldNetworked("CBasePlayerPawn", "m_pObserverServices");
    }

    // Regression test for https://github.com/roflmuffin/CounterStrikeSharp/issues/1463
    [Fact]
    public void GetSchemaOffset_ResolvedDuringLoad_RemainsValid()
    {
        Assert.True(_observerServicesOffsetOnLoad > 0);
        Assert.Equal(_observerServicesOffsetOnLoad, NativeAPI.GetSchemaOffset("CBasePlayerPawn", "m_pObserverServices"));
    }

    [Theory]
    [InlineData("m_pObserverServices", true)]
    [InlineData("m_hController", true)]
    [InlineData("v_anglePrevious", false)]
    public void IsSchemaFieldNetworked_ClassResolvedDuringLoad_ReturnsExpectedValue(string fieldName, bool expected)
    {
        Assert.Equal(expected, Schema.IsSchemaFieldNetworked("CBasePlayerPawn", fieldName));
        Assert.Equal(expected, Schema.IsSchemaFieldNetworked("CBasePlayerPawn", fieldName));
    }

    [Fact]
    public void GetSchemaOffset_ReturnsValidOffset()
    {
        var offset = NativeAPI.GetSchemaOffset("CBaseEntity", "m_iHealth");

        Assert.Equal(1456, offset); // Hardcode for now, this may change but I want to know if it changes
    }

    [Fact]
    public async Task GetSchemaOffset_CanRunOnAnotherThread()
    {
        await Task.Run(async () =>
        {
            await Task.Yield();
            Assert.NotEqual(Thread.CurrentThread.ManagedThreadId, NativeTestsPlugin.gameThreadId);
            var offset = NativeAPI.GetSchemaOffset("CBaseEntity", "m_iHealth");
            Assert.True(offset > 0);
        });
    }

    [Fact]
    public void GetSchemaOffset_CachesValues()
    {
        // First call should populate cache
        var offset1 = Schema.GetSchemaOffset("CBaseEntity", "m_iHealth");
        // Second call should return cached value
        var offset2 = Schema.GetSchemaOffset("CBaseEntity", "m_iHealth");

        Assert.Equal(offset1, offset2);
    }

    [Theory]
    [InlineData("CBaseEntity", "m_iDoesNotExist")]
    [InlineData("CDoesNotExist", "m_iHealth")]
    public void GetSchemaOffset_UnknownField_ThrowsInsteadOfZero(string className, string fieldName)
    {
        Assert.Throws<NativeException>(() => NativeAPI.GetSchemaOffset(className, fieldName));
        Assert.Throws<NativeException>(() => NativeAPI.IsSchemaFieldNetworked(className, fieldName));
        // Failure must not be cached: the second lookup has to fail the same way.
        Assert.Throws<NativeException>(() => Schema.GetSchemaOffset(className, fieldName));
        Assert.Throws<NativeException>(() => Schema.GetSchemaOffset(className, fieldName));
    }

    // Regression: SetStateChanged probes __m_pChainEntity, which only component classes declare.
    [Fact]
    public void SetStateChanged_ClassWithoutChainEntity_DoesNotThrow()
    {
        Assert.Equal(0, NativeAPI.GetSchemaChainOffset("CBaseEntity"));

        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        Assert.NotNull(entity);

        try
        {
            entity.DispatchSpawn();
            entity.Health = 50;
            Utilities.SetStateChanged(entity, "CBaseEntity", "m_iHealth");
            // Second call reads the cached chain lookup instead of probing again.
            Utilities.SetStateChanged(entity, "CBaseEntity", "m_iHealth");
            Assert.True(entity.IsValid);
        }
        finally
        {
            entity.Remove();
        }
    }

    [Fact]
    public void GetSchemaOffset_ComponentClass_DeclaresChainEntity()
    {
        Assert.True(Schema.GetSchemaOffset("CBodyComponent", "__m_pChainEntity") > 0);
    }

    [Theory]
    [InlineData("CBodyComponent", true)]
    [InlineData("CCSPlayer_ItemServices", true)] // inherited from CPlayerPawnComponent
    [InlineData("CCSPlayerController_InventoryServices", true)] // inherited from CPlayerControllerComponent
    [InlineData("CBaseEntity", false)]
    [InlineData("CCSPlayerController", false)]
    [InlineData("CDoesNotExist", false)]
    public void GetSchemaChainOffset_WalksBaseClasses_NoWarningOnMiss(string className, bool expected)
    {
        Assert.Equal(expected, NativeAPI.GetSchemaChainOffset(className) > 0);
    }

    [Fact]
    public void GetSetSchemaValue_UnknownField_ThrowsWithoutTouchingMemory()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        Assert.NotNull(entity);

        try
        {
            Assert.Throws<NativeException>(() => Schema.GetSchemaValue<int>(entity.Handle, "CBaseEntity", "m_iDoesNotExist"));
            Assert.Throws<NativeException>(() => Schema.SetSchemaValue(entity.Handle, "CBaseEntity", "m_iDoesNotExist", 1));
            Assert.True(entity.IsValid); // vtable pointer at offset 0 stayed intact
        }
        finally
        {
            entity.Remove();
        }
    }

    [Fact]
    public void SetSchemaValueByName_FieldBlockedByGuidelines_Throws()
    {
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        Assert.NotNull(entity);

        try
        {
            // The class does not exist, so nothing is written when the guidelines are off.
            var error = Assert.Throws<NativeException>(() => NativeAPI.SetSchemaValueByName(entity.Handle,
                (int)DataType.DATA_TYPE_INT, "CDoesNotExist", "m_nFallbackSeed", 1));
            Assert.Contains(CoreConfig.FollowCS2ServerGuidelines ? "FollowCS2ServerGuidelines" : "Unknown schema field", error.Message);
        }
        finally
        {
            entity.Remove();
        }
    }

    [Fact]
    public void GetSchemaClassSize_UnknownClass_ReturnsMinusOne()
    {
        Assert.Equal(-1, Schema.GetClassSize("CDoesNotExist"));
    }

    [Fact]
    public void GetSchemaClassSize_ReturnsCorrectSize()
    {
        var size = Schema.GetClassSize("CEntityIdentity");

        // This seems like the most likely fixed size class to test with
        Assert.Equal(112, size);
    }

    [Fact]
    public void IsSchemaFieldNetworked_ReturnsExpectedValue()
    {
        // m_iHealth is a networked field
        var isNetworked = Schema.IsSchemaFieldNetworked("CBaseEntity", "m_iHealth");

        Assert.True(isNetworked, "m_iHealth should be a networked field");
    }

    [Fact]
    public void GetSchemaValue_ReadsEntityProperty()
    {
        // Get the world entity which is always present
        var world = Utilities.FindAllEntitiesByDesignerName<CWorld>("worldent").FirstOrDefault();

        Assert.NotNull(world);

        // Read a schema value - world entity should have valid health
        var health = world.Health;

        // Health can be 0 for world entity, just verify we can read it without exception
        Assert.True(health >= 0, $"Health should be non-negative, got {health}");
    }

    [Fact]
    public void SetSchemaValue_WritesEntityProperty()
    {
        // Create a test entity that we can safely modify
        var entity = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");

        Assert.NotNull(entity);

        try
        {
            // Set the health value
            var newHealth = 50;

            entity.Health = newHealth;

            // Read back the value
            var readHealth = entity.Health;

            Assert.Equal(newHealth, readHealth);
        }
        finally
        {
            // Clean up the entity
            entity.Remove();
        }
    }
}
