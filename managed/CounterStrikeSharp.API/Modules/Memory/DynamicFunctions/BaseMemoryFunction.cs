using System.Runtime.Loader;

namespace CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;

public abstract class BaseMemoryFunction : NativeObject
{
    private static Dictionary<string, IntPtr> _createdFunctions = new();

    internal static Dictionary<string, IntPtr> _createdOffsetFunctions = new();

    // Active hooks, so that a plugin unload can find the hooks of that plugin.
    private static readonly HashSet<(IntPtr Function, Func<DynamicHook, HookResult> Handler, bool Post)> Hooks = new();

    internal static string FunctionCacheKey(string function, DataType returnType, IEnumerable<DataType> argumentTypes)
    {
        return $"{function}:{returnType}:{string.Join(",", argumentTypes)}";
    }

    private static IntPtr CreateValveFunctionBySignature(string signature, DataType returnType,
        DataType[] argumentTypes)
    {
        var cacheKey = FunctionCacheKey($"{Addresses.ServerPath}:{signature}", returnType, argumentTypes);
        if (!_createdFunctions.TryGetValue(cacheKey, out var function))
        {
            try
            {
                function = NativeAPI.CreateVirtualFunctionBySignature(IntPtr.Zero, Addresses.ServerPath, signature,
                    argumentTypes.Length, (int)returnType, argumentTypes.Cast<object>().ToArray());
                _createdFunctions[cacheKey] = function;
            }
            catch (Exception)
            {
            }
        }

        return function;
    }

    private static IntPtr CreateValveFunctionBySignature(string signature, string binarypath, DataType returnType,
        DataType[] argumentTypes)
    {
        var cacheKey = FunctionCacheKey($"{binarypath}:{signature}", returnType, argumentTypes);
        if (!_createdFunctions.TryGetValue(cacheKey, out var function))
        {
            try
            {
                function = NativeAPI.CreateVirtualFunctionBySignature(IntPtr.Zero, binarypath, signature,
                    argumentTypes.Length, (int)returnType, argumentTypes.Cast<object>().ToArray());
                _createdFunctions[cacheKey] = function;
            }
            catch (Exception)
            {
            }
        }

        return function;
    }

    private static IntPtr CreateValveFunctionByOffset(string symbolName, int offset, DataType returnType,
        DataType[] argumentTypes, Func<nint> nativeCaller)
    {
        string constructKey = FunctionCacheKey($"{symbolName}_{offset}", returnType, argumentTypes);

        if (!_createdOffsetFunctions.TryGetValue(constructKey, out var function))
        {
            try
            {
                function = nativeCaller();
                _createdOffsetFunctions[constructKey] = function;
            }
            catch (Exception)
            {
            }
        }

        return function;
    }

    private static IntPtr CreateValveFunctionByOffset(IntPtr objectPtr, string symbolName, int offset, DataType returnType,
        DataType[] argumentTypes)
    {
        return CreateValveFunctionByOffset(symbolName, offset, returnType, argumentTypes, () =>
        {
            return NativeAPI.CreateVirtualFunction(objectPtr, offset, argumentTypes.Length,
                (int)returnType, argumentTypes.Cast<object>().ToArray());
        });
    }

    private static IntPtr CreateValveFunctionBySymbol(string symbolName, string binaryPath, int offset, DataType returnType,
        DataType[] argumentTypes)
    {
        return CreateValveFunctionByOffset(symbolName, offset, returnType, argumentTypes, () =>
        {
            return NativeAPI.CreateVirtualFunctionBySymbol(binaryPath, symbolName, offset, argumentTypes.Length,
                (int)returnType, argumentTypes.Cast<object>().ToArray());
        });
    }

    private static IntPtr CreateValveFunctionFromVTable(string symbolName, IntPtr vtable, int offset, DataType returnType,
        DataType[] argumentTypes)
    {
        return CreateValveFunctionByOffset(symbolName, offset, returnType, argumentTypes, () =>
        {
            return NativeAPI.CreateVirtualFunctionFromVTable(vtable, offset, argumentTypes.Length,
                (int)returnType, argumentTypes.Cast<object>().ToArray());
        });
    }

    public BaseMemoryFunction(string signature, DataType returnType, DataType[] parameters) : base(
        CreateValveFunctionBySignature(signature, returnType, parameters))
    {
    }

    public BaseMemoryFunction(string signature, string binarypath, DataType returnType, DataType[] parameters) : base(
        CreateValveFunctionBySignature(signature, binarypath, returnType, parameters))
    {
    }

    /// <summary>
    /// <b>WARNING:</b> this is only supposed to be used with <see cref="VirtualFunctionVoid{TArg1}"/> and <see cref="VirtualFunctionWithReturn{TArg1, TResult}"/> variants.
    /// </summary>
    internal BaseMemoryFunction(IntPtr objectPtr, string symbolName, int offset, DataType returnType, DataType[] parameters) : base(
        CreateValveFunctionByOffset(objectPtr, symbolName, offset, returnType, parameters))
    {
    }

    /// <summary>
    /// <b>WARNING:</b> this is only supposed to be used with <see cref="VirtualFunctionVoid{TArg1}"/> and <see cref="VirtualFunctionWithReturn{TArg1, TResult}"/> variants.
    /// </summary>
    internal BaseMemoryFunction(string symbolName, string binaryPath, int offset, DataType returnType, DataType[] parameters) : base(
        CreateValveFunctionBySymbol(symbolName, binaryPath, offset, returnType, parameters))
    {
    }

    /// <summary>
    /// <b>WARNING:</b> this is only supposed to be used with <see cref="VirtualFunctionVoid{TArg1}"/> and <see cref="VirtualFunctionWithReturn{TArg1, TResult}"/> variants.
    /// </summary>
    internal BaseMemoryFunction(string symbolName, int offset, DataType returnType, DataType[] parameters) : base(
        CreateValveFunctionBySymbol(symbolName, Addresses.ServerPath, offset, returnType, parameters))
    {
    }

    /// <summary>
    /// <b>WARNING:</b> this is only supposed to be used with <see cref="VirtualFunctionVoid{TArg1}"/> and <see cref="VirtualFunctionWithReturn{TArg1, TResult}"/> variants.
    /// </summary>
    internal BaseMemoryFunction(string symbolName, IntPtr vtable, int offset, DataType returnType, DataType[] parameters) : base(
        CreateValveFunctionFromVTable(symbolName, vtable, offset, returnType, parameters))
    {
    }

    public void Hook(Func<DynamicHook, HookResult> handler, HookMode mode)
    {
        var post = mode == HookMode.Post;
        NativeAPI.HookFunction(Handle, handler, post);
        Hooks.Add((Handle, handler, post));
    }

    public void Unhook(Func<DynamicHook, HookResult> handler, HookMode mode)
    {
        RemoveHook(Handle, handler, mode == HookMode.Post);
    }

    /// <summary>Removes every hook whose handler was loaded by <paramref name="context"/>.</summary>
    internal static void UnhookAll(AssemblyLoadContext? context)
    {
        foreach (var (function, handler, post) in Hooks.ToArray())
        {
            if (AssemblyLoadContext.GetLoadContext(handler.Method.Module.Assembly) != context) continue;
            CallbackRegistry.RunIsolated(() => RemoveHook(function, handler, post));
        }
    }

    private static void RemoveHook(IntPtr function, Func<DynamicHook, HookResult> handler, bool post)
    {
        NativeAPI.UnhookFunction(function, handler, post);

        // Equal handlers share one reference, so only the last hook releases it.
        if (Hooks.Remove((function, handler, post)) && Hooks.All(hook => hook.Handler != handler))
        {
            FunctionReference.Remove(FunctionReference.Create(handler).Identifier);
        }
    }

    protected T InvokeInternal<T>(bool bypass, params object[] args)
    {
        return NativeAPI.ExecuteVirtualFunction<T>(Handle, bypass, args);
    }

    protected void InvokeInternalVoid(bool bypass, params object[] args)
    {
        NativeAPI.ExecuteVirtualFunction<object>(Handle, bypass, args);
    }
}