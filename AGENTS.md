# Instructions for AI agents

Read [docs/AI_DEVELOPMENT_GUIDE.md](docs/AI_DEVELOPMENT_GUIDE.md) before you change anything. It has the rules, a map of the code, a recipe
for new features, and how to build and test. [docs/HOW_IT_WORKS.md](docs/HOW_IT_WORKS.md) explains the design.

The most important rules:

- Never add game files or decompiled game code to this repository.
- Compile only with `tools/build.ps1`, against the DLLs of the game.
- Test only in separate copies of the game, never in the one somebody plays with.
- Say honestly what you tested and what you did not.
