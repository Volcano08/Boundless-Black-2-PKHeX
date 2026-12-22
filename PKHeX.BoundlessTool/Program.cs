using PKHeX.Core;

namespace PKHeX.BoundlessTool;

internal static class Program
{
    private static readonly GameStrings Strings = GameInfo.GetStrings("en");

    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: BoundlessTool info <save.sav>");
            Console.WriteLine("       BoundlessTool roundtrip <save.sav>");
            Console.WriteLine("       BoundlessTool learnset <species>");
            Console.WriteLine("       BoundlessTool inject <in.sav> <out.sav> [--level N] [--box N] [--date YYYY-MM-DD]");
            Console.WriteLine("       BoundlessTool repair <save.sav> <out.sav>   (fixes block checksums, the module binding, the backup copy and Pokémon the game cannot handle)");
            Console.WriteLine("       BoundlessTool flags <save.sav> [--all]      (lists the event flags that are set, or every labeled flag with --all)");
            Console.WriteLine("       BoundlessTool setflag <in.sav> <out.sav> <flag> <0|1>   (flag as decimal or 0x hex, e.g. 0x30EF)");
            Console.WriteLine("       BoundlessTool trainer <in.sav> [<out.sav> [--bp 0-9999] [--coins 0-50000]]   (shows / sets the Battle Points and the Game Corner coins)");
            Console.WriteLine("       BoundlessTool pwt <in.sav> [<out.sav> [--unlock-champions] [--unlock-all] [--set <record>=<wins> ...]]   (Pokémon World Tournament wins: shows them and which tournaments they open; --set World=10, --set Kanto=1, --set Fire=3, --set Kalos=2)");
            Console.WriteLine("       BoundlessTool selftest <save.sav>");
            return 1;
        }

        var cmd = args[0].ToLowerInvariant();
        if (cmd == "learnset")
            return ShowLearnset(args);
        var path = args[1];
        var bytes = File.ReadAllBytes(path);
        if (!SaveUtil.TryGetSaveFile((Memory<byte>)bytes, out var sav, path))
        {
            Console.WriteLine("Save not recognized.");
            return 2;
        }

        switch (cmd)
        {
            case "info": Info(sav); return 0;
            case "roundtrip": return RoundTrip(sav, bytes);
            case "inject": return Inject(sav, args);
            case "selftest": return SelfTest(sav, bytes);
            case "repair": return Repair(sav, args);
            case "flags": return ListFlags(sav, args);
            case "setflag": return SetFlag(sav, args);
            case "trainer": return Trainer(sav, args);
            case "pwt": return Pwt(sav, args);
            default:
                Console.WriteLine($"Unknown command: {cmd}");
                return 1;
        }
    }


    // The final team, reduced to the first stage of each evolution line, with the natures from the team paste.
    private static readonly (string Species, Nature Nature)[] FirstStages =
    [
        ("Dhelmise", Nature.Adamant),   // Dhelmise (no pre-evolution)
        ("Finizen", Nature.Adamant),    // -> Palafin
        ("Larvesta", Nature.Modest),    // -> Volcarona
        ("Rookidee", Nature.Adamant),   // -> Corvisquire -> Corviknight
        ("Impidimp", Nature.Adamant),   // -> Morgrem -> Grimmsnarl
        ("Teddiursa", Nature.Adamant),  // -> Ursaring -> Ursaluna
    ];

    private const ushort MetLocationRoute20 = 125;
    private const byte PokeBall = 4;

    private static int Inject(SaveFile sav, string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("inject needs an output path.");
            return 1;
        }

        byte level = 8;
        int box = 0;
        var today = DateTime.Now;
        for (int i = 3; i < args.Length - 1; i++)
        {
            if (args[i] == "--level") level = byte.Parse(args[i + 1]);
            if (args[i] == "--box") box = int.Parse(args[i + 1]) - 1;
            if (args[i] == "--date") today = DateTime.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture);
        }

        var rnd = new Random(20261129);
        int slot = 0;
        Span<ushort> moves = stackalloc ushort[4];
        foreach (var (name, nature) in FirstStages)
        {
            var species = (ushort)Array.FindIndex(Strings.specieslist, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            var info = sav.Personal.GetFormEntry(species, 0);

            var pk = new PK5
            {
                Species = species,
                Form = 0,
                TID16 = sav.TID16,
                SID16 = sav.SID16,
                Language = sav.Language,
                Version = sav.Version,
                OriginalTrainerGender = sav.Gender,
                Ball = PokeBall,
                MetLocation = MetLocationRoute20,
                MetLevel = level,
                MetYear = (byte)(today.Year - 2000),
                MetMonth = (byte)today.Month,
                MetDay = (byte)today.Day,
                Nature = nature,
                OriginalTrainerFriendship = info.BaseFriendship,
            };
            pk.OriginalTrainerName = sav.OT;

            // Random, non-shiny PID using the first ability slot (Gen 5: PID bit 16 selects the ability slot).
            uint pid;
            do { pid = (uint)rnd.NextInt64(0, 1L << 32) & 0xFFFEFFFFu; }
            while ((pk.TID16 ^ pk.SID16 ^ (pid >> 16) ^ (pid & 0xFFFF)) < 8);
            pk.PID = pid;
            pk.Gender = EntityGender.GetFromPIDAndRatio(pid, info.Gender);
            pk.Ability = info.GetAbilityAtIndex(0);

            // Random IVs, like a wild catch.
            pk.IV_HP = rnd.Next(32); pk.IV_ATK = rnd.Next(32); pk.IV_DEF = rnd.Next(32);
            pk.IV_SPA = rnd.Next(32); pk.IV_SPD = rnd.Next(32); pk.IV_SPE = rnd.Next(32);

            // Level -> Experience via the hack's growth rate, and the moves the game would generate at that level.
            pk.CurrentLevel = level;
            pk.Stat_Level = level;
            BoundlessB2.GetEncounterMoves(species, 0, level, moves);
            pk.SetMoves(moves);
            pk.HealPP();

            pk.IsNicknamed = false;
            pk.Nickname = SpeciesName.GetSpeciesNameGeneration(species, pk.Language, 5);
            // The game always leaves a terminator in the last (11th) nickname slot.
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pk.NicknameTrash[20..], 0xFFFF);
            pk.RefreshChecksum();

            // Only touch the storage slot: no Pokédex/records changes, no ownership adaptation.
            sav.SetBoxSlotAtIndex(pk, box, slot, EntityImportSettings.FromFlags(EntityImportFlags.SlotTransition));
            slot++;
        }

        Console.WriteLine($"Added {slot} Pokémon to Box {box + 1}:");
        for (int i = 0; i < slot; i++)
            Console.WriteLine($"  Slot {i + 1}: {Describe(sav.GetBoxSlotAtIndex(box, i))}");

        WriteSave(sav, args[2]);
        Console.WriteLine($"Wrote {args[2]} (checksums {(sav.ChecksumsValid ? "valid" : "INVALID")})");
        return 0;
    }

    private static int ListFlags(SaveFile sav, string[] args)
    {
        if (sav is not SAV5B2W2 b2w2)
        {
            Console.WriteLine("Event flags are only supported for Black 2 / White 2 saves.");
            return 1;
        }
        bool all = args.Contains("--all", StringComparer.OrdinalIgnoreCase);
        var ws = new EventWorkspace<IEventFlag37, ushort>(b2w2.EventWork, sav.Version);
        var labels = ws.Labels.Flag.ToDictionary(x => x.Index, x => x.Name);
        Console.WriteLine($"{ws.Flags.Count(f => f)} of {ws.Flags.Length} flags are set ({labels.Count} have a label)");
        for (int i = 0; i < ws.Flags.Length; i++)
        {
            bool known = labels.TryGetValue(i, out var name);
            if (ws.Flags[i] || (all && known))
                Console.WriteLine($"  [{(ws.Flags[i] ? 'x' : ' ')}] {i,5} (0x{i:X4})  {name}");
        }
        return 0;
    }

    private static int SetFlag(SaveFile sav, string[] args)
    {
        if (sav is not SAV5B2W2 b2w2 || args.Length < 5)
        {
            Console.WriteLine("usage: BoundlessTool setflag <in.sav> <out.sav> <flag> <0|1>   (Black 2 / White 2 saves)");
            return 1;
        }
        var text = args[3];
        if (!(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? int.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var flag) : int.TryParse(text, out flag)))
        {
            Console.WriteLine($"Not a flag number: {text}");
            return 1;
        }
        var ev = b2w2.EventWork;
        if ((uint)flag >= (uint)ev.EventFlagCount)
        {
            Console.WriteLine($"Flag {flag} is outside this save's flag range (0..{ev.EventFlagCount - 1}).");
            return 1;
        }
        try { ev.SetEventFlag(flag, args[4] != "0"); }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine(ex.Message);
            return 1;
        }
        WriteSave(sav, args[2]);
        Console.WriteLine($"Flag {flag} (0x{flag:X}) = {(ev.GetEventFlag(flag) ? 1 : 0)}; wrote {args[2]} (checksums {(sav.ChecksumsValid ? "valid" : "INVALID")})");
        return 0;
    }

    private static int Trainer(SaveFile sav, string[] args)
    {
        if (sav is not SAV5 gen5)
        {
            Console.WriteLine("usage: BoundlessTool trainer <in.sav> [<out.sav> [--bp 0-9999] [--coins 0-50000]]   (Black 2 / White 2 saves)");
            return 1;
        }
        var boundless = sav as SAV5B2W2Boundless;
        bool canCoins = boundless is { HasExtendedEventFlags: true };
        Console.WriteLine($"Battle Points: {gen5.BattleSubway.BP}");
        Console.WriteLine(canCoins ? $"Game Corner coins: {boundless!.GameCornerCoins}" : "Game Corner coins: (only Boundless Black 2 saves with a readable extension module have them)");
        if (args.Length < 3)
            return 0;

        int? bp = null, coins = null;
        for (int i = 3; i + 1 < args.Length; i += 2)
        {
            if (!int.TryParse(args[i + 1], out var value))
            {
                Console.WriteLine($"Not a number: {args[i + 1]}");
                return 1;
            }
            switch (args[i])
            {
                case "--bp": bp = value; break;
                case "--coins": coins = value; break;
                default:
                    Console.WriteLine($"Unknown option: {args[i]}");
                    return 1;
            }
        }
        if (bp is { } b && (uint)b > (uint)sav.MaxCoins)
        {
            Console.WriteLine($"Battle Points go from 0 to {sav.MaxCoins}.");
            return 1;
        }
        if (coins is { } c && (!canCoins || (uint)c > SAV5B2W2Boundless.MaxGameCornerCoins))
        {
            Console.WriteLine(canCoins ? $"The Coin Case holds 0 to {SAV5B2W2Boundless.MaxGameCornerCoins} coins." : "This save has no readable extension module, so its coins cannot be stored.");
            return 1;
        }
        if (bp is { } newBp)
            gen5.BattleSubway.BP = (ushort)newBp;
        if (coins is { } newCoins)
            boundless!.GameCornerCoins = (ushort)newCoins;
        WriteSave(sav, args[2]);
        Console.WriteLine($"Battle Points {gen5.BattleSubway.BP}" + (canCoins ? $", coins {boundless!.GameCornerCoins}" : string.Empty) + $"; wrote {args[2]} (checksums {(sav.ChecksumsValid ? "valid" : "INVALID")})");
        return 0;
    }

    private static int Pwt(SaveFile sav, string[] args)
    {
        const string Usage = "usage: BoundlessTool pwt <in.sav> [<out.sav> [--unlock-champions] [--unlock-all] [--hall-of-fame] [--set <record>=<wins> ...]]   (Black 2 / White 2 saves)";
        if (sav is not SAV5B2W2 b2w2)
        {
            Console.WriteLine(Usage);
            return 1;
        }
        var pwt = b2w2.PWT;
        if (args.Length >= 3)
        {
            bool champions = false, all = false, hallOfFame = false;
            var sets = new List<(PWTRecordID Record, PWTTournament Extra, ushort Wins)>();   // Extra is 0 for one of the game's own counters
            for (int i = 3; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--unlock-champions": champions = true; break;
                    case "--unlock-all": all = true; break;
                    case "--hall-of-fame": hallOfFame = true; break;
                    case "--set":
                        if (i + 1 >= args.Length)
                        {
                            Console.WriteLine("--set needs <record>=<wins>, for example --set World=10");
                            return 1;
                        }
                        if (!TryParseRecord(args[++i], out var record, out var extra, out var wins, out var problem))
                        {
                            Console.WriteLine(problem);
                            return 1;
                        }
                        sets.Add((record, extra, wins));
                        break;
                    default:
                        Console.WriteLine($"Unknown option: {args[i]}");
                        return 1;
                }
            }
            if (!champions && !all && !hallOfFame && sets.Count == 0)
            {
                Console.WriteLine("Nothing to change: give --unlock-champions, --unlock-all, --hall-of-fame or --set <record>=<wins>.");
                return 1;
            }

            // Explicit values go last, so --set World=3 wins over the unlock options.
            if (all)
                Console.WriteLine($"Unlock all: {pwt.UnlockAllTournaments()} counter(s) raised");
            else if (champions)
                Console.WriteLine(pwt.UnlockChampionsTournament() ? "Unlock Champions Tournament: World Leaders wins raised to " + PWTBlock5.ChampionsWinsOriginal : "Unlock Champions Tournament: World Leaders already has enough wins");
            foreach (var (target, extra, count) in sets)
            {
                if (extra == 0)
                {
                    pwt.SetPWTRecord(target, count);
                    continue;
                }
                try
                {
                    pwt.SetExtraWins(extra, count);
                }
                catch (InvalidOperationException ex)
                {
                    Console.WriteLine($"Cannot set {PWTBlock5.GetTournamentName(extra)}: {ex.Message}");
                    return 1;
                }
            }
            if (hallOfFame)
            {
                Console.WriteLine(pwt.HallOfFameEntered ? "Hall of Fame flag (2400) was already set" : "Hall of Fame flag (2400) set");
                pwt.HallOfFameEntered = true;
            }
        }

        PrintPwt(b2w2);
        if (args.Length >= 3)
        {
            WriteSave(sav, args[2]);
            Console.WriteLine($"Wrote {args[2]} (checksums {(sav.ChecksumsValid ? "valid" : "INVALID")})");
        }
        return 0;
    }

    private static bool TryParseRecord(string text, out PWTRecordID record, out PWTTournament extra, out ushort wins, out string problem)
    {
        record = default;
        extra = default;
        wins = 0;
        var parts = text.Split('=', 2);
        var name = parts[0].Trim();
        if (parts.Length != 2 || !(TryParseExtra(name, out extra) || (Enum.TryParse(name, true, out record) && Enum.IsDefined(record))))
        {
            problem = $"Not a record: {text}. Use a name such as World, Kanto, Champion, Fire (the {PWTBlock5.RecordCount} records are listed by the pwt command) or its number, " +
                      "or Kalos, Alola, Heroes, Rivals, Villains or Professors for the tournaments that Boundless Black 2 adds, then =<wins>.";
            return false;
        }
        if (!ushort.TryParse(parts[1], out wins) || wins > PWTBlock5.MaxRecord)
        {
            problem = $"Wins go from 0 to {PWTBlock5.MaxRecord}: {text}";
            return false;
        }
        problem = string.Empty;
        return true;
    }

    /// <summary>The six tournaments of Boundless Black 2 by name: "Kalos" or "KalosLeaders", "Alola", "Heroes", "Rivals", "Villains", "Professors".</summary>
    private static bool TryParseExtra(string name, out PWTTournament tournament)
    {
        var key = name.Replace(" ", string.Empty);
        foreach (var candidate in Enum.GetValues<PWTTournament>())
        {
            if (!PWTBlock5.IsExtraTournament(candidate))
                continue;
            var full = candidate.ToString();
            var shortName = full.EndsWith("Leaders", StringComparison.Ordinal) ? full[..^"Leaders".Length] : full;
            if (key.Equals(full, StringComparison.OrdinalIgnoreCase) || key.Equals(shortName, StringComparison.OrdinalIgnoreCase))
            {
                tournament = candidate;
                return true;
            }
        }
        tournament = default;
        return false;
    }

    private static void PrintPwt(SAV5B2W2 sav)
    {
        var pwt = sav.PWT;
        Console.WriteLine($"Pokémon World Tournament wins (the Champions Tournament opens at {pwt.ChampionsWinsRequired} World Leaders win{(pwt.ChampionsWinsRequired == 1 ? string.Empty : "s")} in this game):");
        for (var id = PWTRecordID.Champion; id <= PWTRecordID.MixMaster; id++)
            Console.WriteLine($"  {PWTBlock5.GetRecordName(id),-28} {pwt.GetPWTRecord(id),5}   ({(int)id})");
        Console.WriteLine("  Type Expert wins: " + string.Join(", ", Enumerable.Range((int)PWTRecordID.Normal, (int)PWTRecordID.Dark + 1).Select(i => $"{(PWTRecordID)i} {pwt.GetPWTRecord((PWTRecordID)i)}")));
        if (pwt.HasExtraWins)
        {
            Console.WriteLine("  Boundless Black 2 tournaments (their wins are event works of the save's extension module, not counters of the original block):");
            foreach (var extra in Enum.GetValues<PWTTournament>().Where(PWTBlock5.IsExtraTournament))
                Console.WriteLine($"  {PWTBlock5.GetTournamentName(extra),-28} {pwt.GetExtraWins(extra),5}   (work 0x{PWTBlock5.GetExtraWork(extra):X})");
        }
        else if (sav is SAV5B2W2Boundless)
        {
            Console.WriteLine("  Wins in the six tournaments that Boundless Black 2 adds can't be read or stored: this save has no readable extension module.");
        }
        var tournaments = Enum.GetValues<PWTTournament>().Where(pwt.Exists).ToArray();
        Console.WriteLine("Open:   " + string.Join(", ", tournaments.Where(pwt.IsOpen).Select(PWTBlock5.GetTournamentName)));
        var locked = tournaments.Where(t => !pwt.IsOpen(t)).Select(PWTBlock5.GetTournamentName).ToArray();
        Console.WriteLine("Locked: " + (locked.Length == 0 ? "-" : string.Join(", ", locked)));
        if (!pwt.HallOfFameEntered)
            Console.WriteLine($"        The second reception desk, which offers every tournament except Download, Driftveil, Rental and Mix, stays closed until the event flag {PWTBlock5.HallOfFameFlag} (\"Entered Hall of Fame\") is set: add --hall-of-fame, or use setflag or the Event Flags editor.");
    }

    private static int ShowLearnset(string[] args)
    {
        BoundlessB2.Activate();
        int index = Array.FindIndex(Strings.specieslist, n => n.Equals(args[1], StringComparison.OrdinalIgnoreCase));
        if (index <= 0 && int.TryParse(args[1], out var number))
            index = number;
        if (index <= 0 || index > BoundlessB2.MaxSpeciesID)
        {
            Console.WriteLine("Unknown species: give its English name (Magearna) or its National Dex number (801).");
            return 1;
        }
        var species = (ushort)index;
        var info = BoundlessB2.Personal.GetFormEntry(species, 0);
        Console.WriteLine($"{Strings.specieslist[species]} (#{species}, hack ID {BoundlessB2.ToRaw(species)}): " +
                          $"base {info.HP}/{info.ATK}/{info.DEF}/{info.SPA}/{info.SPD}/{info.SPE}, growth {info.EXPGrowth}, gender {info.Gender}, " +
                          $"abilities {Strings.abilitylist[info.GetAbilityAtIndex(0)]} / {Strings.abilitylist[info.GetAbilityAtIndex(1)]} / {Strings.abilitylist[info.GetAbilityAtIndex(2)]}");
        // Forms with abilities of their own (Mega / Gigantamax / special forms).
        string AbilitiesOf(PersonalInfo5B2W2 pi) => $"{Strings.abilitylist[pi.Ability1]} / {Strings.abilitylist[pi.Ability2]} / {Strings.abilitylist[pi.AbilityH]}";
        var formNames = FormConverter.GetFormList(species, Strings.types, Strings.forms, GameInfo.GenderSymbolUnicode, EntityContext.Gen5);
        for (byte form = 1; form < info.FormCount; form++)
        {
            var formInfo = BoundlessB2.Personal.GetFormEntry(species, form);
            if (AbilitiesOf(formInfo) != AbilitiesOf(info))
                Console.WriteLine($"  form {form} ({(form < formNames.Length ? formNames[form] : "?")}): abilities {AbilitiesOf(formInfo)}");
        }
        var ls = BoundlessB2.GetLearnset(species);
        var allMoves = ls.GetAllMoves().ToArray();
        var allLevels = ls.GetAllLevels().ToArray();
        Console.WriteLine("Level-up: " + string.Join(", ", Enumerable.Range(0, allMoves.Length).Select(i => $"L{allLevels[i]} {Strings.movelist[allMoves[i]]}")));
        Span<ushort> mv = stackalloc ushort[4];
        for (byte lv = 5; lv <= 12; lv++)
        {
            BoundlessB2.GetEncounterMoves(species, 0, lv, mv);
            Console.WriteLine($"  at Lv{lv,2}: " + string.Join(", ", mv.ToArray().Where(m => m != 0).Select(m => Strings.movelist[m])));
        }
        return 0;
    }

    private static string Describe(PKM pk)
    {
        // IDs the game does not have (see BoundlessSaveGuard) have no name: show the ID instead of failing on exactly the saves that need looking at.
        var name = pk.Species < Strings.specieslist.Length ? Strings.specieslist[pk.Species] : $"ID {pk.Species & 0x7FFF}?";
        var moves = string.Join(", ", pk.Moves.Where(m => m != 0).Select(m => m < Strings.movelist.Length ? Strings.movelist[m] : $"#{m}?"));
        var abil = pk.Ability < Strings.abilitylist.Length ? Strings.abilitylist[pk.Ability] : $"#{pk.Ability}";
        var met = pk.MetLocation == 0 ? "-" : $"{GameInfo.Strings.GetLocationName(false, pk.MetLocation, pk.Format, pk.Generation, pk.Version)} ({pk.MetLocation})";
        return $"{name,-12} Lv{pk.CurrentLevel,3}  {abil,-14} {(Nature)pk.Nature,-8} [{moves}]  met: {met}";
    }

    private static void Info(SaveFile sav)
    {
        Console.WriteLine($"Type:        {sav.GetType().Name}  ({sav.Version}, Gen {sav.Generation})");
        Console.WriteLine($"Trainer:     {sav.OT}  TID {sav.TID16}  SID {sav.SID16}  Gender {sav.Gender}  Lang {sav.Language}");
        Console.WriteLine($"Play time:   {sav.PlayedHours}h {sav.PlayedMinutes}m {sav.PlayedSeconds}s");
        Console.WriteLine($"Checksums:   {(sav.ChecksumsValid ? "valid" : "INVALID")}");
        if (sav is SAV5B2W2Boundless bound)
            Console.WriteLine($"Module bind: {(bound.IsModuleBindingValid ? "valid (the game will accept this save)" : "INVALID (the game would report the save as corrupted until it is exported again)")}");
        if (sav is SAV5B2W2Boundless guarded)
        {
            var issues = guarded.CheckStorage(repair: false);
            Console.WriteLine(issues.Count == 0 ? "Game safety: no Pokémon the game cannot handle" : "Game safety: " + BoundlessSaveGuard.FormatReport(issues));
        }
        if (sav is SAV5 gen5)
            Console.WriteLine($"Battle Points: {gen5.BattleSubway.BP}" + (sav is SAV5B2W2Boundless { HasExtendedEventFlags: true } coinSav ? $"   Game Corner coins: {coinSav.GameCornerCoins}" : string.Empty));
        if (sav is SAV5B2W2 pwtSav)
            Console.WriteLine($"PWT:         {pwtSav.PWT.GetPWTRecord(PWTRecordID.World)} World Leaders wins, Champions Tournament {(pwtSav.PWT.IsAvailable(PWTTournament.Champions) ? "open" : pwtSav.PWT.IsOpen(PWTTournament.Champions) ? "waiting for the Hall of Fame flag (2400)" : "locked")}");
        Console.WriteLine($"Boxes:       {sav.BoxCount}  (unlocked {sav.BoxesUnlocked})");
        Console.WriteLine($"Max IDs:     species {sav.MaxSpeciesID}, move {sav.MaxMoveID}, ability {sav.MaxAbilityID}");
        Console.WriteLine($"Party ({sav.PartyCount}):");
        for (int i = 0; i < sav.PartyCount; i++)
            Console.WriteLine($"  {i + 1}. {Describe(sav.GetPartySlotAtIndex(i))}");
        int total = 0;
        for (int b = 0; b < sav.BoxCount; b++)
        {
            for (int s = 0; s < sav.BoxSlotCount; s++)
            {
                var pk = sav.GetBoxSlotAtIndex(b, s);
                if (pk.Species == 0)
                    continue;
                if (total++ == 0)
                    Console.WriteLine("Boxes:");
                Console.WriteLine($"  Box {b + 1,2} Slot {s + 1,2}: {Describe(pk)}");
            }
        }
        if (total == 0)
            Console.WriteLine("Boxes: (all empty)");
        if (sav is SAV5B2W2Boundless boundless)
        {
            Console.WriteLine("Box names (extra boxes): " + string.Join(", ", Enumerable.Range(24, 3).Select(i => boundless.GetBoxName(i))));
        }
    }


    private static int SelfTest(SaveFile sav, byte[] original)
    {
        int fails = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {what}");
            if (!ok) fails++;
        }

        Check(sav is SAV5B2W2Boundless, "save recognized as SAV5B2W2Boundless");
        Check(sav.ChecksumsValid, "all 90 block checksums + table checksum valid on load");
        Check(sav is SAV5B2W2Boundless { IsModuleBindingValid: true }, "extension-module binding (SHA-256 written by the game) reproduced exactly on load");
        Check(sav.Write().Span.SequenceEqual(original), "unmodified export is byte-identical to the input file");
        Check(sav.BoxCount == 40, "40 PC boxes exposed");
        var named = (IBoxDetailName)sav;
        Check(named.GetBoxName(0) == "BOX 1" && named.GetBoxName(24) == "BOX 25" && named.GetBoxName(39) == "BOX 40", "box names incl. extra boxes read correctly");

        // Party: species translation (hack ID 766 -> Wattrel #940), 9-bit ability, Galarian form byte.
        var wattrel = sav.GetPartySlotAtIndex(2);
        Check(wattrel.Species == (ushort)Species.Wattrel, "hack species ID 766 read as Wattrel (#940)");
        Check(wattrel.Ability == 277 && Strings.abilitylist[wattrel.Ability] == "Wind Power", "extended ability 277 (Wind Power) read from the 0x43 high byte");
        var zig = sav.GetPartySlotAtIndex(1);
        Check(zig.Species == (ushort)Species.Zigzagoon && zig.Form == 1, "Zigzagoon keeps form 1 (Galar)");

        // Species mapping must survive a write/read cycle for every one of the 1025 species, and be stored as the hack's own ID.
        var work = sav.Clone();
        var rnd = new Random(1);
        bool allRoundTrip = true, allRaw = true;
        int placed = 0;
        for (ushort sp = 1; sp <= BoundlessB2.MaxSpeciesID; sp++)
        {
            int b = (sp - 1) / 30, s = (sp - 1) % 30;
            var pk = new PK5 { Species = sp, PID = (uint)rnd.NextInt64(1, 1L << 32), TID16 = 1, SID16 = 2, Language = 2, Version = GameVersion.B2 };
            pk.OriginalTrainerName = "Test";
            pk.Nickname = "X";
            pk.RefreshChecksum();
            work.SetBoxSlotAtIndex(pk, b, s, EntityImportSettings.FromFlags(EntityImportFlags.Checksum));
            placed++;
            if (work.GetBoxSlotAtIndex(b, s).Species != sp)
                allRoundTrip = false;
            var rawSlot = work.Data.Slice(work.GetBoxOffset(b) + (s * 136), 136).ToArray();
            PokeCrypto.Decrypt45(rawSlot);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(rawSlot.AsSpan(8)) != BoundlessB2.ToRaw(sp))
                allRaw = false;
        }
        Check(placed == 1025 && allRoundTrip, "all 1025 species survive write -> read through the species translation");
        Check(allRaw, "all 1025 species are stored under the hack's own species ID");
        var exported = work.Write().Span;   // checksums are refreshed on export
        Check(work.ChecksumsValid, "checksums valid after rewriting all 40 boxes and exporting");
        Check(exported[..SAV5B2W2Boundless.CopyLength].SequenceEqual(exported.Slice(SAV5B2W2Boundless.BackupOffset, SAV5B2W2Boundless.CopyLength)), "primary and backup copies are identical after export");
        Check(SaveUtil.TryGetSaveFile((Memory<byte>)exported.ToArray(), out var reread) && reread is SAV5B2W2Boundless && reread.ChecksumsValid, "exported file is recognized again with valid checksums");
        Check(work is SAV5B2W2Boundless { IsModuleBindingValid: true } && reread is SAV5B2W2Boundless { IsModuleBindingValid: true }, "extension-module binding is valid again after editing all 40 boxes and exporting");

        // A save that was edited by a tool which does not know about the binding must be repaired on export.
        var stale = original.ToArray();
        stale[0x400 + 5] ^= 0x5A;
        if (SaveUtil.TryGetSaveFile((Memory<byte>)stale, out var staleSav) && staleSav is SAV5B2W2Boundless staleBoundless)
        {
            Check(!staleBoundless.ChecksumsValid && !staleBoundless.IsModuleBindingValid, "a hand-edited save is reported as invalid before export");
            var fixedBytes = staleBoundless.Write().ToArray();
            Check(SaveUtil.TryGetSaveFile((Memory<byte>)fixedBytes, out var fixedSav) && fixedSav is SAV5B2W2Boundless { IsModuleBindingValid: true } && fixedSav.ChecksumsValid, "…and is repaired (block checksums, module binding, backup copy) on export");
            // Only the active module copy may change: the other journal copy and the Dex Nav module stay byte-identical.
            Check(fixedBytes.AsSpan(SAV5B2W2Boundless.ModuleOffsetA, 0x20000).SequenceEqual(original.AsSpan(SAV5B2W2Boundless.ModuleOffsetA, 0x20000)), "the inactive module copy is left untouched");
            Check(fixedBytes.AsSpan(0xC0000, 0x2000).SequenceEqual(original.AsSpan(0xC0000, 0x2000)), "the Dex Nav module is left untouched");
        }
        else
            Check(false, "hand-edited save could not be loaded");

        // Known hack IDs (read independently from the ROM's species name table).
        (Species, ushort)[] known = [(Species.Rookidee, 755), (Species.Wattrel, 766), (Species.Dhelmise, 768), (Species.Impidimp, 854), (Species.Finizen, 937), (Species.Ursaluna, 1011), (Species.Larvesta, 636), (Species.Teddiursa, 216)];
        Check(known.All(k => BoundlessB2.ToRaw((ushort)k.Item1) == k.Item2), "hack IDs for Rookidee/Wattrel/Dhelmise/Impidimp/Finizen/Ursaluna/Larvesta/Teddiursa match the ROM");

        // Ability extension on PK5
        var t = new PK5();
        t.Ability = 278;
        Check(t.Ability == 278 && t.Data[0x15] == 22 && t.Data[0x43] == 1 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(t.Data[0x44..]) == PK5.AbilityExtensionMagic, "PK5.Ability stores 278 as low byte 22 + high byte 1 + 'B2A' tag");
        t.Ability = 22;
        Check(t.Ability == 22 && t.Data[0x43] == 0 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(t.Data[0x44..]) == 0, "PK5.Ability clears the extension again for IDs <= 255");

        // Hack personal data for a post-Gen-5 species and PP lookup for a Gen 7 move.
        var rook = sav.Personal.GetFormEntry((ushort)Species.Rookidee, 0);
        Check(rook.HP == 38 && rook.EXPGrowth == 3, "personal data for Rookidee (HP 38, Medium Slow) available");
        Check(new PK5().GetMovePP((ushort)Move.PowerTrip, 0) == 10, "PP of a Gen 7 move (Power Trip) is available");

        // UI data sources and legality must not throw for hack Pokémon.
        try
        {
            var filtered = new FilteredGameDataSource(sav, GameInfo.Sources);
            Check(filtered.Species.Any(x => x.Value == (int)Species.Rookidee), "editor species list includes post-Gen-5 species");
            Check(filtered.Moves.Any(x => x.Value == (int)Move.PowerTrip), "editor move list includes Gen 6+ moves");
        }
        catch (Exception ex) { Check(false, "FilteredGameDataSource threw: " + ex.Message); }
        try
        {
            foreach (var pk in new[] { wattrel, zig, sav.GetPartySlotAtIndex(0) })
                _ = new LegalityAnalysis(pk).Valid;
            Check(true, "legality analysis runs without throwing on hack Pokémon");
        }
        catch (Exception ex) { Check(false, "LegalityAnalysis threw: " + ex.Message); }

        TestItems(sav, original, Check);
        TestSwitching(sav, Check);
        TestGuard(sav, original, Check);
        TestMoves(sav, Check);
        TestItemIcons(sav, Check);
        TestPokeIcons(sav, Check);
        TestForms(sav, original, Check);
        TestAbilities(sav, Check);
        TestFileDetection(sav, Check);
        TestLocations(sav, Check);
        TestLegality(sav, Check);
        TestEventFlags(sav, original, Check);
        TestEventLabels(sav, Check);
        TestBattlePointsAndCoins(sav, original, Check);
        TestWorldTournament(sav, original, Check);

        Console.WriteLine(fails == 0 ? "ALL TESTS PASSED" : $"{fails} TEST(S) FAILED");
        return fails == 0 ? 0 : 4;
    }

    /// <summary> The flags the hack stores in its extension module: 0x3000-0x3FFF (EVNT / RGNF chunks) and 0x4400-0x45FF (end of the RGNV chunk). </summary>
    private static IEnumerable<int> ExtendedFlagRange() => Enumerable.Range(0x3000, 0x1000).Concat(Enumerable.Range(0x4400, 0x200));

    private static void TestEventFlags(SaveFile sav, byte[] original, Action<bool, string> Check)
    {
        var boundless = (SAV5B2W2Boundless)sav;
        var ev = boundless.EventWork;
        Check(boundless.HasExtendedEventFlags && ev.EventFlagCount == 0x4600, "the event editor exposes 0x4600 flags (the vanilla 0xBF8 + the hack's 0x3000-0x3FFF and 0x4400-0x45FF)");
        var extended = ExtendedFlagRange().Where(ev.GetEventFlag).ToArray();
        Check(extended.SequenceEqual([0x30EF]), "the one extended flag set in the sample save (0x30EF) is read from the module");
        Check(ev.GetWork(48) == 1 && ev.GetEventFlag(2403), "vanilla event data still reads correctly (starter = Tepig, Running Shoes flag)");

        var ws = new EventWorkspace<IEventFlag37, ushort>(ev, sav.Version);
        var flagLabels = ws.Labels.Flag;
        Check(ws.Flags.Length == 0x4600 && flagLabels.Count == 0xBF8 + 0x1000 + 0x200 && flagLabels.All(f => f.Index < ws.Flags.Length), $"the hack's own label file loads for the editor ({flagLabels.Count} flag labels, all in range)");
        Check(flagLabels.Any(f => f.Index == 2403 && f.Name == "[2403] Has Running Shoes") && flagLabels.Any(f => f.Index == 0x30C3 && f.Name.Contains("Zorua", StringComparison.Ordinal)), "labels cover the original game's flags and the hack's new ones");
        Check(ws.Labels.Work.Any(w => w.Index == 48 && w.Name == "[0048] Starter"), "event constant labels load (Starter = work 48)");
        Check(ws.Flags[0x30EF] && ws.Flags.Count(x => x) > 100, "the editor's flag array contains the extended flag");

        // Edit: clear 0x30EF, set 0x3001 (chunk exists), 0x3400 / 0x3FFF and 0x4400 / 0x45FF (chunks do not exist yet), try flags that have no storage.
        var work = (SAV5B2W2Boundless)sav.Clone();
        var wev = work.EventWork;
        wev.SetEventFlag(0x30EF, false);
        wev.SetEventFlag(0x3001, true);
        wev.SetEventFlag(0x3400, true);
        wev.SetEventFlag(0x3FFF, true);
        wev.SetEventFlag(0x4400, true);
        wev.SetEventFlag(0x45FF, true);
        wev.SetEventFlag(0x2000, true); // the game has no storage for these flags either: ignored
        wev.SetEventFlag(0x4000, true); // (0x4000-0x403F are temporary flags the game never saves)
        wev.SetEventFlag(0x43FF, true);
        Check(wev.GetEventFlag(0x3400) && wev.GetEventFlag(0x3FFF) && wev.GetEventFlag(0x3001) && wev.GetEventFlag(0x4400) && wev.GetEventFlag(0x45FF) && !wev.GetEventFlag(0x30EF)
              && !wev.GetEventFlag(0x2000) && !wev.GetEventFlag(0x4000) && !wev.GetEventFlag(0x43FF), "edited extended flags read back (flags without storage stay clear)");
        var exported = work.Write().ToArray();
        Check(SaveUtil.TryGetSaveFile((Memory<byte>)exported, out var again) && again is SAV5B2W2Boundless { IsModuleBindingValid: true, HasExtendedEventFlags: true } && again.ChecksumsValid, "the edited save exports with valid checksums, module binding and a chunk layout the game's loader accepts");
        if (again is SAV5B2W2Boundless re)
        {
            var got = ExtendedFlagRange().Where(re.EventWork.GetEventFlag).ToArray();
            Check(got.SequenceEqual([0x3001, 0x3400, 0x3FFF, 0x4400, 0x45FF]), "the edited extended flags survive export → reload (and nothing else changed)");
            var before = original.AsSpan(SAV5B2W2Boundless.ModuleOffsetB + 0xC, 4).ToArray();
            var after = exported.AsSpan(SAV5B2W2Boundless.ModuleOffsetB + 0xC, 4).ToArray();
            Check(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(after) - System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(before) == 0x188 + 0x248, "creating the RGNF and RGNV chunks grew the module payload by exactly their sizes (0x188 + 0x248 bytes)");
            var rgnv = exported.AsSpan(SAV5B2W2Boundless.ModuleOffsetB + 0x80 + 0x44E0 + 0x14 + (0x188 * 2), 0x248); // after the sample's one 0x14-byte record, EVNT and RGNF
            Check(rgnv[..4].SequenceEqual("RGNV"u8) && rgnv[8 + 0x200] == 0x01 && rgnv[8 + 0x23F] == 0x80 && rgnv[8..(8 + 0x200)].IndexOfAnyExcept((byte)0) < 0, "flags 0x4400 / 0x45FF are the first and last bit of the last 0x40 bytes of the RGNV chunk (the rest of the chunk stays empty)");
            Check(re.EventWork.Data.SequenceEqual(boundless.EventWork.Data), "the vanilla event block is untouched by the extended-flag edit");
        }

        // Chunk order: an older module copy with an empty stream; create RGNV first, then RGNF, then EVNT, which must each be inserted *before* the chunks that exist.
        var older = original.ToArray();
        older.AsSpan(SAV5B2W2Boundless.ModuleOffsetB, 8).Clear();
        if (SaveUtil.TryGetSaveFile((Memory<byte>)older, out var olderSav) && olderSav is SAV5B2W2Boundless o)
        {
            Check(o.HasExtendedEventFlags && !ExtendedFlagRange().Any(o.EventWork.GetEventFlag), "a module without chunks is understood (all extended flags clear)");
            o.EventWork.SetEventFlag(0x4402, true);
            o.EventWork.SetEventFlag(0x3400, true);
            o.EventWork.SetEventFlag(0x3001, true);
            o.EventWork.SetEventFlag(0x3002, true);
            o.EventWork.SetEventFlag(0x3400, false);
            o.EventWork.SetEventFlag(0x3401, true);
            var bytes = o.Write().ToArray();
            var payload = bytes.AsSpan(SAV5B2W2Boundless.ModuleOffsetA + 0x80, 0x44E0 + 0x188 * 2 + 0x248);
            Check(payload.Slice(0x44E0, 4).SequenceEqual("EVNT"u8) && payload.Slice(0x44E0 + 0x188, 4).SequenceEqual("RGNF"u8) && payload.Slice(0x44E0 + 0x188 * 2, 4).SequenceEqual("RGNV"u8), "chunks are stored in the order the game expects (EVNT, RGNF, RGNV)");
            Check(SaveUtil.TryGetSaveFile((Memory<byte>)bytes, out var ordered) && ordered is SAV5B2W2Boundless { IsModuleBindingValid: true } os
                  && ExtendedFlagRange().Where(os.EventWork.GetEventFlag).ToArray().SequenceEqual([0x3001, 0x3002, 0x3401, 0x4402]), "…and the flags in all three chunks read back after export");
        }
        else
            Check(false, "older-module test save could not be loaded");

        // No module at all: flags above 0xBF8 do not exist, and setting one must fail loudly instead of being lost.
        var none = original.ToArray();
        none.AsSpan(SAV5B2W2Boundless.ModuleOffsetA, 8).Clear();
        none.AsSpan(SAV5B2W2Boundless.ModuleOffsetB, 8).Clear();
        if (SaveUtil.TryGetSaveFile((Memory<byte>)none, out var noneSav) && noneSav is SAV5B2W2Boundless n)
        {
            bool threw = false, threwRgnv = false;
            try { n.EventWork.SetEventFlag(0x3400, true); } catch (InvalidOperationException) { threw = true; }
            try { n.EventWork.SetEventFlag(0x4400, true); } catch (InvalidOperationException) { threwRgnv = true; }
            n.EventWork.SetEventFlag(0x3400, false);
            n.EventWork.SetEventFlag(0x4400, false);
            Check(!n.HasExtendedEventFlags && n.EventWork.EventFlagCount == 0xBF8 && threw && threwRgnv, "without a readable module the editor falls back to the vanilla 0xBF8 flags and refuses to lose an extended flag");
            var plain = new EventWorkspace<IEventFlag37, ushort>(n.EventWork, n.Version);
            Check(plain.Flags.Length == 0xBF8 && plain.Labels.Flag.Count == 0xBF8 && plain.Labels.Flag.All(f => f.Index < 0xBF8), "…and the label file still loads there (the extended flags' labels are left out instead of failing)");
        }
        else
            Check(false, "module-less test save could not be loaded");
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    private static uint U32(ReadOnlySpan<byte> data, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    /// <summary> Offsets of the bytes in which two saves differ that are not in one of the allowed (start, length) ranges. </summary>
    private static int[] UnexpectedDifferences(byte[] a, byte[] b, params (int Start, int Length)[] allowed)
    {
        var bad = new List<int>();
        for (int i = 0; i < a.Length && i < b.Length; i++)
        {
            if (a[i] != b[i] && !allowed.Any(r => i >= r.Start && i < r.Start + r.Length))
                bad.Add(i);
        }
        if (a.Length != b.Length)
            bad.Add(Math.Min(a.Length, b.Length));
        return bad.ToArray();
    }

    private static void TestWorldTournament(SaveFile sav, byte[] original, Action<bool, string> Check)
    {
        var boundless = (SAV5B2W2Boundless)sav;
        const int Active = SAV5B2W2Boundless.ModuleOffsetB;
        const int Backup = SAV5B2W2Boundless.BackupOffset;
        const int Block = 0x23700;                          // block 63 (Battle Institute & PWT related data)
        const int WorldOffset = Block + 0x5C + (24 * 2);    // the 29 win counters start 0x5C into the block, two bytes each; World Leaders is number 24
        const int BlockChecksum = 0x237AA;
        const int TableEntry = SAV5B2W2Boundless.ChecksumTableOffset + (63 * 2);
        const int TableFooter = SAV5B2W2Boundless.ChecksumTableOffset + SAV5B2W2Boundless.ChecksumTableLength + 0xE;

        Check(PWTBlock5.RecordCount == 29 && (int)PWTRecordID.Champion == 17 && (int)PWTRecordID.World == 24 && (int)PWTRecordID.MixMaster == 28 && PWTBlock5.MaxRecord == 9999,
            "29 World Tournament win counters: 17 types, then Champions (17), Driftveil, Unova, Kanto, Johto, Hoenn, Sinnoh, World Leaders (24), Rental, Rental Master, Mix, Mix Master (28); the game stops counting at 9999");

        // Where the counters are: the u16 at 0x5C + 2 * number in block 63 (the game reads them from the Battle Institute block + 0x5C, as the ROM's code shows).
        var set = (SAV5B2W2Boundless)sav.Clone();
        set.PWT.SetPWTRecord(PWTRecordID.World, 0x0123);
        var setBytes = set.Write().ToArray();
        Check(U16(setBytes, WorldOffset) == 0x0123, "World Leaders wins are the u16 at 0x2378C (block 63 + 0x5C + 2 * 24)");
        Check(SaveUtil.TryGetSaveFile((Memory<byte>)setBytes, out var setAgain) && setAgain is SAV5B2W2Boundless { IsModuleBindingValid: true } setReload && setReload.ChecksumsValid && setReload.PWT.GetPWTRecord(PWTRecordID.World) == 0x0123,
            "World Leaders wins survive export → reload with valid block checksums and module binding (the game would accept the save)");
        var bad = UnexpectedDifferences(original, setBytes, (WorldOffset, 2), (BlockChecksum, 2), (TableEntry, 2), (TableFooter, 2),
            (Backup + WorldOffset, 2), (Backup + BlockChecksum, 2), (Backup + TableEntry, 2), (Backup + TableFooter, 2), (Active + 0x34, 0x40));
        Check(bad.Length == 0, "…and only that counter, its block checksum, the checksum table, the backup copy and the module binding changed" + (bad.Length == 0 ? string.Empty : $" (unexpected: 0x{bad[0]:X})"));

        // Unlocking the Champions Tournament.
        var champ = (SAV5B2W2Boundless)sav.Clone();
        for (int i = 0; i < PWTBlock5.RecordCount; i++)
            champ.PWT.SetPWTRecord(i, 0);
        var pwt = champ.PWT;
        Check(!pwt.IsOpen(PWTTournament.Champions) && pwt.ChampionsWinsRequired == PWTBlock5.ChampionsWinsBoundless, "without World Leaders wins the Champions Tournament is locked (Boundless Black 2 asks for one win, the original games for ten)");
        Check(pwt.UnlockChampionsTournament() && pwt.GetPWTRecord(PWTRecordID.World) == 10 && pwt.IsOpen(PWTTournament.Champions), "Unlock Champions Tournament raises World Leaders to 10 wins, enough for either rule");
        Check(!pwt.UnlockChampionsTournament() && pwt.GetPWTRecord(PWTRecordID.World) == 10, "…and does nothing the second time");
        pwt.SetPWTRecord(PWTRecordID.World, 1);
        var oneWin = pwt.IsOpen(PWTTournament.Champions);
        pwt.SetPWTRecord(PWTRecordID.World, 0);
        Check(oneWin && !pwt.IsOpen(PWTTournament.Champions), "one World Leaders win opens the Champions Tournament here and none does not (the game's list agrees, version 1.0.9)");
        pwt.SetPWTRecord(PWTRecordID.World, 30);
        Check(pwt.UnlockChampionsTournament() == false && pwt.GetPWTRecord(PWTRecordID.World) == 30, "a counter that is already higher is never lowered");
        var throws = false;
        try { pwt.SetPWTRecord(29, 1); } catch (ArgumentOutOfRangeException) { throws = true; }
        Check(throws, "a counter number outside 0-28 is refused instead of writing into the neighbouring data");

        // Unlocking everything.
        var all = (SAV5B2W2Boundless)sav.Clone();
        for (int i = 0; i < PWTBlock5.RecordCount; i++)
            all.PWT.SetPWTRecord(i, 0);
        var wins = all.PWT;
        Check(wins.IsOpen(PWTTournament.DriftveilFirst) && !wins.IsOpen(PWTTournament.Driftveil) && !wins.IsOpen(PWTTournament.KantoLeaders) && !wins.IsOpen(PWTTournament.WorldLeaders),
            "a fresh counter set opens only the first Driftveil match");
        Check(wins.UnlockAllTournaments() == 9 && wins.UnlockAllTournaments() == 0, "Unlock all tournaments raises nine counters (Driftveil, the five regions, Rental, Mix, World Leaders) and is a no-op the second time");
        var closed = Enum.GetValues<PWTTournament>().Where(t => !wins.IsOpen(t)).ToArray();
        Check(closed.SequenceEqual([PWTTournament.UnovaLeaders, PWTTournament.DriftveilFirst]),
            "…which opens every tournament except the first Driftveil match (done with) and Unova Leaders (it waits for the Hall of Fame flag)" + (closed.Length == 2 ? string.Empty : $" (closed: {string.Join(", ", closed)})"));
        all.EventWork.SetEventFlag(PWTBlock5.HallOfFameFlag, true);
        Check(wins.IsOpen(PWTTournament.UnovaLeaders), "…and Unova Leaders opens with the Hall of Fame flag (2400)");

        // The two reception desks: the second one waits for the Hall of Fame flag before it offers anything.
        var firstDesk = Enum.GetValues<PWTTournament>().Where(t => !PWTBlock5.UsesSecondDesk(t)).ToArray();
        Check(firstDesk.SequenceEqual([PWTTournament.Download, PWTTournament.Driftveil, PWTTournament.DriftveilFirst, PWTTournament.Rental, PWTTournament.Mix]),
            "the first desk offers Download, Driftveil, the first Driftveil match, Rental and Mix, the second one every other tournament (the lists seen in the game)");
        wins.HallOfFameEntered = false;
        Check(!all.EventWork.GetEventFlag(PWTBlock5.HallOfFameFlag) && wins.IsAvailable(PWTTournament.Rental) && wins.IsOpen(PWTTournament.Champions) && !wins.IsAvailable(PWTTournament.Champions) && !wins.IsAvailable(PWTTournament.Professors),
            "without the Hall of Fame flag the second desk offers nothing, however many wins there are, and the first desk is not affected");
        wins.HallOfFameEntered = true;
        Check(all.EventWork.GetEventFlag(PWTBlock5.HallOfFameFlag) && wins.IsAvailable(PWTTournament.Champions) && wins.IsAvailable(PWTTournament.Professors) && wins.IsAvailable(PWTTournament.UnovaLeaders),
            "…and with the flag set it offers the Champions Tournament and the rest");
        Check(Enumerable.Range((int)PWTRecordID.Normal, 17).All(i => wins.GetPWTRecord(i) == 0) && wins.GetPWTRecord(PWTRecordID.Champion) == 0, "Unlock all leaves the Type Expert counters and the Champions Tournament's own wins alone");

        // Partial progress: all five regions are needed for World Leaders, Rental Master needs Rental wins as well.
        var part = (SAV5B2W2Boundless)sav.Clone();
        for (int i = 0; i < PWTBlock5.RecordCount; i++)
            part.PWT.SetPWTRecord(i, 0);
        var p = part.PWT;
        p.SetPWTRecord(PWTRecordID.Driftveil, 1);
        p.SetPWTRecord(PWTRecordID.Unova, 1);
        var step1 = p.IsOpen(PWTTournament.KantoLeaders) && p.IsOpen(PWTTournament.KalosLeaders) && p.IsOpen(PWTTournament.Rental) && p.IsOpen(PWTTournament.Mix) && !p.IsOpen(PWTTournament.WorldLeaders) && !p.IsOpen(PWTTournament.Heroes);
        p.SetPWTRecord(PWTRecordID.Kanto, 1);
        p.SetPWTRecord(PWTRecordID.Johto, 1);
        p.SetPWTRecord(PWTRecordID.Hoenn, 1);
        var step2 = !p.IsOpen(PWTTournament.WorldLeaders);
        p.SetPWTRecord(PWTRecordID.Sinnoh, 1);
        var step3 = p.IsOpen(PWTTournament.WorldLeaders) && p.IsOpen(PWTTournament.TypeExpert) && p.IsOpen(PWTTournament.Professors) && !p.IsOpen(PWTTournament.RentalMaster) && !p.IsOpen(PWTTournament.MixMaster);
        p.SetPWTRecord(PWTRecordID.Rental, 1);
        var step4 = p.IsOpen(PWTTournament.RentalMaster) && !p.IsOpen(PWTTournament.MixMaster);
        Check(step1 && step2 && step3 && step4, "tournaments open in the game's order: Driftveil, Unova, the other regions one by one, then World Leaders / Type Expert, and the Masters after a Rental / Mix win");

        // --- The six tournaments that Boundless Black 2 adds count their wins in event works of the extension module (the hack's win-recording code adds to them).
        const int EvntData = Active + 0x80 + 0x44E0 + 0x14 + 8;   // the sample has one 0x14-byte record, then the EVNT chunk (header 8 bytes)
        (PWTTournament Tournament, int Work, int Offset)[] extras =
        [
            (PWTTournament.KalosLeaders, 0x5010, 0xA0), (PWTTournament.AlolaLeaders, 0x5016, 0xAC), (PWTTournament.Heroes, 0x5017, 0xAE),
            (PWTTournament.Rivals, 0x5018, 0xB0), (PWTTournament.Villains, 0x5014, 0xA8), (PWTTournament.Professors, 0x5015, 0xAA),
        ];
        Check(PWTBlock5.ExtraTournamentCount == 6 && extras.All(e => PWTBlock5.IsExtraTournament(e.Tournament) && PWTBlock5.GetExtraWork(e.Tournament) == e.Work && 0x80 + ((e.Work - 0x5000) * 2) == e.Offset)
              && !PWTBlock5.IsExtraTournament(PWTTournament.MixMaster) && !PWTBlock5.IsExtraTournament(PWTTournament.Champions),
              "Kalos, Alola, Heroes, Rivals, Villains and Professors count their wins in works 0x5010, 0x5016, 0x5017, 0x5018, 0x5014 and 0x5015 (offsets 0xA0, 0xAC, 0xAE, 0xB0, 0xA8 and 0xAA of the EVNT chunk, from the hack's own table)");
        Check(boundless.PWT.HasExtraWins && boundless.PWT.Exists(PWTTournament.Professors) && extras.All(e => boundless.PWT.GetExtraWins(e.Tournament) == U16(original, EvntData + e.Offset)),
              "a Boundless save with a readable module has room for them and reads them from the EVNT chunk");

        var extra = (SAV5B2W2Boundless)sav.Clone();
        for (int i = 0; i < extras.Length; i++)
            extra.PWT.SetExtraWins(extras[i].Tournament, (ushort)(11 + i));
        var extraBytes = extra.Write().ToArray();
        Check(extras.Select((e, i) => U16(extraBytes, EvntData + e.Offset) == 11 + i).All(ok => ok),
              "the values 11 to 16 land at those offsets (the game's records screen showed Kalos Leaders 11 to Professors 16 for such a save, and its total counted them)");
        Check(SaveUtil.TryGetSaveFile((Memory<byte>)extraBytes, out var extraAgain) && extraAgain is SAV5B2W2Boundless { IsModuleBindingValid: true } extraReload && extraReload.ChecksumsValid
              && extras.Select((e, i) => extraReload.PWT.GetExtraWins(e.Tournament) == 11 + i).All(ok => ok),
              "the six counts survive export → reload with valid checksums and module binding");
        var extraBad = UnexpectedDifferences(original, extraBytes, extras.Select(e => (EvntData + e.Offset, 2)).Append((Active + 0x54, 0x20)).ToArray());
        Check(extraBad.Length == 0, "…and only those twelve bytes and the module's own hash changed (main save, backup copy and binding are byte-identical)" + (extraBad.Length == 0 ? string.Empty : $" (unexpected: 0x{extraBad[0]:X})"));
        extra.PWT.UnlockAllTournaments();
        extra.PWT.UnlockChampionsTournament();
        Check(extras.Select((e, i) => extra.PWT.GetExtraWins(e.Tournament) == 11 + i).All(ok => ok), "Unlock all leaves the six counts alone (no tournament waits for them)");
        foreach (var e in extras)
            extra.PWT.SetExtraWins(e.Tournament, U16(original, EvntData + e.Offset));
        var restored = extra.Write().ToArray();
        var restoredBad = UnexpectedDifferences(original, restored, (WorldOffset, 2), (Block + 0x5C, 0x4C), (BlockChecksum, 2), (TableEntry, 2), (TableFooter, 2),
            (Backup + WorldOffset, 2), (Backup + Block + 0x5C, 0x4C), (Backup + BlockChecksum, 2), (Backup + TableEntry, 2), (Backup + TableFooter, 2), (Active + 0x34, 0x40));
        Check(restoredBad.Length == 0 && extras.All(e => U16(restored, EvntData + e.Offset) == U16(original, EvntData + e.Offset)),
              "putting the six counts back gives their original bytes again" + (restoredBad.Length == 0 ? string.Empty : $" (unexpected: 0x{restoredBad[0]:X})"));

        var refused = 0;
        try { PWTBlock5.GetExtraWork(PWTTournament.KantoLeaders); } catch (ArgumentOutOfRangeException) { refused++; }
        try { extra.PWT.SetExtraWins(PWTTournament.Champions, 1); } catch (ArgumentOutOfRangeException) { refused++; }
        try { _ = extra.PWT.GetExtraWins(PWTTournament.MixMaster); } catch (ArgumentOutOfRangeException) { refused++; }
        Check(refused == 3, "a tournament that is not one of the six is refused instead of writing into another work");

        // A module without chunks gets its EVNT chunk when a count is stored, and a save without a module refuses what it cannot store.
        var older = original.ToArray();
        older.AsSpan(Active, 8).Clear();
        if (SaveUtil.TryGetSaveFile((Memory<byte>)older, out var olderSav) && olderSav is SAV5B2W2Boundless o)
        {
            const int Older = SAV5B2W2Boundless.ModuleOffsetA;
            var emptyLength = U32(older, Older + 0xC);
            o.PWT.SetExtraWins(PWTTournament.Professors, 0);
            var nothing = U32(o.Write().ToArray(), Older + 0xC) == emptyLength;
            o.PWT.SetExtraWins(PWTTournament.Professors, 9);
            var chunkBytes = o.Write().ToArray();
            Check(nothing && SaveUtil.TryGetSaveFile((Memory<byte>)chunkBytes, out var chunkSav) && chunkSav is SAV5B2W2Boundless { IsModuleBindingValid: true } chunkReload
                  && chunkReload.PWT.GetExtraWins(PWTTournament.Professors) == 9 && chunkReload.PWT.GetExtraWins(PWTTournament.KalosLeaders) == 0 && chunkBytes.AsSpan(Older + 0x80 + 0x44E0, 4).SequenceEqual("EVNT"u8),
                  "setting 0 on a module without chunks creates nothing, and a count creates the EVNT chunk and reads back after export");
        }
        else
            Check(false, "older-module test save could not be loaded");

        var none = original.ToArray();
        none.AsSpan(SAV5B2W2Boundless.ModuleOffsetA, 8).Clear();
        none.AsSpan(SAV5B2W2Boundless.ModuleOffsetB, 8).Clear();
        if (SaveUtil.TryGetSaveFile((Memory<byte>)none, out var noneSav) && noneSav is SAV5B2W2Boundless n)
        {
            bool threw = false;
            try { n.PWT.SetExtraWins(PWTTournament.Heroes, 5); } catch (InvalidOperationException) { threw = true; }
            n.PWT.SetExtraWins(PWTTournament.Heroes, 0);
            Check(!n.PWT.HasExtraWins && n.PWT.GetExtraWins(PWTTournament.Heroes) == 0 && threw, "without a readable module the six read 0 and a count that cannot be stored is refused loudly");
        }
        else
            Check(false, "module-less test save could not be loaded");
    }

    private static void TestBattlePointsAndCoins(SaveFile sav, byte[] original, Action<bool, string> Check)
    {
        var boundless = (SAV5B2W2Boundless)sav;
        const int Active = SAV5B2W2Boundless.ModuleOffsetB;     // the copy of the module the sample save is bound to
        const int Payload = Active + 0x80;
        const int EvntData = Payload + 0x44E0 + 0x14 + 8;       // the sample has one 0x14-byte record, then the EVNT chunk (header 8 bytes)
        const int Backup = SAV5B2W2Boundless.BackupOffset;

        // --- Battle Points: the u16 at the start of block 57 (Battle Subway Score Info); the game stops adding at 9999 and so does the editor.
        Check(boundless.BattleSubway.BP == U16(original, 0x21B00) && sav.MaxCoins == 9999, $"Battle Points are the u16 at the start of block 57 (0x21B00), limit 9999 (the sample has {boundless.BattleSubway.BP})");
        var bpSav = (SAV5B2W2Boundless)sav.Clone();
        bpSav.BattleSubway.BP = 7777;
        var bpBytes = bpSav.Write().ToArray();
        Check(U16(bpBytes, 0x21B00) == 7777 && SaveUtil.TryGetSaveFile((Memory<byte>)bpBytes, out var bpAgain) && bpAgain is SAV5B2W2Boundless { IsModuleBindingValid: true } bpReload && bpReload.ChecksumsValid && bpReload.BattleSubway.BP == 7777,
              "Battle Points 7777 survive export → reload with valid block checksums and module binding (the game would accept the save)");
        var bpBad = UnexpectedDifferences(original, bpBytes, (0x21B00, 2), (0x21CAE, 2), (0x36272, 2), (0x362C2, 2),
            (Backup + 0x21B00, 2), (Backup + 0x21CAE, 2), (Backup + 0x36272, 2), (Backup + 0x362C2, 2), (Active + 0x34, 0x40));
        Check(bpBad.Length == 0, "…and only the Battle Points, their block checksum, the checksum table, the backup copy and the module binding changed" + (bpBad.Length == 0 ? string.Empty : $" (unexpected: 0x{bpBad[0]:X})"));

        // --- Game Corner coins: event work 0x5012, the u16 at offset 0x80 + 2 * 0x12 of the EVNT chunk's data.
        Check(SAV5B2W2Boundless.GameCornerCoinsWork == 0x5012 && SAV5B2W2Boundless.MaxGameCornerCoins == 50000 && boundless.HasExtendedEventFlags, "the Game Corner coins are event work 0x5012 (limit 50,000: \"the Coin Case holds up to 50,000 coins\")");
        var hasMarker = boundless.TryGetExtendedEventWork(0x5005, out var marker);
        Check(boundless.GameCornerCoins == 0 && hasMarker && marker == U16(original, EvntData + 0x80 + (2 * 5)) && marker != 0,
              "extended works are read from the EVNT chunk (the sample has work 0x5005 = 1, no coins yet)");

        var coinSav = (SAV5B2W2Boundless)sav.Clone();
        coinSav.GameCornerCoins = 12345;
        var coinBytes = coinSav.Write().ToArray();
        Check(U16(coinBytes, EvntData + 0xA4) == 12345, "12345 coins are stored at offset 0xA4 of the EVNT chunk's data (confirmed in the game: its RAM image of that chunk is where the Bag, the coin counter and the slot machines read it)");
        Check(SaveUtil.TryGetSaveFile((Memory<byte>)coinBytes, out var coinAgain) && coinAgain is SAV5B2W2Boundless { IsModuleBindingValid: true, HasExtendedEventFlags: true } coinReload && coinReload.ChecksumsValid
              && coinReload.GameCornerCoins == 12345 && ExtendedFlagRange().Where(coinReload.EventWork.GetEventFlag).SequenceEqual([0x30EF]) && coinReload.TryGetExtendedEventWork(0x5005, out var still) && still == marker,
              "the coins survive export → reload with valid checksums and module binding, and the other extended flags / works are untouched");
        var coinBad = UnexpectedDifferences(original, coinBytes, (EvntData + 0xA4, 2), (Active + 0x54, 0x20));
        Check(coinBad.Length == 0, "…and only those two bytes and the module's own hash changed (main save, backup copy, binding and chunk layout are byte-identical)" + (coinBad.Length == 0 ? string.Empty : $" (unexpected: 0x{coinBad[0]:X})"));

        coinSav.GameCornerCoins = 60000;
        var capped = coinSav.GameCornerCoins == 50000;
        coinSav.GameCornerCoins = 0;
        Check(capped && coinSav.GameCornerCoins == 0 && UnexpectedDifferences(original, coinSav.Write().ToArray()).Length == 0, "more than 50,000 coins are limited to 50,000, and setting 0 again gives back the original save byte for byte");

        // --- Chunk creation, chunk order and the works of the other chunks (a module copy with an empty chunk stream).
        var older = original.ToArray();
        older.AsSpan(Active, 8).Clear();
        if (SaveUtil.TryGetSaveFile((Memory<byte>)older, out var olderSav) && olderSav is SAV5B2W2Boundless o)
        {
            const int Older = SAV5B2W2Boundless.ModuleOffsetA;
            var emptyLength = U32(older, Older + 0xC);
            o.GameCornerCoins = 0;
            Check(o.HasExtendedEventFlags && o.GameCornerCoins == 0 && U32(o.Write().ToArray(), Older + 0xC) == emptyLength, "setting 0 coins on a module without chunks creates nothing");
            o.SetExtendedEventWork(0x5100, 0xBEEF);   // RGNV: created first ...
            o.SetExtendedEventWork(0x5080, 0x1234);   // HVAR: must come after RGNV
            o.GameCornerCoins = 777;                 // EVNT: must come before both
            o.SetExtendedEventWork(0x51FF, 0xCAFE);
            var bytes = o.Write().ToArray();
            var payload = bytes.AsSpan(Older + 0x80, 0x44E0 + 0x188 + 0x248 + 0x88);
            Check(payload.Slice(0x44E0, 4).SequenceEqual("EVNT"u8) && payload.Slice(0x44E0 + 0x188, 4).SequenceEqual("RGNV"u8) && payload.Slice(0x44E0 + 0x188 + 0x248, 4).SequenceEqual("HVAR"u8),
                  "chunks created for works are stored in the order the game expects (EVNT, RGNV, HVAR)");
            SaveUtil.TryGetSaveFile((Memory<byte>)bytes, out var orderedSav);
            var ordered = orderedSav as SAV5B2W2Boundless;
            bool got = ordered is { IsModuleBindingValid: true, HasExtendedEventFlags: true, GameCornerCoins: 777 };
            ushort rg0 = 0, rg1 = 0, hv = 0, neighbour = 1;
            got = got && ordered!.TryGetExtendedEventWork(0x5100, out rg0) && ordered.TryGetExtendedEventWork(0x51FF, out rg1) && ordered.TryGetExtendedEventWork(0x5080, out hv) && ordered.TryGetExtendedEventWork(0x5013, out neighbour);
            Check(got && rg0 == 0xBEEF && rg1 == 0xCAFE && hv == 0x1234 && neighbour == 0, "…and the coins and the works of all three chunks read back after export");
            Check(ordered is not null && payload[(0x44E0 + 0x188 + 8 + 0x200)..(0x44E0 + 0x188 + 0x248)].IndexOfAnyExcept((byte)0) < 0 && !ordered.EventWork.GetEventFlag(0x4400) && !ordered.EventWork.GetEventFlag(0x45FF),
                  "the RGNV flags that follow the works of the chunk stay clear");
        }
        else
            Check(false, "older-module test save could not be loaded");

        // --- Works without storage, and a save without a readable module.
        Check(new[] { 0x5000, 0x507F, 0x5080, 0x50BF, 0x5100, 0x51FF, 0x5012 }.All(SAV5B2W2Boundless.IsExtendedEventWork) && new[] { 0x4000, 0x41AE, 0x4FFF, 0x5200, 0x50C0, 0x50FF, 0x4E20 }.All(w => !SAV5B2W2Boundless.IsExtendedEventWork(w)),
              "works 0x5000-0x507F, 0x5080-0x50BF and 0x5100-0x51FF have storage; nothing else does");
        bool threwRange = false;
        try { ((SAV5B2W2Boundless)boundless.Clone()).SetExtendedEventWork(0x50C0, 1); } catch (ArgumentOutOfRangeException) { threwRange = true; }
        Check(threwRange && !boundless.TryGetExtendedEventWork(0x50C0, out _), "a work the game has no storage for is refused instead of being lost");

        var none = original.ToArray();
        none.AsSpan(SAV5B2W2Boundless.ModuleOffsetA, 8).Clear();
        none.AsSpan(SAV5B2W2Boundless.ModuleOffsetB, 8).Clear();
        if (SaveUtil.TryGetSaveFile((Memory<byte>)none, out var noneSav) && noneSav is SAV5B2W2Boundless n)
        {
            bool threw = false;
            try { n.GameCornerCoins = 5; } catch (InvalidOperationException) { threw = true; }
            n.GameCornerCoins = 0;
            Check(!n.HasExtendedEventFlags && n.GameCornerCoins == 0 && threw, "without a readable module the coins read 0 and a value that cannot be stored is refused loudly");
        }
        else
            Check(false, "module-less test save could not be loaded");
    }

    private static void TestEventLabels(SaveFile sav, Action<bool, string> Check)
    {
        // Every flag the game can store must have a name, and the names must be the ones the ROM's scripts support.
        var labels = new EventLabelCollection("boundless", SAV5B2W2Boundless.ExtendedEventFlagCount, 0x1AF);
        var flags = labels.Flag;
        var byIndex = flags.ToDictionary(f => f.Index);
        Check(flags.Count == byIndex.Count && flags.Count == 0xBF8 + 0x1000 + 0x200, $"every stored flag has exactly one label ({flags.Count}: 0..0xBF7, 0x3000..0x3FFF and 0x4400..0x45FF)");
        Check(Enumerable.Range(0, 0xBF8).All(byIndex.ContainsKey) && ExtendedFlagRange().All(byIndex.ContainsKey) && !flags.Any(f => f.Index is (>= 0xBF8 and < 0x3000) or (>= 0x4000 and < 0x4400)), "no flag is missing and none of the ranges the game has no storage for is labeled");
        Check(flags.All(f => f.Name.StartsWith($"[{f.Index:0000}] ", StringComparison.Ordinal) && f.Name.Length > 8), "every name starts with its own flag number (as the diff and custom-flag boxes show it) and has text");
        Check(flags.All(f => f.Type != NamedEventType.None), "every label has a valid type (no unknown type character)");
        Check(flags.Count(f => f.Type == NamedEventType.Unused) is > 3000 and < 5000 && flags.Count(f => f.Type != NamedEventType.Unused) > 2500, $"unused flags are marked as such ({flags.Count(f => f.Type == NamedEventType.Unused)} unused, {flags.Count(f => f.Type != NamedEventType.Unused)} in use)");

        // The ROM's scripts set flag 399 when Regice is caught (Iceberg Chamber) and 400 for Regirock (Rock Peak Chamber); the original game's table has them the other way round.
        Check(byIndex[399].Name == "[0399] Regice Captured" && byIndex[400].Name == "[0400] Regirock Captured" && byIndex[921].Name == "[0921] Regice Disappeared" && byIndex[922].Name == "[0922] Regirock Disappeared", "Regice / Regirock flags match the ROM's scripts");
        Check(byIndex[0x5F0 + 156].Name.Contains("Cheren", StringComparison.Ordinal) && byIndex[0x5F0 + 156].Type == NamedEventType.TrainerToggle, "trainer flags are 0x5F0 + trainer ID (156 = Cheren) and named from the trainer table");

        // The hack's trainer-ID -> flag function (ARM9 0x020B71B0): IDs 0-816 -> 0x5F0 + ID, 817-999 -> ID + 0x2ECF, 1000+ -> ID + 0x4018.
        static int TrainerFlag(int id) => id >= 1000 ? id + 0x4018 : id > 816 ? id + 0x2ECF : id + 0x5F0;
        var trainerLabels = flags.Where(f => f.Type == NamedEventType.TrainerToggle && f.Name.Contains("] Defeated: ", StringComparison.Ordinal)).ToArray();
        var named = trainerLabels.Select(f => (Label: f, Id: System.Text.RegularExpressions.Regex.Match(f.Name, @"\(trainer (\d+)[,)]"))).ToArray();
        Check(trainerLabels.Length > 1100 && named.All(t => t.Id.Success && TrainerFlag(int.Parse(t.Id.Groups[1].Value)) == t.Label.Index), $"all {trainerLabels.Length} trainer labels sit on the flag the game's trainer-ID function gives them (and say which trainer ID)");
        Check(byIndex[0x3200].Name.Contains("Shauna", StringComparison.Ordinal) && byIndex[0x3200].Name.Contains("(trainer 817", StringComparison.Ordinal) && byIndex[0x4401].Name.Contains("Mikey", StringComparison.Ordinal) && byIndex[0x450F].Name.Contains("(trainer 1271", StringComparison.Ordinal),
              "the hack's relocated trainer flags are named too (817 = Shauna at 0x3200, 1001 = Mikey at 0x4401, 1271 at 0x450F)");
        Check(byIndex[0x4510].Type == NamedEventType.Unused && Enumerable.Range(0x921, 0x9A5 - 0x921).All(i => byIndex[i].Type != NamedEventType.TrainerToggle) && byIndex[2403].Name == "[2403] Has Running Shoes", "flags after the trainer block (0x921-0x9A4: system flags) are not mistaken for trainers");
        Check(byIndex[0xB04].Name.Contains("PP Up", StringComparison.Ordinal) && byIndex[0xB04].Type == NamedEventType.HiddenItem, "hidden item slots start at 0xB04 (first one: PP Up in Striaton City)");
        Check(byIndex[2476].Name.Contains("Castelia City", StringComparison.Ordinal) && byIndex[2476].Type == NamedEventType.FlyToggle, "arrival flags come from the town map (2476 = Castelia City)");
        Check(byIndex[0x30DB].Name.Contains("Keldeo", StringComparison.Ordinal) && byIndex[0x30DE].Name.Contains("Tornadus", StringComparison.Ordinal), "extended flags are named from their scripts (Keldeo, Tornadus encounters)");

        var work = labels.Work;
        Check(work.Count == 0x1AF && Enumerable.Range(0, 0x1AF).All(i => work.Any(w => w.Index == i)), "every stored event work (0..430) has a label");
        Check(work.All(w => w.Name.StartsWith($"[{w.Index:0000}] ", StringComparison.Ordinal)), "work names start with their own number");
        Check(work.First(w => w.Index == 48).PredefinedValues.Count > 3, "the starter work keeps its named values (Snivy / Tepig / Oshawott)");

        // Saves whose extension module is unreadable only have the vanilla flags: the same file loads and just leaves the extended labels out.
        var plain = new EventLabelCollection("boundless", 0xBF8, 0x1AF);
        Check(plain.Flag.Count == 0xBF8 && plain.Flag.All(f => f.Index < 0xBF8), "with only the vanilla 0xBF8 flags the extended labels are skipped instead of failing");
    }

    private static void TestItems(SaveFile sav, byte[] original, Action<bool, string> Check)
    {
        // Item IDs above #638 are the hack's own items, so names/pockets must come from the ROM rather than PKHeX's official lists.
        var names = GameInfo.Strings.GetItemStrings(sav.Context, sav.Version);
        Check(names.Length == BoundlessB2.MaxItemID + 1, "item name list has one entry per hack item ID (1179)");
        Check(names[887] == "Inf. Rare Candy" && names[639] == "Gengarite" && names[431] == "DexNav" && names[1178] == "HM07", "item names come from the ROM (Inf. Rare Candy #887, Gengarite #639, DexNav #431, HM07 #1178)");
        Check(names[0].StartsWith('(') && sav.MaxItemID == 1178, "item 0 is the localized (None); MaxItemID is 1178");

        var bag = sav.Inventory;
        var capacities = bag.Pouches.Select(p => p.Items.Length).ToArray();
        Check(capacities.SequenceEqual([310, 83, 109 + BoundlessB2.ExtendedTMCount, 48, 64]), "bag pouches have the game's capacities (310 items, 83 key items, 214 TM slots, 48 medicine, 64 berries)");
        Check(bag.GetPouch(InventoryType.Items).Items[0] is { Index: 4, Count: 7 }, "the Poké Balls in the first save slot are read from the Items pouch");
        var keyIds = bag.GetPouch(InventoryType.KeyItems).Items.Where(i => i.Count > 0).Select(i => i.Index).ToArray();
        Check(keyIds.SequenceEqual([621, 437, 442, 431]), "key items (Xtransceiver, Pal Pad, Town Map, DexNav) are read from the Key Items pouch");

        // Every real item belongs to exactly one pouch.
        int named = Enumerable.Range(1, BoundlessB2.MaxItemID).Count(i => names[i] != "???" && names[i].Length != 0);
        int listed = new[] { InventoryType.Items, InventoryType.KeyItems, InventoryType.TMHMs, InventoryType.Medicine, InventoryType.Berries }.Sum(t => bag.Info.GetItems(t).Length);
        Check(named == listed, $"every named item ({named}) is listed in exactly one pouch ({listed})");
        Check(bag.Info.GetItems(InventoryType.Medicine).Contains((ushort)887) && bag.Info.GetItems(InventoryType.Items).Contains((ushort)639) && bag.Info.GetItems(InventoryType.TMHMs).Contains((ushort)1178) && bag.Info.GetItems(InventoryType.KeyItems).Contains((ushort)1001), "new items land in the pockets the game uses (Inf. Rare Candy → Medicine, Gengarite → Items, HM07 → TMs, Key Stone → Key Items)");
        Check(sav.HeldItems.Contains((ushort)639) && !sav.HeldItems.Contains((ushort)431) && !sav.HeldItems.Contains((ushort)328), "held-item list contains Mega Stones but neither Key Items nor TMs");
        Check(ItemRestrictions.IsHeldItemAllowed(639, EntityContext.Gen5) && !ItemRestrictions.IsHeldItemAllowed(1178, EntityContext.Gen5), "legality accepts a Mega Stone as held item and rejects HM07");
        var held = new FilteredGameDataSource(sav, GameInfo.Sources).Items;
        Check(held.Any(x => x.Text == "Gengarite" && x.Value == 639) && held.All(x => x.Value <= 1178), "held-item drop-down offers the hack's items");

        // Edit the bag: new items in three pouches, export, re-read.
        var work = sav.Clone();
        var edited = work.Inventory;
        edited.GetPouch(InventoryType.Medicine).Items[2] = new InventoryItem { Index = 887, Count = 99 };
        edited.GetPouch(InventoryType.Items).Items[1] = new InventoryItem { Index = 639, Count = 1 };
        edited.GetPouch(InventoryType.TMHMs).Items[0] = new InventoryItem { Index = 1178, Count = 1 };
        edited.GetPouch(InventoryType.Berries).Items[0] = new InventoryItem { Index = 149, Count = 5 };
        edited.CopyTo(work);
        var bytes = work.Write().ToArray();
        var ok = SaveUtil.TryGetSaveFile((Memory<byte>)bytes, out var back) && back is SAV5B2W2Boundless { IsModuleBindingValid: true } && back.ChecksumsValid;
        Check(ok, "a save with edited bag exports with valid checksums and module binding");
        if (ok && back is not null)
        {
            var b = back.Inventory;
            Check(b.GetPouch(InventoryType.Medicine).Items[2] is { Index: 887, Count: 99 }, "Inf. Rare Candy (#887) survives export → reload");
            Check(b.GetPouch(InventoryType.Items).Items[1] is { Index: 639, Count: 1 } && b.GetPouch(InventoryType.TMHMs).Items[0] is { Index: 1178, Count: 1 }, "Gengarite (#639) and HM07 (#1178) survive export → reload");
            Check(b.GetPouch(InventoryType.Items).Items[0] is { Index: 4, Count: 7 } && b.GetPouch(InventoryType.KeyItems).Items.Count(i => i.Count > 0) == 4, "untouched pouch slots are preserved");
        }

        // Loading a normal Black 2 / White 2 save switches the hack's global tables off again.
        var vanilla = new SAV5B2W2();
        Check(!BoundlessB2.IsActive && GameInfo.Strings.GetItemStrings(vanilla.Context, vanilla.Version)[639] != "Gengarite" && vanilla.MaxItemID == 638, "a normal Gen 5 save restores the official item/species tables");
        Check(SaveUtil.TryGetSaveFile((Memory<byte>)original.ToArray(), out var again) && again is SAV5B2W2Boundless && BoundlessB2.IsActive && GameInfo.Strings.GetItemStrings(again.Context, again.Version)[639] == "Gengarite", "…and re-opening a hack save turns the hack tables back on");
    }

    /// <summary>
    /// The editor keeps one hack save open while PKHeX creates other save objects in the background (folder scans, blank saves, the save list, ...).
    /// It turns automatic switching off and switches explicitly when a save becomes the one that is edited: a normal Black 2 / White 2 save that is
    /// merely created must not turn the hack off, or Mega Magearna / Urshifu / every species above #649 is reported as "does not exist in origin game".
    /// </summary>
    private static void TestSwitching(SaveFile sav, Action<bool, string> Check)
    {
        bool automatic = BoundlessB2.AutomaticSwitching;
        try
        {
            bool OriginValid(Species species, byte form)
            {
                var pk = sav.BlankPKM;
                pk.Species = (ushort)species;
                pk.Form = form;
                pk.CurrentLevel = pk.MetLevel = 50;
                pk.OriginalTrainerName = "TEST";
                pk.TID16 = 1234;
                pk.SID16 = 4321;
                pk.Language = 2;
                pk.Version = sav.Version;
                pk.Ability = ((IPersonalAbility12)pk.PersonalInfo).Ability1;
                pk.Move1 = 1;
                pk.RefreshChecksum();
                var la = new LegalityAnalysis(pk, sav.Personal);
                return pk.IsOriginValid && la.Results.All(r => r.Identifier != CheckIdentifier.GameOrigin || r.Valid);
            }

            (Species, byte)[] above649 = [(Species.Magearna, 1), (Species.Urshifu, 0), (Species.Urshifu, 1), (Species.Rookidee, 0), (Species.Wattrel, 0), (Species.Ursaluna, 0)];
            bool AllExist() => above649.All(s => OriginValid(s.Item1, s.Item2));

            BoundlessB2.AutomaticSwitching = false;
            BoundlessB2.SetActiveFor(sav);
            Check(BoundlessB2.IsActive && ReferenceEquals(PersonalTable.B2W2, BoundlessB2.Personal), "SetActiveFor(hack save) turns the hack's data tables on");
            Check(AllExist(), "Mega Magearna, Urshifu (Single Strike / Rapid Strike), Rookidee, Wattrel and Ursaluna exist in the game while the hack save is open");

            // Everything the editor does in the background while the hack save stays open: none of it may switch the hack off.
            var blank = new SAV5B2W2();
            var blankBytes = blank.Write().ToArray();
            bool parsed = SaveUtil.TryGetSaveFile((Memory<byte>)blankBytes, out var normal) && normal is SAV5B2W2 and not SAV5B2W2Boundless;
            var cloned = blank.Clone();
            var white = BlankSaveFile.Get(GameVersion.W2, "TEST");
            var black = BlankSaveFile.Get(GameVersion.B2, sav);
            Check(parsed && cloned is SAV5B2W2 && white is SAV5B2W2 and not SAV5B2W2Boundless && black is SAV5B2W2, "normal Black 2 / White 2 saves can be created (new, from bytes, cloned, blank)");
            Check(BoundlessB2.IsActive && ReferenceEquals(PersonalTable.B2W2, BoundlessB2.Personal) && sav.Personal.IsSpeciesInGame(BoundlessB2.MaxSpeciesID), "…and leave the hack's data tables on");
            Check(AllExist(), "…so every species above #649 is still valid for the hack save");
            Check(SaveUtil.TryGetSaveFile((Memory<byte>)sav.Write().ToArray(), out var hackAgain) && hackAgain is SAV5B2W2Boundless && AllExist(), "creating another hack save object does not change anything either");
            var cloneOfHack = sav.Clone();
            Check(cloneOfHack is SAV5B2W2Boundless && BoundlessB2.IsActive, "cloning the open hack save keeps the hack on");

            // Opening a save in the editor is what switches the tables, both ways.
            BoundlessB2.SetActiveFor(normal!);
            Check(!BoundlessB2.IsActive && !ReferenceEquals(PersonalTable.B2W2, BoundlessB2.Personal) && GameInfo.Strings.GetItemStrings(normal!.Context, normal.Version)[639] != "Gengarite" && normal.MaxItemID == 638, "opening a normal Black 2 / White 2 save (SetActiveFor) switches the hack off");
            BoundlessB2.SetActiveFor(sav);
            Check(BoundlessB2.IsActive && AllExist() && GameInfo.Strings.GetItemStrings(sav.Context, sav.Version)[639] == "Gengarite", "opening the hack save again (SetActiveFor) switches the hack back on");

            // Other formats: the hack is off for them.
            BoundlessB2.SetActiveFor(BlankSaveFile.Get(GameVersion.SW, "TEST"));
            Check(!BoundlessB2.IsActive, "opening a save of another game switches the hack off");
            BoundlessB2.SetActiveFor(sav);

            // The command-line tools keep the old behaviour: the newest save created decides.
            BoundlessB2.AutomaticSwitching = true;
            _ = new SAV5B2W2();
            bool offAutomatic = !BoundlessB2.IsActive;
            _ = SaveUtil.TryGetSaveFile((Memory<byte>)sav.Write().ToArray(), out _);
            Check(offAutomatic && BoundlessB2.IsActive, "with automatic switching (tools that open one save at a time) the save that was created last decides");
        }
        finally
        {
            BoundlessB2.AutomaticSwitching = automatic;
            BoundlessB2.SetActiveFor(sav);
        }
    }

    /// <summary> Moves and species the game cannot handle (it stops with its error screen when it shows such a Pokémon): refused on write, repaired on export. </summary>
    private static void TestGuard(SaveFile sav, byte[] original, Action<bool, string> Check)
    {
        const ushort Magearna = (ushort)Species.Magearna;
        const ushort Urshifu = (ushort)Species.Urshifu;
        const int StoredSize = 136; // a Pokémon in a box

        Check(BoundlessB2.MaxMoveID == BoundlessMoveData.Count - 1 && BoundlessB2.MovePP.Length == BoundlessMoveData.Count, "the move limit of the guard is the last slot of the ROM's move table");
        Check(BoundlessSaveGuard.IsMoveInTable(0) && BoundlessSaveGuard.IsMoveInTable(560) && BoundlessSaveGuard.IsMoveInTable(919)
              && !BoundlessSaveGuard.IsMoveInTable(920) && !BoundlessSaveGuard.IsMoveInTable(921) && !BoundlessSaveGuard.IsMoveInTable(65535),
              "moves up to #919 (also those the hack has not implemented) are in the game's table, #920 and above are not");
        var lastRaw = (ushort)(BoundlessB2.RawSpeciesCount - 1);
        Check(BoundlessSaveGuard.IsSpeciesInTable(Magearna) && BoundlessSaveGuard.IsSpeciesInTable(BoundlessB2.MaxSpeciesID)
              && BoundlessSaveGuard.IsSpeciesInTable((ushort)(0x8000 | lastRaw)) && !BoundlessSaveGuard.IsSpeciesInTable((ushort)(0x8000 | BoundlessB2.RawSpeciesCount)) && !BoundlessSaveGuard.IsSpeciesInTable(2000),
              "species: every Pokémon of the hack and every ID up to the end of the game's table is in the table, past it is not");

        var work = (SAV5B2W2Boundless)sav.Clone();
        var plain = EntityImportSettings.FromFlags(EntityImportFlags.Checksum);

        // A Pokémon with PP 5/7/9/11 and PP Ups 1/2/3/0 on its four moves.
        PK5 Make(ushort species, byte form, ushort m1, ushort m2, ushort m3, ushort m4)
        {
            var pk = (PK5)work.BlankPKM;
            pk.Species = species;
            pk.Form = form;
            pk.CurrentLevel = pk.MetLevel = 50;
            pk.OriginalTrainerName = "TEST";
            pk.TID16 = 1234;
            pk.SID16 = 4321;
            pk.Language = 2;
            pk.Version = work.Version;
            pk.PID = 0x12345670;
            pk.Move1 = m1; pk.Move2 = m2; pk.Move3 = m3; pk.Move4 = m4;
            pk.Move1_PP = 5; pk.Move2_PP = 7; pk.Move3_PP = 9; pk.Move4_PP = 11;
            pk.Move1_PPUps = 1; pk.Move2_PPUps = 2; pk.Move3_PPUps = 3; pk.Move4_PPUps = 0;
            pk.RefreshChecksum();
            return pk;
        }

        // On write: the moves are removed, the others keep their order, PP and PP Ups.
        var bad = Make(Magearna, 1, 921, 33, 1000, 0);
        work.SetBoxSlotAtIndex(bad, 3, 7, plain);
        var back = work.GetBoxSlotAtIndex(3, 7);
        Check(back.Species == Magearna && back.Form == 1 && back.Move1 == 33 && back.Move2 == 0 && back.Move3 == 0 && back.Move4 == 0
              && back.Move1_PP == 7 && back.Move1_PPUps == 2 && back.Move2_PP == 0 && back.Move2_PPUps == 0 && back.ChecksumValid,
              "a Pokémon with moves past the game's table (921, 1000) is written without them: the other move keeps its slot order, PP and PP Ups");
        Check(bad.Move1 == 921 && bad.Move3 == 1000, "…and the Pokémon that was passed in is not modified");
        var viaEditor = Make(Magearna, 1, 33, 2048, 0, 0);
        work.SetBoxSlotAtIndex(viaEditor, 3, 6); // all the write flags, like the editor
        Check(work.GetBoxSlotAtIndex(3, 6) is { Move1: 33, Move2: 0 }, "…also with the editor's write flags (PP healed, Pokédex, records)");

        var none = Make(Magearna, 1, 921, 922, 65535, 2048);
        work.SetBoxSlotAtIndex(none, 3, 8, plain);
        var fallback = work.GetBoxSlotAtIndex(3, 8);
        Span<ushort> wild = stackalloc ushort[4];
        BoundlessB2.GetEncounterMoves(Magearna, 1, 50, wild);
        Check(wild[0] != 0 && fallback.Move1 == wild[0] && fallback.Move2 == wild[1] && fallback.Move3 == wild[2] && fallback.Move4 == wild[3]
              && fallback.Move1_PP == BoundlessB2.MovePP[wild[0]] && fallback.Move1_PPUps == 0,
              "a Pokémon left without any move gets the moves of a wild Pokémon of its level (with full PP)");

        var edge = Make(Magearna, 1, 919, 560, 920, 0);
        work.SetBoxSlotAtIndex(edge, 3, 9, plain);
        var edged = work.GetBoxSlotAtIndex(3, 9);
        Check(edged.Move1 == 919 && edged.Move2 == 560 && edged.Move3 == 0 && edged.Move4 == 0, "#919 and a move the hack has not implemented (#560) stay, #920 goes");
        var healthy = Make(Magearna, 1, 919, 560, 33, 1);
        work.SetBoxSlotAtIndex(healthy, 3, 10, plain);
        var kept = work.GetBoxSlotAtIndex(3, 10);
        Check(kept.Move1 == 919 && kept.Move2 == 560 && kept.Move3 == 33 && kept.Move4 == 1 && kept.Move1_PP == 5 && kept.Move2_PP == 7 && kept.Move3_PP == 9 && kept.Move4_PP == 11
              && kept.Move1_PPUps == 1 && kept.Move2_PPUps == 2 && kept.Move3_PPUps == 3 && kept.Move4_PPUps == 0, "a Pokémon whose moves are all in the table is written exactly as it is");

        work.SetPartySlotAtIndex(Make(Urshifu, 1, 33, 1000, 0, 0), 0, plain);
        Check(work.GetPartySlotAtIndex(0) is { Species: Urshifu, Form: 1, Move1: 33, Move2: 0 }, "the party gets the same treatment");

        // The guard does not depend on which data tables are switched on.
        try
        {
            BoundlessB2.Deactivate();
            work.SetBoxSlotAtIndex(Make(Magearna, 1, 33, 921, 0, 0), 3, 11, plain);
        }
        finally
        {
            BoundlessB2.SetActiveFor(sav);
        }
        Check(work.GetBoxSlotAtIndex(3, 11) is { Species: Magearna, Move1: 33, Move2: 0 }, "…whichever data tables are switched on");

        // On export: what is already in the save is repaired (here put in the way the game would have it, bypassing the write guard).
        SaveUtil.TryGetSaveFile((Memory<byte>)original.ToArray(), out var loaded);
        var broken = (SAV5B2W2Boundless)loaded!;
        void RawPut(int box, int slot, PK5 pk, ushort rawSpecies)
        {
            var copy = (PK5)pk.Clone();
            copy.Species = rawSpecies;
            copy.RefreshChecksum();
            copy.WriteEncryptedDataStoredRaw(broken.Data.Slice(broken.GetBoxSlotOffset(box, slot), StoredSize));
        }

        var unknownRaw = Enumerable.Range(1, BoundlessB2.RawSpeciesCount - 1).Select(r => (ushort)r).FirstOrDefault(r => BoundlessB2.ToNational(r) >= 0x8000);
        RawPut(3, 7, Make(Magearna, 1, 921, 33, 1000, 0), BoundlessB2.ToRaw(Magearna));        // Box 4, slot 8: two moves past the table
        RawPut(30, 2, Make(Urshifu, 1, 65535, 0, 0, 0), BoundlessB2.ToRaw(Urshifu));            // Box 31, slot 3 (one of the extra boxes): all moves past the table
        RawPut(4, 0, Make(Magearna, 1, 33, 0, 0, 0), 1200);                                      // Box 5, slot 1: species past the table
        RawPut(4, 2, Make(Magearna, 1, 921, 33, 0, 0), 1300);                                    // Box 5, slot 3: both
        if (unknownRaw != 0)
            RawPut(4, 1, Make(Magearna, 1, 33, 0, 0, 0), unknownRaw);                           // Box 5, slot 2: an ID inside the table that has no National Dex number: fine
        var before = broken.Data.ToArray();
        var found = broken.CheckStorage(repair: false);
        Check(found.Count == 4 && found.Count(i => i.Problem == BoundlessProblem.MoveOutsideTable) == 2 && found.Count(i => i.Problem == BoundlessProblem.SpeciesOutsideTable) == 1
              && found.Count(i => i.Problem == (BoundlessProblem.SpeciesOutsideTable | BoundlessProblem.MoveOutsideTable)) == 1 && found.All(i => !i.Repaired),
              $"the check finds the {found.Count} Pokémon the game cannot handle (any box, also the extra ones) and nothing else (an ID without a National Dex number is not a problem)");
        Check(before.AsSpan().SequenceEqual(broken.Data) && broken.ChecksumInfo.Contains("Box 4, slot 8") && broken.ChecksumInfo.Contains("Box 31, slot 3"), "…without changing anything; the checksum info lists them");

        // The listing of `info` has to cope with exactly these Pokémon: it shows the IDs the game does not have instead of failing on them.
        bool described;
        try
        {
            described = Describe(broken.GetBoxSlotAtIndex(3, 7)).Contains("#921?") && Describe(broken.GetBoxSlotAtIndex(30, 2)).Contains("#65535?")
                        && Describe(broken.GetBoxSlotAtIndex(4, 0)).Contains("ID 1200?") && Describe(broken.GetBoxSlotAtIndex(4, 2)).Contains("ID 1300?");
        }
        catch (IndexOutOfRangeException)
        {
            described = false;
        }
        Check(described, "`info` names the moves and species the game does not have by their ID");

        var written = broken.Write().ToArray();
        var report = broken.StorageReport;
        Check(report.Contains("Box 4, slot 8") && report.Contains("Box 31, slot 3") && report.Contains("Box 5, slot 1") && report.Contains("delete"), "exporting reports what it repaired and what it could not");
        SaveUtil.TryGetSaveFile((Memory<byte>)written, out var rereadSave);
        var reread = (SAV5B2W2Boundless)rereadSave!;
        var a = reread.GetBoxSlotAtIndex(3, 7);
        var b = reread.GetBoxSlotAtIndex(30, 2);
        var e5 = reread.GetBoxSlotAtIndex(4, 2);
        Check(a is { Species: Magearna, Move1: 33, Move2: 0, Move3: 0, Move4: 0, Move1_PP: 7, Move1_PPUps: 2 } && a.ChecksumValid, "…the moves past the table are gone from the exported save, the other move is as it was");
        Check(b.Species == Urshifu && b.Move1 != 0 && b.Move1 <= BoundlessB2.MaxMoveID && b.Move2 <= BoundlessB2.MaxMoveID && b.Move3 <= BoundlessB2.MaxMoveID && b.Move4 <= BoundlessB2.MaxMoveID, "…a Pokémon that only had such moves has valid ones");
        var remaining = reread.CheckStorage(repair: false);
        Check(remaining.Count == 2 && remaining.All(i => (i.Problem & BoundlessProblem.SpeciesOutsideTable) != 0) && e5.Move1 == 33 && e5.Move2 == 0, "…a species past the table is left as it is (it cannot be repaired), its moves are repaired too");

        bool othersUntouched = true;
        for (int box = 0; box < reread.BoxCount; box++)
        {
            for (int slot = 0; slot < reread.BoxSlotCount; slot++)
            {
                if ((box, slot) is (3, 7) or (30, 2) or (4, 2))
                    continue;
                var ofs = reread.GetBoxSlotOffset(box, slot);
                othersUntouched &= before.AsSpan(ofs, StoredSize).SequenceEqual(written.AsSpan(ofs, StoredSize));
            }
        }
        Check(othersUntouched, "…and every other slot of the 40 boxes is byte for byte what it was");
        var writtenAgain = reread.Write().ToArray();
        Check(writtenAgain.AsSpan().SequenceEqual(written) && reread.StorageReport.Contains("Box 5, slot 1") && !reread.StorageReport.Contains("Box 4, slot 8"), "…and exporting again changes nothing more");

        // Nothing wrong: nothing is touched, nothing is reported.
        SaveUtil.TryGetSaveFile((Memory<byte>)original.ToArray(), out var clean);
        var cleanSave = (SAV5B2W2Boundless)clean!;
        var cleanBytes = cleanSave.Write().ToArray();
        Check(cleanBytes.AsSpan().SequenceEqual(original) && cleanSave.StorageReport.Length == 0 && cleanSave.CheckStorage(repair: false).Count == 0 && BoundlessSaveGuard.FormatReport([]).Length == 0,
              "a save without such Pokémon is exported byte for byte as it was, without a report");
    }

    private static void TestMoves(SaveFile sav, Action<bool, string> Check)
    {
        // The hack ships the move table of the newest games with the newer moves' types (Fairy exists) but has not implemented every move.
        var context = sav.Context;
        byte TypeOf(Move m) => MoveInfo.GetType((ushort)m, context);
        Check(TypeOf(Move.FleurCannon) == 17 && TypeOf(Move.PlayRough) == 17, "Fleur Cannon and Play Rough are Fairy (they were shown as Normal)");
        Check(TypeOf(Move.Ember) == 9 && TypeOf(Move.WaterGun) == 10 && TypeOf(Move.KarateChop) == 1 && TypeOf(Move.Pound) == 0, "Ember is Fire, Water Gun Water, Karate Chop Fighting, Pound Normal");
        Check(TypeOf(Move.Curse) == 7 && TypeOf(Move.IcePunch) == 14 && TypeOf(Move.MalignantChain) == 3, "Curse is Ghost, Ice Punch Ice and Malignant Chain Poison (Gen 4+ type numbering, no '???' type)");

        int count = BoundlessMoveData.Count;
        Check(count == BoundlessB2.MaxMoveID + 1 && BoundlessB2.MovePP.Length == count, $"the move table has {BoundlessB2.MaxMoveID + 1} slots, one per move ID");
        var implemented = Enumerable.Range(1, count - 1).Where(m => BoundlessMoveData.IsImplemented((ushort)m)).ToArray();
        var pp = BoundlessB2.MovePP.ToArray();
        var types = BoundlessMoveData.Types.ToArray();
        Check(implemented.Length > 600 && implemented.All(m => pp[m] > 0 && types[m] <= 17), $"{implemented.Length} moves exist in the hack, each with PP and a valid type");
        Check(Enumerable.Range(1, count - 1).Except(implemented).All(m => pp[m] == 0 && types[m] == 0), "moves the hack has not implemented have no PP and no type");
        Check(!BoundlessMoveData.IsImplemented((ushort)Move.TrickorTreat) && !BoundlessMoveData.IsImplemented((ushort)Move.ForestsCurse) && !BoundlessMoveData.IsImplemented(0) && !BoundlessMoveData.IsImplemented(5000), "Trick-or-Treat and Forest's Curse are not implemented; neither are move 0 and IDs past the table");
        Check(BoundlessMoveData.IsImplemented((ushort)Move.FleurCannon) && BoundlessMoveData.IsImplemented((ushort)Move.PowerTrip) && BoundlessMoveData.IsImplemented((ushort)Move.Pound) && BoundlessMoveData.IsImplemented((ushort)Move.SurgingStrikes), "Fleur Cannon, Power Trip, Pound and Surging Strikes (new in the Definitive Edition) are implemented");

        // The ROM also implements a few Z-Moves, which no Pokémon can know: the normal lists leave them out, the HaX list offers every move the game has.
        var knowable = implemented.Where(m => MoveInfo.IsMoveKnowable((ushort)m)).ToArray();
        foreach (var haX in new[] { false, true })
        {
            var moves = new FilteredGameDataSource(sav, GameInfo.Sources, haX).Moves;
            var ids = moves.Select(m => m.Value).Where(v => v != 0).ToArray();
            string mode = haX ? "HaX " : string.Empty;
            var expected = haX ? implemented : knowable;
            Check(ids.All(v => BoundlessMoveData.IsImplemented((ushort)v)) && !ids.Contains((int)Move.TrickorTreat), $"the {mode}move list offers only moves that exist in the game (no Trick-or-Treat)");
            Check(ids.Length == ids.Distinct().Count() && ids.Order().SequenceEqual(expected.Order()), $"the {mode}move list offers every {(haX ? "implemented" : "knowable")} move exactly once ({ids.Length})");
        }

        // Legality: a move the game does not have is flagged, an implemented move is accepted.
        var template = sav.BoxData.First(p => p.Species == (ushort)Species.Rookidee);
        bool Valid(Move first)
        {
            var pk = template.Clone();
            pk.SetMoves([(ushort)first, (ushort)Move.Peck, (ushort)Move.Leer, (ushort)Move.HoneClaws]);
            pk.HealPP();
            return new LegalityAnalysis(pk, sav.Personal).Valid;
        }
        Check(Valid(Move.FleurCannon) && Valid(Move.SurgingStrikes) && !Valid(Move.TrickorTreat) && !Valid(Move.ForestsCurse), "legality accepts Fleur Cannon and Surging Strikes and flags Trick-or-Treat / Forest's Curse");

        // The vanilla tables are untouched by the hack (a normal Gen 5 save still uses Black 2 / White 2's move types).
        BoundlessB2.Deactivate();
        bool vanillaTypes = MoveInfo.GetType((ushort)Move.Ember, EntityContext.Gen5) == 9 && MoveInfo.GetType((ushort)Move.FleurCannon, EntityContext.Gen5) == 0;
        BoundlessB2.Activate();
        Check(vanillaTypes && MoveInfo.GetType((ushort)Move.FleurCannon, EntityContext.Gen5) == 17, "a normal Gen 5 save keeps the official move types; the hack's apply only while a hack save is open");
    }

    private static void TestItemIcons(SaveFile sav, Action<bool, string> Check)
    {
        // The icons are the ROM's own, picked by the same tables the game uses, so items the official sprite set does not have (Magearnite, ...) get one too.
        var names = GameInfo.Strings.GetItemStrings(sav.Context, sav.Version);
        Check(BoundlessItemIcons.ItemCount == BoundlessB2.MaxItemID + 1 && BoundlessItemIcons.IconCount > 500, $"the icon table covers all {BoundlessB2.MaxItemID + 1} items ({BoundlessItemIcons.IconCount} distinct icons)");

        var real = Enumerable.Range(1, BoundlessB2.MaxItemID).Where(i => names[i] is not ("???" or "")).ToArray();
        var without = real.Where(i => !BoundlessItemIcons.HasIcon(i)).ToArray();
        Check(without.Length < 40 && without.All(i => names[i].StartsWith("Data Card", StringComparison.Ordinal)), $"{real.Length - without.Length} of {real.Length} named items have an icon; only the Data Cards (which the game shows without one) do not");
        Check(real.All(i => BoundlessItemIcons.HasIcon(i) == (BoundlessItemIcons.GetIconNumber(i) >= 0)) && !Enumerable.Range(1, BoundlessB2.MaxItemID).Except(real).Any(BoundlessItemIcons.HasIcon), "unused item IDs (???) have no icon");

        int magearnite = Array.IndexOf(names, "Magearnite");
        Check(magearnite == 726 && BoundlessItemIcons.TryGetIcon(magearnite, out var mage) && mage.Width > 8 && mage.Height > 8, "Magearnite (#726) has an icon");
        Check(BoundlessItemIcons.GetIconNumber(1) != BoundlessItemIcons.GetIconNumber(2) && BoundlessItemIcons.GetIconNumber(17) != BoundlessItemIcons.GetIconNumber(18), "different items show different icons (Master Ball / Ultra Ball, Potion / Antidote)");
        Check(BoundlessItemIcons.GetIconNumber(328) != BoundlessItemIcons.GetIconNumber(329), "TMs of different move types are coloured differently (TM01 / TM02)");

        // TM120 to TM125 (items 1048-1053) are new in the Definitive Edition. The game's code gives them a fixed icon instead of a slot of the extended icon list.
        byte[] Silhouette(int item)
        {
            BoundlessItemIcons.TryGetIcon(item, out var icon);
            return icon is null ? [] : [(byte)icon.Width, (byte)icon.Height, .. Enumerable.Range(0, icon.Width * icon.Height).Select(p => icon.Bgra[(p * 4) + 3])];
        }
        var newTms = Enumerable.Range(1048, 6).ToArray();
        var disc = Silhouette(328);
        Check(newTms.All(i => names[i] == $"TM{120 + i - 1048}" && BoundlessItemIcons.HasIcon(i) && disc.AsSpan().SequenceEqual(Silhouette(i))) && newTms.Select(BoundlessItemIcons.GetIconNumber).Distinct().Count() >= 4,
              "TM120 to TM125 are named and show the TM disc, coloured by move type like the older TMs");

        // Every icon is cropped to its content, small enough for the box sprites, and has the pixels of a 32-bit image.
        var problems = new List<string>();
        foreach (var item in real.Where(BoundlessItemIcons.HasIcon))
        {
            BoundlessItemIcons.TryGetIcon(item, out var icon);
            if (icon is null || icon.Width is < 1 or > BoundlessItemIcons.MaxSize || icon.Height is < 1 or > BoundlessItemIcons.MaxSize || icon.Bgra.Length != icon.Width * icon.Height * 4)
            {
                problems.Add($"{names[item]}: bad size");
                continue;
            }
            bool Visible(int x, int y) => icon.Bgra[(((y * icon.Width) + x) * 4) + 3] != 0;
            bool top = Enumerable.Range(0, icon.Width).Any(x => Visible(x, 0)), bottom = Enumerable.Range(0, icon.Width).Any(x => Visible(x, icon.Height - 1));
            bool left = Enumerable.Range(0, icon.Height).Any(y => Visible(0, y)), right = Enumerable.Range(0, icon.Height).Any(y => Visible(icon.Width - 1, y));
            if (!(top && bottom && left && right))
                problems.Add($"{names[item]}: not cropped");
        }
        Check(problems.Count == 0, "every icon is cropped, at most " + BoundlessItemIcons.MaxSize + " pixels wide/high and has 32-bit pixel data" + (problems.Count == 0 ? string.Empty : " – " + string.Join("; ", problems.Take(5))));

        // The ROM's own Master Ball must come out as a purple ball.
        BoundlessItemIcons.TryGetIcon(1, out var ball);
        bool Purple(int i) => ball is not null && ball.Bgra[(i * 4) + 3] > 200 && ball.Bgra[(i * 4) + 2] > ball.Bgra[(i * 4) + 1] + 60 && ball.Bgra[i * 4] > ball.Bgra[(i * 4) + 1] + 60;
        Check(ball is { Width: >= 16, Height: >= 16 } && Enumerable.Range(0, ball.Width * ball.Height).Count(Purple) >= 30, "the Master Ball icon is a purple ball");
    }

    private static void TestPokeIcons(SaveFile sav, Action<bool, string> Check)
    {
        // The Pokémon pictures are the ROM's own, picked the way the game picks them: the hack's species numbers, its table of forms, the female's own picture and the palette.
        Check(BoundlessPokeIcons.IsAvailable && BoundlessPokeIcons.IconCount > 1000, $"the ROM's Pokémon icon table is part of the build ({BoundlessPokeIcons.IconCount} distinct pictures)");

        static BoundlessPokeIcon? Get(ushort species, byte form = 0, byte gender = 0, bool egg = false)
            => BoundlessPokeIcons.TryGetIcon(species, form, gender, egg, out var icon) ? icon : null;
        static bool Same(BoundlessPokeIcon? a, BoundlessPokeIcon? b) => a is not null && b is not null && a.Bgra.AsSpan().SequenceEqual(b.Bgra);
        static bool Differ(BoundlessPokeIcon? a, BoundlessPokeIcon? b) => a is not null && b is not null && !a.Bgra.AsSpan().SequenceEqual(b.Bgra);
        static int Visible(BoundlessPokeIcon icon)
        {
            int count = 0;
            for (int i = 3; i < icon.Bgra.Length; i += 4)
            {
                if (icon.Bgra[i] != 0)
                    count++;
            }
            return count;
        }

        // Every species of the hack has an icon: 32×32 pixels in the layout of a 32-bit image, with a picture on it, and (almost) every species looks different.
        var names = Strings.specieslist;
        var problems = new List<string>();
        var pictures = new HashSet<(int Number, int Palette)>();
        for (ushort species = 1; species <= BoundlessB2.MaxSpeciesID; species++)
        {
            var icon = Get(species);
            if (icon is null)
                problems.Add($"#{species} {names[species]}: no icon");
            else if (icon.Bgra.Length != BoundlessPokeIcons.Size * BoundlessPokeIcons.Size * 4 || Visible(icon) < 40)
                problems.Add($"#{species} {names[species]}: empty or malformed icon");
            else
                pictures.Add((icon.Number, icon.Palette));
        }
        Check(problems.Count == 0, $"all {BoundlessB2.MaxSpeciesID} species have a 32×32 icon with a picture on it" + (problems.Count == 0 ? string.Empty : " – " + string.Join("; ", problems.Take(5))));
        Check(pictures.Count >= BoundlessB2.MaxSpeciesID - 10, $"…and the species look different ({pictures.Count} distinct pictures for {BoundlessB2.MaxSpeciesID} species)");
        Check(Get(0) is null && Get(BoundlessB2.MaxSpeciesID + 1) is null && Get(1030) is null && Get(0x8000 | 700) is null && Get(ushort.MaxValue) is null,
            "no icon for species 0, for numbers above the hack's last species or for unused slots (the usual sprite is drawn instead)");

        // The newer species sit in a different order in the ROM than in the National Dex; the pictures must follow the species, not the ROM's number.
        var bulbasaur = Get((ushort)Species.Bulbasaur);
        Check(Differ(bulbasaur, Get((ushort)Species.Ivysaur)) && Differ(bulbasaur, Get((ushort)Species.Froakie)) && Differ(Get((ushort)Species.Rookidee), Get((ushort)Species.Wattrel)) && Differ(Get((ushort)Species.Wattrel), Get((ushort)Species.Ursaluna)),
            "different species (Bulbasaur, Ivysaur, Froakie, Rookidee, Wattrel, Ursaluna) show different icons");

        // Females have a picture of their own where the game has one; everything else (and a genderless Pokémon) shows the usual picture.
        Check(Differ(Get((ushort)Species.Unfezant, 0, 0), Get((ushort)Species.Unfezant, 0, 1)) && Differ(Get((ushort)Species.Frillish, 0, 0), Get((ushort)Species.Frillish, 0, 1)),
            "female Unfezant and Frillish have their own icons");
        Check(Same(Get((ushort)Species.Unfezant, 0, 2), Get((ushort)Species.Unfezant, 0, 0)) && Same(bulbasaur, Get((ushort)Species.Bulbasaur, 0, 1)) && Same(bulbasaur, Get((ushort)Species.Bulbasaur, 0, 2)),
            "a genderless Pokémon, and a female with no picture of her own, use the male icon");

        // Forms: the hack's own table (Mega Evolutions, Gigantamax, regional forms) and the vanilla table of Black 2 / White 2 (Rotom, Unown, the seasons of Deerling).
        Check(Differ(Get((ushort)Species.Venusaur, 1), Get((ushort)Species.Venusaur, 0)) && Differ(Get((ushort)Species.Charizard, 1), Get((ushort)Species.Charizard, 2)) && Differ(Get((ushort)Species.Charizard, 3), Get((ushort)Species.Charizard, 0)),
            "Mega Evolutions and Gigantamax forms (Venusaur, Charizard X / Y / Gigantamax) show their own icons");
        Check(Differ(Get((ushort)Species.Zigzagoon, 1), Get((ushort)Species.Zigzagoon, 0)) && Differ(Get((ushort)Species.Rotom, 1), Get((ushort)Species.Rotom, 0)) && Differ(Get((ushort)Species.Unown, 1), Get((ushort)Species.Unown, 0)),
            "Galarian Zigzagoon, Heat Rotom and Unown B show their own icons");
        Check(Differ(Get((ushort)Species.Deerling, 1), Get((ushort)Species.Deerling, 0)) && Differ(Get((ushort)Species.Deerling, 2), Get((ushort)Species.Deerling, 3)) && Differ(Get((ushort)Species.Deerling, 1), Get((ushort)Species.Deerling, 2)),
            "Deerling's seasons show different icons");
        Check(Same(bulbasaur, Get((ushort)Species.Bulbasaur, 1)) && Same(bulbasaur, Get((ushort)Species.Bulbasaur, 9)) && Same(bulbasaur, Get((ushort)Species.Bulbasaur, 255)),
            "a form the species does not have shows the icon of its first form");

        // Every Mega Evolution, Primal Reversion, Gigantamax form and regional form of the hack has a picture of its own. (What is left are forms the game itself
        // draws with the first form's icon: the types of Arceus, the patterns of Vivillon's pre-evolutions, Genesect's drives, ...)
        var s = GameInfo.Strings;
        var genders = GameInfo.GenderSymbolUnicode;
        var special = new SortedDictionary<string, (int Total, List<string> Without)>();
        for (ushort species = 1; species <= BoundlessB2.MaxSpeciesID; species++)
        {
            if (BoundlessB2.Personal[species].FormCount <= 1)
                continue;
            var list = FormConverter.GetFormList(species, s.types, s.forms, genders, sav.Context);
            var first = Get(species);
            for (byte form = 1; form < list.Length; form++)
            {
                var name = list[form];
                var kind = BoundlessForms.IsGigantamax(species, form) ? "Gigantamax"
                    : name.Contains("Mega", StringComparison.Ordinal) ? "Mega"
                    : name.Contains("Primal", StringComparison.Ordinal) ? "Primal"
                    : name.Contains("Alola", StringComparison.Ordinal) || name.Contains("Galar", StringComparison.Ordinal) || name.Contains("Hisui", StringComparison.Ordinal) || name.Contains("Paldea", StringComparison.Ordinal) ? "regional"
                    : null;
                if (kind is null)
                    continue;
                special.TryGetValue(kind, out var entry);
                entry.Without ??= [];
                entry.Total++;
                if (!Differ(Get(species, form), first))
                    entry.Without.Add($"{names[species]} {name}");
                special[kind] = entry;
            }
        }
        var lacking = special.SelectMany(kv => kv.Value.Without).ToArray();
        Check(special.Count == 4 && special.Values.Sum(v => v.Total) > 150 && lacking.Length == 0,
            "every Mega, Primal, Gigantamax and regional form has its own icon (" + string.Join(", ", special.Select(kv => $"{kv.Value.Total} {kv.Key}")) + ")" + (lacking.Length == 0 ? string.Empty : " – without: " + string.Join(", ", lacking.Take(5))));

        // Eggs show the egg picture (a different one for Manaphy), whatever hatches from them.
        var egg = Get((ushort)Species.Bulbasaur, egg: true);
        var manaphyEgg = Get((ushort)Species.Manaphy, egg: true);
        Check(egg is not null && manaphyEgg is not null && Visible(egg) >= 40 && Visible(manaphyEgg) >= 40 && Differ(egg, manaphyEgg) && Differ(egg, bulbasaur) && Same(egg, Get((ushort)Species.Rookidee, 0, 1, true)),
            "eggs have their own icon (Manaphy's is different) that does not depend on the species");

        // Every Pokémon of the save can be drawn from the ROM's pictures (the lookup goes by National Dex number, as PK5.Species reports it while a hack save is open).
        var all = sav.PartyData.Concat(sav.BoxData).Where(p => p.Species != 0).ToArray();
        var missing = all.Where(p => !BoundlessPokeIcons.TryGetIcon(p.Species, p.Form, p.Gender, p.IsEgg, out _)).Select(p => $"#{p.Species}").Distinct().ToArray();
        Check(all.Length > 0 && missing.Length == 0, $"all {all.Length} Pokémon in the save have an icon" + (missing.Length == 0 ? string.Empty : " – missing: " + string.Join(", ", missing.Take(5))));
    }

    private static void TestForms(SaveFile sav, byte[] original, Action<bool, string> Check)
    {
        // The hack numbers forms like the newest official games (Mega Evolutions, regional forms, ...) and adds Gigantamax forms,
        // while PKHeX's Generation 5 form lists only know the forms Black 2 / White 2 have.
        var s = GameInfo.Strings;
        var genders = GameInfo.GenderSymbolUnicode;
        var personal = BoundlessB2.Personal;
        var problems = new List<string>();
        for (ushort sp = 1; sp <= BoundlessB2.MaxSpeciesID; sp++)
        {
            int count = personal[sp].FormCount;
            var list = FormConverter.GetFormList(sp, s.types, s.forms, genders, sav.Context);
            bool storesFormAnyway = sp is (ushort)Species.Unown or (ushort)Species.Mothim or (ushort)Species.Scatterbug or (ushort)Species.Spewpa;
            if (count > 1 && (list.Length != count || list.Any(string.IsNullOrWhiteSpace) || list.Distinct().Count() != list.Length))
                problems.Add($"{s.specieslist[sp]}: {list.Length} names for {count} forms");
            else if (count <= 1 && !storesFormAnyway && list.Length > 1)
                problems.Add($"{s.specieslist[sp]}: {list.Length} names for a single form");
        }
        Check(problems.Count == 0, "every species lists exactly the forms the ROM defines, all named and distinct" + (problems.Count == 0 ? string.Empty : " – " + string.Join("; ", problems.Take(5))));

        string[] Forms(Species species) => FormConverter.GetFormList((ushort)species, s.types, s.forms, genders, sav.Context);
        Check(Forms(Species.Charizard).SequenceEqual(["Normal", "Mega X", "Mega Y", "Gigantamax"]), "Charizard offers Normal, Mega X, Mega Y and Gigantamax");
        Check(Forms(Species.Venusaur).SequenceEqual(["Normal", "Mega", "Gigantamax"]) && Forms(Species.Kingler).SequenceEqual(["Normal", "Gigantamax"]), "Venusaur and Kingler list their Mega / Gigantamax forms");
        Check(Forms(Species.Urshifu).Length == 4 && Forms(Species.Urshifu)[3] == "Gigantamax (Rapid Strike)", "Urshifu has both Gigantamax forms");
        Check(Forms(Species.Slowbro).SequenceEqual(["Normal", "Galar", "Mega"]) && Forms(Species.Greninja)[1] == "Mega" && Forms(Species.Zygarde)[5] == "Mega" && Forms(Species.Magearna).SequenceEqual(["Normal", "Mega"]), "forms the hack orders differently (Slowbro, Greninja, Zygarde, Magearna) are labelled correctly");
        var pika = Forms(Species.Pikachu);
        Check(pika.Length == 16 && pika[1] == "Cosplay" && pika[2] == "Rock Star" && pika[7] == "Original" && pika[15] == "Gigantamax", "Pikachu lists the cosplay forms, cap forms and Gigantamax");
        Check(Forms(Species.Minior).Length == 8 && Forms(Species.Alcremie).SequenceEqual(["Vanilla Cream", "Gigantamax"]), "Minior (Meteor + 7 cores) and Alcremie (Gigantamax) match the hack");

        var gmax = new[] { (3, 2), (6, 3), (9, 2), (12, 1), (25, 15), (52, 3), (68, 1), (94, 2), (99, 1), (131, 1), (133, 1), (143, 1), (569, 1), (809, 1), (812, 1), (815, 1), (818, 1), (823, 1), (826, 1), (834, 1), (839, 1), (844, 1), (849, 2), (851, 1), (858, 1), (861, 1), (869, 1), (879, 1), (884, 1), (892, 2), (892, 3) };
        Check(gmax.All(g => BoundlessForms.IsGigantamax((ushort)g.Item1, (byte)g.Item2) && g.Item2 < personal[g.Item1].FormCount), "all 31 Gigantamax forms exist in the ROM's personal data");
        var charizardGmax = personal.GetFormEntry((ushort)Species.Charizard, 3);
        Check(charizardGmax.HP == 78 && charizardGmax.ATK == 104 && charizardGmax.SPA == 129, "Gigantamax Charizard reads its own base stats (104 Atk / 129 SpA) from the ROM");

        // Editing form, gender and ball in a box slot survives export and reload.
        var work = sav.Clone();
        var pk = work.BlankPKM;
        pk.Species = (ushort)Species.Charizard;
        pk.Form = 3;
        pk.Gender = 1;
        pk.Ball = 25;
        pk.CurrentLevel = 50;
        pk.OriginalTrainerName = "TEST";
        work.SetBoxSlotAtIndex(pk, 0, 0);
        var bytes = work.Write().ToArray();
        var ok = SaveUtil.TryGetSaveFile((Memory<byte>)bytes, out var back) && back is SAV5B2W2Boundless { IsModuleBindingValid: true } && back.ChecksumsValid;
        Check(ok, "a save with an edited form / gender / ball exports with valid checksums and module binding");
        if (ok && back is not null)
        {
            var r = back.GetBoxSlotAtIndex(0, 0);
            Check(r.Species == (ushort)Species.Charizard && r.Form == 3 && r.Gender == 1 && r.Ball == 25, "Charizard's Gigantamax form, gender and Dream Ball survive export → reload");
            Check(r.PersonalInfo.SPA == 129 && Forms(Species.Charizard)[r.Form] == "Gigantamax", "…and read back as Gigantamax with its own stats");
        }
        Check(back is not null && back.MaxBallID == 25, "the ball list covers the Gen 5 balls the hack supports (Master Ball … Dream Ball)");
    }

    private static void TestAbilities(SaveFile sav, Action<bool, string> Check)
    {
        // The hack numbers its abilities like PKHeX only up to #298, has abilities of its own (Molten Core, Soul Engine, ...) and gives some
        // forms (Mega Heatran, Mega Magearna, Gigantamax Venusaur, ...) an ability that is not in their personal entry's own slots in the usual way.
        var s = GameInfo.Strings;
        var names = s.abilitylist;
        var rom = BoundlessB2.AbilityNames;
        var personal = BoundlessB2.Personal;

        Check(rom.Count == 414 && names.Length == rom.Count && BoundlessB2.MaxAbilityID == 413 && sav.MaxAbilityID == 413, "the ability list is the hack's own: 414 IDs, the highest one with a name is 413");
        Check(names[400] == "Canopy" && names[401] == "Deadeye" && names[407] == "Soul Engine" && names[409] == "Molten Core" && names[410] == "Thunder Fist" && names[413] == "Endless Nightmare", "the hack's own abilities (400-413) are named from its ROM");
        Check(names[299] == "Mind's Eye" && names[301] == "Hospitality" && names[304] == "Tera Shift" && names[308] == "Piercing Drill" && names[311] == "Spicy Spray", "IDs 299-314 are numbered the hack's way, not PKHeX's (Hospitality is 301)");
        Check(names[0] == "(None)" && names[14] == "Compound Eyes" && names[31] == "Lightning Rod" && names[266] == "As One (Glastrier)" && names[277] == "Wind Power", "abilities the hack shares with the official games keep PKHeX's names (and so parse in Showdown sets)");
        var blank = Enumerable.Range(1, rom.Count - 1).Where(i => !BoundlessB2.IsAbilityNamed(i)).ToArray();
        Check(blank.Contains(279) && blank.Contains(303) && blank.Contains(399) && !blank.Contains(413) && blank.All(i => rom[i] == "--" && names[i] == "--") && BoundlessB2.AbilityIDs.Length + blank.Length == rom.Count - 1, $"{blank.Length} IDs have no ability in the game (Commander, Embody Aspect and the gap before 400) and are not offered");

        // Personal data: abilities decode the game's way, the custom abilities are on the forms that have them, base species keep their own.
        (Species Species, byte Form, string Ability)[] forms =
        [
            (Species.Venusaur, 1, "Thick Fat"), (Species.Venusaur, 2, "Canopy"), (Species.Charizard, 1, "Tough Claws"), (Species.Charizard, 2, "Drought"), (Species.Charizard, 3, "Sheer Force"),
            (Species.Inteleon, 1, "Deadeye"), (Species.Coalossal, 1, "Boiler"), (Species.Sandaconda, 1, "Quicksand"), (Species.Toxtricity, 2, "Stun Shock"),
            (Species.Urshifu, 2, "One Blow"), (Species.Urshifu, 3, "Rapid Flow"), (Species.Magearna, 1, "Soul Engine"), (Species.Heatran, 1, "Molten Core"),
            (Species.Zeraora, 1, "Thunder Fist"), (Species.Tatsugiri, 3, "Storm Commander"), (Species.Tatsugiri, 5, "Storm Commander"), (Species.Zygarde, 5, "Nihil Core"),
            (Species.Darkrai, 1, "Endless Nightmare"), (Species.Pikachu, 7, "Underdog"), (Species.Pikachu, 14, "Underdog"), (Species.Pikachu, 15, "Electric Surge"),
            (Species.Terapagos, 1, "Tera Shell"), (Species.Terapagos, 2, "Teraform Zero"), (Species.Meganium, 1, "Mega Sol"), (Species.Excadrill, 1, "Piercing Drill"),
            (Species.Feraligatr, 1, "Dragonize"), (Species.Scovillain, 1, "Spicy Spray"), (Species.Eelektross, 1, "Eelevate"), (Species.Pyroar, 1, "Fire Mane"),
            (Species.Lucario, 2, "Aura Guard"), (Species.Garbodor, 1, "Toxic Chain"), (Species.Ursaluna, 1, "Mind's Eye"),
        ];
        var wrong = forms.Where(f =>
        {
            var pi = personal.GetFormEntry((ushort)f.Species, f.Form);
            return !(names[pi.Ability1] == f.Ability && names[pi.Ability2] == f.Ability && names[pi.AbilityH] == f.Ability);
        }).Select(f => $"{s.specieslist[(int)f.Species]} form {f.Form}").ToArray();
        Check(wrong.Length == 0, $"{forms.Length} Mega / Gigantamax / special forms have their ability in all three slots (Mega Heatran: Molten Core, Mega Magearna: Soul Engine, Gigantamax Venusaur: Canopy, ...)" + (wrong.Length == 0 ? string.Empty : " – wrong: " + string.Join(", ", wrong)));

        (Species Species, string First, string Hidden)[] bases =
        [
            (Species.Venusaur, "Overgrow", "Chlorophyll"), (Species.Heatran, "Flash Fire", "Flame Body"), (Species.Magearna, "Soul-Heart", "Soul-Heart"), (Species.Sinistcha, "Hospitality", "Heatproof"),
            (Species.Dipplin, "Supersweet Syrup", "Sticky Hold"), (Species.Okidogi, "Toxic Chain", "Guard Dog"), (Species.Pecharunt, "Poison Puppeteer", "Poison Puppeteer"), (Species.Farigiraf, "Cud Chew", "Sap Sipper"),
        ];
        var wrongBase = bases.Where(b =>
        {
            var pi = personal.GetFormEntry((ushort)b.Species, 0);
            return !(names[pi.Ability1] == b.First && names[pi.AbilityH] == b.Hidden);
        }).Select(b => s.specieslist[(int)b.Species]).ToArray();
        Check(wrongBase.Length == 0, "base species keep the abilities of their own entry, incl. ones above 255 (Sinistcha: Hospitality, Farigiraf: Cud Chew)" + (wrongBase.Length == 0 ? string.Empty : " – wrong: " + string.Join(", ", wrongBase)));

        // Every ability of every entry is one the game has; every one of the hack's own abilities is somebody's.
        var used = new HashSet<int>();
        bool allNamed = true;
        for (int i = 1; i < personal.Count; i++)
        {
            var pi = personal[i];
            for (int slot = 0; slot < 3; slot++)
            {
                var ability = pi.GetAbilityAtIndex(slot);
                used.Add(ability);
                allNamed &= ability == 0 || BoundlessB2.IsAbilityNamed(ability);
            }
        }
        Check(allNamed && used.Max() == 413 && Enumerable.Range(400, 14).All(used.Contains) && Enumerable.Range(299, 16).Where(BoundlessB2.IsAbilityNamed).All(used.Contains), $"all {personal.Count - 1} personal entries use only abilities the game names, and abilities 299-314 / 400-413 are all in use");

        // The editor's lists.
        var sources = GameInfo.Sources;
        var combo = sources.AbilityDataSource;
        Check(combo.Count == BoundlessB2.AbilityIDs.Length + 1 && combo.All(c => c.Text.Length != 0 && c.Text != "--") && combo.Any(c => c.Value == 409 && c.Text == "Molten Core") && combo.All(c => c.Value <= 413), "the ability list of a hack save offers exactly the abilities the game has, by name");
        foreach (var haX in new[] { false, true })
        {
            var filtered = new FilteredGameDataSource(sav, sources, haX);
            Check(filtered.Abilities.Count == combo.Count && Enumerable.Range(400, 14).All(id => filtered.Abilities.Any(a => a.Value == id)), $"the {(haX ? "HaX " : string.Empty)}editor's ability list contains the hack's own abilities");
        }
        var megaHeatran = personal.GetFormEntry((ushort)Species.Heatran, 1);
        var listed = new FilteredGameDataSource(sav, sources).GetAbilityList(megaHeatran);
        Check(listed.Select(l => l.Text).SequenceEqual(["Molten Core (1)", "Molten Core (2)", "Molten Core (H)"]) && listed.All(l => l.Value == 409), "Mega Heatran's ability box shows Molten Core");
        var baseHeatran = new FilteredGameDataSource(sav, sources).GetAbilityList(personal.GetFormEntry((ushort)Species.Heatran, 0));
        Check(baseHeatran.Select(l => l.Text).SequenceEqual(["Flash Fire (1)", "(None) (2)", "Flame Body (H)"]), "…while Heatran's ability box still shows Flash Fire / Flame Body");

        // Saving: an ability above 255 is stored the game's way and survives export -> reload.
        var work = sav.Clone();
        var pk = work.BlankPKM;
        pk.Species = (ushort)Species.Heatran;
        pk.Form = 1;
        pk.CurrentLevel = 50;
        pk.OriginalTrainerName = "TEST";
        pk.Ability = 409;
        work.SetBoxSlotAtIndex(pk, 0, 1);
        pk.Species = (ushort)Species.Magearna;
        pk.Ability = 407;
        work.SetBoxSlotAtIndex(pk, 0, 2);
        var bytes = work.Write().ToArray();
        var loaded = SaveUtil.TryGetSaveFile((Memory<byte>)bytes, out var back) && back is SAV5B2W2Boundless { IsModuleBindingValid: true } && back.ChecksumsValid;
        Check(loaded, "a save with Molten Core / Soul Engine Pokémon exports with valid checksums and module binding");
        if (loaded && back is not null)
        {
            var heatran = back.GetBoxSlotAtIndex(0, 1);
            var magearna = back.GetBoxSlotAtIndex(0, 2);
            Check(heatran.Ability == 409 && heatran.Data[0x15] == 0x99 && heatran.Data[0x43] == 1 && magearna.Ability == 407 && magearna.Form == 1, "Molten Core (409 = 0x199) is stored as 0x99 + high byte 1 and read back; Mega Magearna keeps Soul Engine");
            Check(s.abilitylist[heatran.Ability] == "Molten Core" && new ShowdownSet(heatran).Text.Contains("Ability: Molten Core", StringComparison.Ordinal), "…and shows (and exports to a Showdown set) as Molten Core");
        }

        // Showdown sets: abilities of the hack's own can be read, and PKHeX's spelling of the shared ones still works.
        var set = new ShowdownSet("Magearna\nAbility: Soul Engine\n- Fleur Cannon");
        var set2 = new ShowdownSet("Pikachu\nAbility: Underdog");
        var set3 = new ShowdownSet("Kecleon\nAbility: Compound Eyes");
        Check(set.Ability == 407 && set2.Ability == 408 && set3.Ability == 14, "Showdown sets understand Soul Engine, Underdog and Compound Eyes");

        // Legality: an ability has to be one of the three of the Pokémon's own form.
        var template = sav.BoxData.First(p => p.Species == (ushort)Species.Rookidee);
        bool AbilityOk(Species species, byte form, int ability, int pidBit, bool hidden)
        {
            var legal = template.Clone();
            legal.Species = (ushort)species;
            legal.Form = form;
            legal.Ability = ability;
            legal.PID = (legal.PID & ~(1u << 16)) | ((uint)pidBit << 16);
            ((PK5)legal).HiddenAbility = hidden;
            return new LegalityAnalysis(legal, sav.Personal).Results.First(r => r.Identifier == CheckIdentifier.Ability).Valid;
        }
        const int MoltenCore = 409, FlashFire = 18, FlameBody = 49;
        Check(new[] { 0, 1 }.All(bit => AbilityOk(Species.Heatran, 1, MoltenCore, bit, false)) && AbilityOk(Species.Heatran, 1, MoltenCore, 0, true), "Mega Heatran with Molten Core is accepted, whatever its ability slot");
        Check(!AbilityOk(Species.Heatran, 0, MoltenCore, 0, false) && !AbilityOk(Species.Heatran, 1, FlashFire, 0, false) && !AbilityOk(Species.Heatran, 1, FlameBody, 0, true), "Molten Core on a normal Heatran, and Flash Fire / Flame Body on Mega Heatran, are flagged");
        Check(AbilityOk(Species.Heatran, 0, FlashFire, 0, false) && AbilityOk(Species.Heatran, 0, FlameBody, 0, true), "a normal Heatran with Flash Fire / Flame Body is accepted");
        Check(AbilityOk(Species.Magearna, 1, 407, 1, false) && !AbilityOk(Species.Magearna, 0, 407, 1, false) && AbilityOk(Species.Venusaur, 2, 400, 0, false) && !AbilityOk(Species.Venusaur, 0, 400, 0, false), "Soul Engine and Canopy are accepted on Mega Magearna / Gigantamax Venusaur only");

        // A normal Gen 5 save has none of this.
        BoundlessB2.Deactivate();
        var vanilla = s.abilitylist;
        bool vanillaList = vanilla.Length == (int)Ability.MAX_COUNT && vanilla[299] == "Hospitality" && GameInfo.Sources.AbilityDataSource.Count == (int)Ability.MAX_COUNT;
        BoundlessB2.Activate();
        Check(vanillaList && s.abilitylist.Length == 414, "a normal Gen 5 save keeps PKHeX's own ability list; the hack's applies only while a hack save is open");
    }

    private static void TestFileDetection(SaveFile sav, Action<bool, string> Check)
    {
        // Dragging the editor's Pokémon into a box, opening a .pk5 file and loading a folder of boxes all write the Pokémon out as a file and let PKHeX work out what kind of
        // file that is. An ability above 255 (Mega Magearna's Soul Engine, Urshifu's Unseen Fist, ...) is marked in the bytes 0x44-0x47, where a Gen 4 Pokémon keeps its extended
        // met location, and PKHeX used to take such a Pokémon for a Gen 4 one: Mega Magearna became "species 8451, form 12", which the game cannot show (it stops with its error screen).
        const int PartySize = 220, StoredSize = 136; // PK5 as a party Pokémon / as a box Pokémon
        var personal = BoundlessB2.Personal;
        var work = sav.Clone();
        var examples = new List<string>();
        int tested = 0, wide = 0, failed = 0;

        PKM Build(ushort species, byte form, int ability)
        {
            var pk = work.BlankPKM;
            pk.Species = species;
            pk.Form = form;
            pk.Ability = ability;
            pk.Version = sav.Version;
            pk.CurrentLevel = 50;
            pk.OriginalTrainerName = "TEST";
            pk.Move1 = (ushort)(1 + ((species * 13) + form) % 919);
            pk.Move2 = 919; // the last move the game has
            pk.Move3 = 560; // the first move after Gen 5's
            pk.Move4 = 1;
            pk.ForcePartyData();
            pk.RefreshChecksum();
            return pk;
        }

        // What the editor does when its Pokémon is dragged to a slot: a file in the size of a party Pokémon; the box files and PC binaries have the box size.
        var party = new byte[PartySize];
        var stored = new byte[StoredSize];
        for (ushort sp = 1; sp <= BoundlessB2.MaxSpeciesID; sp++)
        {
            for (int f = 0; f < Math.Max(1, (int)personal[sp].FormCount); f++)
            {
                var form = (byte)f;
                var info = personal.GetFormEntry(sp, form);
                foreach (var ability in new[] { info.Ability1, info.Ability2, info.AbilityH }.Distinct())
                {
                    var pk = Build(sp, form, ability);
                    pk.WriteDecryptedDataParty(party);
                    pk.WriteDecryptedDataStored(stored);
                    tested++;
                    if (ability > 255)
                        wide++;

                    foreach (var data in new[] { party, stored })
                    {
                        var format = EntityFormat.GetFormat(data);
                        var back = EntityFormat.GetFromBytes(data, sav.Context);
                        var converted = back is null ? null : EntityConverter.ConvertToType(back, sav.PKMType, out _);
                        bool same = format == EntityFormatDetected.FormatPK5 && back is PK5 && back.Data[..StoredSize].SequenceEqual(pk.Data[..StoredSize])
                                    && back.Species == sp && back.Form == form && back.Ability == ability && back.Move1 == pk.Move1 && back.Move2 == 919 && back.Move3 == 560 && back.Move4 == 1;
                        string? what = null;
                        if (!same)
                            what = $"read as {format} {back?.Species}/{back?.Form}";
                        else if (converted is null)
                            what = "cannot be converted";
                        else if (sav.EvaluateCompatibility(converted) is { Count: not 0 } warnings)
                            what = "PKHeX would ask \"Continue?\": " + string.Join("; ", warnings);
                        if (what is null)
                            continue;
                        failed++;
                        if (examples.Count < 5)
                            examples.Add($"{Strings.specieslist[sp]} form {form}, ability {ability}, {data.Length} bytes: {what}");
                    }
                }
            }
        }
        Check(failed == 0 && tested > 1000 && wide > 50,
            $"all {tested} Pokémon the game can have (every species and form with each of its abilities, {wide} of them with an ability above 255) come out of a file (party size and box size) as the same Gen 5 Pokémon, and PKHeX has no warning for them"
            + (failed == 0 ? string.Empty : $" – {failed} wrong: " + string.Join("; ", examples)));

        // The same through the real file path (what the drop on a box slot calls), for the Pokémon of the bug report.
        var dir = Path.Combine(Path.GetTempPath(), "bb2-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (Species Species, byte Form, int Ability)[] reported = [(Species.Magearna, 1, 407), (Species.Urshifu, 0, 260), (Species.Urshifu, 1, 260), (Species.Heatran, 1, 409), (Species.Venusaur, 2, 400), (Species.Darkrai, 1, 413)];
            var viaFile = new List<string>();
            int slot = 0;
            foreach (var (species, form, ability) in reported)
            {
                var pk = Build((ushort)species, form, ability);
                pk.WriteDecryptedDataParty(party);
                var path = Path.Combine(dir, $"{(int)species}-{form}.pk5");
                File.WriteAllBytes(path, party);
                var loaded = FileUtil.GetSingleFromPath(path, sav);
                var converted = loaded is null ? null : EntityConverter.ConvertToType(loaded, sav.PKMType, out _);
                if (loaded is not PK5 || converted is null || loaded.Species != (ushort)species || loaded.Form != form || loaded.Ability != ability || sav.EvaluateCompatibility(converted).Count != 0)
                {
                    viaFile.Add($"{Strings.specieslist[(int)species]} form {form}");
                    continue;
                }
                // …and into the box, back out of the save.
                work.SetBoxSlotAtIndex(converted, 0, slot);
                var inBox = work.GetBoxSlotAtIndex(0, slot++);
                if (inBox.Species != (ushort)species || inBox.Form != form || inBox.Ability != ability || inBox.Move1 != pk.Move1 || inBox.Move2 != 919)
                    viaFile.Add($"{Strings.specieslist[(int)species]} form {form} (in the box)");
            }
            Check(viaFile.Count == 0, "Mega Magearna, both Urshifu, Mega Heatran, Gigantamax Venusaur and Mega Darkrai: a .pk5 file (the editor's drag) loads as the same Pokémon and goes into a box unchanged"
                + (viaFile.Count == 0 ? string.Empty : " – wrong: " + string.Join(", ", viaFile)));
            Check(work is SAV5B2W2Boundless boundless && boundless.CheckStorage(repair: false).Count == 0, "…and the game-safety check of the save has nothing to report afterwards");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        // Should a Pokémon the game cannot show still arrive (hand-edited, from a broken file), the question PKHeX asks says so in plain words instead of listing index numbers only.
        var unshowable = Build((ushort)Species.Tepig, 0, 66);
        unshowable.Species = 8451;
        unshowable.Move1 = 921;
        var asked = sav.EvaluateCompatibility(unshowable);
        Check(asked.Any(w => w.Contains("no species with the ID 8451", StringComparison.Ordinal) && w.Contains("error screen", StringComparison.Ordinal))
              && asked.Any(w => w.Contains("no move with the ID 921", StringComparison.Ordinal)),
            "a Pokémon the game cannot show (species ID 8451, move 921) is announced as one that stops the game, in the question PKHeX asks before it goes into a box");
        Check(sav.EvaluateCompatibility(Build((ushort)Species.Magearna, 1, 407)).Count == 0, "…while Mega Magearna with Soul Engine raises no question at all");

        // Real Gen 4 data is still recognised as such: only the hack's marker is exempt from the "a non-zero extended met location means Gen 4" rule.
        var gen5 = Build((ushort)Species.Tepig, 0, 66).Data.ToArray();
        var gen4 = gen5.ToArray();
        gen4[0x46] = 0x34;
        gen4[0x47] = 0x12;
        Check(EntityFormat.GetFormat(gen5) == EntityFormatDetected.FormatPK5 && EntityFormat.GetFormat(gen4) == EntityFormatDetected.FormatBK4
              && EntityFormat.GetFormat(gen4.AsSpan(0, StoredSize)) == EntityFormatDetected.FormatPK4,
            "a Pokémon with a Gen 4 extended met location (and no ability marker) is still read as Gen 4 data, a normal Gen 5 Pokémon as Gen 5");
        Check(PK5.HasAbilityExtensionMarker(Build((ushort)Species.Magearna, 1, 407).Data) && !PK5.HasAbilityExtensionMarker(gen5) && !PK5.HasAbilityExtensionMarker(gen4) && !PK5.HasAbilityExtensionMarker(new byte[0x20]),
            "the ability marker is recognised in Pokémon data with an ability above 255 only (and short data does not throw)");
    }

    private static void TestLocations(SaveFile sav, Action<bool, string> Check)
    {
        // The hack appends Mt. Silver, the Ultra Space areas and Johto to Black 2's location list, so IDs go up to 325 (PKHeX's list stops at 153).
        var s = GameInfo.Strings;
        string Name(ushort id) => s.GetLocationName(false, id, 5, 5, GameVersion.B2);
        Check(Name(117) == "Aspertia City" && Name(124) == "Route 19" && Name(125) == "Route 20" && Name(134).StartsWith("Victory Road", StringComparison.Ordinal), "Black 2's own met locations keep their names");
        Check(Name(154) == "Flower Paradise" && Name(164) == "Ultra Deep Sea" && Name(256) == "Olivine City" && Name(290) == "Olivine Lighthouse" && Name(325) == "Whirl Islands", "the areas the hack adds (Mt. Silver, Ultra Space, Johto) are named from the ROM");
        Check(Name(155) == "Mt. Silver (155)" && Name(319) == "Mt. Silver (319)", "the two Mt. Silver entries are told apart by ID");
        Check(Name(200) == string.Empty && Name(30001).Length != 0, "unused IDs have no name; the shared Poké Transfer / event banks still resolve");

        // The first 154 ROM names are Black 2's own list; GameStrings relies on that to reuse the localized official names for them.
        var rom = BoundlessB2.LocationNames;
        var official = s.Gen5.Met0;
        bool same = rom.Count == 326;
        for (int i = 1; i < official.Length && same; i++)
            same = official[i].Contains(rom[i], StringComparison.Ordinal);
        Check(same, "the ROM's first 154 location names match the official Black 2 / White 2 list");

        var list = GameInfo.GetLocationList(sav.Version, sav.Context, egg: false);
        var values = list.Select(z => z.Value).ToArray();
        Check(list[0].Value == 0 && values.Distinct().Count() == values.Length && list.All(z => z.Text.Length != 0), "met location list: starts with (None), no duplicate IDs, no blank names");
        string TextOf(int id) => list.FirstOrDefault(z => z.Value == id)?.Text ?? string.Empty;
        Check(TextOf(154) == "Flower Paradise" && TextOf(256) == "Olivine City" && TextOf(325) == "Whirl Islands" && TextOf(125) == "Route 20", "the editor's met location list offers Johto and the other added areas");
        Check(BoundlessB2.LocationIDs.ToArray().All(id => values.Contains(id)) && values.Count(v => v < 30000) == BoundlessB2.LocationIDs.Length + 1, "every named ROM location is selectable exactly once");
    }

    private static void TestLegality(SaveFile sav, Action<bool, string> Check)
    {
        // The hack's encounter tables are not decoded, so every hack Pokémon matches one catch-all encounter; everything else is still checked.
        var all = sav.PartyData.Concat(sav.BoxData).Where(p => p.Species != 0).ToArray();
        var bad = all.Where(p => !new LegalityAnalysis(p, sav.Personal).Valid).Select(p => GameInfo.Strings.specieslist[p.Species]).ToArray();
        Check(all.Length > 0 && bad.Length == 0, $"all {all.Length} Pokémon in the save are reported as legal" + (bad.Length == 0 ? string.Empty : " – illegal: " + string.Join(", ", bad)));
        Check(new LegalityAnalysis(all[0], sav.Personal).EncounterMatch is EncounterBoundless, "…matched to the hack's catch-all encounter (no more 'Invalid encounter')");

        var template = sav.BoxData.First(p => p.Species == (ushort)Species.Rookidee);
        bool Valid(Action<PKM> edit)
        {
            var pk = template.Clone();
            edit(pk);
            return new LegalityAnalysis(pk, sav.Personal).Valid;
        }
        Check(Valid(_ => { }), "unmodified Rookidee is legal");
        Check(Valid(p => p.HeldItem = 639), "a hack item (Gengarite) can be held");
        Check(Valid(p => { p.SetMoves([(ushort)Move.PowerTrip, (ushort)Move.Peck, (ushort)Move.Leer, (ushort)Move.HoneClaws]); p.HealPP(); }), "a Gen 7 move the hack implements is accepted");
        Check(!Valid(p => p.Move1_PP = 40), "PP above the move's maximum is still flagged");
        Check(!Valid(p => p.HeldItem = 1178), "HM07 as a held item is still flagged");
        Check(!Valid(p => { p.EV_HP = 252; p.EV_ATK = 252; p.EV_DEF = 96; }), "an EV total above 510 is still flagged");
        Check(!Valid(p => p.Ability = 3), "an ability the species does not have is still flagged");
        Check(!Valid(p => p.Move1 = 950), "a move the hack does not have is still flagged");
        Check(!Valid(p => { p.Move1 = 33; p.Move2 = 33; }), "duplicate moves are still flagged");
        Check(!Valid(p => p.Form = 9), "a form the species does not have is still flagged");
        Check(!Valid(p => p.Ball = 30), "a ball outside the Gen 5 set is still flagged");
        Check(!Valid(p => p.MetLevel = 50), "met level above current level is still flagged");

        // The hack keeps a Pokémon in its Mega / Gigantamax form after a battle (tried in the game with Mega Magearna), so these forms are not "battle-only" here.
        // Other battle forms (Zen Mode, ...) are still judged as in the official games, by the form number PKHeX uses for them (the hack orders some species' forms differently).
        LegalityCheckResultCode FormResult(Species species, byte form)
        {
            var pk = template.Clone();
            pk.Species = (ushort)species;
            pk.Form = form;
            return new LegalityAnalysis(pk, sav.Personal).Results.First(r => r.Identifier == CheckIdentifier.Form).Result;
        }
        bool NotBattleOnly(Species species, byte form) => FormResult(species, form) != LegalityCheckResultCode.FormBattle;
        Check(NotBattleOnly(Species.Magearna, 1) && NotBattleOnly(Species.Heatran, 1) && NotBattleOnly(Species.Charizard, 1) && NotBattleOnly(Species.Charizard, 2) && NotBattleOnly(Species.Slowbro, 2)
              && NotBattleOnly(Species.Greninja, 1) && NotBattleOnly(Species.Zygarde, 5) && NotBattleOnly(Species.Zeraora, 1) && NotBattleOnly(Species.Darkrai, 1),
            "Mega forms (Magearna, Heatran, Charizard X / Y, Slowbro, Greninja, Zygarde, Zeraora, Darkrai) are not reported as 'cannot exist outside of a battle'");
        Check(NotBattleOnly(Species.Venusaur, 2) && NotBattleOnly(Species.Charizard, 3) && NotBattleOnly(Species.Pikachu, 15) && NotBattleOnly(Species.Urshifu, 2) && NotBattleOnly(Species.Urshifu, 3),
            "…and neither are Gigantamax forms (Venusaur, Charizard, Pikachu, both Urshifu)");
        Check(NotBattleOnly(Species.Slowbro, 1) && FormResult(Species.Slowbro, 1) == LegalityCheckResultCode.FormValid, "Galarian Slowbro (form 1 in the hack, which PKHeX numbers as the Mega) is a valid form");
        Check(FormResult(Species.Darmanitan, 1) == LegalityCheckResultCode.FormBattle && FormResult(Species.Magearna, 0) == LegalityCheckResultCode.FormValid,
            "…while Zen Mode Darmanitan is still reported as a battle form, and a normal Magearna as a valid one");
    }

    // Writes the save, which refreshes the checksums and removes what the game cannot handle (see BoundlessSaveGuard), and says what it removed.
    private static void WriteSave(SaveFile sav, string path)
    {
        File.WriteAllBytes(path, sav.Write().ToArray());
        if (sav is SAV5B2W2Boundless { StorageReport.Length: > 0 } boundless)
            Console.WriteLine(boundless.StorageReport);
    }

    private static int Repair(SaveFile sav, string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("usage: BoundlessTool repair <save.sav> <out.sav>");
            return 1;
        }
        Console.WriteLine($"Before: checksums {(sav.ChecksumsValid ? "valid" : "INVALID")}");
        WriteSave(sav, args[2]);
        Console.WriteLine($"Wrote {args[2]} (checksums {(sav.ChecksumsValid ? "valid" : "INVALID")})");
        return sav.ChecksumsValid ? 0 : 5;
    }

    private static int RoundTrip(SaveFile sav, byte[] original)
    {
        var written = sav.Write().ToArray();
        Console.WriteLine($"Original {original.Length} bytes, written {written.Length} bytes");
        int diff = 0;
        for (int i = 0; i < Math.Min(original.Length, written.Length); i++)
        {
            if (original[i] == written[i])
                continue;
            if (diff++ < 20)
                Console.WriteLine($"  diff @ 0x{i:X6}: {original[i]:X2} -> {written[i]:X2}");
        }
        Console.WriteLine(diff == 0 ? "ROUND TRIP IDENTICAL" : $"{diff} differing bytes");
        return diff == 0 ? 0 : 3;
    }
}
