using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Timers;
using Moq;
using Xunit;

namespace NativeTestsPlugin;

public class VirtualFunctionTests
{
    [Fact]
    public async Task ShouldHook()
    {
        var mock = new Mock<Action>();

        var hookHandler = (DynamicHook hook) =>
        {
            mock.Object.Invoke();
            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(hookHandler, HookMode.Pre);

            // Verify hook
            await WaitOneFrame();
            await WaitOneFrame();
            mock.Verify(s => s(), Times.AtLeastOnce);
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(hookHandler, HookMode.Pre);
            mock.Reset();

            // Verify unhook
            await WaitOneFrame();
            await WaitOneFrame();
            mock.Verify(s => s(), Times.Never);
        }
    }

    [Fact]
    public async Task ShouldPreventPostHooks()
    {
        var mock = new Mock<Action>();

        var preHookHandler = (DynamicHook hook) => { return HookResult.Stop; };

        var postHookHandler = (DynamicHook hook) =>
        {
            mock.Object.Invoke();
            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(preHookHandler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(postHookHandler, HookMode.Post);

            await WaitOneFrame();
            mock.Verify(s => s(), Times.Never, "Post hook should not be called if pre hook returns Stop.");
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(preHookHandler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(postHookHandler, HookMode.Post);
        }
    }

    [Fact]
    public async Task MemoryHook_InvokeInTheSameFrame_CallsTheHandlers()
    {
        var (_, pawn) = await CreateTestPlayerAsync();
        var model = pawn.CBodyComponent!.SceneNode!.GetSkeletonInstance().ModelState.ModelName;
        var (preCalls, postCalls) = (0, 0);
        Func<DynamicHook, HookResult> pre = _ =>
        {
            preCalls++;
            return HookResult.Continue;
        };
        Func<DynamicHook, HookResult> post = _ =>
        {
            postCalls++;
            return HookResult.Continue;
        };

        // Metamod before build 1493 can delay a hook only when an earlier hook already patched the function.
        for (var round = 1; round <= 10; round++)
        {
            try
            {
                VirtualFunctions.SetModelFunc.Hook(pre, HookMode.Pre);
                VirtualFunctions.SetModelFunc.Hook(post, HookMode.Post);
                VirtualFunctions.SetModelFunc.Invoke(pawn.Handle, model);
            }
            finally
            {
                VirtualFunctions.SetModelFunc.Unhook(pre, HookMode.Pre);
                VirtualFunctions.SetModelFunc.Unhook(post, HookMode.Post);
            }

            Assert.Equal((round, round), (preCalls, postCalls));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MemoryHook_SetReturnString_KeepsTheTextOfEachCall(bool nested)
    {
        // The original function only returns a pointer, so a call that misses the hook does no harm.
        var function = new MemoryFunctionWithReturn<int, IntPtr>(GameData.GetSignature("LegacyGameEventListener"));
        // Equal lengths, so that a string shared by both calls is overwritten and not freed.
        string[] texts = ["The text of the first call.", "The text of the other call."];
        var results = new IntPtr[2];
        Func<DynamicHook, HookResult> handler = hook =>
        {
            var call = hook.GetParam<int>(0);
            hook.SetReturn(texts[call]);
            if (nested && call == 0) results[1] = function.Invoke(1);
            return HookResult.Stop;
        };

        try
        {
            function.Hook(handler, HookMode.Pre);
            results[0] = function.Invoke(0);
            if (!nested) results[1] = function.Invoke(1);

            Assert.Equal(texts, results.Select(result => Marshal.PtrToStringUTF8(result)));
            // An equal text is stored only once.
            Assert.Equal(results[0], function.Invoke(0));
        }
        finally
        {
            function.Unhook(handler, HookMode.Pre);
        }
    }

    private sealed class ManyArgumentsFunction(string signature, int count) : BaseMemoryFunction(signature,
        DataType.DATA_TYPE_POINTER, Enumerable.Repeat(typeof(long).ToValidDataType(), count).ToArray())
    {
        public void Invoke(long[] arguments) => InvokeInternal<IntPtr>(false, arguments.Cast<object>().ToArray());
    }

    [Fact]
    public void MemoryHook_LaterHookWithMoreArguments_GetsAllArguments()
    {
        // The original function only returns a pointer, so a call that misses the hook does no harm.
        var signature = GameData.GetSignature("LegacyGameEventListener");
        // 27 is the largest count for a signature, and the last ones always use the stack.
        var arguments = Enumerable.Range(1, 27).Select(number => number * 0x100000001L).ToArray();
        var oneArgument = new MemoryFunctionWithReturn<int, IntPtr>(signature);
        var manyArguments = new ManyArgumentsFunction(signature, arguments.Length);
        long[] received = [];
        Func<DynamicHook, HookResult> first = _ => HookResult.Continue;
        Func<DynamicHook, HookResult> later = hook =>
        {
            received = arguments.Select((_, index) => hook.GetParam<long>(index)).ToArray();
            return HookResult.Stop;
        };

        try
        {
            oneArgument.Hook(first, HookMode.Pre);
            manyArguments.Hook(later, HookMode.Pre);
            manyArguments.Invoke(arguments);
        }
        finally
        {
            manyArguments.Unhook(later, HookMode.Pre);
            oneArgument.Unhook(first, HookMode.Pre);
        }

        Assert.Equal(arguments, received);
    }

    [Fact]
    public void MemoryFunction_SameSignatureDifferentArguments_CreatesSeparateFunctions()
    {
#pragma warning disable CS0618
        var twoFlags = VirtualFunctions.CBasePlayerController_SetPawnFunc;
#pragma warning restore CS0618
        var fourFlags = VirtualFunctions.CBasePlayerController_SetPawnFullFunc;
        var fourFlagsAgain =
            new MemoryFunctionVoid<CBasePlayerController, CBasePlayerPawn, bool, bool, bool, bool>(
                GameData.GetSignature("CBasePlayerController_SetPawn"));

        Assert.NotEqual(IntPtr.Zero, twoFlags.Handle);
        Assert.NotEqual(twoFlags.Handle, fourFlags.Handle);
        Assert.Equal(fourFlags.Handle, fourFlagsAgain.Handle);
    }

    // Aborts the server when the native library is older than this test.
    [Theory]
    [InlineData(null)]
    [InlineData("DE AD BE EF DE AD BE EF DE AD BE EF")]
    public void CreateVirtualFunctionBySignature_MissingSignature_Throws(string? signature)
    {
        var exception = Assert.Throws<NativeException>(() => NativeAPI.CreateVirtualFunctionBySignature(IntPtr.Zero,
            Addresses.ServerPath, signature!, 0, (int)DataType.DATA_TYPE_VOID, []));

        Assert.StartsWith("Could not find signature", exception.Message);
    }

    [Fact]
    public void CreateVirtualFunctionBySignature_TakeDamage_ReturnsTheSharedFunction()
    {
        var signature = GameData.GetSignature("CBaseEntity_TakeDamageOld");

        // Other argument types would give a separate function for any other signature.
        var first = NativeAPI.CreateVirtualFunctionBySignature(IntPtr.Zero, Addresses.ServerPath, signature, 0,
            (int)DataType.DATA_TYPE_VOID, []);
        var second = NativeAPI.CreateVirtualFunctionBySignature(IntPtr.Zero, Addresses.ServerPath, signature, 1,
            (int)DataType.DATA_TYPE_INT, [DataType.DATA_TYPE_POINTER]);

        Assert.NotEqual(IntPtr.Zero, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void CreateVirtualFunction_MoreTypesThanSlots_Throws()
    {
        const int type = (int)DataType.DATA_TYPE_INT;
        var server = Addresses.ServerPath;
        var signature = GameData.GetSignature("CCSNavArea_IsValidNavMesh");

        // An object, then its vtable with one function. Nothing calls this function.
        var memory = Marshal.AllocHGlobal(2 * IntPtr.Size);
        var vtable = memory + IntPtr.Size;

        try
        {
            Marshal.WriteIntPtr(memory, vtable);
            Marshal.WriteIntPtr(vtable, 0x1000);

            (int LargestCount, Func<int, object[], IntPtr> Create)[] natives =
            [
                (28, (count, types) => NativeAPI.CreateVirtualFunction(memory, 0, count, type, types)),
                (28, (count, types) => NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, count, type, types)),
                (27, (count, types) => NativeAPI.CreateVirtualFunctionBySignature(IntPtr.Zero, server, signature, count, type, types)),
                (27, (count, types) => NativeAPI.CreateVirtualFunctionBySymbol(server, "CCSGameRules", 0, count, type, types)),
            ];

            foreach (var (largestCount, create) in natives)
            {
                var types = Enumerable.Repeat((object)DataType.DATA_TYPE_INT, largestCount).ToArray();
                Assert.NotEqual(IntPtr.Zero, create(largestCount, types));

                // Without the types, only the native check can throw.
                var exception = Assert.Throws<NativeException>(() => create(largestCount + 1, []));
                Assert.StartsWith("Native argument index", exception.Message);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Fact]
    public void FindSignature_SameSignatureAgain_DoesNotScanAgain()
    {
        var signature = GameData.GetSignature("CCSNavArea_IsValidNavMesh");
        var address = NativeAPI.FindSignature(Addresses.ServerPath, signature);
        Assert.NotEqual(IntPtr.Zero, address);

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(address, NativeAPI.FindSignature(Addresses.ServerPath, signature));
        }

        stopwatch.Stop();

        // One scan takes about 40 ms, so 100 scans take about 4 s.
        Assert.True(stopwatch.ElapsedMilliseconds < 1000, $"100 searches took {stopwatch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void FindSignature_FunctionStartIsOverwritten_ReturnsTheSameAddress()
    {
        // Writes through /proc/self/mem, which Windows does not have.
        if (OperatingSystem.IsWindows()) return;

        var signature = GameData.GetSignature("CCSPlayerController_SwitchTeam");
        var address = NativeAPI.FindSignature(Addresses.ServerPath, signature);
        Assert.NotEqual(IntPtr.Zero, address);

        using var memory = File.OpenHandle("/proc/self/mem", FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        var original = Marshal.ReadByte(address);

        try
        {
            // Like a detour of another addon: only the copy from disk still matches.
            RandomAccess.Write(memory, [0xE9], address);
            Assert.Equal(0xE9, Marshal.ReadByte(address));

            // The extra wildcard avoids the cached address.
            Assert.Equal(address, NativeAPI.FindSignature(Addresses.ServerPath, signature + " ?"));
        }
        finally
        {
            RandomAccess.Write(memory, [original], address);
        }
    }

    [Fact]
    public void FindSignature_LastBytesOfTheCodeSegment_AreFound()
    {
        // Reads ELF headers and writes through /proc/self/mem, which Windows does not have.
        if (OperatingSystem.IsWindows()) return;

        // The first program header with the type PT_LOAD and the flag PF_X.
        var file = File.ReadAllBytes(Addresses.ServerPath);
        var header = (int)BitConverter.ToInt64(file, 32);
        while (BitConverter.ToInt32(file, header) != 1 || (BitConverter.ToInt32(file, header + 4) & 1) == 0) header += 56;

        var start = (int)(BitConverter.ToInt64(file, header + 8) + BitConverter.ToInt64(file, header + 32)) - 256;
        var bytes = file.AsSpan(start, 256).ToArray();
        Assert.Equal(start, file.AsSpan().IndexOf(bytes));

        // KHook does not parse a signature with a space at the end, so this scans the copy from disk.
        var address = NativeAPI.FindSignature(Addresses.ServerPath, Signature());
        Assert.NotEqual(IntPtr.Zero, address);
        var found = new byte[bytes.Length];
        Marshal.Copy(address, found, 0, found.Length);
        Assert.Equal(bytes, found);

        // With another padding byte between two functions, only the scan of the live memory finds it.
        var padding = bytes.AsSpan().IndexOf(new byte[] { 0xCC, 0xCC });
        Assert.NotEqual(-1, padding);
        bytes[padding] = 0xCD;

        using var memory = File.OpenHandle("/proc/self/mem", FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        try
        {
            RandomAccess.Write(memory, [0xCD], address + padding);
            Assert.Equal(address, NativeAPI.FindSignature(Addresses.ServerPath, Signature()));
        }
        finally
        {
            RandomAccess.Write(memory, [0xCC], address + padding);
        }

        string Signature() => string.Concat(bytes.Select(value => $"{value:X2} "));
    }

    [Fact]
    public void VirtualFunction_SameTypeDifferentVTables_CreatesSeparateFunctions()
    {
        // Two objects, then their vtables with one function each. Nothing calls these functions.
        var memory = Marshal.AllocHGlobal(4 * IntPtr.Size);
        var (firstObject, secondObject) = (memory, memory + IntPtr.Size);
        var (firstVTable, secondVTable) = (memory + 2 * IntPtr.Size, memory + 3 * IntPtr.Size);

        try
        {
            Marshal.WriteIntPtr(firstObject, firstVTable);
            Marshal.WriteIntPtr(secondObject, secondVTable);
            Marshal.WriteIntPtr(firstVTable, 0x1000);
            Marshal.WriteIntPtr(secondVTable, 0x2000);

            AssertSeparate(
                new VirtualFunctionVoid<CBaseEntity>(firstObject, 0),
                new VirtualFunctionVoid<CBaseEntity>(secondObject, 0),
                new VirtualFunctionVoid<CBaseEntity>(firstObject, 0));
            AssertSeparate(
                new VTable(firstVTable).GetFunctionWithReturn<CBaseEntity, int>(0),
                new VTable(secondVTable).GetFunctionWithReturn<CBaseEntity, int>(0),
                new VTable(firstVTable).GetFunctionWithReturn<CBaseEntity, int>(0));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }

        static void AssertSeparate(NativeObject first, NativeObject second, NativeObject firstAgain)
        {
            Assert.NotEqual(IntPtr.Zero, first.Handle);
            Assert.NotEqual(IntPtr.Zero, second.Handle);
            Assert.NotEqual(first.Handle, second.Handle);
            Assert.Equal(first.Handle, firstAgain.Handle);
        }
    }

    [Fact]
    public void VirtualFunction_SameSymbolDifferentBinary_IsNotShared()
    {
        var server = new VirtualFunctionVoid<IntPtr>("CCSGameRules", Addresses.ServerPath, 0);
        var engine = new VirtualFunctionVoid<IntPtr>("CCSGameRules", Addresses.EnginePath, 0);

        Assert.NotEqual(IntPtr.Zero, server.Handle);
        Assert.Equal(IntPtr.Zero, engine.Handle);
    }

    // Can crash the server when the native library is older than this test.
    [Fact]
    public void FindVirtualTable_ClassWithoutVTable_ReturnsZero()
    {
        // The class names come from the Linux library.
        if (OperatingSystem.IsWindows()) return;

        var path = Path.Join(Path.GetDirectoryName(Addresses.EnginePath), "libfilesystem_stdio.so");

        Assert.NotEqual(IntPtr.Zero, NativeAPI.FindVirtualTable(path, "CFileSystem_Stdio"));
        Assert.Equal(IntPtr.Zero, NativeAPI.FindVirtualTable(path, "IMemoryMappedFile"));
    }

    [Fact]
    public void VTable_WithBinaryPath_FindsTable()
    {
        var vtable = new VTable("CCSGameRules");
        var vtableWithBinaryPath = new VTable("CCSGameRules", Addresses.ServerPath);

        Assert.NotEqual(IntPtr.Zero, vtable.Handle);
        Assert.Equal(vtable.Handle, vtableWithBinaryPath.Handle);
    }

    // Aborts the server when the native library is older than this test.
    [Fact]
    public void VirtualFunction_InvalidObjectOrOffset_ThrowsInsteadOfCrashing()
    {
        // An object, then its vtable with one empty entry.
        var memory = Marshal.AllocHGlobal(2 * IntPtr.Size);

        try
        {
            Marshal.WriteIntPtr(memory, memory + IntPtr.Size);
            Marshal.WriteIntPtr(memory, IntPtr.Size, IntPtr.Zero);

            Assert.Throws<NativeException>(() => VirtualFunction.CreateVoid<IntPtr>(IntPtr.Zero, 0));
            Assert.Throws<NativeException>(() => VirtualFunction.CreateVoid<IntPtr>(memory, 0));
            Assert.Throws<NativeException>(() => VirtualFunction.CreateVoid<IntPtr>(memory, -1));

            Assert.Equal(IntPtr.Zero, new VirtualFunctionVoid<IntPtr>(IntPtr.Zero, 0).Handle);
            Assert.Equal(IntPtr.Zero, new VTable(memory + IntPtr.Size).GetFunctionVoid<IntPtr>(-1).Handle);
            Assert.Equal(IntPtr.Zero, new VirtualFunctionVoid<IntPtr>("CCSGameRules", -1).Handle);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static int _targetCalls;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReturnSecondArgument(int first, int second)
    {
        _targetCalls++;
        return second;
    }

    [Theory]
    [InlineData(DataType.DATA_TYPE_VARIANT, DataType.DATA_TYPE_INT)]
    [InlineData(DataType.DATA_TYPE_VOID, DataType.DATA_TYPE_INT)]
    [InlineData(DataType.DATA_TYPE_INT, DataType.DATA_TYPE_VARIANT)]
    public unsafe void ExecuteVirtualFunction_UnsupportedType_ThrowsWithoutCallingTheFunction(DataType firstArgument, DataType returnType)
    {
        delegate* unmanaged[Cdecl]<int, int, int> target = &ReturnSecondArgument;
        var vtable = (IntPtr)(&target);
        var supported = NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, 2, (int)DataType.DATA_TYPE_INT,
            [DataType.DATA_TYPE_INT, DataType.DATA_TYPE_INT]);
        var unsupported = NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, 2, (int)returnType,
            [firstArgument, DataType.DATA_TYPE_INT]);
        _targetCalls = 0;

        Assert.Equal(2, NativeAPI.ExecuteVirtualFunction<int>(supported, false, [1, 2]));
        Assert.Equal(1, _targetCalls);

        var exception = Assert.Throws<NativeException>(() => NativeAPI.ExecuteVirtualFunction<int>(unsupported, false, [1, 2]));
        Assert.StartsWith("Unsupported", exception.Message);
        Assert.Equal(1, _targetCalls);
    }

    [Fact]
    public unsafe void ExecuteVirtualFunction_MoreArgumentsThanSlots_ThrowsWithoutCallingTheFunction()
    {
        delegate* unmanaged[Cdecl]<int, int, int> target = &ReturnSecondArgument;
        var types = Enumerable.Repeat((object)DataType.DATA_TYPE_INT, 28).ToArray();
        var function = NativeAPI.CreateVirtualFunctionFromVTable((IntPtr)(&target), 0, types.Length, (int)DataType.DATA_TYPE_INT, types);
        _targetCalls = 0;

        Assert.Equal(2, NativeAPI.ExecuteVirtualFunction<int>(function, false, Arguments(30)));
        Assert.Throws<NativeException>(() => NativeAPI.ExecuteVirtualFunction<int>(function, false, Arguments(31)));
        Assert.Equal(1, _targetCalls);
        Assert.Equal(2, NativeAPI.ExecuteVirtualFunction<int>(function, false, Arguments(30)));

        static object[] Arguments(int count) => Enumerable.Range(1, count).Cast<object>().ToArray();
    }

    private static IntPtr _nestedFunction;
    private static Exception? _nestedFailure;

    // Every value depends on the depth. Some integers do not fit into registers, so they use the stack.
    private static object[] NestedArguments(int depth) =>
    [
        depth, depth + 0.25, depth * 100 + 12, depth * 100 + 13, depth * 100 + 14, depth * 100 + 15,
        depth * 100 + 16, depth * 100 + 17, depth * 100 + 18, depth + 0.5f
    ];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int CallItselfThenCheckArguments(int depth, double second, int third, int fourth, int fifth, int sixth,
        int seventh, int eighth, int ninth, float tenth)
    {
        // An exception that leaves this method ends the server process.
        try
        {
            _targetCalls++;
            if (depth > 0)
            {
                Assert.Equal(1000 + depth - 1,
                    NativeAPI.ExecuteVirtualFunction<int>(_nestedFunction, false, NestedArguments(depth - 1)));
            }

            object[] received = [depth, second, third, fourth, fifth, sixth, seventh, eighth, ninth, tenth];
            Assert.Equal(NestedArguments(depth), received);
        }
        catch (Exception exception)
        {
            _nestedFailure ??= exception;
        }

        return 1000 + depth;
    }

    [Fact]
    public unsafe void ExecuteVirtualFunction_NestedCalls_KeepTheirOwnArguments()
    {
        delegate* unmanaged[Cdecl]<int, double, int, int, int, int, int, int, int, float, int> target = &CallItselfThenCheckArguments;
        var types = NestedArguments(0).Select(argument => (object)argument.GetType().ToValidDataType()).ToArray();
        _nestedFunction = NativeAPI.CreateVirtualFunctionFromVTable((IntPtr)(&target), 0, types.Length,
            (int)DataType.DATA_TYPE_INT, types);
        _nestedFailure = null;
        _targetCalls = 0;

        var result = NativeAPI.ExecuteVirtualFunction<int>(_nestedFunction, false, NestedArguments(3));

        Assert.Null(_nestedFailure);
        Assert.Equal(1003, result);
        Assert.Equal(4, _targetCalls);
    }

    [Fact]
    public unsafe void ExecuteVirtualFunction_AfterAFailedCall_GetsItsOwnArguments()
    {
        delegate* unmanaged[Cdecl]<int, int, int> target = &ReturnSecondArgument;
        var vtable = (IntPtr)(&target);
        var supported = NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, 2, (int)DataType.DATA_TYPE_INT,
            [DataType.DATA_TYPE_INT, DataType.DATA_TYPE_INT]);
        // The unsupported type comes second, so the first argument is already bound when the call fails.
        var unsupported = NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, 2, (int)DataType.DATA_TYPE_INT,
            [DataType.DATA_TYPE_INT, DataType.DATA_TYPE_VARIANT]);

        Assert.Throws<NativeException>(() => NativeAPI.ExecuteVirtualFunction<int>(unsupported, false, [1, 2]));
        Assert.Equal(4, NativeAPI.ExecuteVirtualFunction<int>(supported, false, [3, 4]));
    }

    private static object[] _receivedArguments = [];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long StoreArgumentsAndReturnTheEighth(long first, ulong second, double third, long fourth, ulong fifth,
        long sixth, ulong seventh, long eighth, ulong ninth)
    {
        _receivedArguments = [first, second, third, fourth, fifth, sixth, seventh, eighth, ninth];
        return eighth;
    }

    [Fact]
    public unsafe void ExecuteVirtualFunction_64BitValues_KeepAllBits()
    {
        delegate* unmanaged[Cdecl]<long, ulong, double, long, ulong, long, ulong, long, ulong, long> target = &StoreArgumentsAndReturnTheEighth;
        var vtable = (IntPtr)(&target);
        // The last integers do not fit into registers, so they use the stack.
        object[] arguments =
        [
            long.MinValue + 1, ulong.MaxValue - 1, 0.25, 0x1122334455667788L, 0x8877665544332211UL, 5000000000L,
            0xAABBCCDD00112233UL, -5000000000L, 0x8000000000000001UL
        ];
        var types = arguments.Select(argument => (object)argument.GetType().ToValidDataType()).ToArray();
        var signed = NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, types.Length, (int)typeof(long).ToValidDataType(), types);
        var unsigned = NativeAPI.CreateVirtualFunctionFromVTable(vtable, 0, types.Length, (int)typeof(ulong).ToValidDataType(), types);

        _receivedArguments = [];
        Assert.Equal(-5000000000L, NativeAPI.ExecuteVirtualFunction<long>(signed, false, arguments));
        Assert.Equal(arguments, _receivedArguments);

        _receivedArguments = [];
        Assert.Equal(unchecked((ulong)-5000000000L), NativeAPI.ExecuteVirtualFunction<ulong>(unsigned, false, arguments));
        Assert.Equal(arguments, _receivedArguments);
    }

    [DllImport("libc")]
    private static extern IntPtr mmap(IntPtr address, nuint length, int protection, int flags, int file, nint offset);

    [DllImport("kernel32")]
    private static extern IntPtr VirtualAlloc(IntPtr address, nuint size, uint type, uint protection);

    // A vtable with one native function that KHook can patch. It only jumps to the target. Never freed, because KHook keeps its address.
    private static unsafe VTable CreateHookableVTable(void* target)
    {
        var page = OperatingSystem.IsWindows() ? VirtualAlloc(0, 4096, 0x3000, 0x40) : mmap(0, 4096, 7, 0x22, -1, 0);
        Assert.True(page != 0 && page != -1, "No executable memory");

        var code = new Span<byte>((void*)(page + 16), 32);
        code[..16].Fill(0x90); // nop, room for the detour
        ((byte[])[0x48, 0xB8]).CopyTo(code[16..]); // mov rax, target
        BitConverter.TryWriteBytes(code[18..], (long)target);
        ((byte[])[0xFF, 0xE0]).CopyTo(code[26..]); // jmp rax
        Marshal.WriteIntPtr(page, page + 16);
        return new VTable(page);
    }

    private static T CountCall<T>(T result)
    {
        _targetCalls++;
        return result;
    }

    private const long OriginalLong = 0x1122334455667788;
    private static readonly IntPtr OriginalText = Marshal.StringToCoTaskMemUTF8("original");

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ReturnBool(int _) => CountCall((byte)0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReturnInt(int _) => CountCall(-7);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long ReturnLong(int _) => CountCall(OriginalLong);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static float ReturnFloat(int _) => CountCall(0.1f);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static double ReturnDouble(int _) => CountCall(0.1);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static IntPtr ReturnText(int _) => CountCall(OriginalText);

    [Theory]
    [InlineData(HookMode.Pre, HookResult.Continue)]
    [InlineData(HookMode.Pre, HookResult.Handled)]
    [InlineData(HookMode.Post, HookResult.Continue)]
    public unsafe void MemoryHook_SetReturn_ReplacesTheResult(HookMode mode, HookResult hookResult)
    {
        Check((delegate* unmanaged[Cdecl]<int, byte>)&ReturnBool, false, true);
        Check((delegate* unmanaged[Cdecl]<int, int>)&ReturnInt, -7, int.MinValue + 1);
        Check((delegate* unmanaged[Cdecl]<int, long>)&ReturnLong, OriginalLong, long.MinValue + 1);
        Check((delegate* unmanaged[Cdecl]<int, float>)&ReturnFloat, 0.1f, -0.3f);
        Check((delegate* unmanaged[Cdecl]<int, double>)&ReturnDouble, 0.1, -0.3);
        Check((delegate* unmanaged[Cdecl]<int, IntPtr>)&ReturnText, OriginalText, unchecked((IntPtr)0x8877665544332211));
        Check((delegate* unmanaged[Cdecl]<int, IntPtr>)&ReturnText, "original", "replaced");
        Check((delegate* unmanaged[Cdecl]<int, IntPtr>)&ReturnText, "original", null);

        void Check<T>(void* target, T original, T replacement)
        {
            var function = CreateHookableVTable(target).GetFunctionWithReturn<int, T>(0);
            List<T> seen = [];
            Func<DynamicHook, HookResult> handler = hook =>
            {
                seen.Add(hook.GetReturn<T>());
                hook.SetReturn(replacement);
                seen.Add(hook.GetReturn<T>());
                return hookResult;
            };
            _targetCalls = 0;
            T result;

            try
            {
                function.Hook(handler, mode);
                result = function.Invoke(0);
            }
            finally
            {
                function.Unhook(handler, mode);
            }

            // Only a post hook sees the result of the original function.
            Assert.Equal([mode == HookMode.Post ? original : default!, replacement], seen);
            Assert.Equal(replacement, result);
            Assert.Equal(hookResult == HookResult.Continue ? 1 : 0, _targetCalls);
        }
    }

    [Theory]
    [InlineData(HookResult.Continue, "first later post", 1)]
    [InlineData(HookResult.Handled, "first later", 0)]
    [InlineData(HookResult.Stop, "first", 0)]
    public unsafe void MemoryHook_PreHookResult_DecidesWhatStillRuns(HookResult result, string expectedHandlers, int expectedTargetCalls)
    {
        var function = CreateHookableVTable((delegate* unmanaged[Cdecl]<int, int>)&ReturnInt).GetFunctionWithReturn<int, int>(0);
        List<string> handlers = [];
        var first = Handler("first", result);
        // Continue must not undo the result of the first handler.
        var later = Handler("later", HookResult.Continue);
        var post = Handler("post", HookResult.Continue);
        _targetCalls = 0;

        try
        {
            function.Hook(first, HookMode.Pre);
            function.Hook(later, HookMode.Pre);
            function.Hook(post, HookMode.Post);
            function.Invoke(0);
        }
        finally
        {
            function.Unhook(first, HookMode.Pre);
            function.Unhook(later, HookMode.Pre);
            function.Unhook(post, HookMode.Post);
        }

        Assert.Equal(expectedHandlers, string.Join(' ', handlers));
        Assert.Equal(expectedTargetCalls, _targetCalls);

        Func<DynamicHook, HookResult> Handler(string name, HookResult handlerResult) => _ =>
        {
            handlers.Add(name);
            return handlerResult;
        };
    }

    [Theory]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    [InlineData(false, false, 1)]
    public unsafe void MemoryHook_SetReturnInPreHook_OnlyPostSetReturnReplacesIt(bool postSetsReturn, bool preSetsParam, int expected)
    {
        var function = CreateHookableVTable((delegate* unmanaged[Cdecl]<int, int>)&ReturnInt).GetFunctionWithReturn<int, int>(0);
        int? seen = null;
        Func<DynamicHook, HookResult> pre = hook =>
        {
            hook.SetReturn(1);
            if (preSetsParam) hook.SetParam(0, 5); // takes the recall path of KHook
            return HookResult.Continue;
        };
        Func<DynamicHook, HookResult> post = hook =>
        {
            seen = hook.GetReturn<int>();
            if (postSetsReturn) hook.SetReturn(2);
            return HookResult.Continue;
        };
        _targetCalls = 0;
        int result;

        try
        {
            function.Hook(pre, HookMode.Pre);
            function.Hook(post, HookMode.Post);
            result = function.Invoke(0);
        }
        finally
        {
            function.Unhook(pre, HookMode.Pre);
            function.Unhook(post, HookMode.Post);
        }

        Assert.Equal(1, seen);
        Assert.Equal(expected, result);
        Assert.Equal(1, _targetCalls);
    }

    // Functions with different types on one address are separate hooks. Post hooks run oldest first, pre hooks newest first.
    [Theory]
    [InlineData(HookMode.Post, HookResult.Continue, "first:-7 later:1")]
    [InlineData(HookMode.Post, HookResult.Handled, "first:-7 later:1")]
    [InlineData(HookMode.Post, HookResult.Stop, "first:-7 later:1")]
    [InlineData(HookMode.Pre, HookResult.Continue, "later:0 first:0")]
    public unsafe void MemoryHook_TwoFunctionsOnOneAddress_SetReturnOfTheLaterOneWins(HookMode mode, HookResult firstResult,
        string expectedHandlers)
    {
        var vtable = CreateHookableVTable((delegate* unmanaged[Cdecl]<int, int>)&ReturnInt);
        var first = vtable.GetFunctionWithReturn<uint, int>(0);
        var later = vtable.GetFunctionWithReturn<int, int>(0);
        List<string> handlers = [];
        var firstHandler = Handler("first", 1, firstResult);
        var laterHandler = Handler("later", 2, HookResult.Continue);
        _targetCalls = 0;
        int result;

        try
        {
            first.Hook(firstHandler, mode);
            later.Hook(laterHandler, mode);
            result = later.Invoke(0);
        }
        finally
        {
            first.Unhook(firstHandler, mode);
            later.Unhook(laterHandler, mode);
        }

        Assert.Equal(expectedHandlers, string.Join(' ', handlers));
        Assert.Equal(2, result);
        Assert.Equal(1, _targetCalls);

        Func<DynamicHook, HookResult> Handler(string name, int value, HookResult handlerResult) => hook =>
        {
            handlers.Add($"{name}:{hook.GetReturn<int>()}");
            hook.SetReturn(value);
            return handlerResult;
        };
    }

    [Fact]
    public unsafe void MemoryHook_BoolAndLongFunctionOnOneAddress_KeepsAllBytesOfTheLong()
    {
        var vtable = CreateHookableVTable((delegate* unmanaged[Cdecl]<int, long>)&ReturnLong);
        var small = vtable.GetFunctionWithReturn<int, bool>(0);
        var large = vtable.GetFunctionWithReturn<int, long>(0);
        long? seen = null;
        Func<DynamicHook, HookResult> smallHandler = hook =>
        {
            hook.SetReturn(true);
            return HookResult.Continue;
        };
        Func<DynamicHook, HookResult> largeHandler = hook =>
        {
            seen = hook.GetReturn<long>();
            hook.SetReturn(long.MinValue + 1);
            return HookResult.Continue;
        };
        long result;

        try
        {
            small.Hook(smallHandler, HookMode.Post);
            large.Hook(largeHandler, HookMode.Post);
            result = large.Invoke(0);
        }
        finally
        {
            small.Unhook(smallHandler, HookMode.Post);
            large.Unhook(largeHandler, HookMode.Post);
        }

        Assert.Equal(1, seen);
        Assert.Equal(long.MinValue + 1, result);
    }

    // A void function has no value to store, so its post hook must not change the result of the other function.
    [Theory]
    [InlineData(HookMode.Post, -7)]
    [InlineData(HookMode.Pre, 0)]
    public unsafe void MemoryHook_HandledInPostHookOfVoidFunction_KeepsSetReturnOfOtherFunction(HookMode mode, int expectedSeen)
    {
        var vtable = CreateHookableVTable((delegate* unmanaged[Cdecl]<int, int>)&ReturnInt);
        var voidFunction = vtable.GetFunctionVoid<int>(0);
        var function = vtable.GetFunctionWithReturn<int, int>(0);
        var voidCalls = 0;
        int? seen = null;
        Func<DynamicHook, HookResult> voidHandler = _ =>
        {
            voidCalls++;
            return HookResult.Handled;
        };
        Func<DynamicHook, HookResult> handler = hook =>
        {
            seen = hook.GetReturn<int>();
            hook.SetReturn(2);
            return HookResult.Continue;
        };
        int result;

        try
        {
            voidFunction.Hook(voidHandler, HookMode.Post);
            function.Hook(handler, mode);
            result = function.Invoke(0);
        }
        finally
        {
            voidFunction.Unhook(voidHandler, HookMode.Post);
            function.Unhook(handler, mode);
        }

        Assert.Equal(1, voidCalls);
        Assert.Equal(expectedSeen, seen);
        Assert.Equal(2, result);
    }

    // The last float and the last double use the stack, also on Linux, where 8 of them fit into registers.
    private static object[] MixedArguments(int offset) =>
    [
        offset + 1, offset + 0.1f, offset + 0.2, offset + 0.3f, offset + 0.4, offset + 0.5f, offset + 0.6,
        offset + 0.7f, offset + 0.8, offset + 0.9f, offset + 1.1, offset + 2
    ];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static double StoreMixedArgumentsAndReturnTheLastDouble(int a, float b, double c, float d, double e, float f, double g,
        float h, double i, float j, double k, int l)
    {
        _receivedArguments = [a, b, c, d, e, f, g, h, i, j, k, l];
        return k;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void MemoryHook_FloatAndDoubleArguments_KeepTheirValues(bool change)
    {
        delegate* unmanaged[Cdecl]<int, float, double, float, double, float, double, float, double, float, double, int, double> target =
            &StoreMixedArgumentsAndReturnTheLastDouble;
        var arguments = MixedArguments(0);
        var expected = MixedArguments(change ? 100 : 0);
        var types = arguments.Select(argument => (object)argument.GetType().ToValidDataType()).ToArray();
        var function = NativeAPI.CreateVirtualFunctionFromVTable(CreateHookableVTable(target).Handle, 0, types.Length,
            (int)DataType.DATA_TYPE_DOUBLE, types);
        object[] preArguments = [], postArguments = [];
        Func<DynamicHook, HookResult> pre = hook =>
        {
            preArguments = Read(hook);
            for (var i = 0; change && i < expected.Length; i++)
            {
                if (expected[i] is float single) hook.SetParam(i, single);
                else if (expected[i] is double number) hook.SetParam(i, number);
                else hook.SetParam(i, (int)expected[i]);
            }

            return HookResult.Continue;
        };
        Func<DynamicHook, HookResult> post = hook =>
        {
            postArguments = Read(hook);
            return HookResult.Continue;
        };
        _receivedArguments = [];
        double result;

        try
        {
            NativeAPI.HookFunction(function, pre, false);
            NativeAPI.HookFunction(function, post, true);
            result = NativeAPI.ExecuteVirtualFunction<double>(function, false, arguments);
        }
        finally
        {
            NativeAPI.UnhookFunction(function, pre, false);
            NativeAPI.UnhookFunction(function, post, true);
        }

        Assert.Equal(arguments, preArguments);
        Assert.Equal(expected, _receivedArguments);
        Assert.Equal(expected, postArguments);
        Assert.Equal(expected[10], result);

        object[] Read(DynamicHook hook) => arguments.Select((argument, index) => argument switch
        {
            float => hook.GetParam<float>(index),
            double => hook.GetParam<double>(index),
            _ => (object)hook.GetParam<int>(index)
        }).ToArray();
    }

    [Fact]
    public async Task MemoryHook_PluginDispose_RemovesTheHooksAndReleasesTheHandlers()
    {
        await WaitOneFrame();

        var preCalls = 0;
        var postCalls = 0;
        var plugin = new HookOwner();
        var pre = HookTracked(() => { preCalls++; }, HookMode.Pre);
        var post = HookTracked(() => { postCalls++; }, HookMode.Post);

        try
        {
            await WaitUntilAsync(() => preCalls > 0 && postCalls > 0, "both hooks to fire");

            plugin.Dispose();
            var (preCallsAtDispose, postCallsAtDispose) = (preCalls, postCalls);
            ForceGc();
            Assert.False(pre.IsAlive || post.IsAlive, "The handlers must not outlive the plugin");

            await WaitOneFrame();
            await WaitOneFrame();
            Assert.Equal((preCallsAtDispose, postCallsAtDispose), (preCalls, postCalls));
        }
        finally
        {
            UnhookTracked(pre, HookMode.Pre);
            UnhookTracked(post, HookMode.Post);
            plugin.Dispose();
        }
    }

    [Fact]
    public async Task MemoryHook_PluginDispose_KeepsTheHandlerOfAnotherLoadContext()
    {
        await WaitOneFrame();

        var calls = 0;
        Func<DynamicHook, HookResult> inner = _ =>
        {
            calls++;
            return HookResult.Continue;
        };
        // The method of this delegate is Func.Invoke, which belongs to the default load context.
        var handler = new Func<DynamicHook, HookResult>(inner.Invoke);
        Assert.NotSame(AssemblyLoadContext.GetLoadContext(typeof(HookOwner).Assembly),
            AssemblyLoadContext.GetLoadContext(handler.Method.Module.Assembly));

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, HookMode.Pre);
            new HookOwner().Dispose();
            ForceGc();

            await WaitUntilAsync(() => calls > 0, "the hook of another plugin to fire");
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Pre);
        }
    }

    [Fact]
    public async Task MemoryHook_Unhook_ReleasesTheHandler()
    {
        await WaitOneFrame();

        var calls = 0;
        var handler = HookTracked(() => { calls++; }, HookMode.Pre);

        try
        {
            await WaitUntilAsync(() => calls > 0, "the hook to fire");
        }
        finally
        {
            UnhookTracked(handler, HookMode.Pre);
        }

        ForceGc();
        Assert.False(handler.IsAlive, "The handler must not outlive its hook");
    }

    [Fact]
    public async Task MemoryHook_OneHandlerForPreAndPost_KeepsPostAfterPreIsRemoved()
    {
        await WaitOneFrame();

        var calls = 0;
        Func<DynamicHook, HookResult> handler = _ =>
        {
            calls++;
            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, HookMode.Post);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Pre);
            ForceGc();

            await WaitUntilAsync(() => calls > 0, "the post hook to fire");
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, HookMode.Post);
        }
    }

    // Not public, because the plugin loader takes the first exported IPlugin type.
    private sealed class HookOwner : BasePlugin
    {
        public override string ModuleName => "HookOwner";
        public override string ModuleVersion => "1.0.0";
    }

    // Not inlined, so that no local of the test keeps the handler alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference HookTracked(Action onCall, HookMode mode)
    {
        Func<DynamicHook, HookResult> handler = _ =>
        {
            onCall();
            return HookResult.Continue;
        };
        VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(handler, mode);
        return new WeakReference(handler);
    }

    // A collected handler has no hook left, because each hook keeps its handler alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UnhookTracked(WeakReference tracked, HookMode mode)
    {
        if (tracked.Target is Func<DynamicHook, HookResult> handler)
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(handler, mode);
        }
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // Can abort the server when the native library is older than this test.
    [Fact]
    public async Task HandlerRemovedDuringDispatch_IsNotCalled()
    {
        await WaitOneFrame();

        var removerCalls = 0;
        var removedCalls = 0;
        Func<DynamicHook, HookResult> removed = _ =>
        {
            removedCalls++;
            return HookResult.Continue;
        };
        Func<DynamicHook, HookResult> remover = _ =>
        {
            if (removerCalls++ == 0)
            {
                VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(removed, HookMode.Pre);
                ForceGc();
            }

            return HookResult.Continue;
        };

        try
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(remover, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Hook(removed, HookMode.Pre);

            await WaitUntilAsync(() => removerCalls > 0, "the first hook to fire");
            Assert.Equal(0, removedCalls);
        }
        finally
        {
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(remover, HookMode.Pre);
            VirtualFunctions.CCSPlayerPawnBase_PostThinkFunc.Unhook(removed, HookMode.Pre);
        }
    }
}