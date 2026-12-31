using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace NativeTestsPlugin;

public class NativeObjectsTests
{
    [Fact]
    public async Task EnsureNativeHandle_IsFreed_Vector3()
    {
        await Server.NextFrameAsync(() =>
        {
            var entryCount = NativeHandleTracker._entries.Count;
            var vector = new Vector(0, 0, 500);
            Assert.Equal(IntPtr.Zero, vector.RawHandle);
            Assert.Equal(500, NativeAPI.VectorGetZ(vector.Handle));
            Assert.Equal(entryCount + 1, NativeHandleTracker._entries.Count);
        });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Task.Delay(1000);
        Assert.Empty(NativeHandleTracker._entries);
    }

    [Fact]
    public void UnknownNative_ThrowsNativeException()
    {
        var context = ScriptContext.GlobalScriptContext;
        var tickInterval = NativeAPI.GetTickInterval();

        // Native names hash to 32 bits, so no native can have this identifier.
        context.Reset();
        context.SetIdentifier(0xFFFFFFFFFF);
        context.Invoke();

        var error = Assert.Throws<NativeException>(context.CheckErrors);
        Assert.Contains("0xFFFFFFFFFF", error.Message);
        Assert.Equal(tickInterval, NativeAPI.GetTickInterval());
    }
}