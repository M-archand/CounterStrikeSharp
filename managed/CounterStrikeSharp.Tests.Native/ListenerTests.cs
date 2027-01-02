using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using Moq;
using Xunit;

public class ListenerTests
{
    [Fact]
    public async Task CanRegisterAndDeregisterListeners()
    {
        // The game can add more bots than bot_add asks for, for example while a human is on the server.
        var joined = new List<(int Slot, string Name)>();
        var callback = FunctionReference.Create((int playerSlot, string name, string ipAddress) =>
        {
            Assert.NotNull(ipAddress);
            Assert.NotEmpty(name);
            Assert.Equal("127.0.0.1", ipAddress);
            joined.Add((playerSlot, name));
        });
        int witnessCount = 0;
        var witness = FunctionReference.Create((int playerSlot, string name, string ipAddress) => { witnessCount++; });

        try
        {
            NativeAPI.IssueServerCommand("bot_quota 0; bot_quota_mode normal");
            await WaitOneFrame();

            NativeAPI.AddListener("OnClientConnect", callback);

            // Test hooking
            NativeAPI.IssueServerCommand("bot_kick");
            NativeAPI.IssueServerCommand("bot_add");
            await WaitUntilAsync(() => joined.Count > 0, "OnClientConnect of a new bot");

            Assert.Equal(joined.Distinct(), joined);
            NativeAPI.RemoveListener("OnClientConnect", callback);
            var joinedBeforeRemoval = joined.Count;

            // Test unhooking
            NativeAPI.AddListener("OnClientConnect", witness);
            NativeAPI.IssueServerCommand("bot_kick");
            NativeAPI.IssueServerCommand("bot_add");
            await WaitUntilAsync(() => witnessCount > 0, "OnClientConnect after the removal");
            Assert.Equal(joinedBeforeRemoval, joined.Count);
        }
        finally
        {
            NativeAPI.RemoveListener("OnClientConnect", callback);
            NativeAPI.RemoveListener("OnClientConnect", witness);
            NativeAPI.IssueServerCommand("bot_quota 1");
        }
    }

    [Fact]
    public async Task EntityListenersAreFired()
    {
        var createMock = new Mock<Action<IntPtr>>();
        createMock.Setup(s => s(It.IsAny<IntPtr>())).Callback<IntPtr>((entityPtr) =>
        {
            var entity = new CBaseEntity(entityPtr);
            Assert.Equal("prop_dynamic", entity.DesignerName);
        });
        var createCallback = FunctionReference.Create(createMock.Object);

        var deleteMock = new Mock<Action<IntPtr>>();
        deleteMock.Setup(s => s(It.IsAny<IntPtr>())).Callback<IntPtr>((entityPtr) =>
        {
            var entity = new CBaseEntity(entityPtr);
            Assert.Equal("prop_dynamic", entity.DesignerName);
        });
        var deleteCallback = FunctionReference.Create(deleteMock.Object);

        try
        {
            NativeAPI.AddListener("OnEntityCreated", createCallback);
            NativeAPI.AddListener("OnEntityDeleted", deleteCallback);

            var ent = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
            await WaitOneFrame();

            Assert.Single(createMock.Invocations);

            ent.Remove();
            await WaitOneFrame();

            Assert.Single(deleteMock.Invocations);
        }
        finally
        {
            NativeAPI.RemoveListener("OnEntityCreated", createCallback);
            NativeAPI.RemoveListener("OnEntityDeleted", deleteCallback);
        }
    }

    [Fact]
    public async Task ListenersRemovedDuringDispatch_DoNotAffectTheOthers()
    {
        var plugin = NativeTestsPlugin.NativeTestsPlugin.Instance;
        var calls = new List<string>();

        Listeners.OnEntityCreated removed = _ => calls.Add("removed");
        Listeners.OnEntityCreated last = _ => calls.Add("last");
        Listeners.OnEntityCreated remover = null!;
        remover = _ =>
        {
            calls.Add("remover");
            plugin.RemoveListener(remover);
            plugin.RemoveListener(removed);
        };

        CBaseModelEntity? first = null, second = null;
        plugin.RegisterListener(remover);
        plugin.RegisterListener(removed);
        plugin.RegisterListener(last);
        try
        {
            first = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
            Assert.Equal(new[] { "remover", "last" }, calls);

            second = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
            Assert.Equal(new[] { "remover", "last", "last" }, calls);
        }
        finally
        {
            plugin.RemoveListener(remover);
            plugin.RemoveListener(removed);
            plugin.RemoveListener(last);
            first?.Remove();
            second?.Remove();
            await WaitOneFrame();
        }
    }

    [Fact]
    public async Task NestedDispatch_EntityCreated_KeepsTheArguments()
    {
        var plugin = NativeTestsPlugin.NativeTestsPlugin.Instance;
        var created = new List<IntPtr>();
        var nested = false;
        CBaseModelEntity? outer = null, inner = null;

        Listeners.OnEntityCreated nesting = _ =>
        {
            // `inner` is still null during the nested dispatch, so it cannot be the guard.
            if (nested) return;
            nested = true;
            inner = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
        };
        Listeners.OnEntityCreated recording = entity => created.Add(entity.Handle);

        plugin.RegisterListener(nesting);
        plugin.RegisterListener(recording);
        try
        {
            outer = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic");
            Assert.Equal(new[] { inner!.Handle, outer!.Handle }, created);
        }
        finally
        {
            plugin.RemoveListener(nesting);
            plugin.RemoveListener(recording);
            outer?.Remove();
            inner?.Remove();
            await WaitOneFrame();
        }
    }

    [Fact]
    public void CustomHudClickedIgnoresOtherEntities()
    {
        var gameClients = ValveInterface.ServerGameClients.Pointer;
        // 38 is ISource2GameClients::ClientSvcUserMessage(slot, type, size, buffer)
        var clientSvcUserMessage = VirtualFunction.CreateVoid<IntPtr, int, int, uint, IntPtr>(gameClients, 38);
        var emptySlot = Enumerable.Range(0, Server.MaxPlayers).Last(slot => Utilities.GetPlayerFromSlot(slot) == null);

        void Click(uint handle)
        {
            // CCSUsrMsg_CustomHudClicked: field 1 is the handle as a varint, field 2 the button id.
            byte[] message =
            [
                0x08, (byte)(handle | 0x80), (byte)((handle >> 7) | 0x80), (byte)((handle >> 14) | 0x80), (byte)((handle >> 21) & 0x7F),
                0x12, 3, .. "btn"u8
            ];
            var buffer = Marshal.AllocHGlobal(message.Length);
            try
            {
                Marshal.Copy(message, 0, buffer, message.Length);
                clientSvcUserMessage(gameClients, emptySlot, (int)ECstrike15UserMessages.CS_UM_CustomHudClicked, (uint)message.Length, buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // Net messages carry 14 bits of the index and 10 bits of the serial number.
        static uint NetworkHandle(CEntityInstance entity) =>
            (entity.EntityHandle.Index & 0x3FFF) | ((entity.EntityHandle.SerialNum & 0x3FF) << 14);

        var clicks = new List<(IntPtr Layout, string ButtonId)>();
        var callback = FunctionReference.Create((IntPtr player, IntPtr layout, string buttonId) => { clicks.Add((layout, buttonId)); });
        var prop = Utilities.CreateEntityByName<CBaseModelEntity>("prop_dynamic")!;
        var layout = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout")!;

        NativeAPI.AddListener("OnCustomHudClicked", callback);
        try
        {
            Click(NetworkHandle(prop));
            Click(0xFFFFFF); // Invalid handle
            Assert.Empty(clicks);

            Click(NetworkHandle(layout));
            Assert.Equal(new[] { (layout.Handle, "btn") }, clicks);
        }
        finally
        {
            NativeAPI.RemoveListener("OnCustomHudClicked", callback);
            prop.Remove();
            layout.Remove();
        }
    }

    [Fact]
    public async Task DamageArgumentsExpireAfterTheListener()
    {
        var plugin = NativeTestsPlugin.NativeTestsPlugin.Instance;
        var (player, pawn) = await CreateTestPlayerAsync();
        CBaseEntity? victim = null;
        CTakeDamageInfo? preInfo = null, postInfo = null;
        CTakeDamageResult? result = null;
        var damage = 0f;

        Listeners.OnPlayerTakeDamagePre pre = (hurt, info) =>
        {
            if (hurt == pawn) (victim, preInfo, damage) = (hurt, info, info.Damage);
            return HookResult.Continue;
        };
        Listeners.OnPlayerTakeDamagePost post = (hurt, info, damageResult) =>
        {
            if (hurt == pawn) (postInfo, result) = (info, damageResult);
        };

        plugin.RegisterListener(pre);
        plugin.RegisterListener(post);
        try
        {
            player.CommitSuicide(false, true);
            await WaitUntilAsync(() => result != null, "the damage listeners to fire");
        }
        finally
        {
            plugin.RemoveListener(pre);
            plugin.RemoveListener(post);
        }

        Assert.True(damage > 0);
        Assert.Throws<ObjectDisposedException>(() => preInfo!.Damage);
        Assert.Throws<ObjectDisposedException>(() => postInfo!.Damage);
        Assert.Throws<ObjectDisposedException>(() => result!.HealthLost);
        Assert.Equal(pawn.Handle, victim!.Handle);
    }

    [Fact]
    public async Task TakeDamageListenersAreFired()
    {
        var (player, pawn) = await CreateTestPlayerAsync();
        // The game ignores damage while a new spawn is protected.
        pawn.GunGameImmunity = false;

        int preCallCount = 0;
        int postCallCount = 0;

        var preCallback = FunctionReference.Create((IntPtr entityPtr, IntPtr damageInfoPtr) => { preCallCount++; });

        var postCallback = FunctionReference.Create((IntPtr entityPtr, IntPtr damageInfoPtr) => { postCallCount++; });

        try
        {
            NativeAPI.AddListener("OnEntityTakeDamagePre", preCallback);
            NativeAPI.AddListener("OnEntityTakeDamagePost", postCallback);

            var playerHealth = pawn.Health;
            DealDamageFunc(player, player, 10);

            Assert.Equal(playerHealth - 10, pawn.Health);

            Assert.Equal(1, preCallCount);
            Assert.Equal(1, postCallCount);
        }
        finally
        {
            NativeAPI.RemoveListener("OnEntityTakeDamagePre", preCallback);
            NativeAPI.RemoveListener("OnEntityTakeDamagePost", postCallback);
        }
    }

    [Fact]
    public async Task Listener_ConVarChanged()
    {
        var convar = new ConVar<float>($"css_itest_cvar_{Guid.NewGuid():N}", "Test ConVar", 0);

        var mock = new Mock<Action>();
        var methodCallback = FunctionReference.Create(() => { mock.Object.Invoke(); });

        try
        {
            NativeAPI.AddListener("OnConVarChanged", methodCallback);
            await WaitOneFrame();
            NativeAPI.IssueServerCommand($"{convar.Name} 1");
            await WaitUntilAsync(() => mock.Invocations.Count > 0, "the OnConVarChanged listener to fire");
            Assert.Single(mock.Invocations);
        }
        finally
        {
            NativeAPI.RemoveListener("OnConVarChanged", methodCallback);
            convar.Delete();
        }
    }

    [Theory]
    [InlineData(HookResult.Handled, 2)]
    [InlineData(HookResult.Stop, 1)]
    public async Task TakeDamageListenerCanBeCancelled(HookResult result, int expectedPreCalls)
    {
        var (player, pawn) = await CreateTestPlayerAsync();
        // The game ignores damage while a new spawn is protected.
        pawn.GunGameImmunity = false;

        int preCallCount = 0;
        int postCallCount = 0;

        Listeners.OnEntityTakeDamagePre preCallback = (entityPtr, damageInfoPtr) =>
        {
            preCallCount++;
            return result;
        };

        Listeners.OnEntityTakeDamagePre secondCallback = (entityPtr, damageInfoPtr) =>
        {
            preCallCount++;
            return HookResult.Continue;
        };

        Listeners.OnEntityTakeDamagePost postCallback = (entity, damageInfo, damageResult) => { postCallCount++; };

        try
        {
            NativeAPI.AddListener("OnEntityTakeDamagePre", preCallback);
            NativeAPI.AddListener("OnEntityTakeDamagePre", secondCallback);
            NativeAPI.AddListener("OnEntityTakeDamagePost", postCallback);

            var playerHealth = pawn.Health;
            DealDamageFunc(player, player, 10);

            Assert.Equal(playerHealth, pawn.Health);

            Assert.Equal(expectedPreCalls, preCallCount);
            Assert.Equal(0, postCallCount);

            // Without the blocking result, the same damage must hurt.
            result = HookResult.Continue;
            DealDamageFunc(player, player, 10);
            Assert.Equal(playerHealth - 10, pawn.Health);
        }
        finally
        {
            NativeAPI.RemoveListener("OnEntityTakeDamagePre", preCallback);
            NativeAPI.RemoveListener("OnEntityTakeDamagePre", secondCallback);
            NativeAPI.RemoveListener("OnEntityTakeDamagePost", postCallback);
        }
    }

    [Theory]
    [InlineData("OnEntityTakeDamagePre")]
    [InlineData("OnPlayerTakeDamagePre")]
    [InlineData("OnEntityTakeDamagePost")]
    [InlineData("OnPlayerTakeDamagePost")]
    public async Task NestedDispatch_Damage_KeepsTheArguments(string listener)
    {
        var (player, pawn) = await CreateTestPlayerAsync();
        CCSPlayerController? other = null;
        await WaitUntilAsync(() =>
        {
            other = Utilities.GetPlayers().FirstOrDefault(p => p.IsBot && p != player &&
                p.PlayerPawn.Value is { IsValid: true, LifeState: (byte)LifeState_t.LIFE_ALIVE });
            return other != null;
        }, "a second live test bot");
        AssertTestPlayer(player, pawn);

        var otherPawn = other!.PlayerPawn.Value!;
        // The game ignores damage while a new spawn is protected.
        pawn.GunGameImmunity = false;
        otherPawn.GunGameImmunity = false;

        var hits = new List<(IntPtr Victim, float Damage)>();
        var nested = false;
        var nesting = FunctionReference.Create((CBaseEntity victim, CTakeDamageInfo info) =>
        {
            if (!nested)
            {
                nested = true;
                DealDamageFunc(other, other, 3);
            }

            return HookResult.Continue;
        });
        var recording = FunctionReference.Create((CBaseEntity victim, CTakeDamageInfo info) =>
        {
            hits.Add((victim.Handle, info.Damage));
            return HookResult.Continue;
        });

        try
        {
            NativeAPI.AddListener(listener, nesting);
            NativeAPI.AddListener(listener, recording);

            DealDamageFunc(player, player, 10);

            Assert.Equal(new[] { (otherPawn.Handle, 3f), (pawn.Handle, 10f) }, hits);
        }
        finally
        {
            NativeAPI.RemoveListener(listener, nesting);
            NativeAPI.RemoveListener(listener, recording);
        }
    }

    [Theory]
    [InlineData("OnEntityTakeDamagePre")]
    [InlineData("OnPlayerTakeDamagePre")]
    public async Task DamageListenerRemovedDuringDispatch_IsNotCalled(string listener)
    {
        var (player, _) = await CreateTestPlayerAsync();

        var calls = new List<string>();
        var removed = FunctionReference.Create(() =>
        {
            calls.Add("removed");
            return HookResult.Continue;
        });
        var last = FunctionReference.Create(() =>
        {
            calls.Add("last");
            return HookResult.Continue;
        });
        var remover = FunctionReference.Create(() =>
        {
            calls.Add("remover");
            NativeAPI.RemoveListener(listener, removed);
            return HookResult.Continue;
        });

        NativeAPI.AddListener(listener, remover);
        NativeAPI.AddListener(listener, removed);
        NativeAPI.AddListener(listener, last);
        try
        {
            DealDamageFunc(player, player, 10);
            Assert.Equal(new[] { "remover", "last" }, calls);
        }
        finally
        {
            NativeAPI.RemoveListener(listener, remover);
            NativeAPI.RemoveListener(listener, removed);
            NativeAPI.RemoveListener(listener, last);
        }
    }

    [Theory]
    [InlineData("OnEntityTakeDamagePre")]
    [InlineData("OnPlayerTakeDamagePre")]
    [InlineData("OnEntityTakeDamagePost")]
    [InlineData("OnPlayerTakeDamagePost")]
    public async Task DamageHandler_RemovesItselfDuringDispatch(string listener)
    {
        var (player, _) = await CreateTestPlayerAsync();

        var calls = new List<string>();
        var nested = false;
        var nesting = FunctionReference.Create(() =>
        {
            if (!nested)
            {
                nested = true;
                // The nested dispatch removes `remover`, but the outer dispatch still has it in its copy.
                DealDamageFunc(player, player, 3);
            }

            return HookResult.Continue;
        });
        FunctionReference remover = null!;
        remover = FunctionReference.Create(() =>
        {
            calls.Add("remover");
            NativeAPI.RemoveListener(listener, remover);
            return HookResult.Continue;
        });
        var middle = FunctionReference.Create(() =>
        {
            calls.Add("middle");
            return HookResult.Continue;
        });
        var last = FunctionReference.Create(() =>
        {
            calls.Add("last");
            return HookResult.Continue;
        });

        NativeAPI.AddListener(listener, nesting);
        NativeAPI.AddListener(listener, remover);
        NativeAPI.AddListener(listener, middle);
        NativeAPI.AddListener(listener, last);
        try
        {
            DealDamageFunc(player, player, 10);
            DealDamageFunc(player, player, 10);

            // The nested dispatch gives the first three calls, then the outer one and the second damage give two each.
            Assert.Equal(new[] { "remover", "middle", "last", "middle", "last", "middle", "last" }, calls);
        }
        finally
        {
            NativeAPI.RemoveListener(listener, nesting);
            NativeAPI.RemoveListener(listener, remover);
            NativeAPI.RemoveListener(listener, middle);
            NativeAPI.RemoveListener(listener, last);
        }
    }

    [Theory]
    [InlineData("OnEntityTakeDamagePre", HookResult.Handled)]
    [InlineData("OnEntityTakeDamagePre", HookResult.Stop)]
    [InlineData("OnPlayerTakeDamagePre", HookResult.Handled)]
    [InlineData("OnPlayerTakeDamagePre", HookResult.Stop)]
    public async Task DamageHandlerThatRemovesItself_StillBlocksTheDamage(string listener, HookResult result)
    {
        var (player, pawn) = await CreateTestPlayerAsync();
        // The game ignores damage while a new spawn is protected.
        pawn.GunGameImmunity = false;

        FunctionReference handler = null!;
        handler = FunctionReference.Create(() =>
        {
            NativeAPI.RemoveListener(listener, handler);
            return result;
        });

        NativeAPI.AddListener(listener, handler);
        try
        {
            var health = pawn.Health;
            DealDamageFunc(player, player, 10);
            Assert.Equal(health, pawn.Health);

            // The handler is gone, so the same damage must hurt.
            DealDamageFunc(player, player, 10);
            Assert.Equal(health - 10, pawn.Health);
        }
        finally
        {
            NativeAPI.RemoveListener(listener, handler);
        }
    }

    // Each of these listeners needs a gamedata key. Without the key, AddListener throws and names it.
    [Theory]
    [InlineData("CheckTransmit")]
    [InlineData("OnPlayerChat")]
    [InlineData("OnEntityTakeDamagePre")]
    [InlineData("OnEntityTakeDamagePost")]
    [InlineData("OnPlayerTakeDamagePre")]
    [InlineData("OnPlayerTakeDamagePost")]
    public void ListenerWithGamedataKey_CanBeAdded(string listener)
    {
        var callback = FunctionReference.Create(() => { });

        try
        {
            Assert.True(NativeAPI.AddListener(listener, callback));
        }
        finally
        {
            NativeAPI.RemoveListener(listener, callback);
        }
    }

    private static void DealDamageFunc(CCSPlayerController attacker, CCSPlayerController victim, int damage,
        object data = null, DamageTypes_t type = DamageTypes_t.DMG_ENERGYBEAM)
    {
        var size = Schema.GetClassSize("CTakeDamageInfo");
        var ptr = Marshal.AllocHGlobal(size);

        for (var i = 0; i < size; i++)
            Marshal.WriteByte(ptr, i, 0);

        var damageInfo = new CTakeDamageInfo(ptr);
        var attackerInfo = new AttackerInfo_t()
        {
            AttackerPawn = attacker.Pawn.Raw, AttackerPlayerSlot = attacker.Slot,
            IsPawn = true, NeedInit = true,
        };

        Marshal.StructureToPtr(attackerInfo, new IntPtr(ptr.ToInt64() + 0x88), false);

        if (attacker.Team == victim.Team)
            attacker = victim;

        Schema.SetSchemaValue(damageInfo.Handle, "CTakeDamageInfo", "m_hInflictor",
            attacker.PawnIsAlive ? attacker.Pawn.Raw : attacker.PlayerPawn.Raw);
        Schema.SetSchemaValue(damageInfo.Handle, "CTakeDamageInfo", "m_hAttacker", attacker.Pawn.Raw);

        damageInfo.Damage = damage;
        damageInfo.BitsDamageType = type;
        if (type == DamageTypes_t.DMG_ENERGYBEAM)
            damageInfo.DamageFlags = TakeDamageFlags_t.DFLAG_IGNORE_ARMOR;

        size = Schema.GetClassSize("CTakeDamageResult");
        var ptr2 = Marshal.AllocHGlobal(size);

        for (var i = 0; i < size; i++)
            Marshal.WriteByte(ptr2, i, 0);

        var damageResult = new CTakeDamageResult(ptr2);
        Schema.SetSchemaValue(damageResult.Handle, "CTakeDamageResult", "m_pOriginatingInfo", damageInfo.Handle);

        damageResult.HealthBefore = victim.PlayerPawn.Value.Health;
        damageResult.HealthLost = damage;
        damageResult.DamageDealt = damage;
        damageResult.PreModifiedDamage = damage;
        damageResult.TotalledHealthLost = damage;
        damageResult.TotalledDamageDealt = damage;
        damageResult.WasDamageSuppressed = false;

        VirtualFunctions.CBaseEntity_TakeDamageOldFunc.Invoke(victim.Pawn.Value, damageInfo, damageResult);
        Marshal.FreeHGlobal(ptr);
        Marshal.FreeHGlobal(ptr2);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct AttackerInfo_t
{
    public bool NeedInit;
    public bool IsPawn;
    public bool IsWorld;
    public uint AttackerPawn;
    public int AttackerPlayerSlot;
    public int TeamChecked;
    public int Team;
};