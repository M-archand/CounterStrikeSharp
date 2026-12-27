using CounterStrikeSharp.API.Modules.Memory;

namespace CounterStrikeSharp.API.Tests;

public class DataTypeTests
{
    private enum UlongEnum : ulong;

    // Native long has 4 bytes on Windows, so 64-bit types need the long long variants.
    [Theory]
    [InlineData(typeof(long), DataType.DATA_TYPE_LONG_LONG)]
    [InlineData(typeof(ulong), DataType.DATA_TYPE_ULONG_LONG)]
    [InlineData(typeof(long?), DataType.DATA_TYPE_LONG_LONG)]
    [InlineData(typeof(UlongEnum), DataType.DATA_TYPE_ULONG_LONG)]
    [InlineData(typeof(sbyte), DataType.DATA_TYPE_CHAR)]
    [InlineData(typeof(byte), DataType.DATA_TYPE_UCHAR)]
    public void IntegerTypes_MapToTheNativeTypeOfTheSameSizeAndSign(Type type, DataType expected)
    {
        Assert.Equal(expected, type.ToDataType());
        Assert.Equal(expected, type.ToValidDataType());
    }
}
