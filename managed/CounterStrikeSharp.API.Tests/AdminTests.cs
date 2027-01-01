using System.Reflection;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Entities;
using Microsoft.Extensions.Logging;
using Moq;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class AdminTests
{
    public AdminTests()
    {
        AdminManager.LoadAdminData(TestUtils.GetTestPath("admins.json"));
        AdminManager.LoadAdminGroups(TestUtils.GetTestPath("admin_groups.json"));
        AdminManager.LoadCommandOverrides(TestUtils.GetTestPath("admin_overrides.json"));
        AdminManager.MergeGroupPermsIntoAdmins();
    }
    
    [Fact]
    public void ShouldReturnValidAdminData()
    {
        var adminData = AdminManager.GetPlayerAdminData((SteamID)76561197960265731);
        Assert.NotNull(adminData);
        Assert.Equal("#css/admin", adminData.Groups.Single());
    }

    [Fact]
    public void ShouldUseGroupImmunity()
    {
        var adminData = AdminManager.GetPlayerAdminData((SteamID)76561197960265731);
        Assert.NotNull(adminData);
        Assert.Equal(125u, AdminManager.GetPlayerImmunity((SteamID)76561197960265731)); // Group immunity is 125, Admin immunity is 100
        AdminManager.SetPlayerImmunity((SteamID)76561197960265731, 150u);
        Assert.Equal(150u, AdminManager.GetPlayerImmunity((SteamID)76561197960265731)); // Group immunity is 125, Admin immunity is 100
    }
    
    [Fact]
    public void ShouldReturnNullAdminData()
    {
        var adminData = AdminManager.GetPlayerAdminData((SteamID)76561197960265732);
        Assert.Null(adminData);
    }
    
    [Fact]
    public void ShouldReturnValidCommandOverrides()
    {
        var adminData = AdminManager.GetPlayerAdminData((SteamID)76561197960265731);
        Assert.NotNull(adminData);
        Assert.True(adminData.CommandOverrides["fake_command"]);
        Assert.False(adminData.CommandOverrides["css"]);
    }
    
    [Fact]
    public void ShouldHandleWildcardDomainFlags()
    {
        // User has @mycustomplugin/* so should have the admin subflag despite it not being in their group.
        Assert.True(AdminManager.PlayerHasPermissions((SteamID)76561197960265731, "@mycustomplugin/admin"));
        
        // User has @mycustomplugin/* so should have the admin subflag despite it not existing anywhere else.
        Assert.True(AdminManager.PlayerHasPermissions((SteamID)76561197960265731, "@mycustomplugin/fake"));
        
        // User has @css/root so should have the slay subflag despite it not being in their group.
        Assert.True(AdminManager.PlayerHasPermissions((SteamID)76561197960265731, "@css/slay"));
        
        // Flag provided explicitly in the admins.json file
        Assert.True(AdminManager.PlayerHasPermissions((SteamID)76561197960265731, "@css/custom-flag-2"));
    }

    [Fact]
    public void ShouldAddFlagsAtRuntime()
    {
        // Existing player
        Assert.False(AdminManager.PlayerHasPermissions((SteamID)76561197960265731, "@runtime/flag1"));
        AdminManager.AddPlayerPermissions((SteamID)76561197960265731, "@runtime/flag1");
        Assert.True(AdminManager.PlayerHasPermissions((SteamID)76561197960265731, "@runtime/flag1"));
        
        // Non-existent player
        Assert.False(AdminManager.PlayerHasPermissions((SteamID)76561197960265730, "@runtime/flag1"));
        AdminManager.AddPlayerPermissions((SteamID)76561197960265730, "@runtime/flag1");
        Assert.True(AdminManager.PlayerHasPermissions((SteamID)76561197960265730, "@runtime/flag1"));
        
        AdminManager.ClearPlayerPermissions((SteamID)76561197960265730);
        Assert.False(AdminManager.PlayerHasPermissions((SteamID)76561197960265730, "@runtime/flag1"));
        Assert.Empty(AdminManager.GetPlayerAdminData((SteamID)76561197960265730)!.GetAllFlags());
    }

    [Fact]
    public void ShouldAddPlayerToGroup()
    {
        AdminManager.AddPlayerToGroup(new SteamID("STEAM_0:1:3"), "#css/root");
        var adminData = AdminManager.GetPlayerAdminData(new SteamID("STEAM_0:1:3"));
        Assert.NotNull(adminData);
        Assert.Equal("#css/root", adminData.Groups.Single());
    }
    
    [Fact]
    public void ShouldAddPlayerPermissionOverridesAtRuntime()
    {
        Assert.False(AdminManager.PlayerHasCommandOverride((SteamID)76561197960265731, "runtime_command"));
        AdminManager.SetPlayerCommandOverride((SteamID)76561197960265731, "runtime_command", true);
        Assert.True(AdminManager.PlayerHasCommandOverride((SteamID)76561197960265731, "runtime_command"));
    }
    
    [Fact]
    public void ShouldAddCommandPermissionOverridesAtRuntime()
    {
        Assert.False(AdminManager.CommandIsOverriden("runtime_command_a"));
        AdminManager.AddPermissionOverride("runtime_command_a", "@runtime/override");
        Assert.True(AdminManager.CommandIsOverriden("runtime_command_a"));
        Assert.Equal("@runtime/override", AdminManager.GetPermissionOverrides("runtime_command_a").Single());
    }

    [Fact]
    public void ShouldAddCommandPermissionOverridesWithEmpty()
    {
        Assert.False(AdminManager.CommandIsOverriden("runtime_command_b"));
        AdminManager.AddPermissionOverride("runtime_command_b");
        Assert.True(AdminManager.CommandIsOverriden("runtime_command_b"));
        Assert.False(AdminManager.GetPermissionOverrides("runtime_command_b").Any());
    }

    [Fact]
    public void ShouldKeepFlagsWhenCommandOverrideStateChanges()
    {
        AdminManager.AddPermissionOverride("runtime_command_c", "@runtime/override");

        AdminManager.SetCommandOverideState("runtime_command_c", false);
        Assert.False(AdminManager.CommandIsOverriden("runtime_command_c"));
        Assert.Equal("@runtime/override", AdminManager.GetPermissionOverrides("runtime_command_c").Single());

        AdminManager.SetCommandOverideState("runtime_command_c", true);
        Assert.True(AdminManager.CommandIsOverriden("runtime_command_c"));
        Assert.Equal("@runtime/override", AdminManager.GetPermissionOverrides("runtime_command_c").Single());
    }

    [Theory]
    [InlineData(true, "@css/root", "@css/ban", "@css/kick")]
    [InlineData(true, "@css/*", "@css/ban", "@other/flag")]
    [InlineData(true, "@css/root", "#css/admin")]
    [InlineData(true, "@css/root", "#css/admin", "#nodomain")]
    [InlineData(true, "@css/ban", "@css/ban", "@css/kick")]
    [InlineData(true, "@css/chat", "#nodomain")]
    [InlineData(false, "@css/chat", "@css/ban", "@css/kick")]
    [InlineData(false, "@css/root", "@other/flag")]
    [InlineData(false, "@css/root", "@mycss/ban")]
    [InlineData(false, "@css/root", "#mycss/admin")]
    [InlineData(false, "@mycss/root", "@css/ban")]
    [InlineData(false, "@css/root", "css/ban")]
    [InlineData(false, "@css/root", "xcss/ban")]
    [InlineData(false, "@css/root", "@css")]
    [InlineData(false, "@css/root", "")]
    public void RequiresPermissionsOr_AcceptsAnyPermission(bool expected, string flag, params string[] required)
    {
        var adminData = new AdminData { Identity = "", Groups = ["#nodomain"] };
        adminData.AddFlags([flag]);
        var attribute = new RequiresPermissionsOr(required);

        Assert.Equal(expected, attribute.HasAnyPermission(adminData));
        Assert.Equal(required.ToHashSet(), attribute.Permissions);
    }

    [Theory]
    [InlineData(true, "@css/chat")]
    [InlineData(true, "@css/root")]
    [InlineData(true, "@css/chat", "@css/chat")]
    [InlineData(true, "@css/root", "@css/chat", "@css/ban")]
    [InlineData(false, "@css/chat", "@css/ban")]
    [InlineData(false, "@css/chat", "css/ban")]
    [InlineData(false, "@css/chat", "")]
    [InlineData(false, "@css/chat", "@")]
    [InlineData(false, "@css/chat", "@css")]
    [InlineData(false, "@css/chat", "#css/admin")]
    [InlineData(false, "@css/chat", "#nodomain")]
    [InlineData(false, "@css/root", "css/ban")]
    [InlineData(false, "@css/root", "")]
    [InlineData(false, "@css/root", "@")]
    [InlineData(false, "@css/root", "@css")]
    [InlineData(false, "@css/root", "#css/admin")]
    [InlineData(false, "@css/root", "#nodomain")]
    [InlineData(false, "@css/chat", "@css/chat", "css/ban")]
    [InlineData(false, "@css/root", "css/ban", "@css/ban")]
    [InlineData(false, "@css/root", "@css/ban", null)]
    public void PlayerHasPermissions_NeedsEveryEntry(bool expected, string flag, params string[] required)
    {
        var steamId = (SteamID)76561197960265801;
        AdminManager.RemovePlayerAdminData(steamId);
        AdminManager.AddPlayerPermissions(steamId, flag);

        Assert.Equal(expected, AdminManager.PlayerHasPermissions(steamId, required));
    }

    [Fact]
    public void RequiresPermissions_SplitPermissions_KeepsInvalidEntries()
    {
        var (user, group) = new RequiresPermissions("@css/ban", "css/ban", "@css", "", null!, "#css/admin", "#nodomain").SplitPermissions();

        Assert.Equal(new[] { "@css/ban", "css/ban", "@css", "", null }, user);
        Assert.Equal(new[] { "#css/admin", "#nodomain" }, group);
    }

    internal static string InvalidPermission(string command, string permission) =>
        $"Command {command} requires the invalid permission \"{permission}\". No admin can have it. Use \"@domain/flag\" or \"#group\".";

    [Fact]
    public void LoadCommandOverrides_InvalidPermissions_AreLogged()
    {
        var logger = new Mock<ILogger>();
        var loggerField = typeof(AdminManager).GetField("_logger", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousLogger = loggerField.GetValue(null);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                {
                  "invalid_override_a": { "flags": ["@css/ban", "css/ban", "#css/admin", ""], "check_type": "all" },
                  "invalid_override_b": { "flags": null, "check_type": "all" },
                  "invalid_override_c": null,
                  "invalid_override_d": { "flags": ["@css", null, "#nodomain"], "check_type": "any" }
                }
                """);
            loggerField.SetValue(null, logger.Object);
            AdminManager.LoadCommandOverrides(path);
        }
        finally
        {
            loggerField.SetValue(null, previousLogger);
            File.Delete(path);
        }

        Assert.Equal(new[]
        {
            InvalidPermission("invalid_override_a", "css/ban"),
            InvalidPermission("invalid_override_a", ""),
            InvalidPermission("invalid_override_d", "@css"),
            InvalidPermission("invalid_override_d", "(null)"),
        }, logger.Invocations
            .Where(x => x.Method.Name == nameof(ILogger.Log) && Equals(x.Arguments[0], LogLevel.Warning))
            .Select(x => x.Arguments[2].ToString()));
        Assert.True(AdminManager.CommandIsOverriden("invalid_override_d"));
    }
}