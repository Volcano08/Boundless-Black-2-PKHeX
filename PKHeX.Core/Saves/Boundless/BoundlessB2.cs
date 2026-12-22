using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// Data and ID translation for the "Boundless Black 2" ROM hack: a Black 2 hack that adds Pokémon, moves and abilities from later generations.
/// </summary>
/// <remarks>
/// The hack keeps the Generation 5 container formats (PK5, box layout, checksums), but:
/// <list type="bullet">
/// <item>Species IDs above #649 are NOT in National Dex order (e.g. Rookidee is 755 rather than 821). They are translated to/from National Dex numbers when slots are read/written.</item>
/// <item>Moves use the standard Generation 9 move IDs (the Gen 6+ moves the hack has not implemented are blanked in its text).</item>
/// <item>Ability IDs are standard up to #298, then the hack has its own order and its own abilities; the ability ID is widened to 9 bits (see <see cref="PK5.Ability"/>).</item>
/// <item>Pokémon data (stats, learnsets, ...) comes from the hack's ROM and is embedded here, indexed by National Dex number.</item>
/// </list>
/// All data tables are generated from the ROM by <c>PKHeX.BoundlessTool/DataGeneration/extract_rom_data.py</c> and embedded as resources.
/// </remarks>
public static class BoundlessB2
{
    /// <summary> Number of species slots in the hack's species table (raw IDs 0..1085). </summary>
    public const int RawSpeciesCount = 1086;

    /// <summary> Highest National Dex number available in the hack. </summary>
    public const ushort MaxSpeciesID = 1025;

    /// <summary> Highest move ID in the hack's move table. </summary>
    public const ushort MaxMoveID = 919;

    /// <summary> Highest ability ID the hack has a name for (<see cref="AbilityNames"/>). </summary>
    public static int MaxAbilityID => LazyAbilityIDs.Value is { Length: not 0 } ids ? ids[^1] : 0;

    /// <summary> Highest item ID in the hack's item table (v1.0.6 through the Definitive Edition: 1179 entries, most of them unused placeholders). </summary>
    public const int MaxItemID = 1178;

    /// <summary> Item pocket value used by <see cref="ItemPockets"/> for IDs that are not real items. </summary>
    public const byte NoPocket = 0xFF;

    private const ushort UnknownRawBase = 0x8000;

    private static readonly ushort[] RawToNat = LoadSpeciesMap();
    private static readonly ushort[] NatToRaw = Invert(RawToNat);

    private static readonly Lazy<PersonalTable5B2W2> LazyPersonal = new(() => new PersonalTable5B2W2(Util.GetBinaryResource("personal_boundless"), MaxSpeciesID));
    private static readonly Lazy<Learnset[]> LazyLearnsets = new(LoadLearnsets);
    private static readonly Lazy<byte[]> LazyMovePP = new(() => Util.GetBinaryResource("movepp_boundless.pkl"));
    private static readonly Lazy<string[]> LazyItemNames = new(() => Util.GetStringList("ItemsBoundless", "en"));
    private static readonly Lazy<string[]> LazyAbilityNames = new(() => Util.GetStringList("AbilitiesBoundless", "en"));
    private static readonly Lazy<ushort[]> LazyAbilityIDs = new(BuildAbilityIDs);
    private static readonly Lazy<bool[]> LazySharedAbilities = new(BuildSharedAbilities);
    private static readonly Lazy<byte[]> LazyItemPockets = new(() => Util.GetBinaryResource("itempocket_boundless.pkl"));
    private static readonly Lazy<byte[]> LazyItemSprites = new(() => Util.GetBinaryResource("itemsprite_boundless.pkl"));
    private static readonly Lazy<string[]> LazyLocationNames = new(() => Util.GetStringList("LocationsBoundless", "en"));
    private static readonly Lazy<ushort[]> LazyLocationIDs = new(BuildLocationIDs);
    private static readonly Lazy<ushort[][]> LazyPouchItems = new(BuildPouchItems);
    private static readonly Lazy<ushort[]> LazyHeldItems = new(BuildHeldItems);
    private static readonly Lazy<bool[]> LazyReleasedHeldItems = new(BuildReleasedHeldItems);

    /// <summary> Indicates if a hack save has been loaded and the hack data has replaced the Gen 5 tables. </summary>
    public static bool IsActive { get; private set; }

    /// <summary> Personal data for the hack, indexed by National Dex number (alternate forms follow the species entries). </summary>
    public static PersonalTable5B2W2 Personal => LazyPersonal.Value;

    /// <summary> Level-up learnsets for the hack, indexed the same way as <see cref="Personal"/>. </summary>
    public static ReadOnlySpan<Learnset> Learnsets => LazyLearnsets.Value;

    /// <summary> Base PP of each move as defined by the hack. </summary>
    public static ReadOnlySpan<byte> MovePP => LazyMovePP.Value;

    /// <summary> Item names exactly as written in the hack's ROM, indexed by item ID. Unused IDs are named "???". </summary>
    public static IReadOnlyList<string> ItemNames => LazyItemNames.Value;

    /// <summary>
    /// Ability names exactly as written in the hack's ROM (text bank 374), indexed by ability ID. IDs the game has no ability for are named "--".
    /// </summary>
    /// <remarks>
    /// The numbering is PKHeX's own only up to ID 298. Past that the hack has its own order (Hospitality is 301, not 299) and adds abilities
    /// (Molten Core, Soul Engine, Canopy, ...), several of which only Mega / Gigantamax / special forms have: see <see cref="PersonalInfo5B2W2"/>.
    /// </remarks>
    public static IReadOnlyList<string> AbilityNames => LazyAbilityNames.Value;

    /// <summary> Every ability ID the hack has a name for, in ID order (without 0, which is "none"). </summary>
    public static ReadOnlySpan<ushort> AbilityIDs => LazyAbilityIDs.Value;

    /// <summary> Checks if the game has an ability with this ID (it has a name in <see cref="AbilityNames"/>). </summary>
    public static bool IsAbilityNamed(int ability) => (uint)ability < (uint)AbilityNames.Count && HasName(AbilityNames[ability]);

    /// <summary>
    /// Checks if the ability is the very same one PKHeX's own ability list has under that ID: same ID, same name (apart from spelling:
    /// the hack writes "Compoundeyes", PKHeX "Compound Eyes"). Those can be shown with PKHeX's localized names; the others only have the hack's.
    /// </summary>
    public static bool IsSharedAbility(int ability)
    {
        var shared = LazySharedAbilities.Value;
        return (uint)ability < (uint)shared.Length && shared[ability];
    }

    private static ushort[] BuildAbilityIDs()
    {
        var names = AbilityNames;
        var result = new List<ushort>(names.Count);
        for (int i = 1; i < names.Count; i++)
        {
            if (HasName(names[i]))
                result.Add((ushort)i);
        }
        return [.. result];
    }

    private static bool[] BuildSharedAbilities()
    {
        var names = AbilityNames;
        var result = new bool[names.Count];

        // Compared with the English list as shipped (the list the game strings use is changed when they are prepared, e.g. "As One (Glastrier)").
        var official = Util.GetStringResource("text_abilities_en").Split('\n');
        for (int i = 0; i < result.Length && i < official.Length; i++)
            result[i] = Simplify(names[i]) == Simplify(official[i]);
        return result;
    }

    private static bool HasName(string name) => Simplify(name).Length != 0; // the hack blanks the names of what it does not have ("--")

    /// <summary> Letters and digits only, lower case: names that differ in spacing, punctuation or typographic apostrophes are the same. </summary>
    private static string Simplify(string name)
    {
        Span<char> buffer = stackalloc char[name.Length];
        int count = 0;
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
                buffer[count++] = char.ToLowerInvariant(c);
        }
        return new string(buffer[..count]);
    }

    /// <summary>
    /// Met location names exactly as written in the hack's ROM (text bank 109), indexed by location ID. Unused IDs are empty.
    /// </summary>
    /// <remarks>
    /// IDs 0..153 are Black 2 / White 2's own list. The hack appends Mt. Silver, the Ultra Space areas (154..172) and the whole Johto region (256..325),
    /// so locations no longer fit in a byte: <see cref="PK5.Met_Location"/> is a full 16-bit value in the hack.
    /// </remarks>
    public static IReadOnlyList<string> LocationNames => LazyLocationNames.Value;

    /// <summary> Every location ID in <see cref="LocationNames"/> a Pokémon can have as its met location, in ID order (without 0 and the text placeholders). </summary>
    public static ReadOnlySpan<ushort> LocationIDs => LazyLocationIDs.Value;

    private static ushort[] BuildLocationIDs()
    {
        var names = LocationNames;
        var result = new List<ushort>(names.Count);
        for (int i = 1; i < names.Count; i++)
        {
            // 3 is the "<trainer>'s <nickname>" text placeholder and 138 a row of dashes; neither is a place (same as the official list).
            if (names[i].Length == 0 || i is 3 or 138)
                continue;
            result.Add((ushort)i);
        }
        return [.. result];
    }

    /// <summary> Bag pocket of every item ID (see <see cref="InventoryType"/> order in <see cref="GetPouchType"/>), or <see cref="NoPocket"/>. </summary>
    public static ReadOnlySpan<byte> ItemPockets => LazyItemPockets.Value;

    /// <summary> Item IDs that can be held by a Pokémon (everything except Key Items and TMs/HMs). </summary>
    public static ReadOnlySpan<ushort> HeldItems => LazyHeldItems.Value;

    /// <summary> Flags of every item ID that may legitimately be held (<see cref="HeldItems"/> as a lookup table). </summary>
    internal static ReadOnlySpan<bool> ReleasedHeldItems => LazyReleasedHeldItems.Value;

    private static readonly PersonalTable5B2W2 VanillaPersonal = PersonalTable.B2W2;

    /// <summary>
    /// Indicates if creating a save object switches the hack data on (a hack save) or off (a normal Black 2 / White 2 save) by itself.
    /// </summary>
    /// <remarks>
    /// This is on by default, which is right for tools that open one save at a time.
    /// A program that keeps a save open while it creates other save objects (the editor scans folders for saves, builds blank saves, lists the
    /// saves of a backup folder, ...) must turn it off and call <see cref="SetActiveFor"/> when a save becomes the one that is being edited:
    /// otherwise any normal Black 2 / White 2 save that is created in the background turns the hack off while the hack save is still open,
    /// and every Pokémon above #649 (Mega Magearna, Urshifu, ...) is then reported as not existing in the game.
    /// </remarks>
    public static bool AutomaticSwitching { get; set; } = true;

    /// <summary>
    /// Replaces the global Gen 5 (B2W2) data tables with the hack's data. Called when a hack save is loaded.
    /// </summary>
    public static void Activate()
    {
        if (IsActive)
            return;
        PersonalTable.B2W2 = Personal;
        IsActive = true;
    }

    /// <summary>
    /// Restores the vanilla Black 2 / White 2 data tables. Called when a normal Gen 5 save is loaded after a hack save.
    /// </summary>
    /// <remarks>Some legality caches are created once per session; restart the program when switching between hack and normal saves.</remarks>
    public static void Deactivate()
    {
        if (!IsActive)
            return;
        PersonalTable.B2W2 = VanillaPersonal;
        IsActive = false;
    }

    /// <summary>
    /// Makes the global data tables match the save that is being edited: the hack's for a <see cref="SAV5B2W2Boundless"/>, the official ones for anything else.
    /// </summary>
    /// <param name="sav">The save that becomes the current one.</param>
    public static void SetActiveFor(SaveFile sav)
    {
        if (sav is SAV5B2W2Boundless)
            Activate();
        else
            Deactivate();
    }

    /// <summary> Called by the save constructors: switches the tables only when <see cref="AutomaticSwitching"/> is on. </summary>
    internal static void SwitchForNewSave(bool hack)
    {
        if (!AutomaticSwitching)
            return;
        if (hack)
            Activate();
        else
            Deactivate();
    }

    /// <summary>
    /// Gets the ID of PKHeX's item sprite (<c>bitem_&lt;id&gt;</c>) that shows the hack's item, or 0 if PKHeX has no sprite for it.
    /// </summary>
    /// <remarks>The hack numbers its own items (Mega Stones, Z-Crystals, TMs, ...) differently from the official games.</remarks>
    public static int GetItemSpriteID(int item)
    {
        var table = LazyItemSprites.Value;
        int index = item * 2;
        if ((uint)item >= (uint)(table.Length / 2))
            return 0;
        return table[index] | (table[index + 1] << 8);
    }

    /// <summary> First TM number that the game stores as a bit of the extension module instead of in the bag. </summary>
    private const int FirstExtendedTM = 96;

    /// <summary> Number of machines stored that way (TM96 to TM199, and HM07). </summary>
    public const int ExtendedTMCount = 105;

    /// <summary> HM07 is the one HM the game stores as a bit too (seen in a save the game wrote). </summary>
    private const int BitHM07 = 154;

    /// <summary> Item ID and bit of every TM stored in the extension module. </summary>
    public static IReadOnlyList<(ushort Item, int Bit)> ExtendedTMs => LazyExtendedTMs.Value;

    /// <summary> Checks if the item is a TM that the game stores in the extension module. </summary>
    public static bool IsExtendedTM(int item)
    {
        foreach (var (id, _) in ExtendedTMs)
        {
            if (id == item)
                return true;
        }
        return false;
    }

    private static readonly Lazy<(ushort, int)[]> LazyExtendedTMs = new(() =>
    {
        var result = new List<(ushort, int)>(ExtendedTMCount);
        var names = ItemNames;
        for (int i = 1; i < names.Count; i++)
        {
            var name = names[i];
            if (name.StartsWith("TM", StringComparison.Ordinal) && int.TryParse(name.AsSpan(2), out var number) && (uint)(number - FirstExtendedTM) <= 199 - FirstExtendedTM)
                result.Add(((ushort)i, number - FirstExtendedTM));
            else if (name == "HM07")
                result.Add(((ushort)i, BitHM07));
        }
        return [.. result];
    });

    /// <summary> Checks if the item is a TM or HM (shown with the generic disc sprite). </summary>
    public static bool IsTechnicalMachine(int item) => GetPouchType(item) == InventoryType.TMHMs;

    /// <summary> Gets the bag pocket the game puts an item into, or <see cref="InventoryType.None"/> if the ID is not an item. </summary>
    public static InventoryType GetPouchType(int item)
    {
        var table = ItemPockets;
        if ((uint)item >= (uint)table.Length)
            return InventoryType.None;
        return table[item] switch
        {
            0 => InventoryType.Items,
            1 => InventoryType.Medicine,
            2 => InventoryType.TMHMs,
            3 => InventoryType.Berries,
            4 => InventoryType.KeyItems,
            _ => InventoryType.None,
        };
    }

    /// <summary> Gets every item ID the game stores in the given bag pocket, in ID order. </summary>
    public static ReadOnlySpan<ushort> GetPouchItems(InventoryType type) => type switch
    {
        InventoryType.Items => LazyPouchItems.Value[0],
        InventoryType.Medicine => LazyPouchItems.Value[1],
        InventoryType.TMHMs => LazyPouchItems.Value[2],
        InventoryType.Berries => LazyPouchItems.Value[3],
        InventoryType.KeyItems => LazyPouchItems.Value[4],
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    private static ushort[][] BuildPouchItems()
    {
        var table = ItemPockets;
        var lists = new List<ushort>[5];
        for (int i = 0; i < lists.Length; i++)
            lists[i] = [];
        for (int item = 1; item < table.Length; item++)
        {
            var pocket = table[item];
            if (pocket < lists.Length)
                lists[pocket].Add((ushort)item);
        }
        var result = new ushort[lists.Length][];
        for (int i = 0; i < result.Length; i++)
            result[i] = [.. lists[i]];
        return result;
    }

    private static ushort[] BuildHeldItems()
    {
        var result = new List<ushort>();
        result.AddRange(GetPouchItems(InventoryType.Items));
        result.AddRange(GetPouchItems(InventoryType.Medicine));
        result.AddRange(GetPouchItems(InventoryType.Berries));
        result.Sort();
        return [.. result];
    }

    private static bool[] BuildReleasedHeldItems()
    {
        var result = new bool[MaxItemID + 1];
        foreach (var item in HeldItems)
            result[item] = true;
        return result;
    }

    /// <summary> Gets the level-up learnset of a species (National Dex number) in the hack. </summary>
    public static Learnset GetLearnset(ushort species, byte form = 0)
    {
        var index = Personal.GetFormIndex(species, form);
        var all = LazyLearnsets.Value;
        return (uint)index < all.Length ? all[index] : all[0];
    }

    /// <summary> Gets the moves a wild/gifted Pokémon of the species would have at the given level (the last four learned). </summary>
    public static void GetEncounterMoves(ushort species, byte form, byte level, Span<ushort> moves)
    {
        moves.Clear();
        GetLearnset(species, form).SetEncounterMoves(level, moves);
    }

    /// <summary> Gets the base PP of a move, if hack data is active and the move is known. </summary>
    public static bool TryGetBasePP(ushort move, out byte pp)
    {
        pp = 0;
        if (!IsActive)
            return false;
        var table = MovePP;
        if (move >= table.Length)
            return false;
        pp = table[move];
        return true;
    }

    /// <summary> Converts a species ID as stored by the hack into a National Dex number. </summary>
    public static ushort ToNational(ushort raw)
    {
        if (raw == 0)
            return 0;
        if (raw < RawToNat.Length)
        {
            var nat = RawToNat[raw];
            if (nat != 0)
                return nat;
        }
        // Not a Pokémon slot of the hack: keep the value recoverable on write-back.
        return (ushort)(UnknownRawBase | raw);
    }

    /// <summary> Converts a National Dex number into the species ID stored by the hack. </summary>
    public static ushort ToRaw(ushort national)
    {
        if (national == 0)
            return 0;
        if (national >= UnknownRawBase)
            return (ushort)(national & ~UnknownRawBase);
        if (national < NatToRaw.Length)
        {
            var raw = NatToRaw[national];
            if (raw != 0)
                return raw;
        }
        return national;
    }

    private static ushort[] LoadSpeciesMap()
    {
        var data = Util.GetBinaryResource("speciesmap_boundless.pkl");
        var result = new ushort[data.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = ReadUInt16LittleEndian(data.AsSpan(i * 2));
        return result;
    }

    private static ushort[] Invert(ushort[] map)
    {
        var result = new ushort[MaxSpeciesID + 1];
        for (ushort raw = 1; raw < map.Length; raw++)
        {
            var nat = map[raw];
            if (nat != 0 && nat < result.Length)
                result[nat] = raw;
        }
        return result;
    }

    private static Learnset[] LoadLearnsets()
    {
        var data = Util.GetBinaryResource("learnset_boundless.pkl");
        // 'BL', u16 count, u32 reserved; then per entry: u16 n, u16[n] moves, u8[n] levels
        var count = ReadUInt16LittleEndian(data.AsSpan(2));
        var result = new Learnset[count];
        int ofs = 8;
        for (int i = 0; i < count; i++)
        {
            int n = ReadUInt16LittleEndian(data.AsSpan(ofs));
            ofs += 2;
            var moves = new ushort[n];
            for (int j = 0; j < n; j++, ofs += 2)
                moves[j] = ReadUInt16LittleEndian(data.AsSpan(ofs));
            var levels = data.AsSpan(ofs, n).ToArray();
            ofs += n;
            result[i] = new Learnset(moves, levels);
        }
        return result;
    }
}
