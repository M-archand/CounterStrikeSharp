using System;
using System.Linq;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace NativeTestsPlugin;

public sealed class NetworkedVectorTests : IDisposable
{
    private const int ElementsOffset = 0x20;

    private readonly IntPtr _memory = Marshal.AllocHGlobal(ElementsOffset + 3 * sizeof(int));
    private readonly NetworkedVector<CHandle<CBaseEntity>> _vector;

    // Fake CUtlVector with two elements: the size at 0, the element pointer at 8. A third value follows the elements.
    public NetworkedVectorTests()
    {
        Marshal.Copy(new byte[ElementsOffset], 0, _memory, ElementsOffset);
        Marshal.WriteInt32(_memory, 2);
        Marshal.WriteIntPtr(_memory, 8, _memory + ElementsOffset);
        Marshal.Copy(new[] { 11, 22, 33 }, 0, _memory + ElementsOffset, 3);

        _vector = new NetworkedVector<CHandle<CBaseEntity>>(_memory);
    }

    [Fact]
    public void Indexer_ValidIndex_ReturnsTheElement()
    {
        Assert.Equal(new uint[] { 11, 22 }, _vector.Select(handle => handle.Raw));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void Indexer_IndexOutOfRange_Throws(int index)
    {
        Assert.Throws<NativeException>(() => _vector[index]);
    }

    [Fact]
    public void RemoveAll_EmptiesTheVector()
    {
        _vector.RemoveAll();

        Assert.Empty(_vector);
        Assert.Throws<NativeException>(() => _vector[0]);
    }

    // Aborts the server when the native library is older than this test.
    [Fact]
    public void NullVector_ThrowsInsteadOfCrashing()
    {
        var vector = new NetworkedVector<CHandle<CBaseEntity>>(IntPtr.Zero);

        Assert.Throws<NativeException>(() => vector.Count);
        Assert.Throws<NativeException>(() => vector[0]);
        Assert.Throws<NativeException>(() => vector.RemoveAll());
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal(_memory);
    }
}
