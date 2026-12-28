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

using System.Diagnostics;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;

namespace CounterStrikeSharp.API.Core.Logging
{
    /// <summary>
    /// Logs each distinct error in full once, then only counts its repeats.
    /// Holds text only, because a reference to an exception or method would keep an unloaded plugin in memory.
    /// </summary>
    internal sealed class CallbackErrorLog
    {
        internal const int MaxErrors = 256;
        internal const long ReportIntervalMs = 60_000;
        private const int MaxFrames = 32;

        private sealed class Entry
        {
            public required string Description { get; init; }
            public int Repeats { get; set; }
        }

        private readonly ILogger _logger;
        private readonly Dictionary<string, Entry> _errors = new();
        private long _nextReport;

        public CallbackErrorLog(ILogger logger)
        {
            _logger = logger;
        }

        public void Log(Exception exception, string title = "Error invoking callback")
        {
            var (key, description) = Describe(exception);
            key = $"{title}\n{key}";

            lock (_errors)
            {
                if (_errors.Count >= MaxErrors && !_errors.ContainsKey(key))
                {
                    (key, description) = (title, "Other errors");
                }

                if (_errors.TryGetValue(key, out var known))
                {
                    known.Repeats++;
                    return;
                }

                _errors[key] = new Entry { Description = $"{title}: {description}" };
            }

            _logger.LogError(exception, title);
        }

        /// <summary>Logs one line per repeated error, and forgets the errors that did not repeat since the last report.</summary>
        public void ReportRepeats(long nowMs)
        {
            if (nowMs < _nextReport) return;
            _nextReport = nowMs + ReportIntervalMs;

            lock (_errors)
            {
                foreach (var (key, error) in _errors)
                {
                    if (error.Repeats == 0)
                    {
                        _errors.Remove(key);
                        continue;
                    }

                    _logger.LogError("{Error} repeated {Count} times since the last report",
                        error.Description, error.Repeats);
                    error.Repeats = 0;
                }
            }
        }

        private static (string Key, string Description) Describe(Exception exception)
        {
            while (exception is TargetInvocationException { InnerException: { } inner })
            {
                exception = inner;
            }

            // The callback method is not enough as a key: events, listeners and commands share wrappers of this API.
            var key = new StringBuilder(exception.GetType().FullName);
            string? site = null;

            foreach (var frame in new StackTrace(exception, fNeedFileInfo: false).GetFrames().Take(MaxFrames))
            {
                var method = frame.GetMethod();
                var type = method?.DeclaringType;

                // The runtime changes its own frames after the first calls.
                if (method == null || type == null || type.Assembly == typeof(object).Assembly) continue;

                key.Append('\n').Append(type.FullName).Append('.').Append(method.Name).Append('+').Append(frame.GetILOffset());

                if (type.Assembly != typeof(CallbackErrorLog).Assembly && type.Namespace?.StartsWith("System") != true)
                {
                    site ??= $"{type.FullName}.{method.Name}";
                }
            }

            return (key.ToString(), $"{exception.GetType().FullName} in {site ?? "an unknown method"}");
        }
    }
}
