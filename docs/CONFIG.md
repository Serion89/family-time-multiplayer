# Settings

`FamilyTime_Data/Multiplayer/config.ini` is created at the first start. Close the game before you edit it. Most values can
also be changed on the Multiplayer pages. A wrong value falls back to its default.

| Section | Key | Default | Meaning |
| --- | --- | --- | --- |
| player | name | Player | Up to 20 characters |
| player | key | random | Identifies you to hosts, so you return to your last position. Keep it private |
| player | color | CCA378 | Color of your shirt, `RRGGBB` |
| join | address, port, recent | | Filled in by the menu |
| host | world | Our World | Name of the shared world. Its save is `MP_<name>` |
| host | password | empty | Empty means no password |
| host | port | 7777 | TCP |
| host | max_players | 8 | 2 to 32, including the host |
| host | show_on_lan | yes | Announce the game on the local network (UDP 7778) |
| host | guests_can_build | yes | `no` protects buildings, terrain, trees and planting. Doors, food, water and berries still work |
| host | autosave_minutes | 5 | 0 turns it off |
| host | upnp | no | Ask the router to open the port while you host. Some routers have UPnP switched off |
| host | starter_pups | 3 | A friend without pups gets this many on arrival, 0 to 50 |
| game | name_tags | yes | |
| game | player_arrows | yes | An arrow at the edge of the screen points to players who are far or out of view |
| keys | menu, chat | F4, T | Key names of the Unity Input System, for example `Backquote` or `Numpad0` |
| keys | marker | G | Show others the point you look at |
| keys | interact | H | Hand the held item to the player you look at, or high five |
| keys | wave, point, cheer, sit | Z, X, C, V | Emotes. A key that the game itself uses is ignored |
| tuning | player_rate | 20 | Updates per second, 5 to 60 |
| tuning | item_rate | 10 | 2 to 30 |
| tuning | creature_rate | 5 | 1 to 15 |
| tuning | interpolation_delay | 0.12 | Smallest delay in seconds. It grows by itself, up to 0.35, on an uneven connection |
| ui | chat_scale | 1 | Size of chat and name tags, 0.6 to 1.6 |

The rates are what this machine sends, so the host's values matter most. Sections of other mods are kept.
