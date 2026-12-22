# PKHeX for Boundless Black 2

![License](https://img.shields.io/badge/License-GPLv3-blue.svg)

[PKHeX](https://github.com/kwsch/PKHeX) is a save editor for the main Pokémon games. It doesn't know Boundless Black 2, the Black 2 ROM hack that adds Pokémon, moves, abilities and items from later generations. This fork adds the hack's data and its save format. You can edit your Pokémon and your progress in the hack's saves, and the game accepts what you write back.

Everything else in PKHeX is unchanged.

## Features

- Opens the hack's `.sav` files (1 MiB) with the party and all 40 PC boxes.
- All 1,025 species with their forms: Mega Evolutions, Primal Reversions, Gigantamax forms and regional forms.
- The hack's own moves, items and abilities. Move types, power, accuracy and PP are read from the ROM, and moves the hack hasn't implemented are hidden.
- Each form's own ability where it has one, such as Soul Engine on Mega Magearna or Molten Core on Mega Heatran.
- Pokémon and item pictures from the ROM: the boxes show the game's own icons.
- Event flags named after what the game's scripts do with them (item balls, trainers, visited towns, story progress), including the flags the hack added.
- Battle Points and Game Corner coins.
- Pokémon World Tournament wins, with one-click unlocks for the Champions Tournament and for every other tournament.
- Protection against Pokémon that make the game crash when the PC opens (see below).

## Download

Get the latest version from the [Releases](../../releases) page and unpack it anywhere. The program is a single `PKHeX.exe` for 64-bit Windows. Nothing else needs to be installed.

To build it yourself, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and double-click `build-windows.bat`. The program ends up in `publish\PKHeX.exe`.

This fork doesn't check for updates. The original PKHeX shows a notice when a new release comes out and links to its download page, and an official build can't open the hack's saves.

## Using it

1. Copy your save somewhere safe before you start.
2. Start PKHeX, choose File > Open and pick the hack's `.sav` file.
3. Make your changes.
4. Choose File > Export SAV and put the file back where your emulator or flash cart keeps the save.

On export, PKHeX recalculates the block checksums and the two SHA-256 digests the hack adds, and refreshes the backup copy inside the file. If one of them is wrong, the game calls the save corrupted. A save that you open and export without changing anything comes out identical to the original.

Where to find the extras:

- Event flags: the Event Flags button in the save editor panel, next to Trainer Info and Pokédex. Each flag starts with its number, and the search box filters by name.
- Battle Points and coins: Trainer Info. BP is in the group with the badges, and Coins is the box right under it. The + button next to Coins fills the Coin Case to 50,000. The game only lets you use the coins while the Coin Case is in your Key Items.
- World Tournament: the PWT Records button, after Join Avenue and Medals. It lists the win counters the game opens its tournaments from, and the win counts of the six tournaments the hack adds (Kalos Leaders, Alola Leaders, Heroes, Rivals, Villains and Professors). Unlock Champions Tournament raises the World Leaders wins to 10 and Unlock all tournaments opens every tournament. Most tournaments are offered at the second reception desk in the lobby, and that desk stays closed until the Entered Hall of Fame event flag (2400) is set, so the window offers to set it. Boundless Black 2 opens the Champions Tournament after a single World Leaders win. The original games want ten.
- ROM pictures: Options > Settings > Sprite > `UseRomSprites`. It is on by default. Turn it off to get PKHeX's own sprites.

This is meant for your own game. Please don't use edited Pokémon in trades or battles with people who don't know about it.

## Pokémon the game can't handle

The game trusts whatever it reads from a PC box. If a Pokémon has a move or a species that isn't in the game's tables, the game stops with its error screen as soon as the PC shows that Pokémon. If it sits in the first slot of the box the PC opens on, that happens the moment you open the PC.

PKHeX deals with this in two ways:

- Moves the game doesn't have are removed from every Pokémon you write to the save, and again from the whole save when you export it. A message after the export lists what was changed.
- A species the game doesn't have can't be repaired, because there is nothing to turn it into. PKHeX lists these Pokémon when you open the save. Delete them in the editor.

## Known limits

- Seasons can't be changed from the save. The game reads the console's clock at every map change and overwrites the stored season. To get another season, change the date on the DS or in the emulator: Spring is January, May and September; Summer is February, June and October; Autumn is March, July and November; Winter is April, August and December.
- The hack's extended Pokédex isn't edited. A Pokémon you add with PKHeX isn't registered in it until you see or catch it in the game.
- Legality checking is approximate. PKHeX checks stats, EVs, abilities, forms, held items, balls and the moves the hack has implemented, using the learnsets from the ROM. It doesn't know where a Pokémon can be caught or which TM, tutor and egg moves it can learn. Passing means a Pokémon is internally consistent. It might still be impossible to obtain in the game.
- Mega, Primal and Gigantamax forms pass the legality check outside of battle, because the hack keeps them. Other battle-only forms, such as Zen Mode and Shields Down, are still judged by the official rules.
- The hack's own ability and location names are English only.
- ROM pictures are 32×32 pixels scaled up and look blockier than PKHeX's own sprites. The game has no shiny icons, so a shiny Pokémon only gets PKHeX's star.
- Don't drag a Pokémon out of the editor with Ctrl held down. That writes an encrypted file (`.ek5`), and PKHeX can't reliably recognize encrypted Gen 5 Pokémon files. Upstream PKHeX has the same limit.
- If you switch between a Boundless save and a normal Gen 5 save in one session and anything looks off, restart PKHeX.

## Command-line tool

`PKHeX.BoundlessTool` is a small console program built on the same code. It shows a summary of a save, repairs one, lists and sets event flags, sets Battle Points and coins, shows and sets World Tournament wins, prints a species' learnset and runs the project's self-test. The commands are listed in [its README](PKHeX.BoundlessTool/README.md).

## Updating for a new ROM version

Species, forms, moves, items, learnsets, locations, ability names and the pictures are read from the ROM, not typed in. When a new version of the hack comes out:

1. Join the ROM parts into one file if it came in pieces, for example `copy /b part1+part2 boundless.nds`.
2. Run `update-rom-data.bat "C:\path\to\boundless.nds"`. It needs Python 3 and takes a few seconds. It also writes `icon-check.png`, a picture of every Pokémon icon it found, so you can look the result over.
3. Run `build-windows.bat` again.

The current data comes from a later build of the Definitive Edition ("Background Border 33"), with 822 moves and TMs up to TM199. A new-game save from that build was edited, loaded in an emulator, saved by the game and read back. The game keeps TM96 to TM199 and HM07 as bits of the extension module; PKHeX shows them in the TM pocket with the others. What the extractor reads, and the few limits that would need a code change, are described in [docs/TECHNICAL.md](docs/TECHNICAL.md#updating-for-a-new-rom-version).

## More documentation

- [docs/TECHNICAL.md](docs/TECHNICAL.md): how the save is laid out, how the hack's data is handled, how the game crash was found, how event flags are named, and how the project is tested.
- [PKHeX.BoundlessTool/README.md](PKHeX.BoundlessTool/README.md): the console tool.

## Reporting problems

Open an issue on this repository. Say which ROM version you play, what you did and what happened, and copy any message PKHeX showed. If you can share the save, attach it.

## Credits and license

- PKHeX is the work of [Kurt (kwsch)](https://github.com/kwsch) and its contributors. This fork starts from [commit ab1e177](https://github.com/kwsch/PKHeX/commit/ab1e177f18e2f998c89568114b358044744eeb10).
- Boundless Black 2 is made by its own authors.
- QR code generation comes from [QRCoder](https://github.com/codebude/QRCoder) ([MIT](https://github.com/codebude/QRCoder/blob/master/LICENSE.txt)). The shiny sprites come from [pokesprite](https://github.com/msikma/pokesprite) ([MIT](https://github.com/msikma/pokesprite/blob/master/license.md)). The Pokémon Legends: Arceus sprites come from the [National Pokédex - Icon Dex](https://www.deviantart.com/pikafan2000/art/National-Pokedex-Version-Delta-Icon-Dex-824897934) project and its contributors.

This is an unofficial project. It isn't affiliated with or endorsed by the authors of Boundless Black 2, the PKHeX team, Nintendo, Creatures or Game Freak. Pokémon and Pokémon character names are trademarks of Nintendo, Creatures and Game Freak.

The repository doesn't contain the ROM or any save files. The data files in `PKHeX.Core/Resources` (names, stats, learnsets, locations and the icon images) were extracted from the ROM.

PKHeX is licensed under the GPL-3.0, and so is this fork. See [LICENSE](LICENSE).
