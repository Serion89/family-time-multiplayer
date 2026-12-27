# How it works

## In short

1. **One host.** One player's game is the real world. The others are guests.
2. **Joining copies the world.** The host's game makes a save in the background and sends it. The guest's game loads it like a
   normal save. That is why both start with exactly the same trees, buildings, items and pups.
3. **After that only changes travel.** When someone places a wall, the mod sends "wall, here, turned like this", and every game
   places the same wall with the game's own code.
4. **You never wait for the host.** Your own actions happen at once on your screen. The host checks them afterwards and passes
   them on. If two players grab the same item, the first one to reach the host keeps it.
5. **Moving things are sent many times per second.** Players, loose items and pups are corrected all the time, so small
   differences disappear by themselves.
6. **After a night everyone gets a fresh copy**, because a night changes too much to describe piece by piece.

The mod does not change any file of the game's code. It is one extra DLL that the game loads at the start.

The rest of this page is for people who want to read or change the code. See also the
[AI and developer guide](AI_DEVELOPMENT_GUIDE.md).

## Code

| Folder | Content |
| --- | --- |
| `src/Core` | `Plugin` (entry point, input), `Session` (state machine, handshake, players), `GameAccess` (all reflection), config, log |
| `src/Net` | Byte reader and writer, packet ids, `ITransport`, TCP, LAN discovery |
| `src/Sync` | One module per kind of world state, and `WorldTransfer` for the whole world |
| `src/Players` | Position sync, the man (built in code), companions |
| `src/Ui` | `Menu` adds pages to the game's book out of copies of its own buttons and fields. `Hud` shows chat and name tags |
| `src/Api` | Everything third-party mods may use |

`GameAccess` is the only file that uses private members of the game. After a game update, start there: missing members are
named in the log.

## Loading

The game starts `FamilyTimeMP.Plugin.Initialize` because the installer adds the DLL to `ScriptingAssemblies.json` and the method
to `RuntimeInitializeOnLoads.json`. No game code is changed.

## Session

```
Guest: Offline -> Connecting -> Downloading -> LoadingWorld -> InWorld -> Offline
Host:  Offline -> OpeningWorld -> InWorld -> Offline
```

The host is always player 1 and has the final word. Guests apply their own actions at once, so nothing feels delayed, and
send them to the host, which checks them and passes them on.

### Handshake

1. Host: `Challenge` with protocol version, game build and a random number.
2. Guest: `Hello` with name, color, hash of its player key, `SHA-256(random number + password)` and its mods.
3. Host: `Welcome` with the player list, or `Reject` with a sentence for the player.

Until `Hello` is accepted, the host ignores everything else and closes the connection after 15 seconds.

### Joining a running world

1. The host sends `WorldMark`. From here on the guest buffers every world change.
2. The host saves a snapshot, without the fade of a normal save, together with the network ids of all items and pups.
3. The guest downloads the file, loads it like a normal save, assigns the ids and replays the buffered changes.

Because every change is safe to apply twice, it does not matter whether the snapshot already contains it. The same path is used
after a night, when the host loads another save and for *Refresh world*.

## Sync modules

| Module | Notes |
| --- | --- |
| `BuildSync` | Finished blueprints are only removed remotely. The new part arrives on its own |
| `TerrainSync` | The game applies edits a frame later, so echoes are recognised by value |
| `PropSync`, ground effects | The game's events name a cell but not its content. It is read back from the GPU |
| `ItemSync` | Physics ids are reused by the game, so items get ids of their own. Resting items are repeated slowly, which heals differences |
| `CreatureSync` | Pups live on the GPU. Positions are read asynchronously, and copies are pulled towards the host's |
| `TimeSync` | The guest's `DayManager` is off, and the host's clock is applied |

`Session.Applying` is above 0 while a change from the network is applied. Events that the game raises then are not sent back.

## Packets

TCP, each packet prefixed with its length (4 bytes, little endian, at most 1 MB). The first byte is the `PacketType` in
[Protocol.cs](../src/Net/Protocol.cs). State that is repeated anyway (positions, item moves) is dropped when a connection is
congested. World changes never are. Raise `Protocol.Version` whenever a payload changes.

## Known weak spots

- Wild animals, enemies and the story's Wolf Mama are simulated by every game on its own.
- Contents of cauldrons, wells and other stations travel only with a full copy of the world.
- A guest that sleeps gets the host's world again, because only the host can end a day.
- Traffic is not encrypted, and a guest with a modified game can send false positions or items. Play with people you trust.
- The host's game stops for a moment when someone joins, because the game's own save code runs on the main thread. Numbers are in
  [Testing and benchmarks](TESTING.md).
