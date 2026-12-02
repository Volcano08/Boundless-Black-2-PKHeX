using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Resources;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// Pokémon icons of the "Boundless Black 2" ROM hack, taken from the game's own graphics: the pictures its boxes and party menu show.
/// </summary>
/// <remarks>
/// <c>pokeicon_boundless.pkl</c> is generated from the ROM by <c>extract_rom_data.py</c>, which does what the game's code does to pick the icon
/// (hack species numbering, the hack's table of forms, the female's icon, the palette of each icon), so nothing here is specific to a version of the hack.
/// <para>
/// File layout (little-endian): <c>'B' 'P'</c>, u16 version, u16 palette count, u16 icon count, u16 species count, u16 variant count,
/// u16 egg icon, u16 Manaphy egg icon, u8 egg palette, u8 Manaphy egg palette, u16 0;
/// 16 × u16 RGB555 colours per palette (colour 0 is transparent);
/// per species ID of the hack: u16 icon (0xFFFF = none), u8 palette, u8 0 - the icon of the male / genderless Pokémon in its first form;
/// per variant, sorted by species ID, form and gender: u16 species ID, u8 form, u8 flags (bit 0 = female), u16 icon, u8 palette, u8 0;
/// then per icon 32×32 pixels of 4 bits each, as 4×4 tiles of 8×8 pixels.
/// </para>
/// A form or gender that has no variant of its own looks like the next simpler one: female form → male form → female first form → male first form.
/// </remarks>
public static class BoundlessPokeIcons
{
    /// <summary> Icons are 32×32 pixels. </summary>
    public const int Size = 32;

    private const int HeaderSize = 20;
    private const int Tiles = Size / 8;
    private const int TileBytes = Size * Size / 2;
    private const int PaletteBytes = 16 * 2;
    private const int SpeciesEntryBytes = 4;
    private const int VariantEntryBytes = 8;
    private const ushort NoIcon = 0xFFFF;
    private const byte FemaleFlag = 1;

    private static readonly Lazy<IconTable?> LazyTable = new(Load);
    private static readonly ConcurrentDictionary<(int Number, int Palette), BoundlessPokeIcon> Cache = new();

    /// <summary> Checks if the icon table is part of this build. When it is not, callers draw their own sprites. </summary>
    public static bool IsAvailable => LazyTable.Value is not null;

    /// <summary> Number of distinct pictures in the table (forms that only differ in their palette share theirs). </summary>
    public static int IconCount => LazyTable.Value?.IconCount ?? 0;

    /// <summary>
    /// Gets the icon the game shows for a Pokémon.
    /// </summary>
    /// <param name="species">National Dex number (as <see cref="PKM.Species"/> reports it while a hack save is open).</param>
    /// <param name="form">Form value as stored in the Pokémon (the hack's own numbering).</param>
    /// <param name="gender">0 = male, 1 = female, 2 = genderless.</param>
    /// <param name="isEgg">The egg icon (the game does not show the species of an egg).</param>
    /// <param name="icon">The pixels of the icon (shared; do not modify).</param>
    /// <returns>False if the game has no icon for the species.</returns>
    public static bool TryGetIcon(ushort species, byte form, byte gender, bool isEgg, [NotNullWhen(true)] out BoundlessPokeIcon? icon)
    {
        icon = null;
        var table = LazyTable.Value;
        if (table is null || !table.TryFind(species, form, gender, isEgg, out var number, out var palette))
            return false;
        icon = Cache.GetOrAdd((number, palette), static (key, t) => t.Render(key.Number, key.Palette), table);
        return true;
    }

    private static IconTable? Load()
    {
        try
        {
            return IconTable.Create(Util.GetBinaryResource("pokeicon_boundless.pkl"));
        }
        catch (MissingManifestResourceException)
        {
            return null;
        }
    }

    private sealed class IconTable
    {
        private readonly byte[] Data;
        private readonly int PaletteCount;
        private readonly int SpeciesCount;
        private readonly int VariantCount;
        private readonly int PalettesOffset;
        private readonly int SpeciesOffset;
        private readonly int VariantsOffset;
        private readonly int IconsOffset;

        public int IconCount { get; }

        private IconTable(byte[] data)
        {
            Data = data;
            PaletteCount = ReadUInt16LittleEndian(data.AsSpan(4));
            IconCount = ReadUInt16LittleEndian(data.AsSpan(6));
            SpeciesCount = ReadUInt16LittleEndian(data.AsSpan(8));
            VariantCount = ReadUInt16LittleEndian(data.AsSpan(10));
            PalettesOffset = HeaderSize;
            SpeciesOffset = PalettesOffset + (PaletteCount * PaletteBytes);
            VariantsOffset = SpeciesOffset + (SpeciesCount * SpeciesEntryBytes);
            IconsOffset = VariantsOffset + (VariantCount * VariantEntryBytes);
        }

        public static IconTable Create(byte[] data)
        {
            if (data.Length < HeaderSize || data[0] != (byte)'B' || data[1] != (byte)'P')
                throw new InvalidOperationException("pokeicon_boundless.pkl is not a Boundless Black 2 Pokémon icon table.");
            var table = new IconTable(data);
            if (data.Length != table.IconsOffset + (table.IconCount * TileBytes))
                throw new InvalidOperationException("pokeicon_boundless.pkl has an unexpected size.");
            table.Validate();
            return table;
        }

        /// <summary> Every icon and palette the table names has to exist, so lookups cannot read outside of the data. </summary>
        private void Validate()
        {
            CheckEntry(ReadUInt16LittleEndian(Data.AsSpan(12)), Data[16]);
            CheckEntry(ReadUInt16LittleEndian(Data.AsSpan(14)), Data[17]);
            for (int i = 0; i < SpeciesCount; i++)
            {
                var o = SpeciesOffset + (i * SpeciesEntryBytes);
                var icon = ReadUInt16LittleEndian(Data.AsSpan(o));
                if (icon != NoIcon)
                    CheckEntry(icon, Data[o + 2]);
            }
            for (int i = 0; i < VariantCount; i++)
            {
                var o = VariantsOffset + (i * VariantEntryBytes);
                CheckEntry(ReadUInt16LittleEndian(Data.AsSpan(o + 4)), Data[o + 6]);
            }
        }

        private void CheckEntry(int icon, int palette)
        {
            if (icon >= IconCount || palette >= PaletteCount)
                throw new InvalidOperationException("pokeicon_boundless.pkl names an icon or palette that does not exist.");
        }

        public bool TryFind(ushort species, byte form, byte gender, bool isEgg, out int number, out int palette)
        {
            if (isEgg)
            {
                bool manaphy = species == (ushort)Species.Manaphy;
                number = ReadUInt16LittleEndian(Data.AsSpan(manaphy ? 14 : 12));
                palette = Data[manaphy ? 17 : 16];
                return true;
            }

            number = palette = 0;
            if (species is 0 or > BoundlessB2.MaxSpeciesID) // not one of the hack's Pokémon (PKHeX keeps IDs of unused slots recoverable, but those have no picture)
                return false;
            int raw = BoundlessB2.ToRaw(species);
            if (raw <= 0 || raw >= SpeciesCount)
                return false;

            bool female = gender == 1;
            for (int f = form; ; f = 0)
            {
                if (female && TryFindVariant(raw, f, true, out number, out palette))
                    return true;
                if (TryFindVariant(raw, f, false, out number, out palette))
                    return true;
                if (f == 0)
                    break;
            }

            var o = SpeciesOffset + (raw * SpeciesEntryBytes);
            number = ReadUInt16LittleEndian(Data.AsSpan(o));
            palette = Data[o + 2];
            return number != NoIcon;
        }

        private bool TryFindVariant(int species, int form, bool female, out int number, out int palette)
        {
            uint key = (uint)((species << 16) | (form << 8) | (female ? FemaleFlag : 0));
            int low = 0, high = VariantCount - 1;
            while (low <= high)
            {
                int mid = (low + high) >>> 1;
                int o = VariantsOffset + (mid * VariantEntryBytes);
                uint found = (uint)((ReadUInt16LittleEndian(Data.AsSpan(o)) << 16) | (Data[o + 2] << 8) | Data[o + 3]);
                if (found == key)
                {
                    number = ReadUInt16LittleEndian(Data.AsSpan(o + 4));
                    palette = Data[o + 6];
                    return true;
                }
                if (found < key)
                    low = mid + 1;
                else
                    high = mid - 1;
            }
            number = palette = 0;
            return false;
        }

        public BoundlessPokeIcon Render(int number, int palette)
        {
            var bgra = new byte[Size * Size * 4];
            var tiles = Data.AsSpan(IconsOffset + (number * TileBytes), TileBytes);
            var colours = Data.AsSpan(PalettesOffset + (palette * PaletteBytes), PaletteBytes);
            for (int tile = 0; tile < Tiles * Tiles; tile++)
            {
                int tileX = (tile % Tiles) * 8;
                int tileY = (tile / Tiles) * 8;
                for (int y = 0; y < 8; y++)
                {
                    for (int x = 0; x < 8; x++)
                    {
                        var pair = tiles[(tile * 32) + (y * 4) + (x / 2)];
                        int colour = (x & 1) == 0 ? pair & 0xF : pair >> 4;
                        if (colour == 0)
                            continue; // transparent

                        var rgb = ReadUInt16LittleEndian(colours[(colour * 2)..]);
                        int o = ((tileY + y) * Size + tileX + x) * 4;
                        bgra[o + 0] = Expand5((rgb >> 10) & 31);
                        bgra[o + 1] = Expand5((rgb >> 5) & 31);
                        bgra[o + 2] = Expand5(rgb & 31);
                        bgra[o + 3] = 0xFF;
                    }
                }
            }
            return new BoundlessPokeIcon(number, palette, bgra);
        }

        private static byte Expand5(int value) => (byte)((value << 3) | (value >> 2));
    }
}

/// <summary> A Pokémon icon: 32×32 pixels in B, G, R, A byte order (the layout of a 32bppArgb bitmap). </summary>
/// <param name="Number">Number of the picture in the icon table</param>
/// <param name="Palette">Number of the palette the picture is drawn with (forms with the same picture can have different colours)</param>
/// <param name="Bgra">Pixels, row by row, without padding (<see cref="BoundlessPokeIcons.Size"/> × <see cref="BoundlessPokeIcons.Size"/>)</param>
public sealed record BoundlessPokeIcon(int Number, int Palette, byte[] Bgra);
