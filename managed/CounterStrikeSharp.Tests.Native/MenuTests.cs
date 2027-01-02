using System;
using System.Collections.Generic;
using System.Linq;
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

    // The asserts take only a bool: xUnit prints an object by reading its properties, and the player can be gone.
    private static bool HasTickListener() => TickListeners().Length > 0;

    private static Listeners.OnTick[] TickListeners() =>
        NativeTestsPlugin.Instance.Listeners.Keys.OfType<Listeners.OnTick>().Where(handler => handler.Target is CenterHtmlMenuInstance).ToArray();

    private static void RemoveMenus(CCSPlayerController player)
    {
        foreach (var handler in TickListeners()) NativeTestsPlugin.Instance.RemoveListener(handler);
        MenuManager.GetActiveMenus().Remove(player.Handle);
    }

    private sealed class TestMenuInstance(CCSPlayerController player, IMenu menu)
        : CenterHtmlMenuInstance(NativeTestsPlugin.Instance, player, menu)
    {
        public override void Display() { }
    }
}
