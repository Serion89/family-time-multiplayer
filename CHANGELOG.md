# Changelog

## 1.1.0

All players need this version. It was tested with up to three copies of the game on one PC, not completely:
see [Testing](docs/TESTING.md).

- Other players move smoothly on uneven connections.
- Two players taking the same thing at the same moment no longer doubles items.
- A guest who loses the connection gets back by itself, to the same place.
- New: mark a point for everyone (G), and wave, point, cheer and sit (Z, X, C, V).
- New: cauldrons, wells and doors are shared between world copies.
- New: you see the tool a friend holds, and a preview of what they are about to build.
- New: hand the held item to a friend, or high five (H).
- New: marks name what they point at, arrows point to friends out of view, and you are told who is in bed.
- Less network traffic for moving items and pups.
- New: animals, fish, food, bowls, seeds and enemies are shared, not only pups. Fishing, hunting, fetch and feeding give
  one result for everybody.
- New: the night starts when every player is in bed. Walk away from the bed to get up again.
- New: every player has a Wolf Mama of their own. Only her owner can carry and command her, and everybody sees and hears
  what she does. Her roar also drives enemies away when she belongs to a guest.
- Two players who take the last portion of soup at the same moment no longer both get it.
- New: every player has pups of their own. Only you can call and command them, and they behave as in the normal game. A
  friend without pups gets three from the host's world, and pups of a night go to those whose Wolf Mama was in bed.
- Friends' pups walk evenly instead of jumping, and pups that you lock in a friend's world stay locked after a night and when
  you come back.
- New: only the owner of a pup can give it a name.
- New: a friend's Wolf Mama has a tail and ears in the color of the friend's shirt. She is next to the friend soon after joining.
- The bed only asks about your own pups.
- Removed: the extra pup that followed every player. It was only decoration and could not be picked up. The setting
  `companions` is gone with it.
- New: blueprints that one player unlocks are unlocked for everybody.
- Other mods no longer react to the blueprints of friends, which could leave players with different buildings.
- A guest no longer runs the tutorial, and a night played on a guest's machine no longer ends in its own game over.
- With `guests_can_build = no`, guests can now use doors, eat, draw water and pick berries.
- New, off by default: the host can ask the router to open the port (UPnP). Not yet tried on a real router.

## 1.0.0

First release.
