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
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Config;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.UserMessages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace CounterStrikeSharp.API.Core
{
    public abstract class BasePlugin : IPlugin
    {
        private bool _disposed;

        public BasePlugin()
        {
            RegisterListener<Listeners.OnMapEnd>(() =>
            {
                Timer.KillMapTimers();

                UnhookSingleEntityOutputs(_ => true);
            });
        }

        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }

        public virtual string ModuleAuthor { get; }

        public virtual string ModuleDescription { get; }

        public string ModulePath { get; set; }

        public string ModuleDirectory => Path.GetDirectoryName(ModulePath);
        public ILogger Logger { get; set; }

        public ICommandManager CommandManager { get; set; }

        public IStringLocalizer Localizer { get; set; }

        internal Plugin.ISelfPluginControl SelfControl { get; set; }

        public void TerminateSelf(string reason)
        {
            SelfControl?.TerminateSelf(reason);
        }

        public virtual void Load(bool hotReload)
        {
        }

        public virtual void Unload(bool hotReload)
        {
        }

        public virtual void OnAllPluginsLoaded(bool hotReload)
        {
        }

        public class CallbackSubscriber : IDisposable
        {
            private Delegate _underlyingMethod;
            private readonly int _functionReferenceIdentifier;

            private readonly InputArgument _inputArgument;
            private readonly Action _dispose;

            public CallbackSubscriber(Delegate underlyingMethod, Delegate wrapperMethod, Action dispose)
                : this(underlyingMethod, FunctionReference.Create(wrapperMethod), dispose)
            {
            }

            internal CallbackSubscriber(Delegate underlyingMethod, FunctionReference functionReference, Action dispose)
            {
                _dispose = dispose;
                _underlyingMethod = underlyingMethod;

                _inputArgument = (InputArgument)functionReference;

                _functionReferenceIdentifier = functionReference.Identifier;
            }

            public InputArgument GetInputArgument()
            {
                return _inputArgument;
            }

            public int GetReferenceIdentifier()
            {
                return _functionReferenceIdentifier;
            }

            public void Dispose()
            {
                _dispose();
            }
        }

        // Keyed by (handler, mode) so one delegate hooked in both modes keeps two entries.
        public readonly Dictionary<(Delegate Handler, HookMode Mode), CallbackSubscriber> Handlers = new();

        public readonly Dictionary<(Delegate Handler, HookMode Mode), CallbackSubscriber> CommandListeners = new();

        public readonly Dictionary<Delegate, CallbackSubscriber> Listeners =
            new Dictionary<Delegate, CallbackSubscriber>();

        public readonly Dictionary<(Delegate Handler, HookMode Mode), CallbackSubscriber> EntityOutputHooks = new();

        internal readonly List<EntityIO.EntityOutputCallback> EntitySingleOutputHooks = new();

        // The dictionaries above keep only the last registration per key, this one keeps all of them.
        private readonly CallbackRegistry _callbacks = new();

        internal readonly List<ConVarBase> ConVars = [];

        public readonly List<CommandDefinition> CommandDefinitions = new List<CommandDefinition>();

        public readonly List<Timer> Timers = new List<Timer>();

        public delegate HookResult GameEventHandler<T>(T @event, GameEventInfo info) where T : GameEvent;

        private void RegisterEventHandlerInternal<T>(string name, GameEventHandler<T> handler, bool post)
            where T : GameEvent
        {
            var subscriber = new CallbackSubscriber(handler, FunctionReference.CreateUnshared(handler),
                () => DeregisterEventHandler(name, handler, post));

            NativeAPI.HookEvent(name, subscriber.GetInputArgument(), post);
            _callbacks.Add(Handlers, (handler, post ? HookMode.Post : HookMode.Pre), name, subscriber,
                callback => NativeAPI.UnhookEvent(name, callback, post));
        }

        /// <summary>
        /// Registers a game event handler.
        /// </summary>
        /// <typeparam name="T">The type of the game event.</typeparam>
        /// <param name="handler">The event handler to register.</param>
        /// <param name="hookMode">The mode in which the event handler is hooked. Default is `HookMode.Post`.</param>
        public void RegisterEventHandler<T>(GameEventHandler<T> handler, HookMode hookMode = HookMode.Post) where T : GameEvent
        {
            var name = typeof(T).GetCustomAttribute<EventNameAttribute>()?.Name;
            RegisterEventHandlerInternal(name, handler, hookMode == HookMode.Post);
        }

        /// <summary>
        /// De-registers a game event handler.
        /// </summary>
        /// <inheritdoc cref="RegisterEventHandler{T}"/>
        public void DeregisterEventHandler<T>(GameEventHandler<T> handler, HookMode hookMode = HookMode.Post) where T : GameEvent
        {
            var name = typeof(T).GetCustomAttribute<EventNameAttribute>()!.Name;

            _callbacks.Remove(Handlers, (handler, hookMode), name);
        }

        [Obsolete("Use the generic version of this method")]
        public void DeregisterEventHandler(string name, Delegate handler, bool post)
        {
            _callbacks.Remove(Handlers, (handler, post ? HookMode.Post : HookMode.Pre), name);
        }


        /// <summary>
        /// Registers a new server command.
        /// </summary>
        /// <param name="name">The name of the command.</param>
        /// <param name="description">The description of the command.</param>
        /// <param name="handler">The callback function to be invoked when the command is executed.</param>
        public void AddCommand(string name, string description, CommandInfo.CommandCallback handler)
        {
            var definition = new CommandDefinition(name, description, handler);
            CommandDefinitions.Add(definition);
            CommandManager.RegisterCommand(definition);
        }

        private void AddCommand(CommandDefinition definition)
        {
            CommandDefinitions.Add(definition);
            CommandManager.RegisterCommand(definition);
        }

        /// <summary>
        /// Adds a command listener which will be called before or after the command is executed on the server by a player.
        /// </summary>
        /// <param name="name">Name of the command, e.g. `jointeam`</param>
        /// <param name="handler">Code to run when command is executed. Return <see cref="HookResult.Handled"/> or higher to prevent command execution.</param>
        /// <param name="mode">Whether to hook before or after the command is executed.</param>
        public void AddCommandListener(string? name, CommandInfo.CommandListenerCallback handler, HookMode mode = HookMode.Pre)
        {
            var wrappedHandler = new Func<int, IntPtr, HookResult>((i, ptr) =>
            {
                var caller = (i != -1) ? new CCSPlayerController(NativeAPI.GetEntityFromIndex(i + 1)) : null;

                var command = new CommandInfo(ptr, caller);
                try
                {
                    return handler.Invoke(caller, command);
                }
                finally
                {
                    command.Expire();
                }
            });

            var subscriber = new CallbackSubscriber(handler, FunctionReference.CreateUnshared(wrappedHandler),
                () => { RemoveCommandListener(name, handler, mode); });
            NativeAPI.AddCommandListener(name, subscriber.GetInputArgument(), mode == HookMode.Post);
            // Native code compares command names without case.
            _callbacks.Add(CommandListeners, (handler, mode), name?.ToLowerInvariant(), subscriber,
                callback => NativeAPI.RemoveCommandListener(name!, callback, mode == HookMode.Post));
        }

        /// <summary>
        /// Removes a server command.
        /// </summary>
        /// <param name="name">The name of the command.</param>
        /// <param name="handler">The callback function to be invoked when the command is executed.</param>
        public void RemoveCommand(string name, CommandInfo.CommandCallback handler)
        {
            var definition = CommandDefinitions.FirstOrDefault(
                definition => definition.Name == name && definition.Callback == handler);

            if (definition != null)
            {
                CommandDefinitions.Remove(definition);
                CommandManager.RemoveCommand(definition);
            }
        }

        /// <summary>
        /// Remove a command listener.
        /// </summary>
        /// <inheritdoc cref="AddCommandListener"/>
        public void RemoveCommandListener(string name, CommandInfo.CommandListenerCallback handler, HookMode mode)
        {
            _callbacks.Remove(CommandListeners, (handler, mode), name?.ToLowerInvariant());
        }

        /// <summary>
        /// Registers a global listener, e.g. <see cref="Listeners.OnTick"/>, <see cref="Listeners.OnClientConnect"/>.
        /// </summary>
        /// <param name="handler"></param>
        /// <typeparam name="T">Listener delegate type</typeparam>
        /// <exception cref="ArgumentException">Invalid listener <see cref="T"/> provided</exception>
        /// <example>
        /// <code lang="C#">
        /// RegisterListener&lt;Listeners.OnTick&gt;(OnTick);
        /// </code>
        /// </example>
        public void RegisterListener<T>(T handler) where T : Delegate
        {
            var listenerName = typeof(T).GetCustomAttribute<ListenerNameAttribute>()?.Name;
            if (string.IsNullOrEmpty(listenerName))
            {
                throw new ArgumentException("Listener of type T is invalid and does not have a name attribute",
                    nameof(T));
            }

            Application.Instance.Logger.LogDebug("Registering listener for {ListenerName} with {ParameterCount} parameters",
                listenerName, typeof(T).GetMethod("Invoke")!.GetParameters().Length);

            var wrappedHandler = WrapListener(handler);

            var subscriber =
                new CallbackSubscriber(handler, FunctionReference.CreateUnshared(wrappedHandler),
                    () => { RemoveListener(listenerName, handler); });

            NativeAPI.AddListener(listenerName, subscriber.GetInputArgument());
            _callbacks.Add(Listeners, handler, listenerName, subscriber,
                callback => NativeAPI.RemoveListener(listenerName, callback));
        }

        internal static Func<ScriptContext, HookResult> WrapListener<T>(T handler) where T : Delegate
        {
            var invoker = FunctionReference.GetInvoker(typeof(T));
            var parameterTypes = invoker.ParameterTypes;
            var castedParameterTypes = typeof(T).GetMethod("Invoke")!.GetParameters()
                .Select(p => p.GetCustomAttribute<CastFromAttribute>()?.Type)
                .ToArray();
            var castConstructors = castedParameterTypes
                .Select((type, i) => type == null ? null : ConstructorInvoker.Create(parameterTypes[i].GetConstructor([type])!))
                .ToArray();

            return context =>
            {
                var args = new object[parameterTypes.Length];
                for (int i = 0; i < parameterTypes.Length; i++)
                {
                    args[i] = context.GetArgument(castedParameterTypes[i] ?? parameterTypes[i], i);
                    if (castConstructors[i] is { } constructor)
                        args[i] = constructor.Invoke(args[i]);
                }

                try
                {
                    var result = invoker.Invoke(handler, args);
                    if (result is HookResult hookResult)
                    {
                        return hookResult;
                    }

                    return HookResult.Continue;
                }
                finally
                {
                    FunctionReference.ExpireArguments(args);
                }
            };
        }

        /// <summary>
        /// Removes a global listener.
        /// </summary>
        /// <param name="handler"></param>
        /// <typeparam name="T"></typeparam>
        /// <exception cref="ArgumentException">Invalid listener <see cref="T"/> provided</exception>
        public void RemoveListener<T>(T handler) where T : Delegate
        {
            var listenerName = typeof(T).GetCustomAttribute<ListenerNameAttribute>()?.Name;
            if (string.IsNullOrEmpty(listenerName))
            {
                throw new ArgumentException("Listener of type T is invalid and does not have a name attribute",
                    nameof(T));
            }

            _callbacks.Remove(Listeners, handler, listenerName);
        }

        /// <summary>
        /// Removes a global listener.
        /// </summary>
        /// <param name="name"></param>
        /// <param name="handler"></param>
        [Obsolete("Use the generic version of this method")]
        public void RemoveListener(string name, Delegate handler)
        {
            _callbacks.Remove(Listeners, handler, name);
        }

        /// <summary>
        /// Adds a timer that will call the given callback after the specified amount of seconds.
        /// By default will only run once unless the <see cref="TimerFlags.REPEAT"/> flag is set.
        /// </summary>
        /// <param name="interval">Interval/Delay in seconds</param>
        /// <param name="callback">Code to run when timer elapses</param>
        /// <param name="flags">Controls if the timer is a one-off, repeat or stops on map change etc.</param>
        /// <returns>An instance of the <see cref="Timer"/></returns>
        public Timer AddTimer(float interval, Action callback, TimerFlags? flags = null)
        {
            return TrackTimer(new Timer(interval, callback, flags ?? 0));
        }

        /// <summary>
        /// Adds a timer that will call the given callback after the specified amount of ticks.
        /// By default will only run once unless the <see cref="TimerFlags.REPEAT"/> flag is set.
        /// </summary>
        /// <param name="interval">Interval/Delay in ticks</param>
        /// <param name="callback">Code to run when timer elapses</param>
        /// <param name="flags">Controls if the timer is a one-off, repeat or stops on map change etc.</param>
        /// <returns>An instance of the <see cref="Timer"/></returns>
        public Timer AddTickTimer(int tickInterval, Action callback, TimerFlags? flags = null)
        {
            return TrackTimer(new Timer(tickInterval * Server.TickInterval, callback, flags ?? 0));
        }

        private Timer TrackTimer(Timer timer)
        {
            // Not in Timer.Kill, because plugins call Kill while they loop over Timers.
            Timers.RemoveAll(other => other.HasEnded);
            Timers.Add(timer);
            return timer;
        }

        /// <summary>
        /// Registers all attribute handlers on the given instance.
        /// Can be used to register event handlers, console commands, entity outputs etc. from classes that are not derived from `BasePlugin`.
        /// </summary>
        /// <param name="instance"></param>
        public void RegisterAllAttributes(object instance)
        {
            this.RegisterAttributeHandlers(instance);
            this.RegisterConsoleCommandAttributeHandlers(instance);
            this.RegisterEntityOutputAttributeHandlers(instance);
            this.RegisterConVars(instance);
            this.RegisterFakeConVars(instance);
        }

        public void InitializeConfig(object instance, Type pluginType)
        {
            Type[] interfaces = pluginType.GetInterfaces();
            Func<Type, bool> predicate = (i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IPluginConfig<>));

            // if the plugin has set a configuration type (implements IPluginConfig<>)
            if (interfaces.Any(predicate))
            {
                // IPluginConfig<>
                Type @interface = interfaces.Where(predicate).FirstOrDefault()!;

                // custom config type passed as generic
                Type genericType = @interface!.GetGenericArguments().First();

                var config = typeof(ConfigManager)
                    .GetMethod("Load")!
                    .MakeGenericMethod(genericType)
                    .Invoke(null, new object[] { Path.GetFileName(ModuleDirectory) }) as IBasePluginConfig;

                // we KNOW that we can do this "safely"
                pluginType.GetRuntimeMethod("OnConfigParsed", new Type[] { genericType })
                    .Invoke(instance, new object[] { config });
            }
        }

        /// <summary>
        /// Registers all game event handlers that are decorated with the <see cref="GameEventHandlerAttribute"/> and <see cref="ListenerHandlerAttribute{T}"/> attribute.
        /// </summary>
        /// <param name="instance">The instance of the object where the event handlers are defined.</param>
        public void RegisterAttributeHandlers(object instance)
        {
            var methods = instance.GetType().GetMethods();

            var eventHandlers = methods
                .Where(method => method.GetCustomAttribute<GameEventHandlerAttribute>() != null)
                .Where(method =>
                    method.GetParameters().FirstOrDefault()?.ParameterType.IsSubclassOf(typeof(GameEvent)) == true)
                .ToArray();

            var listenerHandlers = methods
                .Where(method => method.GetCustomAttribute(typeof(ListenerHandlerAttribute<>)) != null)
                .ToArray();

            var registerEvent = typeof(BasePlugin).GetMethod(nameof(RegisterEventHandlerInternal), BindingFlags.NonPublic |
                BindingFlags.Instance)!;
            var registerListener = GetType().GetMethod(nameof(RegisterListener))!;

            foreach (var eventHandler in eventHandlers)
            {
                var parameterType = eventHandler.GetParameters().First().ParameterType;
                var attribute = parameterType.GetCustomAttribute<EventNameAttribute>();
                var eventName = attribute?.Name;
                var hookMode = eventHandler.GetCustomAttribute<GameEventHandlerAttribute>()!.Mode;

                var actionType = typeof(GameEventHandler<>).MakeGenericType(parameterType);
                var action = Delegate.CreateDelegate(actionType, instance, eventHandler);

                var registerEventGeneric = registerEvent.MakeGenericMethod(parameterType);
                registerEventGeneric.Invoke(this, [eventName, action, hookMode == HookMode.Post]);
            }

            foreach (var listnerHandler in listenerHandlers)
            {
                var attribute = listnerHandler.GetCustomAttribute(typeof(ListenerHandlerAttribute<>))!;
                var listenerType = attribute.GetType().GetGenericArguments().First();

                if (listenerType.GetCustomAttribute<ListenerNameAttribute>() == null)
                    throw new ArgumentException("Listener of type T is invalid and does not have a name attribute",
                        listenerType.Name);

                var listenerDelegate = Delegate.CreateDelegate(listenerType, instance, listnerHandler);

                registerListener.MakeGenericMethod(listenerType).Invoke(this, [listenerDelegate]);
            }
        }

        /// <summary>
        /// Registers all console command handlers that are decorated with the <see cref="ConsoleCommandAttribute"/> attribute.
        /// </summary>
        /// <param name="instance">The instance of the object where the console command handlers are defined.</param>
        public void RegisterConsoleCommandAttributeHandlers(object instance)
        {
            var eventHandlers = instance.GetType()
                .GetMethods()
                .Where(method => method.GetCustomAttributes<ConsoleCommandAttribute>().Any())
                .ToArray();

            foreach (var eventHandler in eventHandlers)
            {
                var attributes = eventHandler.GetCustomAttributes<ConsoleCommandAttribute>();
                var helperAttribute = eventHandler.GetCustomAttribute<CommandHelperAttribute>();
                foreach (var commandInfo in attributes)
                {
                    var definition = new CommandDefinition()
                    {
                        Name = commandInfo.Command,
                        Description = commandInfo.Description,
                        Callback = eventHandler.CreateDelegate<CommandInfo.CommandCallback>(instance),
                        MinArgs = helperAttribute?.MinArgs,
                        UsageHint = helperAttribute?.Usage,
                        ExecutableBy = helperAttribute?.WhoCanExcecute ?? CommandUsage.CLIENT_AND_SERVER,
                    };
                    AddCommand(definition);
                }
            }
        }

        /// <summary>
        /// Registers all entity output handlers that are decorated with the <see cref="EntityOutputHookAttribute"/> attribute.
        /// </summary>
        /// <param name="instance">The instance of the object where entity output hook handlers are defined.</param>
        public void RegisterEntityOutputAttributeHandlers(object instance)
        {
            var handlers = instance.GetType()
                .GetMethods()
                .Where(method => method.GetCustomAttributes<EntityOutputHookAttribute>().Any())
                .ToArray();

            foreach (var handler in handlers)
            {
                var attributes = handler.GetCustomAttributes<EntityOutputHookAttribute>();
                foreach (var outputInfo in attributes)
                {
                    HookEntityOutput(outputInfo.Classname, outputInfo.OutputName, handler.CreateDelegate<EntityIO.EntityOutputHandler>(instance));
                }
            }
        }

        public void RegisterFakeConVars(Type type, object instance = null)
        {
            var convars = type
                .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(prop => prop.FieldType.IsGenericType &&
                               prop.FieldType.GetGenericTypeDefinition() == typeof(FakeConVar<>));

            foreach (var prop in convars)
            {
                object propValue = prop.GetValue(instance); // FakeConvar<?> instance
                var propValueType = prop.FieldType.GenericTypeArguments[0];
                var name = prop.FieldType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance)
                    .GetValue(propValue);

                var description = prop.FieldType.GetProperty("Description", BindingFlags.Public | BindingFlags.Instance)
                    .GetValue(propValue);

                MethodInfo executeCommandMethod = prop.FieldType
                    .GetMethod("ExecuteCommand", BindingFlags.Instance | BindingFlags.NonPublic);

                this.AddCommand((string)name, (string)description, (caller, command) =>
                {
                    executeCommandMethod.Invoke(propValue, new object[] { caller, command });
                });
            }
        }

        /// <summary>Makes the unload also delete the ConVars in the public fields of <paramref name="type"/>.</summary>
        /// <remarks>Only needed for ConVars that a shared library created. The plugin deletes its own ConVars anyway.</remarks>
        public void RegisterConVars(Type type, object instance = null)
        {
            var convars = type
                .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(prop => prop.FieldType.IsGenericType && 
                               prop.FieldType.GetGenericTypeDefinition() == typeof(ConVar<>));
            
            foreach (var prop in convars)
            {
                if (prop.GetValue(instance) is ConVarBase { Owned: true } conVar)
                    ConVars.Add(conVar);
            }
        }
        
        /// <summary>
        /// Used to bind a fake ConVar to a plugin command. Only required for ConVars that are not public properties of the plugin class.
        /// </summary>
        /// <param name="convar"></param>
        /// <typeparam name="T"></typeparam>
        public void RegisterFakeConVars(object instance)
        {
            RegisterFakeConVars(instance.GetType(), instance);
        }

        /// <inheritdoc cref="RegisterConVars(Type, object)"/>
        public void RegisterConVars(object instance) {
            RegisterConVars(instance.GetType(), instance);
        }

        /// <summary>
        /// Hooks an <a href="https://developer.valvesoftware.com/wiki/Inputs_and_Outputs">entity output</a>.
        /// </summary>
        /// <param name="classname">Classname to hook, or `*` for wildcard</param>
        /// <param name="outputName">Output name to hook, or `*` for wildcard</param>
        /// <param name="handler">Handler to call</param>
        public void HookEntityOutput(string classname, string outputName, EntityIO.EntityOutputHandler handler, HookMode mode = HookMode.Pre)
        {
            var subscriber = new CallbackSubscriber(handler, FunctionReference.CreateUnshared(handler),
                () => UnhookEntityOutput(classname, outputName, handler, mode));

            NativeAPI.HookEntityOutput(classname, outputName, subscriber.GetInputArgument(), mode);
            _callbacks.Add(EntityOutputHooks, (handler, mode), (classname, outputName), subscriber,
                callback => NativeAPI.UnhookEntityOutput(classname, outputName, callback, mode));
        }

        public void HookUserMessage(int messageId, UserMessage.UserMessageHandler handler, HookMode mode = HookMode.Pre)
        {
            var subscriber = new CallbackSubscriber(handler, FunctionReference.CreateUnshared(handler),
                () => UnhookUserMessage(messageId, handler, mode));

            NativeAPI.HookUsermessage(messageId, subscriber.GetInputArgument(), mode);
            _callbacks.Add(Handlers, (handler, mode), messageId, subscriber,
                callback => NativeAPI.UnhookUsermessage(messageId, callback, mode));
        }

        public void UnhookUserMessage(int messageId, UserMessage.UserMessageHandler handler, HookMode mode = HookMode.Pre)
        {
            _callbacks.Remove(Handlers, (handler, mode), messageId);
        }

        /// <summary>
        /// Unhooks an entity output.
        /// </summary>
        /// <inheritdoc cref="HookEntityOutput"/>
        public void UnhookEntityOutput(string classname, string outputName, EntityIO.EntityOutputHandler handler, HookMode mode = HookMode.Pre)
        {
            _callbacks.Remove(EntityOutputHooks, (handler, mode), (classname, outputName));
        }

        /// <summary>
        /// Hooks an entity output for a single entity instance.
        /// </summary>
        /// <param name="entityInstance">Entity instance to hook</param>
        /// <param name="outputName">Output name to hook, or `*` for wildcard</param>
        /// <param name="handler">Handler to call</param>
        public void HookSingleEntityOutput(CEntityInstance entityInstance, string outputName, EntityIO.EntityOutputHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);

            // since we wrap around the plugin handler we need to do this to ensure that the plugin callback is only called
            // if the entity instance is the same.
            EntityIO.EntityOutputHandler internalHandler = (output, name, activator, caller, value, delay) =>
            {
                if (caller == entityInstance)
                {
                    return handler(output, name, activator, caller, value, delay);
                }

                return HookResult.Continue;
            };

            var classname = entityInstance.DesignerName;
            HookEntityOutput(classname, outputName, internalHandler);

            // because of ^ we would not be able to unhook since we passed the 'internalHandler' and that's what is being stored, not the original handler
            // but the plugin could only pass the original handler for unhooking.
            // (this list does not needed to be cleared on dispose as it has no unmanaged reference and those are already being disposed, but on map end)
            // (the internal class is needed to be able to remove them on map start)
            EntitySingleOutputHooks.Add(new EntityIO.EntityOutputCallback(entityInstance.EntityHandle.Raw, classname, outputName, handler, internalHandler));
        }

        /// <summary>
        /// Unhooks an entity output for a single entity instance.
        /// </summary>
        /// <inheritdoc cref="HookSingleEntityOutput"/>
        public void UnhookSingleEntityOutput(CEntityInstance entityInstance, string outputName, EntityIO.EntityOutputHandler handler)
        {
            var entity = entityInstance.EntityHandle.Raw;
            UnhookSingleEntityOutputs(hook => hook.Entity == entity && hook.Output == outputName && hook.Handler == handler);
        }

        private void UnhookSingleEntityOutputs(Func<EntityIO.EntityOutputCallback, bool> predicate)
        {
            foreach (var hook in EntitySingleOutputHooks.Where(predicate).ToArray())
            {
                // The stored class name, because a removed entity no longer has one.
                UnhookEntityOutput(hook.Classname, hook.Output, hook.InternalHandler);
                EntitySingleOutputHooks.Remove(hook);
            }
        }

        public void Dispose()
        {
            Dispose(true);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed) return;
            if (!disposing) return;

            // First, because the Close method of a plugin's own menu can register a listener.
            CallbackRegistry.RunIsolated(() => MenuManager.CloseAll(AssemblyLoadContext.GetLoadContext(GetType().Assembly)));

            _callbacks.DisposeAll();

            foreach (var subscriber in Handlers.Values)
            {
                CallbackRegistry.RunIsolated(() => subscriber.Dispose());
            }

            foreach (var subscriber in CommandListeners.Values)
            {
                CallbackRegistry.RunIsolated(() => subscriber.Dispose());
            }

            foreach (var subscriber in Listeners.Values)
            {
                CallbackRegistry.RunIsolated(() => subscriber.Dispose());
            }

            foreach (var subscriber in EntityOutputHooks.Values)
            {
                CallbackRegistry.RunIsolated(() => subscriber.Dispose());
            }

            CallbackRegistry.RunIsolated(() => BaseMemoryFunction.UnhookAll(AssemblyLoadContext.GetLoadContext(GetType().Assembly)));
            CallbackRegistry.RunIsolated(() => Capabilities.Capabilities.RemoveProviders(AssemblyLoadContext.GetLoadContext(GetType().Assembly)));

            foreach (var convar in ConVars)
            {
                CallbackRegistry.RunIsolated(() =>
                {
                    if (convar.IsTracked && convar.IsValid) convar.Delete();
                });
            }

            CallbackRegistry.RunIsolated(() => ConVarBase.DeleteAll(AssemblyLoadContext.GetLoadContext(GetType().Assembly)));

            foreach (var definition in CommandDefinitions)
            {
                CallbackRegistry.RunIsolated(() => CommandManager.RemoveCommand(definition));
            }

            foreach (var timer in Timers)
            {
                CallbackRegistry.RunIsolated(() => timer.Kill());
            }

            CallbackRegistry.RunIsolated(() => Timer.KillAll(AssemblyLoadContext.GetLoadContext(GetType().Assembly)));

            _disposed = true;
        }
    }
}
