# Technical notes

These notes are for anyone changing the code or updating the data for a new ROM version. To use the program, read the [README](../README.md).

The game data comes from the Definitive Edition ("Background Border 33"). The game code that implements the save extension (module format, SHA-256 binding, flag and variable storage) is the same in 1.0.6, 1.0.8, 1.0.9 and the Definitive Edition, apart from moved call offsets.

## Where things are

| What | Where |
| --- | --- |
| Save class: layout, checksums, digests, extra boxes, extension module, event flags, Battle Points, coins | `PKHeX.Core/Saves/Boundless/SAV5B2W2Boundless.cs` |
| Save detection (size and block checksums), registered in `SaveUtil.CustomSaveReaders` | `PKHeX.Core/Saves/Util/Recognition/BoundlessB2Reader.cs` |
| Data tables, ID translation, the switch between hack and official tables | `PKHeX.Core/Saves/Boundless/BoundlessB2.cs` |
| Form numbering, move table, icon data | `BoundlessForms.cs`, `BoundlessMoveData.cs`, `BoundlessPokeIcons.cs`, `BoundlessItemIcons.cs` in the same folder |
| Guard against Pokémon the game can't handle | `BoundlessSaveGuard.cs` in the same folder |
| Items and bag | `PKHeX.Core/Items/ItemStorage5Boundless.cs`, `PKHeX.Core/Items/Bags/PlayerBag5Boundless.cs` |
| Ability extension of PK5, file type detection | `PKHeX.Core/PKM/PK5.cs`, `PKHeX.Core/PKM/Util/EntityFormat.cs` |
| Legality | `EncounterBoundless.cs` (Legality/Encounters/Templates/Gen5), `FormVerifier.cs` (Legality/Verifiers) |
| Event flag names | `PKHeX.Core/Resources/text/script/gen5/flags_boundless_en.txt`, read by `PKHeX.Core/Editing/Saves/Editors/EventOld` |
| Generated data | `PKHeX.Core/Resources/byte/boundless`, `PKHeX.Core/Resources/text/boundless` |
| Pictures from the ROM | `PKHeX.Drawing.PokeSprite/Util/BoundlessPokeSprite.cs`, `BoundlessItemSprite.cs` |
| Windows program | `Main.cs` (opening a save), `WinFormsUtil.cs` (report after export), `SpriteSettings.cs` (`UseRomSprites`), `SAV_SimpleTrainer.cs` (Coins box) |
| Console tool and ROM extractor | `PKHeX.BoundlessTool` |
| Update check (removed) | `UpdateUtil.cs` and `Main.CheckForUpdates` are deleted and `Program.cs` doesn't call them, so nothing is requested at startup. The only things the program fetches from the internet are a Showdown or Pokepaste team link and the address of a QR code image, and only when you import them. |

## The save file

### Layout

A save is 1 MiB (`0x100000`): the Black 2 / White 2 blocks in their original layout, plus the hack's own additions.

| Offset | Contents |
| --- | --- |
| `0x00000-0x25E00` | The blocks of a Black 2 / White 2 save, laid out as in `SaveBlockAccessor5B2W2`. Boxes 1 to 24 are at `0x400 + n * 0x1000`. |
| `0x25E00` | The hack's save ID block. |
| `0x25F00-0x35EF0` | Boxes 25 to 40, `0xFF0` bytes each, `0x1000` apart. |
| `0x35F00` | Names (`0x28` bytes each) and wallpapers (at `+0x280`) of boxes 25 to 40. |
| `0x36200` | Block checksum table: 90 values of 16 bits, with a footer CRC at `0x362C2`. |
| `0x80000`, `0xA0000` | Two journaled copies of the `B2DEXEXT` module (see below). |
| `0xC0000` | The `B2DEXNAV` module. PKHeX doesn't touch it. |
| `0xC5000` | Backup copy of everything from `0x0` to `0x362C4`. |

When the primary copy is damaged and the backup copy is intact, the reader opens the backup.

### Checksums and digests

The game refuses to load a save whose checksums or digests are wrong, and then wipes it. PKHeX recomputes all of them on export:

1. The 90 block checksums and the CRC of the checksum table.
2. The binding digest of the module, stored at `+0x34` of its header. It is a SHA-256 over the prefix `B2DEX-native-v2\0`, then, for each of the 90 blocks, its index (`u32`), its length (`u32`) and its data, then the checksum table including its footer.
3. The module digest at `+0x54`, a second SHA-256 over the header (with this field zeroed) and the payload.
4. The backup copy at `0xC5000`.

A save that is opened and exported without changes is written back identical to the original. `BoundlessTool repair` applies the same steps to a save that was edited with a tool that skipped them.

### The extension module

`B2DEXEXT` holds what the hack adds to the save. Each of the two copies has a region of `0x20000` bytes. A copy starts with a `0x80`-byte header: the magic `B2DEXEXT`, a version, the header size, the payload length (`+0xC`), a sequence number (`+0x14`), the binding digest (`+0x34`) and the module digest (`+0x54`). The payload follows, and the last 16 bytes of the region hold the commit marker `B2DEX-COMMIT-v1!`, which PKHeX leaves alone.

The active copy is the one whose binding digest matches the save. When neither does, as in a save that was edited by a tool that doesn't know about the binding, PKHeX takes the copy with the higher sequence number and repairs it. Only the active copy is updated.

The payload starts with `0x4000` bytes of extended Pokédex data (not edited), then a record count (`u32` at `0x44DC`), then `count * 0x14` bytes of records at `0x44E0`. After that comes a stream of chunks (`ITEM`, `EVNT`, `FUSN`, `TMHM`, `RGNF`, `RGNV`, `HVAR`), each as `tag[4]`, `u16` version, `u16` length and the data. The stream runs to the end of the payload.

Every chunk is optional, and the game only writes the ones that aren't empty. PKHeX creates a chunk that isn't in a save yet in the order the loader expects, and touches nothing else in the module. The game's own limit for the payload is `0x5658` bytes.

Inside the chunks the hack keeps event flags and event variables (called "works", 16 bits each). The game's address functions for them are in the ARM9 code, the one for works at `0x02203D2C`.

| Chunk | Data offset | Contents |
| --- | --- | --- |
| `EVNT` | `0x00-0x7F` | Flags `0x3000-0x33FF` |
| `EVNT` | `0x80-0x17F` | Works `0x5000-0x507F` (the Game Corner coins are work `0x5012`, the `u16` at data offset `0xA4`) |
| `RGNF` | whole chunk | Flags `0x3400-0x3FFF` |
| `RGNV` | `0x000-0x1FF` | Works `0x5100-0x51FF` |
| `RGNV` | `0x200-0x23F` | Flags `0x4400-0x45FF` |
| `HVAR` | whole chunk | Works `0x5080-0x50BF` |

The ranges of the three work chunks were confirmed in an emulator: values written into the chunks of a save turned up in the game's memory at the addresses that the game's variable function returns for those variable numbers.

## Species, forms and IDs

### Species numbering

The hack keeps the Generation 5 container formats, but species above 649 aren't in National Dex order in the ROM. Rookidee is 755 where its National Dex number is 821. PKHeX keeps National Dex numbers in memory and translates when slots are read and written (`BoundlessB2.ToNational` and `ToRaw`, driven by `speciesmap_boundless.pkl`). The ROM has 1,086 species slots (`RawSpeciesCount`) and the highest National Dex number is 1,025 (`MaxSpeciesID`). IDs 650 to 709 are unused. A raw ID that has no National Dex number is kept in memory as `0x8000 + raw`, so it can be shown and reported instead of being lost.

### Forms

Most forms use the official numbering, and the form names of PKHeX's newest context (`Gen9a`) apply to them. The differences:

- Gigantamax is an extra form with its own stats instead of a flag. `BoundlessForms.IsGigantamax` lists the 31 of them.
- Slowbro, Greninja, Zygarde, Magearna and Minior list their forms in another order than PKHeX does, and Pikachu has its own numbering for cosplay and caps. `BoundlessForms.GetOfficialForm` translates the hack's form number to PKHeX's. The form names, the pictures (`GetSpriteForm`) and the battle form check of the legality verifier all use it. Pikachu is handled by separate code in the names and the pictures.
- Forms that only exist as battle visuals or in the data of other regions (Alcremie decorations, the seven meteor colors of Minior) are collapsed.

### Moves

Move IDs follow the Generation 9 numbering. Type, category, power, accuracy, PP and priority come from the ROM's move table (`a/0/2/1`, 36 bytes per move), not from PKHeX's tables, which only know the Generation 5 moves and would show every newer move as Normal.

A move exists when the ROM gives it a name. The hack blanks the name and zeroes the data of the moves it hasn't implemented: 150 of the 919 IDs in the Definitive Edition (247 in v1.0.8). The legality check flags those 150. Of the 769 that exist, five are Z-Moves that no Pokémon can know. The move lists show the other 764 and the HaX list shows all 769. A later ROM version that implements more moves needs no code change.

### Items

The item table has 1,179 IDs, 877 of them with a name. Names, bag pockets (bits 7 to 10 of the `u16` at `+8` in the 36-byte entries of `a/0/2/4`), classification and bag capacities come from the ROM.

### Pictures

Pokémon icons are in `a/0/0/7`. The extractor reads the game's rules for choosing an icon from the ROM's code: the species by the hack's numbering, the form from the hack's table of 307 form records (or the original Black 2 form table for Unown, Rotom and Deerling, among others), the female picture where the game has one (Unfezant, Frillish, Jellicent), and the palette. All 1,025 species have an icon. Every Mega Evolution, Gigantamax form, Primal Reversion and regional form has a picture of its own. Forms without one show the first form's picture (the Arceus types, Genesect's drives, the Scatterbug and Spewpa patterns, Mothim's cloaks, Ash-Greninja, Zygarde 50%-C, Dusk Rockruff and Ice Silvally). The game does the same.

The icons are 32×32 pixels. `BoundlessPokeSprite` enlarges them 1.75× with nearest-neighbor sampling to fill the height of PKHeX's 68×56 sprite slot and centers them. Held-item markers and the shiny star are layered on top. Eggs keep PKHeX's own egg drawing over a faded copy of the species icon. `UseRomSprites` (on by default) switches the whole thing off.

Item icons come from `a/0/2/5`, as NCGR/NCLR pairs. Tables in the ARM9 code decide which pair belongs to which item. IDs up to 638 use the original game's table, except two (534 and 535) that the hack takes from its own list. The hack's items from 639 on are numbered in order in that list, skipping a sorted table of 287 unused IDs. The Definitive Edition adds TM120 to TM125 (IDs 1048 to 1053). A short function in new code gives these six a fixed pair from a table of its own (the TM disc in five colours), and their IDs stay in the table of skipped IDs, so the icons after them are numbered as before. The extractor reads that function and the table, and stops if the table isn't the unused IDs plus the six. 850 of the 877 named items have an icon, and the other 27 are Data Cards, which the game shows without one.

The data is in `pokeicon_boundless.pkl` (about 700 KB) and `itemicon_boundless.pkl`.

## Abilities

Abilities need three things from the ROM: the names, a ninth bit for IDs above 255, and the abilities of forms that have their own.

### Names

The hack's ability numbers match PKHeX's only up to ID 298. After that the order differs (Hospitality is 301 in the hack and 299 in PKHeX). IDs 308 to 314 are abilities that PKHeX's list doesn't have, and 400 to 413 are 14 of the hack's own: Canopy, Deadeye, Boiler, Quicksand, Stun Shock, One Blow, Rapid Flow, Soul Engine, Underdog, Molten Core, Thunder Fist, Storm Commander, Nihil Core and Endless Nightmare.

The name list of a hack save is the ROM's own (`a/0/0/2`, entry 374, 414 IDs). Of those IDs, 87 are blank in the game (Commander is one) and aren't offered, so the ability boxes list only abilities the game has. Abilities shared with the official games keep PKHeX's localized names, and Showdown sets such as `Ability: Compound Eyes` still read.

### Abilities above 255

The personal data keeps a second byte for these: bytes `0x35-0x37` of a personal entry hold the high byte of the three ability slots, valid when bytes `0x39-0x3B` read `B`, `2`, `1`. The game's code at `0x020C1D20` decodes it, and so does the extractor. A Pokémon stores the low byte at `0x15` as before and the high byte at `0x43`, together with the tag `0x01413242` (`B2A` and version 1) at `0x44-0x47`, which `PK5.Ability` writes and reads. The high byte matters for 131 of the 3,308 combinations of species, form and ability that the game has.

### Forms with their own ability

The personal entry of a Mega, Gigantamax or special form only repeats the abilities of the base species: Mega Heatran's entry says Flash Fire and Flame Body, not Molten Core. The ability itself is in a table of 131 records in `a/0/6/5`. Each record pairs a form with its item, its required move and its ability. The extractor finds the table by a property of its records: in each one the weight equals the weight in that form's personal entry, which random data doesn't do. It then writes the ability into the three slots of the form's entry. The official games do this for Mega Evolutions too. That covers 129 forms, for example Heatran form 1 (Molten Core), Magearna form 1 (Soul Engine), Venusaur form 2 (Canopy) and Charizard form 3 (Sheer Force).

Terapagos, Bloodmoon Ursaluna and Sinistcha were checked against the official games and agree. All 1,372 personal entries use only abilities the game has a name for.

### File type detection

PKHeX decides what kind of Pokémon a file holds from a few bytes. `EntityFormat.GetFormat45` treats a non-zero `u16` at `0x46` as "this is a Generation 4 Pokémon" (a Gen 4 Pokémon keeps its extended met location there). The tag of the ability extension ends in `0x0141` at the same place. A Pokémon with an ability above 255 was read as Gen 4, and every field came out wrong. `PK5.HasAbilityExtensionMarker` now excludes them, and Gen 4 data without the tag is still recognized as Gen 4.

This matters when a Pokémon is dragged from the editor into a box: the editor writes it to a temporary file and reads it back through `FileUtil.GetSingleFromPath`, `EntityFormat.GetFromBytes` and `EntityConverter.ConvertToType`. Slot to slot moves inside a save are plain copies and never go through detection. The same path is taken when a `.pk5` file is loaded.

The detection works on decrypted data only. Encrypted files (`.ek5`, made by dragging with Ctrl held down) aren't recognized reliably for Generation 4 and 5 Pokémon. Upstream PKHeX has this limit too.

## Keeping the game from crashing

The game doesn't check what it reads from a PC box. It uses the IDs inside a Pokémon as positions in its own tables, and an ID past the end of a table points at memory that isn't a table entry. The PC opens on a box and shows the details of the Pokémon under the cursor right away. A Pokémon like that in slot 1 stops the game as the PC opens, and a Pokémon anywhere else stops it once the cursor reaches it. The screen then reads "An error has occurred. Please turn off the power."

This was worked out in an emulator, one Pokémon at a time in slot 1 of a copy of a save:

| The Pokémon had | The PC |
| --- | --- |
| A move ID above the last move of the game: 921, 1000, 2048, 65535 | error screen |
| A species ID above the last species of the game: 1086, 1200, 2000, 32768 | error screen |
| The last move of the game (919), moves the hack lists but hasn't implemented (560, 561, 563, 565), Surging Strikes (818) | opens |
| Mega Magearna (also shiny), both Urshifu styles, any held item up to 65535, any ball, met location, language, game version, egg flag, nature, ability, gender, level, nickname length, no moves, any "current box" value | opens |
| Each of the 1,025 species and each of the 1,414 species and form combinations (also the shiny and female ones of species 850 to 1025) | opens |

Directly past the end of a table the game happens to read something harmless for a few IDs. That is luck, so the guard treats every ID past the end of a table as invalid (the limits are `BoundlessB2.MaxMoveID` and `RawSpeciesCount`).

`BoundlessSaveGuard` acts in three places:

- Writing: every Pokémon written to the save (editor, drag and drop, imports) loses the moves the game doesn't have. The other moves keep their order, PP and PP Ups. A Pokémon left without a move gets the moves a wild Pokémon of its level would have (`BoundlessB2.GetEncounterMoves`).
- Exporting: the party and all 40 boxes are checked the same way, and a save that already contains such moves is repaired. `WinFormsUtil.ExportSAV` lists every Pokémon that was changed. A healthy save is exported byte for byte as before.
- Opening: `Main.OpenSAV` lists the Pokémon the game can't handle. A species the game doesn't have can't be repaired because there is nothing to turn it into, and those entries say "cannot be repaired, delete this Pokémon". When such a Pokémon is about to be placed in a slot, the question PKHeX asks first (`GetSaveFileErrata`) names the problem in plain words as well. `BoundlessTool info` has a "Game safety" line for the same purpose.

Checked in the emulator: a save with a Mega Magearna that knows move 1000 in slot 1 of box 1 ends in the error screen as the PC opens, and after `BoundlessTool repair` the PC opens and shows the Pokémon. All 1,025 species and all 1,414 species and form combinations were put into boxes, 480 at a time, and the cursor was moved over every slot while the emulator took a picture of each details panel. The game never stopped.

## Hack tables and official tables

PKHeX's tables (species, moves, items, abilities, personal data) are static. While a Boundless save is open, the hack's tables replace them, and for any other save the official ones apply. `BoundlessB2.IsActive` says which are in use.

Saves are created in many places without being opened in the editor: folder scans, the Open dialog's detection, the save list, blank saves, the database. If creating a normal Black 2 / White 2 save switched the tables back, the hack would be switched off while a hack save was still open, and every Pokémon above 649 would be reported as "Species does not exist in origin game".

Instead, the switch follows the save that is open:

- The editor sets `BoundlessB2.AutomaticSwitching = false` when it starts (`Program.cs` in `PKHeX.WinForms`).
- `Main.OpenSAV` calls `BoundlessB2.SetActiveFor(sav)` once, when a save becomes the one being edited. A Boundless save activates the hack tables and any other save the official ones.
- The console tool keeps the automatic switching, because it opens one save at a time.

A few things PKHeX builds once per session (some legality tables) aren't rebuilt on a switch. After switching between a Boundless save and a normal Gen 5 save, restart PKHeX if anything looks off.

## Event flags

The editor can read and write every flag the game can store: `0-0xBF7` (the normal Black 2 block), `0x3000-0x3FFF` and `0x4400-0x45FF` (the hack's, in the module), 7,672 in all. Everything between `0xBF8` and `0x45FF` that isn't in those ranges has no storage in the game either (`0x4000-0x403F` are temporary flags that are never saved). If a save's module can't be read, the editor falls back to the normal flags. It refuses to set an extended flag rather than lose it silently.

Flag names are in `flags_boundless_en.txt`. Each describes what the game does with the flag, as far as the scripts and map events of the Definitive Edition show.

| Name pattern | Meaning |
| --- | --- |
| `Item ball taken: TM53 (Aspertia City)` | The NPC that gives this item is hidden while the flag is set. |
| `Hidden item: PP Up (Striaton City)` | A hidden item pick-up. |
| `Defeated: Team Plasma Grunt (trainer 343, Plasma Frigate)` | The "already beaten" flag of a trainer. The ID tells apart the many trainers that share a name. |
| `Visited: Join Avenue (Fly destination)` | The town map arrival flag. |
| `Wild encounter gone: Kyurem Lv.70 (Giant Chasm)`, `NPC hidden: NPC 2 (Battle Subway)` | The NPC is hidden while the flag is set. "NPC 2" is its number in that map's event data. |
| `Received Fresh Water (Castelia City)`, `Set by a story script (Castelia City)` | Set by the scripts named. For story flags the name can't say more than where and by what. |
| `Temporary map flag (reset when the map changes): 26 NPCs and 22 scripts (10 maps)` | Flags 1 to 99, which the game clears whenever a map loads. |
| `Daily: ...` | Flags `0xAA0-0xB03`, the "today" flags of the original game. |
| `No script uses this flag` | Nothing in the scripts reads or writes it. The game's code may still use it, so change these only if you know what they do. |

These names are hints read from the scripts, not official descriptions. `PKHeX.BoundlessTool/DataGeneration/boundless_event_flag_usage.csv` lists the rule behind every name and the scripts and map events it is based on. Its columns are `kind`, `number`, `hex`, `type`, `rule`, `name` and `evidence`. In the evidence column, `set:1231.0` means script entry 0 of file 1231 in the field script archive (`a/0/5/6`) sets the flag, `get:` means it checks it, `reset:` means it clears it, and `npc:z12#3` means NPC 3 of map 12 uses it as its hide flag.

Trainer flags: the game turns a trainer ID into a flag with its own function. IDs 0 to 816 use `0x5F0 + ID`, the original game's rule. IDs 817 to 999 use `ID + 0x2ECF` (`0x3200-0x32B6`). IDs from 1000 on are the trainers the hack added (mostly Johto) and use `ID + 0x4018`; in the Definitive Edition the highest is 1271, which gives `0x4400-0x450F`. The flags `0x921-0x9A4` that follow the original trainer block are progress flags, not trainers.

Event variables are the 431 stored variables `0-430` (`0x4000-0x41AE`), named as `Event progress variable`, `Map trigger variable`, `Temporary map variable` or `Unused event variable`, with the original game's named values (such as the starter) where they exist. The hack's variables above that (`0x5000-0x507F`, `0x5080-0x50BF`, `0x5100-0x51FF`) aren't decoded and aren't listed, except for the Game Corner coins.

PKHeX addresses the range `0x4400-0x45FF` by following the game's code. It hasn't been compared with flags that the game saved itself, because the sample save used for testing (a v1.0 save) has no `RGNV` chunk.

## Battle Points, coins and seasons

Battle Points are the first 16 bits of save block 57 (the Battle Subway score info). PKHeX already edits them in the Trainer Info window. The hack leaves the game's code for them as it is. The limit is 9,999.

The Game Corner coins (the Alley Game Corner) are event variable `0x5012`, saved in the `EVNT` chunk of the module at data offset `0xA4`. The scripts of the coin counter and the prize counter, the hack's Game Corner code and the "Your Coins" line of the Bag all use it. The limit is 50,000, the number the Coin Case's description gives. The counter doesn't sell coins that wouldn't fit under that, and says "Your Coin Case is full" instead. The Coins box only appears for a save whose module can be read. The Game Corner counters and machines also check that the Coin Case is in the Key Items.

The game accepted saves with both values: started in melonDS, its memory held the coin count at the address that the game's variable function returns for `0x5012`, the block with the Battle Points held the same bytes as the save, and the Bag showed "Your Coins: 31337" for a save with that many.

Seasons can't be set from a save. At every map change the game reads the console's date, plays the season change if it differs from the season stored in the player data (a single byte that only remembers the last visit) and overwrites the stored one. The hack doesn't replace that code. It only changes which areas have seasons.

This was tried with the emulator's clock set to different months: a save with Autumn stored showed Autumn when loaded and switched to the clock's season at the first map change. The month decides the season: Spring is January, May and September; Summer is February, June and October; Autumn is March, July and November; Winter is April, August and December. The season forms of Deerling and Sawsbuck are separate and can be set in the Pokémon editor.

## World Tournament

The win counters are in save block 63 (the Battle Institute and PWT data, file offset `0x23700`, `0xA8` bytes). The game gets the tournament data as the block's address plus `0x5C`, and `WorldTournamentSave_GetCount` reads the 16-bit value at `2 * id` from there, so the counters start at file offset `0x2375C`. There are 29 of them. Ids 0 to 16 are the Type Expert wins, one per type from Normal to Dark. After those come Champions (17), Driftveil (18), Unova (19), Kanto (20), Johto (21), Hoenn (22), Sinnoh (23), World Leaders (24), Rental (25), Rental Master (26), Mix (27) and Mix Master (28). The game stops adding at 9,999. World Leaders is the `u16` at `0x2378C`.

The lobby offers a tournament when `WorldTournamentTournament_IsOpenByCounts` says it is open:

| Tournament | Open when |
| --- | --- |
| Champions | World Leaders has 10 wins in the original games, 1 win in Boundless Black 2 |
| Type Expert, World Leaders | Unova, Kanto, Johto, Hoenn and Sinnoh each have a win |
| Download, Driftveil, Rental, Mix | Driftveil has a win |
| Driftveil (first match) | Driftveil has no win yet |
| Unova Leaders | event flag 2400, Entered Hall of Fame |
| Kanto, Johto, Hoenn, Sinnoh Leaders | Unova has a win |
| Rental Master, Mix Master | Rental Master needs a Rental win and Mix Master a Mix win, and both need all five regions |
| Kalos Leaders, Alola Leaders (hack) | the same as Kanto Leaders |
| Heroes, Rivals, Villains, Professors (hack) | the same as World Leaders |

The lobby has two reception desks. Script file 1277 holds them (scripts 10655 to 10664). The first desk offers Download, Driftveil (and its first match), Rental and Mix. The second desk offers every other tournament, and its script checks flag 2400 before anything else. Without the flag it only says that special tournaments are being prepared. So the counters alone don't open the Champions Tournament in a save that hasn't entered the Hall of Fame. `PWTBlock5.IsOpen` follows the table above, and `IsAvailable` adds the second desk's flag check.

Boundless Black 2 changes the Champions rule. The comparison in overlay 55 (`0x021E6660` in v1.0.9 and in the Definitive Edition) is `cmp r0, #1` where the original game has `#10`. The hack also adds six tournaments, ids 16 to 21. A small function that the hack puts at `0x02218E30` calls the game's rule with the id of Kanto Leaders (6) for Kalos and Alola and with the id of World Leaders (10) for the other four.

The 29 counters have no room for these six. The hack's tournament table gives each of them record 29, which the game's own win-recording code (`WorldTournamentCommand_IncrementWinCount`) skips. The hack wraps that script command instead. Its replacement at `0x02218E4C` calls the original, then adds a win to an event work of the extension module, up to 9,999. A table at `0x02219068` lists where, as offsets into the `EVNT` chunk:

| Tournament | Id | Event work | `EVNT` data offset |
| --- | --- | --- | --- |
| Kalos Leaders | 16 | `0x5010` | `0xA0` |
| Alola Leaders | 17 | `0x5016` | `0xAC` |
| Heroes | 18 | `0x5017` | `0xAE` |
| Rivals | 19 | `0x5018` | `0xB0` |
| Villains | 20 | `0x5014` | `0xA8` |
| Professors | 21 | `0x5015` | `0xAA` |

The records screen lists the six after the Type Expert wins, and its total includes them. Nothing opens from them. `PWTBlock5.GetExtraWins` and `SetExtraWins` read and write the works through the extended event works, so they need a save with a readable module.

This was checked in melonDS with v1.0.9. The code above (overlay 55 and the hack's functions and tables) is byte for byte the same in the Definitive Edition, and the records screen was checked again with it (see the last point of the list).

- The game's "Number of wins" screen showed the values the tool had written for all 29 counters, with a total that matched their sum.
- A save started inside the lobby showed no receptionists in the emulator, so a copy of the ROM was changed to make the Winning Records terminal run a desk's script. That copy was only used for the test. With it, the second desk offered Unova Leaders alone at 0 World Leaders wins, and Unova Leaders and Champions at 1 win and at 10. It offered the lists the table gives for Unova alone, for the five regions alone and for all counters filled, and nothing when flag 2400 was clear. The first desk offered only Driftveil without a Driftveil win, and Driftveil, Rental, Mix and Download with one.
- The wins of the six hack tournaments were checked with more test copies of the ROM. In them the terminal's script recorded wins for a list of tournaments. A copy that recorded 1, 2, 3, 4, 5 and 6 wins for tournaments 16 to 21 left those numbers in the six event works of the table above, read from the emulator's memory. Two more copies were saved from the game's own menu: a control that recorded one Kanto Leaders win, and one that recorded a win in each of the six as well. The control's save held 0 in all six works and the other held 1 in each. Their Kanto Leaders and World Leaders counters were the same.
- With the six counters set to 11 through 16 by the tool, the game's records screen listed Kalos Leaders 11, Alola Leaders 12, Heroes 13, Rivals 14, Villains 15 and Professors 16 below the Type Expert rows. Total wins read 110, which is the 29 from the other counters plus 81 from the six.
- The Definitive Edition's records screen showed the 29 counters of a test save as the tool had written them (Champions 117, Driftveil 118, Kanto 120 and so on up to the Type Expert rows) and, with the six counters set to 31 through 36, Kalos Leaders 31 to Professors 36. A save that the game had just written, with its first module copy active (the other test saves had the second), showed 41 to 46 for the six after the tool set them.

`BoundlessTool pwt` and the PWT Records window write the counters and, when asked, the flag. Unlock Champions Tournament raises World Leaders to 10, which satisfies either rule, and never lowers a counter that is already higher.

## Legality

PKHeX's checker is only partly useful for hack Pokémon. The hack replaces the wild, static and gift encounters of Black 2 / White 2 and adds most Pokémon released after Generation 5. Its encounters, evolution rules and TM, tutor and egg move lists aren't decoded. A catch-all `EncounterBoundless` is used for every Pokémon of a Boundless save, and move legality is lenient: level-up moves come from the ROM's learnsets, and any other move the hack implements is accepted. A move the hack hasn't implemented is flagged.

Checked as usual: EV total, the ability against the ability slots of the Pokémon's own form, held item, ball, form existence, PP Ups, met level against level, and duplicate moves. "Legal" means internally consistent. Whether the Pokémon can be obtained in the hack isn't checked.

Battle-only forms: in the official games a Mega, Primal or Gigantamax form can't exist outside a battle, and PKHeX flags it when it does. The hack keeps them. Mega Magearna, sent out in a battle, was still Mega afterwards, so `FormVerifier` accepts these forms for Boundless saves. The other battle forms, such as Zen Mode, Busted and Shields Down, are judged by the official rules once `BoundlessForms.GetOfficialForm` has translated the form number. Whether the hack keeps those hasn't been tested.

## Updating for a new ROM version

These are generated from the ROM and need no code change: moves and their data, items and their icons, Pokémon icons, species, forms, learnsets, locations, ability names and the abilities of every form.

Event flag names are the exception. They come from an analysis of the ROM's scripts and map events, which was run on the Definitive Edition and gives the same names as v1.0.8. A newer version works, because the flags are stored the same way, but flags it adds show the generic name. The program that derives the names isn't part of this repository, and `boundless_event_flag_usage.csv` is its output.

The steps are in the [README](../README.md#updating-for-a-new-rom-version). `update-rom-data.bat` calls `PKHeX.BoundlessTool/DataGeneration/extract_rom_data.py` with `--rom`, `--pkhex` and `--icon-sheet icon-check.png`. The script uses only the Python standard library and reads the ROM through `mmap`. The 512 MB file is never loaded into memory.

The extractor prints what it found. For the Definitive Edition it reports 1,025 species with icons, 368 form and gender variants, 1,390 different pictures, 414 ability names, 129 forms with their own ability (from 131 records), 769 existing moves and 850 items with an icon. `icon-check.png` shows every Pokémon icon it found, so the result can be checked by eye.

If the extractor can't find the table of forms with their own ability, it stops with an error instead of writing a half-correct file. If it can't find the game's icon code (it prints `Pokemon icons: SKIPPED`), it deletes the icon file of the previous ROM, because those pictures would be wrong for the new one, and PKHeX falls back to its own sprites. If it can't make sense of the item icon code (`item icons: SKIPPED`), it leaves the previous file alone, so read the output: items whose icons moved show the wrong picture until the extractor is fixed.

Some limits are structural and would need a code change if the hack ever outgrows them: 1,179 item IDs, 1,086 internal species IDs and move IDs up to 919.

## Testing

`dotnet run --project PKHeX.BoundlessTool -- selftest my.sav` runs 261 checks against a Boundless save. They cover:

- the digests the game wrote, round trips of all 40 boxes and all 1,025 species, and writes that change only the intended bytes and the digests
- items, forms, abilities (names, the abilities of named forms, the editor's lists, IDs above 255 through export, reload and a Pokémon file, Showdown sets), and the file type detection
- move types and existence, item and Pokémon icons, locations
- legality
- the data tables staying right while other saves are created
- the removal of moves the game doesn't have (write, export, party, extra boxes)
- every flag label, and the handling of the extended flags (also in saves without a module, and creating chunks in the right order)
- Battle Points and coins
- the World Tournament counters (their position, export and reload, only the intended bytes changing), the six counters of the hack's own tournaments, the unlocks, the opening rules and the two desks

The drag path has its own check. Every species and form with each of its abilities (3,308 Pokémon) is written to a file by the editor's own code, once at party size and once at box size, and read back. Without the file type fix, 262 of those files came back as another Pokémon.

The checks pass in Debug, where warnings are errors, and in Release.

Beyond that:

- PKHeX's own test suite (`Tests`, 616 cases) gives the same result on this source as on the upstream commit it started from. All of them pass.
- Saves written by this code were started in melonDS. The game loaded them, and it held the Battle Points and the coins at the addresses it uses itself. The World Tournament records screen and the desks' lists agreed with the counters the tool had written (see "World Tournament").
- A second implementation of the save format, written separately in Python (block checksums, backup copy, both module digests), agrees with the tool on edited saves, and only the intended bytes differ from the originals.
- The choice of icon was checked against all species, forms and genders, and by eye on contact sheets. The code that scales an icon gave the same pixels as a separate Python version of the game's rules for 13,467 combinations of species, form and gender.

`PKHeX.Core` and the console tool build and run on Windows, Linux and macOS. `PKHeX.WinForms` and `PKHeX.Drawing.PokeSprite` need Windows. The Windows program was built on Windows with `build-windows.bat` and tried by hand with saves from the game.

## Limitations

- The hack's extended Pokédex isn't edited.
- The names of the hack's own abilities, and the location names, are English only.
- Which Pokémon can learn which TM, tutor or egg move isn't decoded, so those aren't checked.
- The hack's tables and PKHeX's own are global. See "Hack tables and official tables" above.
- Seasons can't be changed from a save.
