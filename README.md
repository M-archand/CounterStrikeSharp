<div align=right>Table of Contents ↗️</div>

<h1 align=center><code>CounterStrikeSharp-Redux</code></h1>

<div align=center>
    <a href=https://github.com/M-archand/CounterStrikeSharp/releases><img src=https://img.shields.io/github/v/release/M-archand/CounterStrikeSharp?style=flat-square&label=latest></a>
    <a href=https://github.com/M-archand/CounterStrikeSharp/releases><img src=https://img.shields.io/github/release-date/M-archand/CounterStrikeSharp?style=flat-square&label=last%20release></a>
  <a href=https://github.com/M-archand/CounterStrikeSharp/releases><img src=https://img.shields.io/github/downloads/M-archand/CounterStrikeSharp/total.svg?style=flat-square alt=downloads></a>
  <a href=https://www.nuget.org/packages/CounterStrikeSharp.API.Redux><img src=https://img.shields.io/nuget/v/CounterStrikeSharp.API.Redux?style=flat-square&label=nuget alt="NuGet package"></a>
  <a href=https://discord.gg/eAZU3guKWU><img src=https://img.shields.io/discord/1160907911501991946?logo=discord&cacheSeconds=3500&style=flat-square alt="chat on discord"></a>
</div>
<br>

CounterStrikeSharp-Redux is a fork of [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) that focuses on server stability, clean plugin reloads and performance. It is a drop-in replacement for upstream.

## Why use this fork?

- **Fewer server crashes**: many mistakes that stop an upstream server, such as null or invalid native arguments, now raise an error in the plugin instead. More forgiving to plugin developers.
- **Cleaner plugin unloads and hot reloads**: memory function hooks, timers, ConVars, capabilities and services no longer outlive the plugin that created them.
- **Less overhead**: signature scans are cached, native calls reuse their call buffer, and the server skips event copies and entity output work that no plugin needs.
- **Errors you can see**: exceptions in `Server.NextFrame`, `Server.NextWorldUpdate` and `async void` methods are logged instead of being lost or stopping the server.
- **Safer admin commands**: `css_plugins` requires `@css/root` and only loads plugins from the `plugins` folder. Players cannot run the `css_dump_*` debug commands.
- **Active maintenance**: I run CS2 servers on this framework myself, so when a game update breaks something, a same-day fix is my priority. Improvements and fixes continue between game updates too.

**No API breakage**: the assembly name, namespaces and plugin API match upstream, so existing plugins work without code changes or a recompile.[^1] The build also fails if a change breaks the API.

To build plugins against this fork, use the [CounterStrikeSharp.API.Redux](https://www.nuget.org/packages/CounterStrikeSharp.API.Redux) NuGet package in place of `CounterStrikeSharp.API`:

```bash
dotnet add package CounterStrikeSharp.API.Redux
```

[^1]: The only exception is three public `BasePlugin` fields that the framework uses for its own tracking: `Handlers`, `CommandListeners` and `EntityOutputHooks` have a different key type. Plugins have no normal reason to use them.

## About

CounterStrikeSharp is a server side modding framework for Counter-Strike 2. This project implements a .NET 10 scripting layer on top of a Metamod Source Plugin, allowing developers to create plugins that interact with the game server in a modern language (C#) to facilitate the creation of maintainable and testable code.

[Join the upstream CounterStrikeSharp Discord](https://discord.gg/eAZU3guKWU)

## Install

Download the latest build from [here](https://github.com/M-archand/CounterStrikeSharp/releases). (Download the with runtime version if this is your first time installing).

Detailed installation instructions can be found in the [getting started guide](docfx/docs/guides/getting-started.md).

## What works?

These features are the core of the platform and work pretty well/have a low risk of causing issues.

- [x] Console Commands, Server Commands (e.g. css_mycommand)
- [x] Chat Commands with `!` and `/` prefixes (e.g. !mycommand)
- [x] Fake Console Variables (commands which mimic ConVar behaviour as these have not been fully reverse engineered) 
- [x] Game Event Handlers & Firing of Events (e.g. player_death)
  - [x] Basic event value get/set (string, bool, int32, float)
  - [x] Complex event values get/set (ehandle, pawn, player controller)
- [x] Game Tick Based Timers (e.g. repeating map timers)
  - [x] Timer Flags (REPEAT, STOP_ON_MAPCHANGE)
- [x] Listeners (e.g. client connected, disconnected, map start etc.)
  - [x] Client Listeners (e.g. connect, disconnect, put in server)
  - [x] OnMapStart
  - [x] OnTick
- [x] Server Information (current map, game time)
- [x] Schema System Access (access player values like current weapon, money, location etc.)

## Links

- [Join the upstream Discord](https://discord.gg/eAZU3guKWU): Ask questions, provide suggestions
- [Read the upstream docs](https://docs.cssharp.dev/): Plugin guides, hello world plugin example
- [NuGet package](https://www.nuget.org/packages/CounterStrikeSharp.API.Redux): API package for plugin projects
- [Changelog](CHANGELOG.md): Changes in each release
- [Builds](https://github.com/M-archand/CounterStrikeSharp/actions): Download latest unstable dev snapshot
- [Install Docs](docfx/docs/guides/getting-started.md): Installation instructions
- [Example Plugin](managed/TestPlugin/TestPlugin.cs): Test plugin with basic functionality

### Basic Example with Game Event & Console Commands

```csharp
using CounterStrikeSharp.API.Core;

namespace HelloWorldPlugin;

public class HelloWorldPlugin : BasePlugin
{
    public override string ModuleName => "Hello World Plugin";

    public override string ModuleVersion => "0.0.1";

    public override string ModuleAuthor => "roflmuffin";

    public override string ModuleDescription => "Simple hello world plugin";

    public override void Load(bool hotReload)
    {
        Logger.LogInformation("Plugin loaded successfully!");
    }

    [GameEventHandler]
    public HookResult OnPlayerConnect(EventPlayerConnect @event, GameEventInfo info)
    {
        // Userid will give you a reference to a CCSPlayerController class
        Logger.LogInformation("Player {Name} has connected!", @event.Userid.PlayerName);

        return HookResult.Continue;
    }

    [ConsoleCommand("css_issue_warning", "Issue warning to player")]
    public void OnCommand(CCSPlayerController? player, CommandInfo command)
    {
        Logger.LogWarning("Player shouldn't be doing that");
    }
}
```

## Credits

A lot of code has been borrowed from [SourceMod](https://github.com/alliedmodders/sourcemod) as well as [Source.Python](https://github.com/Source-Python-Dev-Team/Source.Python), two pioneering source engine plugin frameworks which this project lends a lot of its credit to.
I've also used the scripting context & native system that is implemented in [FiveM](https://github.com/citizenfx/fivem) for GTA5. Also shoutout to the [CS2Fixes](https://github.com/Source2ZE/CS2Fixes) project for providing good reverse-engineering information so shortly after CS2 release.

## How to Build

Building requires CMake.

Clone the repository

```bash
git clone https://github.com/M-archand/CounterStrikeSharp
```

Init and update submodules

```bash
git submodule update --init --recursive
```

Make build folder

```bash
mkdir build
cd build
```

Generate CMake Build Files

```bash
cmake ..
```

Build

```bash
cmake --build . --config Debug
```

License
-------
CounterStrikeSharp is licensed under the GNU General Public License version 3. A special exemption is outlined regarding published plugins, which you can find in the [LICENSE](LICENSE) file.

<img src="https://repobeats.axiom.co/api/embed/a96f228b8fa98c032070fa8dd831c967334ee553.svg" width="100%" />

