# Making a multiplayer mod

A multiplayer mod is a DLL in `FamilyTime_Data/Multiplayer/Mods`. It can react to players, send its own messages, add chat
commands, decide who may join, or replace the network connection. You do not have to change this mod or the game.

A complete example is [HelloMod.cs](../examples/HelloMod/HelloMod.cs).

## The smallest mod

```csharp
using FamilyTimeMP;

public sealed class MyMod : IMultiplayerMod
{
    public string Id { get { return "yourname.mymod"; } }
    public string Version { get { return "1.0.0"; } }
    public bool RequiredForEveryone { get { return false; } }

    public void OnLoad()
    {
        MultiplayerApi.PlayerJoined += player => MultiplayerApi.ShowMessage("Welcome, " + player.Name);
    }

    public void OnUpdate() { }
}
```

Set `RequiredForEveryone` when the game would break if only some players had the mod. A player without it, or with another
version, is then refused with a message that says what is missing.

## Compile it

The game's assemblies are *stripped*: methods the game does not use are gone, and calling one fails only when the game runs.
Always compile against the DLLs in `FamilyTime_Data/Managed` and not against normal .NET or Unity references, so that the
compiler finds this for you. `Invoke-Compiler` in [tools/build.ps1](../tools/build.ps1) shows the options. For one file:

```powershell
$m = "D:\Games\Family Time\FamilyTime_Data\Managed"
dotnet "<sdk>\Roslyn\bincore\csc.dll" /target:library /langversion:7.3 /nostdlib+ /noconfig `
  "/r:$m\mscorlib.dll" "/r:$m\System.dll" "/r:$m\System.Core.dll" "/r:$m\UnityEngine.CoreModule.dll" `
  "/r:$m\Assembly-CSharp.dll" "/r:$m\FamilyTimeMP.dll" /out:MyMod.dll MyMod.cs
```

## Players and events

`MultiplayerApi` is the whole public API. Use it on the main thread.

| Member | Use |
| --- | --- |
| `InSession`, `IsHost`, `LocalPlayerId` | Current state |
| `Players` | Id, name, color, position and ping of everyone |
| `SessionStarted`, `SessionEnded` | You entered or left a shared world |
| `PlayerJoined`, `PlayerLeft` | |
| `ChatReceived` | Runs for everyone |
| `ChatFilter` | Runs on the host. Return `false` to swallow a message, for example a command |
| `JoinFilter` | Runs on the host. Return a sentence to refuse a player, `null` to accept |
| `Teleport`, `ShowMessage` | Affect the local player only |
| `GetSetting`, `SetSetting` | Your own section in `config.ini` |

## Messages

```csharp
MultiplayerApi.OnMessage("yourname.mymod", (sender, message) =>
{
    int amount = message.Int();
    string item = message.String();
});

MultiplayerApi.Send("yourname.mymod", new ByteWriter().Int(3).String("berry"));
```

- Read values in the order in which you wrote them.
- Messages from guests go to the host only. If other guests need them, the host sends them on.
- The host can address one player: `Send(channel, data, playerId)`.
- `reliable: false` is for values you send many times per second. They may be dropped on a slow connection.
- The host must check what guests send. A guest can run a modified game.
- `ByteReader` throws when a message is too short. The mod catches and logs it.

## World changes are already shared

If your mod changes the world on one machine through the game's normal managers, such as `World.buildPartManager`,
`World.rigidTransformManager` or `World.heightfield`, the change reaches everyone. Do it on **one** machine only,
normally the host:

```csharp
if (MultiplayerApi.IsHost) World.rigidTransformManager.Spawn(prefab, position, rotation);
```

## Another network connection

Everything runs over one `ITransport`. Implement it to use a relay, Steam or another multiplayer framework instead of TCP:

```csharp
public void OnLoad() { MultiplayerApi.UseTransport(() => new MyRelayTransport()); }
```

[ITransport.cs](../src/Net/ITransport.cs) describes what each method must do, and [TcpTransport.cs](../src/Net/TcpTransport.cs) is
the default. All players need the same transport, so set `RequiredForEveryone`. The factory runs once per connection, so
again for each try to reconnect: return a new object every time.

## Living with other mods

This mod is built to stay out of the way, and yours can do the same:

- It does not patch or replace any game assembly. It only adds its own DLL.
- Install and uninstall touch only its own entries in the game's lists, in any order with other mods.
- Its objects are called `FamilyTimeMP ...`, and it blocks no keys except the two in `config.ini`.
- Two mods that both synchronise the same world cannot run in one session. Use only one of them at a time, on different ports
  if needed.

## Versions

`MultiplayerApi.ApiVersion` goes up when something is added. Public members are not removed or changed within one major
version. Everything marked `internal` can change at any time. If you need something that is internal, open an issue.
