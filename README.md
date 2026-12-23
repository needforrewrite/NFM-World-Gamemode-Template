# NFM World gamemode template

A starting point for an [NFM World](https://github.com/needforrewrite/NFM-World) gamemode.

## Set up

1. On GitHub choose **Use this template**, then clone your copy.
2. Install the [.NET 11 SDK](https://dotnet.microsoft.com/download).
3. Copy `Local.props.example` to `Local.props` and set `NfmWorldDir` to your game folder
   (or set the `NFMWORLD_DIR` environment variable).
4. Change `PluginId` in `MyGamemode.csproj`. It names the folder the game loads from.
5. Set `NfmWorldSdkVersion` in `Directory.Build.props` to your game's version. The default `*-*` takes the newest
   SDK, including development builds; a plugin built against another version may fail to load.

## Build and test

```sh
dotnet build
```

A build copies the plugin to `<game>/data/gamemodes/<PluginId>/gamemode.dll`. In the game, open the developer console
(`` ` `` by default; see Settings > Controls) and run:

```
gamemode my-gamemode [stage] [car] [bots] [key=value ...]
gamemode my-gamemode nfm2/1_introductory nfmm/radicalone 3 laps=1
```

To iterate, edit, `dotnet build`, and run the command again: the game loads the new file without restarting.
Load errors and your `Logging` output appear in the console.

The command runs both halves of your gamemode in-process, as singleplayer does. Settings you declare with
`GamemodeConfigProperty` are passed as `key=value`; unset ones take their first option.

## How it fits together

- `MyGamemode` runs on every client: it owns cars and physics, and reports what happened.
- `MyServerGamemode` runs on the server: it decides the result. Never trust a client's claim without checking it.
- They talk with TightPack records (`ClientEvent`, `ServerEvent`).

## Players and teams

```csharp
[assembly: Gamemode(Name = "Capture", Description = "...", MinPlayers = 2, Teams = 2)]
```

- `MinPlayers`: people needed to start, not counting bots. Above 1, the gamemode is only offered online.
- `Teams`: 2 to 4, or 0 for none. Players pick a team in the lobby. Read it from `Info.Team` on the client and
  `Team` on the server's player info; it starts at 1. `GamemodeTeams` has the names and colors.

## Publishing

Upload `gamemode.dll` on the Archive website with the type **Gamemode**. Only the assembly is published, not the rest
of the folder. Campaigns can then use it: pick it from the Archive tab of the campaign editor, or write
`gamemode(archive/<hash>)` in a campaign file. Free play and online lobbies list it under **More gamemodes**. Races in
a community gamemode earn no rating, items or achievements.


## Sandbox

Plugins run sandboxed: no file, network, process, thread, timer or reflection access, no `unsafe`, and no host
events. A forbidden call throws `SecurityException`, and IL that cannot be verified fails to load.

Simulation code must be deterministic: use `fix64` and `DeterministicRandom`, not `float` or `System.Random`.

## Testing against an unreleased game

In a checkout of the game, pack the SDK and build against it:

```sh
dotnet pack NFMWorld.PluginSdk -c Release -p:PackageVersion=0.0.1-local -o artifacts
cd <your plugin>
dotnet build -p:NfmWorldSdkVersion=0.0.1-local -p:RestoreAdditionalProjectSources=<game checkout>/artifacts
```

Then set `NfmWorldDir` to the game's build output, for example `<game checkout>/NFMWorld/bin/Debug/net11.0`.
