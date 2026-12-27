using System.Reflection;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities;

namespace CounterStrikeSharp.API.Tests;

public sealed class NativeEntityTests : IDisposable
{
    private const int MaxChunks = 64;
    private const int EntitiesPerChunk = 512;
    private const int IdentitySize = 0x70;
    private const int HandleOffset = 0x10;
    private const int Index = 5;
    private const uint RawHandle = (1u << Utilities.MaxEntityBits) | Index;

    private static readonly IntPtr EntityPointer = 0x12345678;

    private static readonly FieldInfo EntityListField =
        typeof(EntitySystem).GetField("ConcreteEntityListPointer", BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly object? _originalList = EntityListField.GetValue(null);
    private readonly IntPtr _chunks = Marshal.AllocHGlobal(MaxChunks * IntPtr.Size);
    private readonly IntPtr _identities = Marshal.AllocHGlobal(EntitiesPerChunk * IdentitySize);

    // Fake entity list with one entity, so no native library is needed.
    public NativeEntityTests()
    {
        Marshal.Copy(new byte[MaxChunks * IntPtr.Size], 0, _chunks, MaxChunks * IntPtr.Size);
        Marshal.WriteIntPtr(_chunks, _identities);
        Marshal.WriteIntPtr(Identity, EntityPointer);
        Marshal.WriteInt32(Identity + HandleOffset, (int)RawHandle);

        EntityListField.SetValue(null, new Lazy<IntPtr>(_chunks));
    }

    private IntPtr Identity => _identities + Index * IdentitySize;

    // The engine gives the slot a new serial number, so old handles no longer match.
    private void RemoveEntity() => Marshal.WriteInt32(Identity + HandleOffset, (int)(RawHandle + (1u << Utilities.MaxEntityBits)));

    private static IntPtr PushAndRead(object argument)
    {
        var context = new ScriptContext();
        context.Push(argument);
        return context.GetArgument<IntPtr>(0);
    }

    [Fact]
    public void Push_Entity_ResolvesTheHandle()
    {
        var entity = new CEntityInstance(RawHandle);
        Assert.Equal(EntityPointer, PushAndRead(entity));

        RemoveEntity();

        Assert.Equal(IntPtr.Zero, PushAndRead(entity));
    }

    [Fact]
    public void As_RemovedEntity_ReturnsAnInvalidEntity()
    {
        var entity = new CEntityInstance(RawHandle);
        RemoveEntity();

        var converted = entity.As<CBaseEntity>();

        Assert.Equal(IntPtr.Zero, converted.RawHandle);
        Assert.False(converted.IsValid);
    }

    // VirtualFunctionVoid and VirtualFunctionWithReturn read the handle of a NativeObject.
    [Fact]
    public void Handle_ReadThroughNativeObject_ResolvesTheHandle()
    {
        NativeObject entity = new CEntityInstance(RawHandle);
        Assert.Equal(EntityPointer, entity.Handle);

        RemoveEntity();

        Assert.Equal(IntPtr.Zero, entity.Handle);
    }

    public void Dispose()
    {
        EntityListField.SetValue(null, _originalList);
        Marshal.FreeHGlobal(_identities);
        Marshal.FreeHGlobal(_chunks);
    }
}
