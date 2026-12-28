using System.Collections.Generic;

namespace CounterStrikeSharp.API.Core.Capabilities;

public sealed class PlayerCapability<T>
{
    public string Name { get; }
    internal static readonly Dictionary<string, List<Func<CCSPlayerController, T>>> Providers = new();

    public PlayerCapability(string name)
    {
        Name = name;
    }

    public T? Get(CCSPlayerController entity)
    {
        // The newest provider wins, because a reloaded plugin registers its provider again.
        if (Providers.TryGetValue(Name, out var providers) && providers.Count > 0)
        {
            return providers[^1](entity);
        }

        return default;
    }
}