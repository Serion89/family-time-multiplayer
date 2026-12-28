<p align="center"><img src="docs/images/logo.svg" alt="Family Time Multiplayer Mod" width="480"></p>

<p align="center">Play Family Time together: one player opens a world, friends join it.</p>

> [!WARNING]
> **This mod is new and may be buggy.** It has passed automatic tests on one PC, but few real play sessions so far. Keep a copy of saves
> you care about. If something breaks, [please report it](https://github.com/Serion89/family-time-multiplayer/issues/new/choose).
> Every report helps.

This is an unofficial fan mod. The developer of Family Time did not make it and does not support it. It contains no game
files, so you need your own copy of the game.

![Another player with a pup and a Wolf Mama. The picture is from version 1.0.0.](docs/images/friend.jpg)

## What the mod includes

- **Your world, shared.** Play a new world, a saved one or the one you are in, with up to 32 players (8 by default).
- **Building together.** Parts, blueprints, digging, trees, bushes, rocks and planted seeds.
- **Shared items and animals.** Carry logs and food, hunt, fish and feed. Everyone sees the same.
- **Pups of your own.** Only you can call and command yours. You may pick up a friend's pup.
- **Cook and build together.** Cauldrons, wells and doors are shared. You see the tool a friend holds and what they are about
  to build.
- **Hand things over** or high five (H).
- **Find each other.** Arrows point to friends out of view, and marks name what they point at.
- **Visible friends** with names and shirt colors.
- **A Wolf Mama for every player.** Only you can carry and command yours. Your friends see and hear what she does,
  with a tail and ears in the color of your shirt.
- **Sleep together.** The night starts when every player is in bed.
- **Its own pages in the game's book.** Join, open a world, see who is there, visit or remove players.
- **Chat** with speech bubbles.
- **Point and wave.** Mark a spot for everyone, or wave, point, cheer and sit.
- **Smooth movement** of other players, also on an uneven connection.
- **No doubled items** when two players take the same thing at the same moment.
- **Reconnects by itself** after a lost connection.
- **Optional router setup (UPnP)** for hosting without a VPN app. Off by default.
- **LAN games appear by themselves**, also in Hamachi and Radmin VPN networks.
- **Password, player limit** and a switch that stops guests from building.
- **Safe saves.** The shared world is saved as `MP_<name>`. Your singleplayer saves are not changed.
- **You return to where you left** when you join the same world again.
- **Support for other mods** through an API, and no other mod is needed.

| In the table of contents | Join or open a world | Your name and shirt |
| --- | --- | --- |
| ![The book](docs/images/contents.jpg) | ![The Multiplayer pages](docs/images/menu.jpg) | ![The You page](docs/images/you.jpg) |

![A friend walking at sunrise](docs/images/walking.jpg)

## Install

1. Download the newest `FamilyTimeMP` zip from [Releases](https://github.com/Serion89/family-time-multiplayer/releases). Until 1.1.0 is
   there, you can [build it yourself](docs/AI_DEVELOPMENT_GUIDE.md).
2. **Extract** the zip into any folder. Do not start the installer inside the zip.
3. Close the game and run `Install.cmd`. If it asks for the game, select `FamilyTime.exe`.
   Windows may warn about an unknown file. The installer is a readable script: `setup.ps1`.
4. Start the game, press any key and choose **Multiplayer** in the Table of Contents.

Every player needs the **same game build and the same mod version**. The mod was made for Episode 3, build 108, on Windows.

**Update:** run the new `Install.cmd`. Do the same after a game update.
**Remove:** run `Uninstall.cmd`. Your worlds and settings stay.

## Play

**Open a world:** *Multiplayer*, right page. Choose a world and a name, then *Open World*.

**Join a friend:** *Multiplayer*, left page. Click their world, or enter their address and password.

**In the same house (LAN):** nothing to set up.

**Over the internet:** use an app that puts you in one virtual network. Everyone installs the same one and joins the same
network, then the host opens a world.

| App | Address of the host |
| --- | --- |
| [Hamachi](https://vpn.net) | `25.x.x.x` |
| [Radmin VPN](https://www.radmin-vpn.com) | `26.x.x.x` |
| [Tailscale](https://tailscale.com) | `100.x.x.x` |
| [ZeroTier](https://www.zerotier.com) and others | shown in the app itself |

The host's Multiplayer page shows the address for the first three. These apps count as a public network in Windows, so allow
Family Time for **public** networks in the Windows Firewall as well.

Without such an app, the host has to forward TCP port 7777 in the router, or switch on *Open my router automatically (UPnP)*
on the host page. Set a password then: the mod does not encrypt its traffic, and anyone who finds an open port can try to
join.

| Key | Action |
| --- | --- |
| F4 | Open the book at the Multiplayer page |
| T | Chat |
| G | Mark the point you look at |
| H | Give the held item to the player you look at, or high five (press within 2 seconds of each other) |
| Z, X, C, V | Wave, point, cheer, sit |

## What is new in 1.1.0

Everyone in a session needs this version. The full list is in the [changelog](CHANGELOG.md).

- **Animals, enemies, fish, food, bowls and seeds are shared.** When one player kills a chicken, it is gone for all.
- **Pups of your own.** Only you can call, command and name yours. A friend without pups gets three. Friends' pups walk evenly,
  and pups you locked stay locked after a night.
- **A Wolf Mama for every player**, with a tail and ears in the color of the player. She comes along when a friend joins, and
  keeps moving when her player looks away.
- **One night for all.** It starts when every player is in bed.
- **Cauldrons, wells and doors** are shared, and so are unlocked blueprints.
- **Hand things over**, high five, wave, point, cheer, sit and mark places.
- **Reconnects by itself**, moves smoothly on uneven connections, and can open the router's port (UPnP).

## Limits and known bugs

- **Not explained yet:** in one test with visible windows, a held item was not in the hand, a friend walked unevenly and a chicken was
  missing for the other player. The same checks pass in tests without windows.
- **Animals far away from the host** stand still in the host's world, also when a guest is next to them.
- **Flash floods** appear at random for every player.
- **Water on the ground** and **stations other than cauldrons, wells and doors** only update after a night or with
  *Refresh world*.
- **After a night** everyone gets a fresh copy of the host's world, with a short loading screen.
- **The host's game stops for a moment** when someone joins, longer in big worlds.
- **If the host's game closes**, the world is as old as its last save. It is saved every 5 minutes and with *Close to friends*.
- **Up to 32 players** can be allowed, but only three were ever tested together.
- **The connection is not encrypted.** Use a password, or an app such as Radmin VPN or Tailscale.
- **Everyone needs the same game build and mod version.** Only Episode 3, build 108, on Windows was tested.
- **Other mods** that change the world only for their own player can make two players see different things. *Refresh world* helps.

Found something else? [Please report it](https://github.com/Serion89/family-time-multiplayer/issues/new/choose).

## What may come next

Ideas, not promises. The order can change.

- Friends' pups that call you "Uncle!" when you pick them up. It is in the code, but switched off until it sounds right.
- Animals that also move when only a guest is near them.
- The same floods and water for everybody.
- The other stations.
- A night without the loading screen.
- Tests on two separate PCs, over the internet and with more players.

## How well is it tested?

Version 1.1.0 was tested with real copies of the game, all on **one PC**. The test with three players passes (51 checks). The test
with two players has **not had a full clean pass yet**: the last hidden run passed 184 of 186 checks, and the bug behind the other two
is fixed. A run with visible windows failed five more, about held items, even walking and a chicken. Nobody knows why yet. We have
**not** tested two separate PCs, real internet connections, more than three players or long sessions. Details:
[Testing and benchmarks](docs/TESTING.md).

## Benchmark

Version 1.0.0, measured with an existing world of 985 building parts, 243 items and 166 pups, two games on one laptop (Ryzen 7 7840HS,
RTX 4060 Laptop). [How it was measured](docs/TESTING.md#benchmark)

| | Host | Guest |
| --- | --- | --- |
| Time the mod needs per frame | 0.03 to 0.16 ms | 0.06 to 0.28 ms |
| Data sent while standing still | 21 KB/s | 0.5 KB/s |
| Joining, world copy of 14 MB | stops for about 0.3 s | 3 to 4 s |

Joining takes longer over the internet: 14 MB have to be sent first. On a PC that was short of memory it took 10 s, and the
host stopped for 1.6 s.

## Report a bug

[Open a bug report](https://github.com/Serion89/family-time-multiplayer/issues/new/choose) and tell us what you did, whether you
were host or guest, and which version you have. Please add the log: `FamilyTime_Data/Multiplayer/multiplayer.log`.

| Problem | Try this first |
| --- | --- |
| No Multiplayer in the Table of Contents | Run `Install.cmd` again and check the folder it names |
| "Could not reach ..." | Check the address and the firewall of the host |
| "Port 7777 is already in use" | Change `port` in `config.ini` |
| Something looks different for two players | *Refresh world* on the guest's Multiplayer page |

## Documentation

- [How it works](docs/HOW_IT_WORKS.md)
- [Testing and benchmarks](docs/TESTING.md)
- [Settings](docs/CONFIG.md)
- [Make your own multiplayer mod](docs/MODDING.md)
- [Change this mod: guide for AI agents and developers](docs/AI_DEVELOPMENT_GUIDE.md)

## License

The code is under the [MIT license](LICENSE). Family Time, its logo and its characters belong to the game's developer. The
mod logo and the pictures of the game are not covered by the MIT license.

---

## Maintainers & Owners

<div align="center">
  <table>
    <tr>
      <td align="center" width="240">
        <a href="https://github.com/Ciel-441">
          <img src="https://avatars.githubusercontent.com/u/327354846?v=4" width="96" height="96" alt="Ciel" /><br />
          <sub><b>Ciel</b> (@Ciel-441)</sub>
        </a><br /><br />
        <a href="https://github.com/Ciel-441">
          <img src="https://img.shields.io/badge/GitHub-Ciel--441-181717?style=flat-square&logo=github" alt="Ciel-441" />
        </a>
      </td>
      <td align="center" width="240">
        <a href="https://github.com/Serion89">
          <img src="https://avatars.githubusercontent.com/u/205588838?v=4" width="96" height="96" alt="Serion" /><br />
          <sub><b>Serion</b> (@Serion89)</sub>
        </a><br /><br />
        <a href="https://github.com/Serion89">
          <img src="https://img.shields.io/badge/GitHub-Serion89-181717?style=flat-square&logo=github" alt="Serion89" />
        </a>
      </td>
    </tr>
  </table>
</div>
