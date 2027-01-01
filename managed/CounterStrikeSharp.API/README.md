# CounterStrikeSharp.API.Redux

API for writing Counter-Strike 2 server plugins in C#, built from [M-archand's fork of CounterStrikeSharp](https://github.com/M-archand/CounterStrikeSharp).

This is an unofficial package. The official one is [CounterStrikeSharp.API](https://www.nuget.org/packages/CounterStrikeSharp.API).

## Requirements

- Your plugin must target `net10.0`.
- The server must run [this fork](https://github.com/M-archand/CounterStrikeSharp/releases), ideally the same version as this package or newer.

## Install

```shell
dotnet add package CounterStrikeSharp.API.Redux
```

If your project already references `CounterStrikeSharp.API`, replace that reference. Namespaces and the assembly name are the same, so most plugins need no code changes.

## Example

```csharp
using CounterStrikeSharp.API.Core;

namespace HelloWorldPlugin;

public class HelloWorldPlugin : BasePlugin
{
    public override string ModuleName => "Hello World Plugin";
    public override string ModuleVersion => "0.0.1";

    public override void Load(bool hotReload)
    {
        Console.WriteLine("Hello World!");
    }
}
```

## Using libraries that depend on CounterStrikeSharp.API

Some libraries, such as CS2MenuManager, also install the official package. Add this line so that your project always compiles against this one:

```xml
<PackageReference Include="CounterStrikeSharp.API" Version="1.0.381" ExcludeAssets="all" />
```

The version must be at least the one the library requires.

## Links

- [Changelog](https://github.com/M-archand/CounterStrikeSharp/blob/main/CHANGELOG.md)
- [Issues](https://github.com/M-archand/CounterStrikeSharp/issues)
- [CounterStrikeSharp documentation](https://docs.cssharp.dev/) (written for the official version)

## License

GPL-3.0, with an exception that allows plugins to use the MIT license. See [LICENSE](https://github.com/M-archand/CounterStrikeSharp/blob/main/LICENSE).
