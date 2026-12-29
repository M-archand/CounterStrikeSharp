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

    private sealed class TestMenuInstance(CCSPlayerController player, IMenu menu)
        : CenterHtmlMenuInstance(NativeTestsPlugin.Instance, player, menu)
    {
        public override void Display() { }
    }
}
