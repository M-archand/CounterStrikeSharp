using System.Collections.Generic;
using System.Runtime.Loader;

namespace CounterStrikeSharp.API.Core.Capabilities;

public static class Capabilities
{
    // The load context of each supplier, so that a plugin unload can find the providers of that plugin.
    private static readonly List<(AssemblyLoadContext? Context, Action Remove)> Registrations = new();

    public static void RegisterPluginCapability<T>(PluginCapability<T> capability, Func<T> supplier)
    {
        Register(PluginCapability<T>.Providers, capability.Name, supplier);
    }

    public static void RegisterPlayerCapability<T>(PlayerCapability<T> capability,
        Func<CCSPlayerController, T> supplier)
    {
        Register(PlayerCapability<T>.Providers, capability.Name, supplier);
    }

    /// <summary>Removes every provider whose supplier was loaded by <paramref name="context"/>.</summary>
    internal static void RemoveProviders(AssemblyLoadContext? context)
    {
        Registrations.RemoveAll(registration =>
        {
            if (registration.Context != context) return false;
            registration.Remove();
            return true;
        });
    }

    private static void Register<TSupplier>(Dictionary<string, List<TSupplier>> providers, string name, TSupplier supplier)
        where TSupplier : Delegate
    {
        var context = AssemblyLoadContext.GetLoadContext(supplier.Method.Module.Assembly);
        if (!providers.TryGetValue(name, out var suppliers)) providers.Add(name, suppliers = new());

        suppliers.Add(supplier);
        Registrations.Add((context, () => suppliers.Remove(supplier)));
    }
}