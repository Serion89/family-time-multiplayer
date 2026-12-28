# Guide for changing the mod

For AI coding agents and developers who want to fix, improve or extend Family Time Multiplayer. Read this page and
[How it works](HOW_IT_WORKS.md) first. If you only want to add something **on top**, you may not need to change this mod at all:
see [Making a multiplayer mod](MODDING.md).

## Rules that keep it working

1. **Compile only against the game's own DLLs** (`FamilyTime_Data/Managed`). The game was built with unused code removed, so many
   normal .NET and Unity methods do not exist. `tools/build.ps1` does this, and a missing method becomes a compiler error instead of
   a crash in the game. The C# version is 7.3.
2. **Never put game files into the repository**: no DLLs, no assets, no decompiled code.
3. **Private members of the game belong in `src/Core/GameAccess.cs`** and its second part
   `GameAccessPlay.cs`, nowhere else. Look them up with the helpers there, and handle
   the case that a member is missing.
4. **The host decides.** In `Handle`, the host validates a guest's packet, applies it and passes it on. Never trust an index, a
   position or a length from the network.
5. **Do not echo.** A change that came from the network must not be sent back. Check `Session.IsLocalAction` in event handlers. Some
   game events arrive a frame later: then compare values or count expected events, as `TerrainSync` and `CreatureSync` do.
6. **Applying a change twice must be harmless.** Changes are replayed after a world copy that may already contain them.
7. **All game and Unity calls run on the main thread.** Only `TcpTransport`, `LanDiscovery` and `Log` use other threads.
8. **Never save over a player's own saves.** Shared worlds are `MP_<name>`. A guest's copy is `MP_Guest` and is deleted.
9. **Raise `Protocol.Version`** when a packet changes, and never reuse a packet number.
10. **The menu lives in the game's book.** Use `UiKit`, which copies the game's own buttons and fields. No separate windows.

## Where to change what

| I want to ... | Look at |
| --- | --- |
| sync another kind of thing | a new module in `src/Sync`, see the recipe below |
| change a page of the menu | `src/Ui/Menu.cs`, one method per page |
| change chat or name tags | `src/Ui/Hud.cs` |
| change the player's look or walk | `src/Players/PapaModel.cs`: bodies are stacks of rings |
| change whose pup is whose, or their locks | `src/Sync/PupFamilies.cs`, in saves `src/Sync/PupLedger.cs` |
| change how friends' pups move | `src/Sync/PupPath.cs`, `CreatureSync.WalkPups` |
| change what pups say | `src/Players/PupVoice.cs`, `src/Players/UncleWord.cs` |
| change how Wolf Mama is shown to the others | `src/Players/MamaSync.cs`, `MamaPuppet.cs` and `MamaPaint.cs` there, `src/Core/Unseen.cs` |
| change when the night starts | `src/Players/NightSync.cs` |
| add a setting | `src/Core/ModConfig.cs`: field, `Get` in the constructor, `put` in `Save`, and a row in `docs/CONFIG.md` |
| change joining, passwords, kicking | `src/Core/Session.cs` |
| change how the world is copied | `src/Sync/WorldTransfer.cs` |
| use another connection than TCP | implement `src/Net/ITransport.cs` |
| offer more to other mods | `src/Api/MultiplayerApi.cs`. Only add, do not change what exists |
| repair the mod after a game update | the log names missing members, then fix `GameAccess.cs` |

## Recipe: sync something new

Example: the contents of cauldrons.

1. **Find out how the game does it.** Decompile your own copy of `Assembly-CSharp.dll`, for example with ILSpy, and look for the
   manager class, an event that fires on every change, and a public method that sets the state. Keep the decompiled code out of the
   repository.
2. **Add packet types** in `src/Net/Protocol.cs`. Numbers 30 to 49 are changes that must arrive: they are buffered while a guest
   loads. Numbers 50 to 59 are repeated states that may be dropped. Raise `Protocol.Version`.
3. **Write the module** in `src/Sync`:

   ```csharp
   internal sealed class CauldronSync : SyncModule
   {
       public CauldronSync(Session session) : base(session) { }

       public override void Begin() { /* subscribe to the game's event */ }
       public override void End() { /* unsubscribe; the objects may be destroyed already */ }

       private void OnChanged(int cauldron, int soup)
       {
           if (Session.IsLocalAction)
               Session.SendWorld(Protocol.Packet(PacketType.Cauldron).Int(cauldron).Int(soup));
       }

       public override bool Handle(PacketType type, int sender, ByteReader reader)
       {
           if (type != PacketType.Cauldron) return false;
           int cauldron = reader.Int(), soup = reader.Int();
           // 1. Validate both numbers and return true if they are wrong.
           // 2. As host, pass it on:
           if (Session.IsHost) Session.SendWorld(Protocol.Packet(type).Int(cauldron).Int(soup), sender);
           // 3. Set the state with the game's own method.
           return true;
       }
   }
   ```

4. **Register it** in the constructor of `Session`, in the list `_modules`.
5. **Test it in both directions** in `tests/PilotMod.cs`: the host changes something and the guest sees it, then the other way round,
   and for guests among each other in the scenario for three players.
6. **Update** the table "What is shared" in the README, and [Testing](TESTING.md) if you measured something.

A module must not send every frame. Collect changes and send them about 10 times per second.

## Build and test

You need Windows, a copy of the game and a .NET SDK. A Unity editor brings one.

```powershell
.\tools\build.ps1 -GameDir "D:\Games\Family Time"
.\tests\run.ps1 -HostDir C:\test\a -GuestDir C:\test\b                         # two players
.\tests\run.ps1 -HostDir C:\test\a -GuestDir C:\test\b -ThirdDir C:\test\c     # three players
.\tests\run.ps1 -HostDir C:\test\a -GuestDir C:\test\b -Save C:\saves\big.family   # costs in a big world
.\tests\logic.ps1 -GameDir C:\test\a                                                   # no game is started
.\tests\pictures.ps1 -GameDir C:\test\a -OutDir C:\test\pictures               # look at the menu and the models
```

- The folders must be **separate copies** of the game that you do not play with. The tests install the mod there and create worlds.
- Run one scenario at a time. Each one starts two or three games.
- Look at the pictures after every change of the menu or the models. The tests cannot see that something is ugly.
- The log is `FamilyTime_Data/Multiplayer/multiplayer.log`.
- If you did not run a test, say so. Do not write "tested" into the docs for something nobody tried.

## Traps in this game

- `BitConverter.ToSingle`, `Vector3.ClampMagnitude`, `Mathf.PI`, `Mesh.RecalculateNormals`, `UdpClient`, `TcpListener`, `float.Parse(string)` and
  many others were removed from the game. The existing code shows the replacements.
- Item ids of the game are physics shape ids. They differ on every machine and are reused. Use the ids of `ItemSync`.
- `RigidTransform` overloads `==`: all destroyed items are equal. Compare with `ReferenceEquals`.
- Pups live in GPU buffers. Read them with `AsyncGPUReadback`. An immediate read stops the whole game.
- Animals far from the camera are stored away and have no valid handle for a while. That is not a deletion. Pups are never
  stored away.
- `AudioClip.GetData`, `SetData` and `Create` were removed. Sounds can only be changed while they play, with
  `OnAudioFilterRead`, which runs on another thread.
- The game reloads its scene when a new game starts, which destroys every manager. Modules get `End` and `Begin` around that.
- Components on copied objects run `Awake` at once if the parent is active. Copy below an inactive parent.
- The game normally pauses when its window is in the background. `src/Core/Background.cs` prevents that during a session.

## Ideas that are still open

- Water on the ground, and stations other than cauldrons, wells and doors, between two world copies
- Encryption
- A connection without a VPN app, for example a relay as an `ITransport`
- Compressing the world copy
- Translations
