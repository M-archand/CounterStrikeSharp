using System.Collections.Generic;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using Xunit;

namespace NativeTestsPlugin;

public sealed class CVariantTests : IDisposable
{
    private readonly List<IntPtr> _memory = new();

    [Theory]
    [InlineData(fieldtype_t.FIELD_CSTRING)]
    [InlineData(fieldtype_t.FIELD_STRING)]
    public async Task SetString_KeepsTheText(fieldtype_t type)
    {
        var first = CreateVariant(type);
        var second = CreateVariant(type);
        var third = CreateVariant(type);

        // Inside an outer native call, the text would not be freed right after Set.
        await WaitOneFrame();

        // The texts have the same length, so a freed block is used again, and they differ only in their case.
        first.Set("Text With Capital Letters");
        second.Set("text with capital letters");
        third.Set("Text With Capital Letters");

        Assert.NotEqual(TextPointer(first), TextPointer(second));
        Assert.Equal(TextPointer(first), TextPointer(third));

        await WaitOneFrame();

        Assert.Equal("Text With Capital Letters", first.Get<string>());
        Assert.Equal("text with capital letters", second.Get<string>());
        Assert.Equal(type, first.FieldType);
    }

    [Theory]
    [InlineData(fieldtype_t.FIELD_CSTRING)]
    [InlineData(fieldtype_t.FIELD_STRING)]
    public async Task SetString_Empty_GivesAnEmptyText(fieldtype_t type)
    {
        var variant = CreateVariant(type);
        await WaitOneFrame();

        variant.Set("text");
        variant.Set("");

        Assert.Equal("", variant.Get<string>());
        Assert.Equal(type, variant.FieldType);
        // The engine stores an empty FIELD_STRING as a null pointer.
        Assert.Equal(type == fieldtype_t.FIELD_STRING, TextPointer(variant) == IntPtr.Zero);
    }

    public void Dispose() => _memory.ForEach(Marshal.FreeHGlobal);

    // A variant has 16 bytes: the value at 0 and the type at 8.
    private CVariant CreateVariant(fieldtype_t type)
    {
        var memory = Marshal.AllocHGlobal(16);
        _memory.Add(memory);
        Marshal.WriteInt64(memory, 0);
        Marshal.WriteInt64(memory, 8, (long)type);
        return new CVariant(memory);
    }

    private static IntPtr TextPointer(CVariant variant) => Marshal.ReadIntPtr(variant.Handle);
}
