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
using System.Runtime.Loader;
using CounterStrikeSharp.API.Core;

namespace CounterStrikeSharp.API.Modules.Timers
{
    [Flags]
    public enum TimerFlags
    {
        REPEAT = (1 << 0), // Timer will repeat until stopped
        STOP_ON_MAPCHANGE = (1 << 1)

    }

    public class Timer : NativeObject
    {
        // Running timers only: the load context of an ended timer must stay free to unload.
        private static readonly Dictionary<Timer, (AssemblyLoadContext? Context, bool StopOnMapChange)> _liveTimers = new();

        // Null once the timer has ended.
        private FunctionReference? _reference;

        internal bool HasEnded => _reference == null;

        public Timer(float interval, Action callback, TimerFlags? flags = null) : base(IntPtr.Zero)
        {
            ArgumentNullException.ThrowIfNull(callback);
            var timerFlags = flags ?? 0;
            var context = AssemblyLoadContext.GetLoadContext(callback.Method.Module.Assembly);
            _reference = timerFlags.HasFlag(TimerFlags.REPEAT)
                ? FunctionReference.CreateUnshared(callback)
                : FunctionReference.Create(() =>
                {
                    End();
                    callback();
                }, FunctionLifetime.SingleUse);
            Handle = NativeAPI.CreateTimer(interval, _reference, (int)timerFlags);
            _liveTimers.Add(this, (context, timerFlags.HasFlag(TimerFlags.STOP_ON_MAPCHANGE)));
        }

        public void Kill()
        {
            if (_reference == null) return;

            // Can throw, so the reference must outlive this call.
            NativeAPI.KillTimer(Handle);
            FunctionReference.Remove(_reference.Identifier);
            End();
        }

        internal static void KillMapTimers()
        {
            foreach (var (timer, owner) in _liveTimers.ToArray())
            {
                // Native code deletes these after OnMapEnd without telling managed code.
                if (owner.StopOnMapChange) CallbackRegistry.RunIsolated(timer.Kill);
            }
        }

        /// <summary>Kills every timer whose callback was loaded by <paramref name="context"/>.</summary>
        internal static void KillAll(AssemblyLoadContext? context)
        {
            foreach (var (timer, owner) in _liveTimers.ToArray())
            {
                if (owner.Context == context) CallbackRegistry.RunIsolated(timer.Kill);
            }
        }

        private void End()
        {
            _reference = null;
            _liveTimers.Remove(this);
        }
    }
}