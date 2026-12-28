# Testing and benchmarks

What was really tested, and what was not. December 2026, Family Time Episode 3, build 108.

## Version 1.1.0

`tests/run.ps1` starts real copies of the game without a window, on **one PC**. A test mod plays each side and compares what they see.

| Test | Result |
| --- | --- |
| Two players, no window | **2 of 186 checks failed**: two players both got the last portion of soup. Fixed since, and confirmed in the next run |
| Two players, visible windows | **5 checks failed**, see below |
| Three players | passed, 51 checks, shortly before the soup was fixed. One of the three games had another mod installed |
| Without the game | passed, 76 checks |

**What the two-player test covers:**

- Joining, a wrong password, the search in the network, the *Join* button.
- Parts, blueprints, items, terrain and pups in both directions.
- Pups of your own, starter pups, names that only the owner may give, carrying a friend's pup, locks after a night and after
  coming back.
- Two players who take, build or grab the same thing at the same moment, also the last portion of soup.
- Cauldrons, wells, doors, handing over an item, markers and waving.
- A chicken killed by the host, and one killed by the pups of the guest. Afterwards both games count the same animals and food.
- A Wolf Mama for both, next to her player soon after joining, who moves while nobody looks at her.
- The night that waits for everybody.
- A cut and a silently dead connection, garbage connections, an uneven connection.
- UPnP against a pretend router.

**Real bugs that these runs found, now fixed:** a guest got one starter pup less than the setting says, two players could both get the last portion of soup when one was far from the cauldron, a Wolf Mama stood still for
the others while her player did not look at her, and a mod that reacts to every blueprint changed those of friends as well.

**Not explained yet.** The run with visible windows failed at: an item in the host's hand (three checks), even walking of the host on a bad
line, and a chicken that the guest did not get in time. All of them passed in the runs without a window. The window or real input may
be the reason, or a bug. After the last change there was no complete run without a window.

Some runs failed because of the test itself, for example because it compared two different chickens. Those checks were corrected.

**By hand:** two short sessions in which one person hosted and a test program (`tests/FriendBot.cs`) joined from a second copy of the
game on the same PC. Friends' names, bodies, pups and Wolf Mamas were visible.

**No test case:** fishing, fetch, tied animals, building previews, tools, the lying pose, the high five, pups born in a night with
several players, spawning around guests, and thousands of creatures at once.

**Never tested on a real router.** UPnP has only talked to `tests/fake_igd.py` on the same PC.

### Checked without the game

`tests/logic.ps1 -GameDir <folder>` runs parts of the mod on .NET Framework, with the game's Unity math assemblies: the jitter
buffer, the short number forms, UPnP, cauldrons, the decisions about creatures, the owners and the way of pups, the filters of "Uncle!" (switched off) and
the color of Wolf Mama. All 76 checks passed. The movement numbers come from a simulation, not from a network: a
walk of 30 seconds, 20 samples per second, each 40 to 140 ms late, shown at 60 frames per second.

The same is done for a friend's pup that walks 10 m, with 5 positions per second: its largest step in one frame went from 0.85 m to
0.07 m. At 4 m/s, 0.06 m is an even walk.

| | 1.0.0 method | 1.1.0 |
| --- | --- | --- |
| Error of the speed on screen (walking at 4 m/s) | 3.52 m/s | 0.12 m/s |
| Frames that visibly stutter | 607 | 0 |

The largest errors of the short forms in 100,000 random values: position 3.34 mm, rotation 0.235 degrees, speed 0.33 cm/s.

## Not tested

Nobody has checked these yet. They may work, or not.

- **Two separate PCs.** Every test ran two or three copies of the game on the same PC.
- **Real internet connections**, with their delays and lost packets, and real sessions over Hamachi, Radmin VPN or Tailscale. We only
  saw that the world is announced in a Radmin VPN network.
- **More than three players.** The limit of 32 is what the code allows, not a promise.
- **Long sessions.** The longest automatic test takes about three minutes.
- **Big families** of several hundred pups. The largest world had 166.
- **Playing by hand.** The tests press the mod's buttons and call the game's own functions. They do not chop a tree with the mouse.
- **Some parts of the mod itself:** feeding pups, rain, removing a player, *Refresh world*, and *Visit*. The code is there, but no
  test uses it.
- **Everything the game has.** Fishing, thirst and the tutorial were not tried with several players.
- **Other game builds, Mac and Linux.**

If you try one of these, please tell us how it went, also when it worked.

## Tested automatically (version 1.0.0)

`tests/run.ps1` starts real copies of the game without a window. A test mod plays each side and compares what they see.
All 90 checks passed. That number includes simple steps such as "the game reached the menu".

**Two players, 68 checks**

- The world is found on the network. *Open World* and *Join* are pressed on the real pages.
- A wrong password is refused with the reason.
- After joining, items, building parts, pups and the day are equal.
- Items, parts, blueprints, terrain and plants arrive in both directions, once, without echoes.
- Items and pups in a player's hands, and both players grabbing the same item.
- New and removed pups, and pups that move.
- Chat, messages of other mods, and the example mod.
- 6 seconds of garbage connections. The host keeps running and the guest stays connected.
- A new day with a new copy of the world. The guest stays where it was.
- Leaving, saving, joining again at the old position, and closing the world.

**Three players, 22 checks**

- What one guest does reaches the other guest.
- With building forbidden, a guest's part and digging are undone.
- One guest's game closes with an item in its hand. The others keep playing and the item falls down.
- One of the three games had another mod installed (a save system mod).

**By hand:** installing, installing again and removing the mod, also next to another mod. Pictures of the pages and the player model were
looked at.

The tests found real bugs that are fixed, for example two players holding the same item. More are probably left.

## Benchmark

Version 1.0.0. Version 1.1.0 has not been measured.

**World:** an existing save with 985 building parts, 243 items and 166 pups, 14.3 MB.
**PC:** laptop, Ryzen 7 7840HS, RTX 4060 Laptop, 16 GB, Windows 11. Host and guest ran on this PC at the same time.

| | Run A | Run B |
| --- | --- | --- |
| Conditions | earlier build, short of memory, larger picture | version 1.0.0, enough memory, 480 x 270 pixels |
| Mod per frame, host | 0.162 ms, at most 1.5 | 0.026 ms, at most 1.1 |
| Mod per frame, guest | 0.278 ms, at most 2.3 | 0.055 ms, at most 0.7 |
| Guest joins and loads the world | 10.4 s | 3.0 s |
| Longest stop of the host while the guest joins | 1.64 s | 0.32 s |
| Sent by the host | not measured | 21.1 KB/s |
| Sent by the guest | not measured | 0.5 KB/s |
| Distance between a pup at the host and its copy | 0.01 m on average | 0.01 m on average |

For comparison: at 60 frames per second, one frame has 16.7 ms.

How to read this:

- The time per frame only counts the mod's own code on the processor. It does not include work on the graphics card, or drawing the
  other players.
- Both players **stood still** for 10 seconds. Walking, carrying and building send more.
- Per guest, the host sends this amount again.
- Joining over the internet adds the time to send the world. At 10 Mbit/s, 14.3 MB take about 12 seconds.
- We do not list frames per second. Without a window they say nothing about real play.
- The longest stop comes from the game's own saving code.

Measure it yourself with your own save:

```powershell
.\tests\run.ps1 -HostDir C:\test\a -GuestDir C:\test\b -Save C:\saves\big.family
```
