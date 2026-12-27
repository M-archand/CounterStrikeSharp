/*
 *  This file is part of CounterStrikeSharp.
 *  CounterStrikeSharp is free software: you can redistribute it and/or modify
 *  it under the terms of the GNU General Public License as published by
 *  the Free Software Foundation, either version 3 of the License, or
 *  (at your option) any later version.
 *
 *  CounterStrikeSharp is distributed in the hope that it will be useful,
 *  but WITHOUT ANY WARRANTY; without even the implied warranty of
 *  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 *  GNU General Public License for more details.
 *
 *  You should have received a copy of the GNU General Public License
 *  along with CounterStrikeSharp.  If not, see <https://www.gnu.org/licenses/>. *
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace CounterStrikeSharp.API.Core
{
    /// <summary>Holds every live callback registration of one plugin, also those that share a key in the public dictionaries.</summary>
    internal sealed class CallbackRegistry
    {
        private readonly record struct Entry(object Published, object Key, object? Target,
            BasePlugin.CallbackSubscriber Subscriber, Action<InputArgument> Unhook);

        private readonly List<Entry> _entries = new();

        public void Add<TKey>(Dictionary<TKey, BasePlugin.CallbackSubscriber> published, TKey key, object? target,
            BasePlugin.CallbackSubscriber subscriber, Action<InputArgument> unhook) where TKey : notnull
        {
            _entries.Add(new Entry(published, key, target, subscriber, unhook));
            published[key] = subscriber;
        }

        public void Remove<TKey>(Dictionary<TKey, BasePlugin.CallbackSubscriber> published, TKey key, object? target)
            where TKey : notnull
        {
            var matches = _entries.Where(entry => ReferenceEquals(entry.Published, published)
                && entry.Key.Equals(key) && Equals(entry.Target, target)).ToArray();

            foreach (var entry in matches)
            {
                // Native code must drop the pointer before the reference that keeps it alive goes away.
                entry.Unhook(entry.Subscriber.GetInputArgument());
                FunctionReference.Remove(entry.Subscriber.GetReferenceIdentifier());
                _entries.Remove(entry);

                if (published.TryGetValue(key, out var current) && ReferenceEquals(current, entry.Subscriber))
                {
                    published.Remove(key);
                }
            }
        }

        public void DisposeAll()
        {
            // Each dispose removes entries, so iterate over a copy.
            foreach (var entry in _entries.ToArray())
            {
                RunIsolated(entry.Subscriber.Dispose);
            }
        }

        /// <summary>Runs one cleanup step and logs its error, so that the steps after it still run.</summary>
        internal static void RunIsolated(Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception e)
            {
                Application.Instance.Logger.LogError(e, "Failed to remove a plugin registration");
            }
        }
    }
}
