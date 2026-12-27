using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace CounterStrikeSharp.API.Tests;

[Collection("Logging collection")]
public class CallbackRegistryTests
{
    private readonly CallbackRegistry _registry = new();
    private readonly Dictionary<Delegate, BasePlugin.CallbackSubscriber> _published = new();
    // Stands in for the listener lists of native code.
    private readonly List<(string Target, IntPtr Callback)> _native = [];
    private readonly Action _handler;
    private int _calls;

    public CallbackRegistryTests()
    {
        // FunctionReference.Remove logs through Application.Instance.
        _ = new Application(NullLoggerFactory.Instance, null!, null!, null!, null!, null!, null!, null!, null!);
        _handler = () => _calls++;
    }

    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public void Remove_OneOfTwoTargets_KeepsTheOtherCallable(string removed, string kept)
    {
        Hook("a");
        var last = Hook("b");
        // Fails here instead of aborting the test host on a collected delegate.
        Assert.NotEqual(_native[0].Callback, _native[1].Callback);

        _registry.Remove(_published, _handler, removed);

        Assert.Equal(kept, Assert.Single(_native).Target);
        if (kept == "b")
        {
            Assert.Same(last, _published[_handler]);
        }
        else
        {
            Assert.Empty(_published);
        }

        CollectAndCallNative();
        Assert.Equal(1, _calls);

        _registry.DisposeAll();
    }

    [Fact]
    public void Remove_UnknownTarget_ChangesNothing()
    {
        var subscriber = Hook("a");

        _registry.Remove(_published, _handler, "b");

        Assert.Same(subscriber, Assert.Single(_published).Value);
        Assert.Equal("a", Assert.Single(_native).Target);
        CollectAndCallNative();
        Assert.Equal(1, _calls);

        _registry.DisposeAll();
    }

    [Fact]
    public void Remove_TargetHookedTwice_RemovesBoth()
    {
        Hook("a");
        Hook("a");

        _registry.Remove(_published, _handler, "a");

        Assert.Empty(_native);
        Assert.Empty(_published);
    }

    [Fact]
    public void DisposeAll_RemovesEveryRegistration()
    {
        Hook("a");
        Hook("b");
        Hook("b");
        var foreign = new BasePlugin.CallbackSubscriber(_handler, _handler, () => { });
        _published[_handler] = foreign;

        _registry.DisposeAll();

        Assert.Empty(_native);
        Assert.Same(foreign, Assert.Single(_published).Value);

        FunctionReference.Remove(foreign.GetReferenceIdentifier());
    }

    [Fact]
    public void DisposeAll_OneUnhookFails_RemovesTheOthers()
    {
        Hook("a");
        var failing = Hook("failing");
        Hook("b");

        _registry.DisposeAll();

        // Native code may still call the failed one, so its reference must stay alive.
        Assert.Equal("failing", Assert.Single(_native).Target);
        CollectAndCallNative();
        Assert.Equal(1, _calls);

        FunctionReference.Remove(failing.GetReferenceIdentifier());
    }

    [Fact]
    public void Remove_KeepsTheSharedReferenceOfAnEqualDelegate()
    {
        var shared = FunctionReference.Create(_handler);

        Hook("a");
        Assert.Same(shared, FunctionReference.Create(_handler));
        _registry.Remove(_published, _handler, "a");
        Assert.Same(shared, FunctionReference.Create(_handler));

        FunctionReference.Remove(shared.Identifier);
    }

    [Fact]
    public void Create_SingleUse_LeavesTheSharedReferenceAlone()
    {
        var shared = FunctionReference.Create(_handler);

        var singleUse = FunctionReference.Create(_handler, FunctionLifetime.SingleUse);
        Assert.Same(shared, FunctionReference.Create(_handler));
        FunctionReference.Remove(singleUse.Identifier);
        Assert.Same(shared, FunctionReference.Create(_handler));

        FunctionReference.Remove(shared.Identifier);
    }

    // Registers the handler in the same way as BasePlugin does.
    private BasePlugin.CallbackSubscriber Hook(string target)
    {
        var subscriber = new BasePlugin.CallbackSubscriber(_handler, FunctionReference.CreateUnshared(_handler),
            () => _registry.Remove(_published, _handler, target));

        _native.Add((target, Pointer(subscriber.GetInputArgument())));
        _registry.Add(_published, _handler, target, subscriber, callback =>
        {
            if (target == "failing") throw new InvalidOperationException();
            _native.RemoveAll(x => x == (target, Pointer(callback)));
        });
        return subscriber;
    }

    private static IntPtr Pointer(InputArgument callback) => (IntPtr)(long)callback.Value;

    private unsafe void CollectAndCallNative()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        foreach (var (_, callback) in _native)
        {
            var context = new fxScriptContext();
            ((delegate* unmanaged<fxScriptContext*, void>)callback)(&context);
        }
    }
}
