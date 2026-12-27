using System.Reflection;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CounterStrikeSharp.API.Tests;

public class CommandManagerTests
{
    private readonly Action<int, IntPtr> _handleCommand = typeof(CommandManager)
        .GetMethod("HandleCommandInternal", BindingFlags.NonPublic | BindingFlags.Instance)!
        .CreateDelegate<Action<int, IntPtr>>(new CommandManager(NullLogger<CommandManager>.Instance));

    // These slots are outside the entity list, so the lookup finds no controller without calling a native.
    [Theory]
    [InlineData(40000)]
    [InlineData(-2)]
    public void HandleCommand_ClientWithoutController_IsIgnored(int slot)
    {
        Assert.Null(Record.Exception(() => _handleCommand(slot, IntPtr.Zero)));
    }

    [Fact]
    public void HandleCommand_ServerConsole_ReadsTheCommand()
    {
        // Reading the command needs the native library, which unit tests do not have.
        Assert.Throws<DllNotFoundException>(() => _handleCommand(-1, IntPtr.Zero));
    }

    [Fact]
    public void RemoveCommand_NotRegistered_DoesNothing()
    {
        var manager = new CommandManager(NullLogger<CommandManager>.Instance);

        Assert.Null(Record.Exception(() => manager.RemoveCommand(new CommandDefinition("css_missing", "", (_, _) => { }))));
    }

    [Fact]
    public void DecoratorDispose_OneRemovalFails_RemovesTheOthers()
    {
        var first = new CommandDefinition("css_first", "", (_, _) => { });
        var failing = new CommandDefinition("css_failing", "", (_, _) => { });
        var last = new CommandDefinition("css_last", "", (_, _) => { });
        var inner = new Mock<ICommandManager>();
        inner.Setup(x => x.RemoveCommand(failing)).Throws<InvalidOperationException>();
        var context = Mock.Of<IPluginContext>(x => x.Plugin == new InvalidConfigPlugin());
        var decorator = new PluginCommandManagerDecorator(inner.Object, context, NullLogger<PluginCommandManagerDecorator>.Instance);
        decorator.RegisterCommand(first);
        decorator.RegisterCommand(failing);
        decorator.RegisterCommand(last);

        decorator.Dispose();

        inner.Verify(x => x.RemoveCommand(first), Times.Once);
        inner.Verify(x => x.RemoveCommand(last), Times.Once);
    }
}
