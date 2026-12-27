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
| host | guests_can_build | yes | `no` protects buildings, terrain and plants |
| host | autosave_minutes | 5 | 0 turns it off |
| game | companions | yes | A personal pup and Wolf Mama follow every player. Decoration, only on your screen |
| game | name_tags | yes | |
| keys | menu, chat | F4, T | Key names of the Unity Input System, for example `Backquote` or `Numpad0` |
| tuning | player_rate | 20 | Updates per second, 5 to 60 |
| tuning | item_rate | 10 | 2 to 30 |
| tuning | creature_rate | 5 | 1 to 15 |
| tuning | interpolation_delay | 0.12 | Seconds. Raise it if other players stutter |
| ui | chat_scale | 1 | Size of chat and name tags, 0.6 to 1.6 |

The rates are what this machine sends, so the host's values matter most. Sections of other mods are kept.
