using System.Collections.Generic;

namespace CounterStrikeSharp.API.Core.Capabilities;

public sealed class PluginCapability<T>
{
    public string Name { get; }
    internal static readonly Dictionary<string, List<Func<T>>> Providers = new();

    public PluginCapability(string name)
    {
        Name = name;
    }

    public T? Get()
    {
        // The newest provider wins, because a reloaded plugin registers its provider again.
        if (Providers.TryGetValue(Name, out var providers) && providers.Count > 0)
        {
            return providers[^1]();
        }

        return default;
    }
}