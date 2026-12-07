# BoundlessTool

A console program for working with Boundless Black 2 saves from the command line. It uses `PKHeX.Core` directly, so it runs on Windows, Linux and macOS. What the project does is described in the [main README](../README.md), and how it works in [docs/TECHNICAL.md](../docs/TECHNICAL.md).

Run it from the repository root:

```
dotnet run --project PKHeX.BoundlessTool -- <command> <arguments>
```

| Command | What it does |
| --- | --- |
| `info my.sav` | Shows a summary of the save, with a "Game safety" line that lists Pokémon the game can't handle. |
| `selftest my.sav` | Runs the 261 built-in checks against the save. |
| `roundtrip my.sav` | Writes the save back unchanged and reports any bytes that differ. |
| `repair in.sav out.sav` | Fixes the block checksums, the module digests, the backup copy and moves the game doesn't have. |
| `flags my.sav [--all]` | Lists the event flags that are set, or every named flag with `--all`. |
| `setflag in.sav out.sav 0x3400 1` | Sets (1) or clears (0) a flag. The number can be decimal or hex. The hack's own flags are `0x3000-0x3FFF` and `0x4400-0x45FF`. |
| `trainer my.sav` | Shows the Battle Points and the Game Corner coins. |
| `trainer in.sav out.sav --bp 9999 --coins 50000` | Sets them (Battle Points 0-9999, coins 0-50000). |
| `pwt my.sav` | Shows the World Tournament win counters, including the wins in the six tournaments the hack adds, which tournaments they open, and whether the second reception desk is open. |
| `pwt in.sav out.sav --unlock-champions` | Raises the World Leaders wins to 10. `--unlock-all` opens every tournament, `--hall-of-fame` sets the Entered Hall of Fame flag (2400) that the second desk waits for, and `--set World=10` sets any counter by name or number (0-9999 wins). `--set Kalos=3` does the same for one of the hack's own tournaments (Kalos, Alola, Heroes, Rivals, Villains, Professors). The options can be combined. |
| `learnset <species>` | Prints the stats, abilities (including those of forms that have their own) and level-up moves of a species, given as an English name or a National Dex number. Takes no save. |
| `inject in.sav out.sav --level 8 --box 1` | Builds six Pokémon from a fixed list (Dhelmise, Finizen, Larvesta, Rookidee, Impidimp, Teddiursa) and puts them into a box. `--date YYYY-MM-DD` sets the date they were met. It began as the first test of writing Pokémon into a save, and it shows how to build one in code. |

The commands that change a save write the result to a new file and leave the input alone.

## Data generation

`DataGeneration/extract_rom_data.py` regenerates the data files embedded in `PKHeX.Core` from a ROM. `update-rom-data.bat` in the repository root runs it. With `--icon-sheet icon-check.png` it also draws every Pokémon icon it found into one picture, so the result for a new ROM can be looked over.

`DataGeneration/boundless_event_flag_usage.csv` lists, for every event flag and variable, the rule that produced its name and the scripts and map events behind it.
