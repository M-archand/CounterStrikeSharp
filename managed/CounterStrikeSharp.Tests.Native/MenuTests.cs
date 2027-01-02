using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using Xunit;

namespace NativeTestsPlugin;

public class MenuTests
{
    // Follows the "next" key through the whole menu, and counts the options that each page shows.
    [Theory]
    [InlineData(5, false, new[] { 5 })]
    [InlineData(6, false, new[] { 6 })]
    [InlineData(7, false, new[] { 6, 1 })]
    [InlineData(12, false, new[] { 6, 5, 1 })]
    [InlineData(5, true, new[] { 5 })]
    [InlineData(6, true, new[] { 5, 1 })]
    [InlineData(11, true, new[] { 5, 4, 2 })]
    public void CenterHtmlMenu_HasNoEmptyPageAndNoHiddenKeys(int options, bool exitButton, int[] expected)
    {
        var player = new CCSPlayerController(IntPtr.Zero);
        var selected = new List<string>();
        var menu = new CenterHtmlMenu("test", NativeTestsPlugin.Instance) { ExitButton = exitButton, PostSelectAction = PostSelectAction.Nothing };
        for (var i = 1; i <= options; i++) menu.AddMenuOption($"{i}", (_, option) => selected.Add(option.Text));

        var instance = new TestMenuInstance(player, menu);
        var pages = new List<int>();
        try
        {
            int page;
            do
            {
                page = instance.Page;
                var before = selected.Count;
                for (var key = 0; key <= 6; key++) instance.OnKeyPress(player, key);
                pages.Add(selected.Count - before);
                instance.OnKeyPress(player, 8);
            } while (instance.Page != page);
        }
        finally
        {
            NativeTestsPlugin.Instance.RemoveListener<Listeners.OnTick>(instance.Display);
        }

        Assert.Equal(expected, pages);
        Assert.Equal(menu.MenuOptions.Select(option => option.Text), selected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CenterHtmlMenu_RemovesItsTickListenerWhenItIsNotActive(bool isReplaced)
    {
        var player = new CCSPlayerController(IntPtr.Zero);
        var menus = MenuManager.GetActiveMenus();
        try
        {
            // No frame may pass before the menu closes: an active menu of an invalid player throws in each tick.
            menus[player.Handle] = new CenterHtmlMenuInstance(NativeTestsPlugin.Instance, player, new CenterHtmlMenu("test", NativeTestsPlugin.Instance));
            Assert.True(HasTickListener());
            if (isReplaced) menus[player.Handle] = new ChatMenuInstance(player, new ChatMenu("test"));
            else MenuManager.CloseActiveMenu(player);

            await WaitUntilAsync(() => !HasTickListener(), "the OnTick listener of the menu to be removed", 2);
        }
        finally
        {
            RemoveMenus(player);
        }
    }

    [Fact]
    public void CenterHtmlMenu_Close_KeepsTheMenuThatAnOptionOpened()
    {
        // The blank message of Close would throw for this player, and it must not replace the panel of the submenu.
        var player = new CCSPlayerController(IntPtr.Zero);
        var menus = MenuManager.GetActiveMenus();
        CenterHtmlMenuInstance? submenu = null;
        var menu = new CenterHtmlMenu("test", NativeTestsPlugin.Instance) { PostSelectAction = PostSelectAction.Close };
        menu.AddMenuOption("1", (_, _) => menus[player.Handle] = submenu =
            new CenterHtmlMenuInstance(NativeTestsPlugin.Instance, player, new CenterHtmlMenu("submenu", NativeTestsPlugin.Instance)));
        try
        {
            menus[player.Handle] = new CenterHtmlMenuInstance(NativeTestsPlugin.Instance, player, menu);

            MenuManager.OnKeyPress(player, 1);

            Assert.True(submenu != null && MenuManager.GetActiveMenu(player) == submenu);
            Assert.True(TickListeners().Single().Target == submenu);
        }
        finally
        {
            RemoveMenus(player);
        }
    }

    [Fact]
    public void CenterHtmlMenu_OpenForAnInvalidPlayer_LeavesNothingBehind()
    {
        var player = new CCSPlayerController(IntPtr.Zero);
        try
        {
            Assert.Throws<InvalidOperationException>(() => new CenterHtmlMenu("test", NativeTestsPlugin.Instance).Open(player));

            Assert.False(HasTickListener());
            Assert.False(MenuManager.GetActiveMenus().ContainsKey(player.Handle));
        }
        finally
        {
            RemoveMenus(player);
        }
    }

    [Fact]
    public async Task ActiveMenu_IsRemovedWhenThePlayerLeaves()
    {
        var (player, _) = await CreateTestPlayerAsync();
        var key = player.Handle;
        var menu = new ChatMenuInstance(player, new ChatMenu("test"));
        MenuManager.GetActiveMenus()[key] = menu;
        try
        {
            // This kicks all bots, and adds new ones for the tests after this one.
            await CreateTestPlayerAsync();

            Assert.False(MenuManager.GetActiveMenus().ContainsValue(menu));
        }
        finally
        {
            MenuManager.GetActiveMenus().Remove(key);
        }
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("console")]
    [InlineData("center")]
    public async Task PluginDispose_ClosesItsMenu(string kind)
    {
        var (player, _) = await CreateTestPlayerAsync();
        var plugin = new MenuOwner();
        var calls = 0;
        BaseMenu menu = kind switch
        {
            "chat" => new ChatMenu("test"),
            "console" => new ConsoleMenu("test"),
            _ => new CenterHtmlMenu("test", plugin),
        };
        menu.AddMenuOption("1", (_, _) => calls++);
        try
        {
            menu.Open(player);
            var instance = MenuManager.GetActiveMenu(player);
            Assert.True(instance != null);

            plugin.Dispose();
            MenuManager.OnKeyPress(player, 1);

            Assert.Equal(0, calls);
            Assert.False(MenuManager.GetActiveMenus().ContainsKey(player.Handle));
            if (instance is CenterHtmlMenuInstance) Assert.False(HasPanelEvent(instance), "The event of the panel must be freed");
        }
        finally
        {
            plugin.Dispose();
            RemoveMenus(player);
        }
    }

    [Fact]
    public void PluginDispose_KeepsTheMenuOfAnotherLoadContext()
    {
        var player = new CCSPlayerController(IntPtr.Zero);
        Action<CCSPlayerController, ChatMenuOption> inner = (_, _) => { };
        var menu = new ChatMenu("test");
        // The method of this delegate is Action.Invoke, which belongs to the default load context.
        menu.AddMenuOption("1", new Action<CCSPlayerController, ChatMenuOption>(inner.Invoke));
        var instance = new ChatMenuInstance(player, menu);
        MenuManager.GetActiveMenus()[player.Handle] = instance;
        try
        {
            new MenuOwner().Dispose();

            Assert.True(MenuManager.GetActiveMenu(player) == instance);
        }
        finally
        {
            RemoveMenus(player);
        }
    }

    [Fact]
    public void PluginDispose_RemovesACenterHtmlMenuWhoseCloseFails()
    {
        // The player is gone, so Close finds no entry and throws. Without options, only the instance knows the plugin.
        var player = new CCSPlayerController(IntPtr.Zero);
        const IntPtr key = 1;
        var plugin = new MenuOwner();
        var menus = MenuManager.GetActiveMenus();
        try
        {
            menus[key] = new CenterHtmlMenuInstance(plugin, player, new CenterHtmlMenu("test", plugin));

            plugin.Dispose();

            Assert.False(menus.ContainsKey(key));
            Assert.True(plugin.Listeners.Count == 0);
        }
        finally
        {
            plugin.Dispose();
            menus.Remove(key);
        }
    }

    private static bool HasPanelEvent(IMenuInstance menu) =>
        typeof(CenterHtmlMenuInstance).GetField("_panelEvent", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(menu) != null;

    // The asserts take only a bool: xUnit prints an object by reading its properties, and the player can be gone.
    private static bool HasTickListener() => TickListeners().Length > 0;

    private static Listeners.OnTick[] TickListeners() =>
        NativeTestsPlugin.Instance.Listeners.Keys.OfType<Listeners.OnTick>().Where(handler => handler.Target is CenterHtmlMenuInstance).ToArray();

    private static void RemoveMenus(CCSPlayerController player)
    {
        foreach (var handler in TickListeners()) NativeTestsPlugin.Instance.RemoveListener(handler);
        MenuManager.GetActiveMenus().Remove(player.Handle);
    }

    // Not public, because the plugin loader takes the first exported IPlugin type.
    private sealed class MenuOwner : BasePlugin
    {
        public override string ModuleName => "MenuOwner";
        public override string ModuleVersion => "1.0.0";
    }

    private sealed class TestMenuInstance(CCSPlayerController player, IMenu menu)
        : CenterHtmlMenuInstance(NativeTestsPlugin.Instance, player, menu)
    {
        public override void Display() { }
    }
}
