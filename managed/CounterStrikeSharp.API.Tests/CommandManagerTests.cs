using System.Reflection;
using CounterStrikeSharp.API.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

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
}
