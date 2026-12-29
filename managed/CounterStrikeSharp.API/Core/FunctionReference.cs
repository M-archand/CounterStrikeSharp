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

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.UserMessages;
using Microsoft.Extensions.Logging;

namespace CounterStrikeSharp.API.Core
{
    /// <summary>
    /// Describes the lifetime of a function reference.
    /// </summary>
    public enum FunctionLifetime
    {
        /// <summary>Delegate will be removed after the first invocation.</summary>
        SingleUse,

        /// <summary>Delegate will remain in memory for the lifetime of the application (or until <see cref="FunctionReference.Remove"/> is called).</summary>
        Permanent
    }

    /// <summary>
    /// Represents a reference to a function that can be called from native code.
    /// </summary>
    public class FunctionReference
    {
        public unsafe delegate void CallbackDelegate(fxScriptContext* context);

        private static readonly ConcurrentDictionary<int, FunctionReference> IdToFunctionReferencesMap = new();
        private static readonly ConcurrentDictionary<Delegate, FunctionReference> TargetMethodToFunctionReferencesMap = new();

        private static readonly object ReferenceCounterLock = new();
        private static int _referenceCounter;

        // Weak keys, so that a delegate type of a plugin does not keep the plugin in memory.
        private static readonly ConditionalWeakTable<Type, DelegateInvoker> Invokers = new();

        // Stateless use only: reads arguments and writes results of any native context.
        private static readonly ScriptContext Marshaller = new();

        private readonly Delegate _targetMethod;
        private readonly DelegateInvoker _invoker;
        private readonly CallbackDelegate _nativeCallback;

        private readonly TaskCompletionSource _taskCompletionSource = new();

        private FunctionReference(Delegate method, FunctionLifetime lifetime)
        {
            Lifetime = lifetime;
            _targetMethod = method;
            _invoker = GetInvoker(method.GetType());
            _nativeCallback = CreateWrappedCallback();
        }

        /// <summary>
        /// <inheritdoc cref="FunctionLifetime"/>
        /// </summary>
        public FunctionLifetime Lifetime { get; }

        /// <summary>
        /// For <see cref="FunctionLifetime.SingleUse"/> function references, this task will complete when
        /// the function has finished invoking.
        /// </summary>
        public Task CompletionTask => _taskCompletionSource.Task;

        public int Identifier { get; private set; }

        private unsafe CallbackDelegate CreateWrappedCallback()
        {
            return context =>
            {
                Exception? error = null;
                object[] parameterList = [];

                try
                {
                    // Allow for manual handling of the script context
                    if (_invoker.TakesScriptContext)
                    {
                        var scriptContext = new ScriptContext(context);
                        var returnValue = _invoker.Invoke(_targetMethod, [scriptContext]);
                        if (returnValue != null)
                        {
                            scriptContext.SetResult(returnValue, context);
                        }

                        return;
                    }

                    var parameterTypes = _invoker.ParameterTypes;
                    if (parameterTypes.Length > 0)
                    {
                        parameterList = new object[parameterTypes.Length];
                        for (var i = 0; i < parameterList.Length; i++)
                        {
                            parameterList[i] = Marshaller.GetArgument(context, parameterTypes[i], i);
                        }
                    }

                    var returnObj = _invoker.Invoke(_targetMethod, parameterList);

                    if (returnObj != null)
                    {
                        Marshaller.SetResult(returnObj, context);
                    }
                }
                catch (Exception e)
                {
                    error = e;

                    if (e is Plugin.PluginTerminationException)
                    {
                        return;
                    }

                    Application.Instance.CallbackErrors.Log(e);
                }
                finally
                {
                    ExpireArguments(parameterList);

                    if (Lifetime == FunctionLifetime.SingleUse)
                    {
                        RemoveSelf();
                    }

                    // A permanent reference must not keep the exception, and with it a plugin, in memory.
                    if (error != null && Lifetime == FunctionLifetime.SingleUse)
                    {
                        _taskCompletionSource.TrySetException(error);
                        // Marks it as observed: it is already logged, and RunOnTick and timers ignore the task.
                        _ = CompletionTask.Exception;
                    }
                    else
                    {
                        _taskCompletionSource.TrySetResult();
                    }
                }
            };
        }

        internal static DelegateInvoker GetInvoker(Type delegateType) => Invokers.GetValue(delegateType, static type => new DelegateInvoker(type));

        /// <summary>Calls delegates of one type. Unlike DynamicInvoke, it does not wrap the exception of the callback.</summary>
        internal sealed class DelegateInvoker
        {
            private readonly MethodInvoker _invoke;

            public DelegateInvoker(Type delegateType)
            {
                // Not Delegate.Method: its parameters differ for expression trees and closed static methods.
                var invoke = delegateType.GetMethod("Invoke")!;
                _invoke = MethodInvoker.Create(invoke);
                ParameterTypes = Array.ConvertAll(invoke.GetParameters(), parameter => parameter.ParameterType);
                TakesScriptContext = ParameterTypes.FirstOrDefault() == typeof(ScriptContext);
            }

            public Type[] ParameterTypes { get; }

            public bool TakesScriptContext { get; }

            public object? Invoke(Delegate callback, object[] arguments) => _invoke.Invoke(callback, arguments.AsSpan()!);
        }

        /// <summary>Expires the arguments that native code owns only during the call.</summary>
        internal static void ExpireArguments(object[] arguments)
        {
            foreach (var argument in arguments)
            {
                if (argument is GameEvent or GameEventInfo or UserMessage or DynamicHook
                    or CTakeDamageInfo or CTakeDamageResult or CCheckTransmitInfoList or CVariant)
                {
                    ((NativeObject)argument).Expire();
                }
            }
        }

        public static FunctionReference Create(Delegate method, FunctionLifetime lifetime = FunctionLifetime.Permanent)
        {
            // We always want to create a new reference if the lifetime is single use.
            if (lifetime == FunctionLifetime.Permanent && TargetMethodToFunctionReferencesMap.TryGetValue(method, out var existingReference))
            {
                return existingReference;
            }

            var reference = new FunctionReference(method, lifetime);
            var referenceId = Register(reference, shared: lifetime == FunctionLifetime.Permanent);

            reference.Identifier = referenceId;

            return reference;
        }

        /// <summary>Creates a permanent reference that <see cref="Create"/> never returns for an equal delegate.</summary>
        internal static FunctionReference CreateUnshared(Delegate method)
        {
            var reference = new FunctionReference(method, FunctionLifetime.Permanent);
            reference.Identifier = Register(reference, shared: false);

            return reference;
        }

        private static int Register(FunctionReference reference, bool shared)
        {
            lock (ReferenceCounterLock)
            {
                var thisRefId = _referenceCounter;
                IdToFunctionReferencesMap[thisRefId] = reference;
                if (shared)
                {
                    TargetMethodToFunctionReferencesMap[reference._targetMethod] = reference;
                }

                unchecked
                {
                    _referenceCounter++;
                }

                return thisRefId;
            }
        }

        public IntPtr GetFunctionPointer() => Marshal.GetFunctionPointerForDelegate(_nativeCallback);

        private void RemoveSelf()
        {
            Remove(Identifier);
        }

        public static void Remove(int reference)
        {
            if (IdToFunctionReferencesMap.TryGetValue(reference, out var functionReference))
            {
                // Compares the value too, so an equal delegate keeps its shared reference.
                TargetMethodToFunctionReferencesMap.TryRemove(KeyValuePair.Create(functionReference._targetMethod, functionReference));

                IdToFunctionReferencesMap.Remove(reference, out _);

                Application.Instance.Logger.LogDebug("Removing function/callback reference: {Reference}", reference);
            }
        }
    }
}
