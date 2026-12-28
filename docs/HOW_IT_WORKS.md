# How it works

## In short

1. **One host.** One player's game is the real world. The others are guests.
2. **Joining copies the world.** The host's game makes a save in the background and sends it. The guest's game loads it like a
   normal save. That is why both start with exactly the same trees, buildings, items and creatures.
3. **After that only changes travel.** When someone places a wall, the mod sends "wall, here, turned like this", and every game
   places the same wall with the game's own code.
4. **You never wait for the host.** Your own actions happen at once on your screen. The host checks them afterwards and passes
   them on. If two players take the same thing, the first one to reach the host keeps it, and nothing is doubled.
5. **Moving things are sent many times per second.** Players, loose items and creatures are corrected all the time, so small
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
| `src/Players` | Position sync, the man (built in code), Wolf Mamas, the night, what pups say |
| `src/Ui` | `Menu` adds pages to the game's book out of copies of its own buttons and fields. `Hud` shows chat and name tags |
| `src/Api` | Everything third-party mods may use |

`GameAccess` (with its other parts, `GameAccessPlay.cs` and `GameAccessCreatures.cs`) is the only class that uses private members of the game. After a game update, start there: missing members are
named in the log.

## Loading

The game starts `FamilyTimeMP.Plugin.Initialize` because the installer adds the DLL to `ScriptingAssemblies.json` and the method
to `RuntimeInitializeOnLoads.json`. No game code is changed.

## Session

```
Guest: Offline -> Connecting -> Downloading -> LoadingWorld -> InWorld -> Offline
                      ^                                        |
                      +------------- Reconnecting <------------+   (connection lost)
Host:  Offline -> OpeningWorld -> InWorld -> Offline
```

The host is always player 1 and has the final word. Guests apply their own actions at once, so nothing feels delayed, and
send them to the host, which checks them and passes them on.

### Handshake

1. Host: `Challenge` with protocol version, game build and a random number.
2. Guest: `Hello` with name, color, hash of its player key, `SHA-256(random number + password)`, a random number of this
   running game and its mods.
3. Host: `Welcome` with the player list, or `Reject` with a sentence for the player.

Until `Hello` is accepted, the host ignores everything else and closes the connection after 15 seconds.

### Joining a running world

1. The host sends `WorldMark`. From here on the guest buffers every world change.
2. The host saves a snapshot, without the fade of a normal save, together with the network ids of all items and creatures.
3. The guest downloads the file, loads it like a normal save, assigns the ids and replays the buffered changes.

Because every change is safe to apply twice, it does not matter whether the snapshot already contains it. The same path is used
after a night, when the host loads another save and for *Refresh world*.

### A lost connection

A guest who was in the world tries to get back five times, after 1, 2, 4, 8 and 8 seconds. *Leave* stops it, and so does
going to the menu. A kick, a refusal and a closing host end the session at once, because the host says so before it closes.
The guest returns to the place where it was. A loss while the game is loading a world is not retried.

The host may not have noticed that the old connection is dead. When the same running game joins again with the right password,
the new connection replaces the old one. Another game with the same player key, for example a copied `config.ini`, is turned
away, so that two of them cannot keep pushing each other out.

## Two players at the same moment

Taking something often creates something else: a removed wall gives back material, an eaten fruit leaves a seed. When two
players do that within one network round trip, both games create the by-product. To stop that:

- Everything a game changes in one frame carries the same **action number**.
- When the host gets a removal of something that another player has just removed, or of an item in somebody else's hands, it
  refuses the whole action: it deletes what the action created, also what arrived earlier, and gives back what the action used.
- A new part that overlaps one that another player built a moment ago is refused.
- The host's own actions always win. In case of doubt the host accepts.

See [Actions.cs](../src/Sync/Actions.cs).

## Movement

Positions carry the sender's clock. The receiver shows the other player a little late and evenly spaced as the samples were
taken, not as they arrived ([MotionBuffer.cs](../src/Players/MotionBuffer.cs)). The delay is at least `interpolation_delay`
and grows with the measured jitter up to 0.35 seconds. When samples stop, the body goes on for at most 0.1 seconds.

## Router

With `upnp = yes` the host asks the router to open the game's TCP port, for one hour at a time, and removes the opening when
the world closes. It runs on its own thread ([Upnp.cs](../src/Net/Upnp.cs)). The game has no HTTP classes and no `SendTo`, so
it uses plain sockets and, for the search, `ws2_32.dll`.

## Sync modules

| Module | Notes |
| --- | --- |
| `BuildSync` | Finished blueprints are only removed remotely. The new part arrives on its own |
| `TerrainSync` | The game applies edits a frame later, so echoes are recognised by value |
| `PropSync`, ground effects | The game's events name a cell but not its content. It is read back from the GPU |
| `ItemSync` | Physics ids are reused by the game, so items get ids of their own. Resting items are repeated slowly, which heals differences |
| `CreatureSync` | Pups, animals, fish, food, bowls, seeds and enemies. See below |
| `TimeSync` | The guest's `DayManager` is off, and the host's clock is applied |
| `StationSync` | Cauldrons, wells and doors. See below |
| `SocialSync` (in `src/Players`) | Held tools, sleeping, building previews, handing over items, high five |

`Session.Applying` is above 0 while a change from the network is applied. Events that the game raises then are not sent back.

## Creatures

Everything that lives in the game's GPU buffers is one kind of thing to `CreatureSync`: pups, animals, fish, food, bowls,
seeds and enemies. Only the players' own bodies and Wolf Mama are handled elsewhere.

- The id is the host's handle. The world copy gives a guest equal handles.
- The game has no creation event. `BufferRelayoutUtil.onRelayout` tells which instances are new, and the frame before
  tells the action number. A guest reports what it made; the host makes its own and answers with the id. A creature that
  is found by the position read without one is reported after two seconds.
- Removing carries the action number. If somebody else was first, the whole action is refused, so there is one set of
  loot, one handful of berries and one finished dish.
- The host's simulation leads. A guest's own game may kill, eat or remove a creature that no player of that machine is
  at. Such a removal is not sent, its loot is deleted, and the creature comes back with the host's next position.
- A guest leads its own pups, what it carries, commands or fishes with, and what its commanded pups carry. What the guest's
  pups were sent to attack is the guest's kill.
- Damage before the kill is not shared: every game counts its own hits. The first kill that reaches the host counts.
- All positions are read with one GPU request. At most 400 creatures are sent at a time, in turn.
- Soup in a bowl is sent as full or empty, so it is never doubled. A tied animal is an item: which animal it is travels
  with `ItemAnimal`, so that it can be set free or cooked by everybody.
- The animals of a day appear when a chunk is first seen. Only the host's game does that, also around the guests.
- A guest does not run the tutorial.

## Whose pup is whose

Every pup belongs to one player. Only this player can call and command it. The game of this player leads it, so there it
behaves exactly as without the mod, and the other games follow.

- The host knows the owners and sends the list of all pups that are not its own (`PupOwners`) when it changes and when a guest
  has loaded the world.
- On every other machine the pup is locked with the game's own pup lock, which keeps it out of calls, attacks and work. So
  friends' pups show the lock icon. The mod takes its locks away before anything is saved.
- When a guest locks or unlocks an own pup, its game tells the host (`PupLocks`). The host sends these locks along with the
  owners and saves them, so they outlive a night, a new connection and a restart.
- A friend's pup within 60 m is placed every frame along the way it took in its owner's game, about a quarter of a second
  late ([PupPath.cs](../src/Sync/PupPath.cs)). It also gets the speed, which the game uses to choose between standing, walking
  and running. A pup that rests is left alone until it is 0.3 m off. Beyond 60 m, or with more than 200 such pups in motion,
  the position is only corrected a few times per second.
- Everybody may pick a pup up. While it is held, only the holder says where it is.
- A pup that a guest makes is the guest's. A friend who has no pup yet gets `starter_pups` of them on arrival. Pups that are
  born in a night go in turn to the players whose Wolf Mama was in bed.
- The host looks after the pups of a friend who is not there. The owners are kept in the host's save as a section of its own,
  `familytimemp.pups` (`PupLedger`). The game ignores it when the mod is not installed.
- Only the owner names a pup. The box for the name stays closed for a friend's pup, and the host refuses such a name.
- The bed only counts the player's own pups. Each player's game reports whether some of them are awake, and the host starts the
  night with that.

**Switched off for now** (`CreatureSync.SaysUncle`), because the sound is not good enough yet:
a pup in the hand of a player it does not belong to says "Uncle!" (`PupVoice`, `UncleWord`). The game has no such sound and its
Unity cannot read or make clips. So three clips of pup words (*mama*, *uppie*, *wahoo*) play together, and a sound filter lets
only a short part of each through. If the clips or the filter are missing, there is only the bubble.

## Guests who may not build

`guests_can_build = no` protects buildings, terrain, trees and planting. A guest can still use doors, eat (also from a
cauldron), draw water, pick berries, fish and do everything with creatures and items. Cut grass gives the guest the
grass, but the grass stays where it is.

## Cauldrons, wells and doors

Cauldrons and wells raise no events, so the small state table is compared four times per second.

- A guest whose hands changed (a log, a bowl, a bucket) sends the cauldron before and after. The host adds the difference to
  its own state, so two players who add at the same time both count. A change from the guest's own simulation only counts
  where it goes further than the host, so it is not counted twice. The host's state is then sent to everyone and wins.
- When two players take the last portion at once, the first one keeps it. The host tells the other how many portions were
  gone already, and that game empties the bowls it filled last.
- A guest's well sends the amount of water that the hands moved. Other differences are set back to the host's value.
- The game shows a station's state by swapping the building part, which `BuildSync` sees as a removal and a new part.
  A removal of a station part is therefore held for one frame: a new part of the same kind in the same place cancels both.
- A door is sent as "from this part to that part". The other games swap it and play the sound. The part that only exists
  during the animation is not sent.
- When `guests_can_build` is `no`, guests can still open doors, eat from a cauldron and draw water from a well. See below.

Water that is poured on the ground or scooped from it is **not** shared: the game raises no event for it, and a changed bucket
does not say which cell was used.

## Players

- Every position update carries the held tool, whether the player uses it and whether the player sleeps.
- While a player aims with the blueprint tool, the part and cell are sent at most five times per second. The others draw the
  game's preview mesh there in the player's color.
- The interact key is a request to the host, which checks the distance. It hands over the held item (into the other player's
  hand if that is free, else to their feet) or answers with a high five.

## Wolf Mama

The game knows one Wolf Mama, `WolfMama.ActiveInstance`, and every machine keeps its own. So every player has one, and only
her owner can carry, command and put her to bed.

- Her owner sends position, rotation, walking speed, current animation and mood ten times per second while something changes, else
  once per second. The others show a puppet: a copy of their own Wolf Mama without scripts, with a tail and ears in the color of
  her player (`MamaPaint`). Unity would stop her animation while no camera sees her, so `Unseen` switches that off on both sides.
- The events inside her animations (clapping, voice, roar) reach `MamaPuppet`, which plays the sound. On the host her roar
  also stops the attackers near her.
- A guest loads the host's world, and with it the host's Wolf Mama. The guest's own is then put back to where she stood, or
  next to the player.

## The night

- A bed asks its questions through the game's prompt. `NightSync` puts itself between the prompt and the bed. After the last
  "yes" the player is in bed, which travels with the position, and the bed is kept from starting the night.
- When every player who is in the world is in bed, the host's bed starts the night as usual. Pups are born when the Wolf
  Mama of any player is in bed.
- Walking 2 m away or answering "no" gets a player up. Players who are still loading do not hold up the night.

## Packets

TCP, each packet prefixed with its length (4 bytes, little endian, at most 1 MB). The first byte is the `PacketType` in
[Protocol.cs](../src/Net/Protocol.cs). State that is repeated anyway (positions, item moves) is dropped when a connection is
congested. World changes never are. Raise `Protocol.Version` whenever a payload changes.

Item moves and creature positions are repeated all the time, so they use short forms: item positions in steps of 1/256 m, rotations
in 4 bytes, speed only when the item moves. Creatures that rest are sent every 6 seconds. World changes are sent exactly.

## Known weak spots

- An action is everything of one frame. In the rare case that two unrelated things happen in one frame and one of them is
  refused, both are undone.
- A creature that comes back from a chunk that was out of view has a new handle. It is recognised by its kind and place,
  so two of the same kind close together can swap ids, and hunger or a name with them.
- Creatures far from the host are stored away in the host's game and stand still there, also while a guest is next to
  them. A guest's changes of their place do not reach the host's save.
- Whether a creature that a guest's game removed was the player's doing is judged by what is near.
- A flash flood appears at random on every machine.
- Stations other than cauldrons, wells and doors travel only with a full copy of the world. So does water on the ground.
- Whether a guest's change of a cauldron came from its hands or from its own simulation is judged by the hands changing in the
  same quarter second. A wrong guess can count one ingredient or portion twice.
- The night relies on private members of the game's bed and prompt. If an update renames them, only the host's bed ends the
  day, and a guest that sleeps gets the host's world again.
- A guest's Wolf Mama scares enemies through the host's copy of her, so her roar works a moment late.
- Traffic is not encrypted, and a guest with a modified game can send false positions or items. Play with people you trust.
- The host's game stops for a moment when someone joins, because the game's own save code runs on the main thread. Numbers are in
  [Testing and benchmarks](TESTING.md).
