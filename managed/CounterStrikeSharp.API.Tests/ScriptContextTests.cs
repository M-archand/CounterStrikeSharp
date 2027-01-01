using System.Numerics;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;

namespace CounterStrikeSharp.API.Tests;

public class ScriptContextTests
{
    // Guard field after the context catches writes past result[8].
    [StructLayout(LayoutKind.Sequential)]
    private struct GuardedContext
    {
        public fxScriptContext Context;
        public ulong Guard;
    }

    private const ulong GuardValue = 0xDEADBEEFCAFEBABE;

    [Theory]
    [InlineData("hello")]
    [InlineData("héllo wörld ✓")]
    [InlineData("")]
    public unsafe void SetResult_String_WritesPointerIntoResultSlot(string value)
    {
        var guarded = new GuardedContext { Guard = GuardValue };
        var scriptContext = new ScriptContext();

        scriptContext.SetResult(value, &guarded.Context);

        Assert.Equal(GuardValue, guarded.Guard);

        var nativeUtf8 = *(IntPtr*)guarded.Context.result;
        Assert.NotEqual(IntPtr.Zero, nativeUtf8);
        Assert.Equal(value, Marshal.PtrToStringUTF8(nativeUtf8));
    }

    [Fact]
    public unsafe void SetResult_String_LongerValueAfterShorterOneIsIntact()
    {
        var guarded = new GuardedContext { Guard = GuardValue };
        var scriptContext = new ScriptContext();
        var longValue = new string('x', 4096);

        scriptContext.SetResult("short", &guarded.Context);
        scriptContext.SetResult(longValue, &guarded.Context);

        Assert.Equal(GuardValue, guarded.Guard);
        Assert.Equal(longValue, Marshal.PtrToStringUTF8(*(IntPtr*)guarded.Context.result));
    }

    [Fact]
    public unsafe void Reset_ClearsTheResultOfThePreviousNative()
    {
        var scriptContext = new ScriptContext();
        fixed (fxScriptContext* context = &scriptContext.m_extContext)
        {
            scriptContext.SetResult("previous", context);
        }

        Assert.Equal("previous", scriptContext.GetResult<string>());

        scriptContext.Reset();

        Assert.Null(scriptContext.GetResult<string>());
        Assert.Equal(0ul, scriptContext.GetResultPrimitive<ulong>());
    }

    [Fact]
    public unsafe void SetResult_Null_WritesNullPointer()
    {
        var guarded = new GuardedContext { Guard = GuardValue };
        var scriptContext = new ScriptContext();

        scriptContext.SetResult("not null", &guarded.Context);
        scriptContext.SetResult(null!, &guarded.Context);

        Assert.Equal(GuardValue, guarded.Guard);
        Assert.Equal(IntPtr.Zero, *(IntPtr*)guarded.Context.result);
    }

    [Theory]
    [InlineData("object")]
    [InlineData("primitive")]
    [InlineData("string")]
    [InlineData("null string")]
    public unsafe void Push_MoreThan32Arguments_Throws(string kind)
    {
        var scriptContext = new ScriptContext();
        fixed (fxScriptContext* context = &scriptContext.m_extContext)
        {
            var slots = (ulong*)context->functionData;
            scriptContext.SetResult(GuardValue, context);

            for (var i = 1; i <= 32; i++) Push(i);
            Assert.Equal(32, context->numArguments);
            var lastSlot = slots[31];

            Assert.Throws<NativeException>(() => Push(33));

            Assert.Equal(GuardValue, *(ulong*)context->result);
            Assert.Equal(32, context->numArguments);
            Assert.Equal(lastSlot, slots[31]);

            scriptContext.Reset();
            slots[0] = GuardValue;
            Push(1);

            Assert.NotEqual(GuardValue, slots[0]);
            Assert.Equal(1, context->numArguments);
        }

        void Push(int value)
        {
            switch (kind)
            {
                case "object": scriptContext.Push(value); break;
                case "primitive": scriptContext.PushPrimitive(value); break;
                case "string": scriptContext.PushString(value.ToString()); break;
                default: scriptContext.PushString(null!); break;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void Push_ValueLargerThanASlot_ThrowsAndUsesNoSlot(bool primitive)
    {
        var scriptContext = new ScriptContext();
        var large = new Vector3(1, 2, 3);
        scriptContext.Push(1);

        Assert.Throws<ArgumentException>(() =>
        {
            if (primitive) scriptContext.PushPrimitive(large);
            else scriptContext.Push(large);
        });

        fixed (fxScriptContext* context = &scriptContext.m_extContext)
        {
            var slots = (ulong*)context->functionData;
            Assert.Equal(1, context->numArguments);
            Assert.Equal(0ul, slots[1]);
            Assert.Equal(0ul, slots[2]);

            scriptContext.Push(2);
            Assert.Equal(2ul, slots[1]);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(32)]
    public void GetArgument_IndexOutsideTheSlots_Throws(int index)
    {
        Assert.Throws<NativeException>(() => new ScriptContext().GetArgument<ulong>(index));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Push_NullString_ClearsTheOldValueOfTheSlot(bool pushString)
    {
        var scriptContext = new ScriptContext();
        scriptContext.PushPrimitive(GuardValue);
        scriptContext.Reset();
        Assert.Equal(GuardValue, scriptContext.GetArgument<ulong>(0));

        if (pushString) scriptContext.PushString(null!);
        else scriptContext.Push(null!);

        Assert.Equal(0ul, scriptContext.GetArgument<ulong>(0));
        Assert.Null(scriptContext.GetArgument<string>(0));
    }

    [Theory]
    [InlineData(long.MinValue + 1)]
    [InlineData(-5000000000L)]
    [InlineData(0x1122334455667788L)]
    [InlineData(ulong.MaxValue - 1)]
    public unsafe void PushAndSetResult_64BitValue_KeepsAllBits<T>(T value) where T : unmanaged
    {
        var scriptContext = new ScriptContext();
        scriptContext.Push(value);
        scriptContext.PushPrimitive(value);
        fixed (fxScriptContext* context = &scriptContext.m_extContext)
        {
            scriptContext.SetResult(value, context);
        }

        Assert.Equal(value, scriptContext.GetArgument<T>(0));
        Assert.Equal(value, scriptContext.GetArgument<T>(1));
        Assert.Equal(value, scriptContext.GetResult<T>());
        Assert.Equal(value, scriptContext.GetResultPrimitive<T>());
    }
}
