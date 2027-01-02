using System.Reflection;
using System.Runtime.Loader;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using Microsoft.Extensions.Logging.Abstractions;

namespace CounterStrikeSharp.API.Tests;

// Shares a collection with the tests that unload plugins, because an unload reads the active menus.
[Collection("Logging collection")]
public class MenuTests
{
    private readonly CCSPlayerController _player = new(IntPtr.Zero);
    private readonly List<string> _selected = [];

    [Theory]
    [InlineData(6, "6")]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(7, null)]
    [InlineData(9, null)]
    [InlineData(10, null)]
    public void OnKeyPress_SelectsOnlyOptionsOfTheFirstPage(int key, string? expected)
    {
        CreateMenu(12).OnKeyPress(_player, key);

        Assert.Equal(expected, _selected.SingleOrDefault());
    }

    [Theory]
    [InlineData(1, "7")]
    [InlineData(6, "12")]
    [InlineData(0, null)]
    [InlineData(8, null)]
    [InlineData(9, null)]
    public void OnKeyPress_SelectsOnlyOptionsOfTheLastPage(int key, string? expected)
    {
        var menu = CreateMenu(12);
        menu.OnKeyPress(_player, 8);
        Assert.Equal(1, menu.Page);

        menu.OnKeyPress(_player, key);

        Assert.Equal(expected, _selected.SingleOrDefault());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void OnClientDisconnect_RemovesOnlyTheMenuOfThatSlot(int slotOffset, bool isKept)
    {
        var menus = MenuManager.GetActiveMenus();
        menus[_player.Handle] = CreateMenu(1);
        try
        {
            MenuManager.OnClientDisconnect(_player.Slot + slotOffset);

            Assert.Equal(isKept, menus.ContainsKey(_player.Handle));
        }
        finally
        {
            menus.Remove(_player.Handle);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnKeyPress_WithPostSelectActionClose_KeepsAMenuThatTheOptionOpened(bool opensSubmenu)
    {
        var menus = MenuManager.GetActiveMenus();
        var submenu = CreateMenu(1);
        var menu = new ChatMenu("test") { PostSelectAction = PostSelectAction.Close };
        menu.AddMenuOption("1", (_, _) =>
        {
            if (opensSubmenu) menus[_player.Handle] = submenu;
        });
        menus[_player.Handle] = new TestMenuInstance(_player, menu);
        try
        {
            MenuManager.OnKeyPress(_player, 1);

            Assert.Same(opensSubmenu ? submenu : null, MenuManager.GetActiveMenu(_player));
        }
        finally
        {
            menus.Remove(_player.Handle);
        }
    }

    [Fact]
    public void CloseAll_RemovesOnlyTheMenusOfThatLoadContext()
    {
        // A failed Close logs through Application.Instance.
        _ = new Application(NullLoggerFactory.Instance, null!, null!, null!, null!, null!, null!, null!, null!);
        var menus = MenuManager.GetActiveMenus();
        var other = CreateMenu(1);
        var context = new AssemblyLoadContext("plugin", isCollectible: true);
        try
        {
            menus[_player.Handle] = other;
            // A copy of this assembly in its own load context opens the menus, like a plugin.
            context.LoadFromAssemblyPath(typeof(MenuTests).Assembly.Location).GetType(typeof(MenuTests).FullName!)!
                .GetMethod(nameof(OpenPluginMenus), BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
            Assert.Equal(4, menus.Count);

            MenuManager.CloseAll(context);

            Assert.Same(other, Assert.Single(menus).Value);
        }
        finally
        {
            menus.Clear();
            context.Unload();
        }
    }

    // No key is the handle of the player, as when the entity is gone.
    private static void OpenPluginMenus()
    {
        var player = new CCSPlayerController(IntPtr.Zero);
        var menus = MenuManager.GetActiveMenus();

        var withHandler = new ConsoleMenu("the handler is from the plugin");
        withHandler.AddMenuOption("1", null!, disabled: true);
        withHandler.AddMenuOption("2", (_, _) => { });
        menus[1] = new ConsoleMenuInstance(player, withHandler);
        menus[2] = new ConsoleMenuInstance(player, new PluginMenu());
        menus[3] = new FailingMenuInstance(player, new ChatMenu("the instance is from the plugin"));
    }

    private TestMenuInstance CreateMenu(int options)
    {
        var menu = new ChatMenu("test") { PostSelectAction = PostSelectAction.Nothing };
        for (var i = 1; i <= options; i++) menu.AddMenuOption($"{i}", (_, option) => _selected.Add(option.Text));
        return new TestMenuInstance(_player, menu);
    }

    private sealed class TestMenuInstance(CCSPlayerController player, IMenu menu) : BaseMenuInstance(player, menu)
    {
        public override void Display() { }
    }

    private sealed class PluginMenu() : ChatMenu("the menu is from the plugin");

    private sealed class FailingMenuInstance(CCSPlayerController player, IMenu menu) : BaseMenuInstance(player, menu)
    {
        public override void Close() => throw new InvalidOperationException();
    }
}
