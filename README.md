<p align="center"><img src="docs/images/logo.svg" alt="Family Time Multiplayer Mod" width="480"></p>

<p align="center">Play Family Time together: one player opens a world, friends join it.</p>

> [!WARNING]
> **This mod is new and may be buggy.** It has passed automatic tests on one PC, but few real play sessions so far. Keep a copy of saves
> you care about. If something breaks, [please report it](https://github.com/Serion89/family-time-multiplayer/issues/new/choose).
> Every report helps.

> [!IMPORTANT]
> **Pups are the only creatures that are shared.** Chickens, pigs, fish, enemies, berries, grass, meat, bowls and other food are
> separate for every player: if you kill a chicken or pick a berry, your friends still see theirs.

This is an unofficial fan mod. The developer of Family Time did not make it and does not support it. It contains no game
files, so you need your own copy of the game.

![Another player with their pup and Wolf Mama](docs/images/friend.jpg)

## What the mod includes

- **Your world, shared.** Play a new world, a saved one or the one you are in, with up to 32 players (8 by default).
- **Building together.** Parts, blueprints, digging, trees, bushes, rocks and planted seeds.
- **Shared pups.** Feed them, name them, pick them up. Everyone sees the same.
- **Shared building materials** such as logs and stones. Carry them, drop them, throw them.
- **Visible friends** with names, shirt colors and a personal pup and Wolf Mama that follow them.
- **Its own pages in the game's book.** Join, open a world, see who is there, visit or remove players.
- **Chat** with speech bubbles.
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

1. Download `FamilyTimeMP-1.0.0.zip` from [Releases](https://github.com/Serion89/family-time-multiplayer/releases).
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

Without such an app, the host has to forward TCP port 7777 in the router. Set a password then: the mod does not encrypt its
traffic, and anyone who finds an open port can try to join.

| Key | Action |
| --- | --- |
| F4 | Open the book at the Multiplayer page |
| T | Chat |

## What does not work yet

- **Animals and enemies** are not shared: chickens, pigs, fish and everything hostile. Every player has their own.
- **Food and small things** are not shared: berries, grass, cord, seeds, bones, meat and bowls.
- **The story's Wolf Mama** is not shared.
- **Cauldrons, wells and other stations** only update their contents after a night or with *Refresh world*.
- **Only the host can end the day.** Afterwards everyone gets a fresh copy of the world, with a short loading screen.
- **The host's game stops for a moment** when someone joins.
- **If the host's game closes**, the world is as old as its last save. It is saved every 5 minutes and with *Close to friends*.

## Coming features

Planned for the next versions. Not in the download yet, and the list can change.

- **Shared animals and enemies.** Everyone sees the same chicken, and when one player kills it, it is gone for all.
- **Shared food and gathering:** berries, grass, seeds, meat, soup and bowls.
- **Shared cauldrons and wells.** Cook together in one pot.
- **Hand things to a friend**, or give a high five.
- **Emotes:** wave, point, cheer and sit.
- **Marks** that show everyone the place you mean, and arrows to friends who are out of view.
- **See what friends do:** the tool in their hand and what they are about to build.
- **Smoother movement** on uneven connections.
- **Automatic reconnect** after a lost connection.
- **Optional router setup (UPnP)** for hosting without a VPN app.

## How well is it tested?

90 automatic checks with two and three real copies of the game pass, on **one PC**. We have **not** tested two separate PCs,
real internet connections, more than three players or long sessions. Details: [Testing and benchmarks](docs/TESTING.md).

## Benchmark

Measured with an existing world of 985 building parts, 243 items and 166 pups, two games on one laptop (Ryzen 7 7840HS,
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
