using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// Item icons of the "Boundless Black 2" ROM hack, taken from the game's own graphics.
/// </summary>
/// <remarks>
/// The hack numbers its items differently from the official games and adds hundreds of its own (Mega Stones, Z-Crystals, Mints, ...), many of which have no sprite in PKHeX.
/// <c>itemicon_boundless.pkl</c> is generated from the ROM by <c>extract_rom_data.py</c>, which also works out which icon belongs to which item, so nothing here is specific to a version of the hack.
/// <para>
/// File layout: <c>'B' 'I'</c>, u16 version, u16 item count, u16 icon count; u16[item count] icon number of every item (0xFFFF = no icon);
/// then per icon the 16 RGB555 colours of its palette (colour 0 is transparent) and 32x32 pixels of 4 bits each, as 4x4 tiles of 8x8 pixels.
/// </para>
/// </remarks>
public static class BoundlessItemIcons
{
    /// <summary> Icons are drawn on a 32x32 canvas in the game; they are cropped to their content and shrunk to fit into this many pixels. </summary>
    public const int MaxSize = 24;

    private const int HeaderSize = 8;
    private const int Canvas = 32;
    private const int TilesPerRow = Canvas / 8;
    private const int PaletteBytes = 16 * 2;
    private const int TileBytes = Canvas * Canvas / 2;
    private const int IconBytes = PaletteBytes + TileBytes;
    private const ushort NoIcon = 0xFFFF;

    private static readonly Lazy<byte[]> LazyData = new(LoadData);
    private static readonly ConcurrentDictionary<int, BoundlessItemIcon?> Cache = new();

    /// <summary> Number of item IDs the icon table covers. </summary>
    public static int ItemCount => ReadUInt16LittleEndian(LazyData.Value.AsSpan(4));

    /// <summary> Number of distinct icons (items such as the Potions share theirs). </summary>
    public static int IconCount => ReadUInt16LittleEndian(LazyData.Value.AsSpan(6));

    /// <summary> Checks if the game shows an icon for the item. </summary>
    public static bool HasIcon(int item) => TryGetIcon(item, out _);

    /// <summary> Gets the number of the icon an item shows (items with the same graphic share it), or -1 if the item has none. </summary>
    public static int GetIconNumber(int item)
    {
        var data = LazyData.Value;
        if ((uint)item >= (uint)ItemCount)
            return -1;
        var number = ReadUInt16LittleEndian(data.AsSpan(HeaderSize + (item * 2)));
        return number == NoIcon || number >= IconCount ? -1 : number;
    }

    /// <summary> Gets the icon of an item, cropped to its content and shrunk to at most <see cref="MaxSize"/> pixels in each direction. </summary>
    /// <param name="item">Item ID of the hack.</param>
    /// <param name="icon">Pixels of the icon (shared; do not modify).</param>
    /// <returns>False if the game shows no icon for the item.</returns>
    public static bool TryGetIcon(int item, [NotNullWhen(true)] out BoundlessItemIcon? icon)
    {
        icon = item < 0 ? null : Cache.GetOrAdd(item, Create);
        return icon is not null;
    }

    private static byte[] LoadData()
    {
        var data = Util.GetBinaryResource("itemicon_boundless.pkl");
        if (data.Length < HeaderSize || data[0] != (byte)'B' || data[1] != (byte)'I')
            throw new InvalidOperationException("itemicon_boundless.pkl is not a Boundless Black 2 item icon table.");
        var items = ReadUInt16LittleEndian(data.AsSpan(4));
        var icons = ReadUInt16LittleEndian(data.AsSpan(6));
        if (data.Length != HeaderSize + (items * 2) + (icons * IconBytes))
            throw new InvalidOperationException("itemicon_boundless.pkl has an unexpected size.");
        return data;
    }

    private static BoundlessItemIcon? Create(int item)
    {
        var number = GetIconNumber(item);
        if (number < 0)
            return null;
        var data = LazyData.Value;
        var offset = HeaderSize + (ItemCount * 2) + (number * IconBytes);
        return Render(data.AsSpan(offset, IconBytes));
    }

    private static BoundlessItemIcon? Render(ReadOnlySpan<byte> icon)
    {
        // Decode the tiles onto a 32x32 canvas of BGRA pixels.
        Span<byte> canvas = stackalloc byte[Canvas * Canvas * 4];
        canvas.Clear();
        var tiles = icon[PaletteBytes..];
        for (int tile = 0; tile < TilesPerRow * TilesPerRow; tile++)
        {
            int tileX = (tile % TilesPerRow) * 8;
            int tileY = (tile / TilesPerRow) * 8;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    var pair = tiles[(tile * 32) + (y * 4) + (x / 2)];
                    int colour = (x & 1) == 0 ? pair & 0xF : pair >> 4;
                    if (colour == 0)
                        continue; // transparent

                    var rgb = ReadUInt16LittleEndian(icon[(colour * 2)..]);
                    int o = ((((tileY + y) * Canvas) + tileX + x)) * 4;
                    canvas[o + 0] = Expand5((rgb >> 10) & 31);
                    canvas[o + 1] = Expand5((rgb >> 5) & 31);
                    canvas[o + 2] = Expand5(rgb & 31);
                    canvas[o + 3] = 0xFF;
                }
            }
        }

        // Crop to the visible part, like PKHeX's own item sprites.
        int minX = Canvas, minY = Canvas, maxX = -1, maxY = -1;
        for (int y = 0; y < Canvas; y++)
        {
            for (int x = 0; x < Canvas; x++)
            {
                if (canvas[((y * Canvas) + x) * 4 + 3] == 0)
                    continue;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        if (maxX < 0)
            return null; // blank

        int width = maxX - minX + 1;
        int height = maxY - minY + 1;
        var cropped = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            canvas.Slice((((minY + y) * Canvas) + minX) * 4, width * 4).CopyTo(cropped.AsSpan(y * width * 4));

        if (width <= MaxSize && height <= MaxSize)
            return new BoundlessItemIcon(width, height, cropped);

        // Shrink to fit, keeping the proportions.
        var scale = MaxSize / (double)Math.Max(width, height);
        int newWidth = Math.Max(1, (int)Math.Round(width * scale));
        int newHeight = Math.Max(1, (int)Math.Round(height * scale));
        return new BoundlessItemIcon(newWidth, newHeight, Shrink(cropped, width, height, newWidth, newHeight));
    }

    /// <summary> Scales an image down by averaging the source pixels each new pixel covers (weighted by alpha, so the edges stay clean). </summary>
    internal static byte[] Shrink(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int width, int height)
    {
        var result = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            double top = y * (double)sourceHeight / height;
            double bottom = (y + 1) * (double)sourceHeight / height;
            for (int x = 0; x < width; x++)
            {
                double left = x * (double)sourceWidth / width;
                double right = (x + 1) * (double)sourceWidth / width;

                double b = 0, g = 0, r = 0, alpha = 0, area = 0;
                for (int sy = (int)top; sy < sourceHeight && sy < bottom; sy++)
                {
                    double weightY = Math.Min(bottom, sy + 1) - Math.Max(top, sy);
                    for (int sx = (int)left; sx < sourceWidth && sx < right; sx++)
                    {
                        double weight = weightY * (Math.Min(right, sx + 1) - Math.Max(left, sx));
                        int i = ((sy * sourceWidth) + sx) * 4;
                        double a = source[i + 3] / 255.0;
                        b += source[i + 0] * a * weight;
                        g += source[i + 1] * a * weight;
                        r += source[i + 2] * a * weight;
                        alpha += a * weight;
                        area += weight;
                    }
                }
                if (alpha <= 0 || area <= 0)
                    continue;

                int o = ((y * width) + x) * 4;
                result[o + 0] = ToByte(b / alpha);
                result[o + 1] = ToByte(g / alpha);
                result[o + 2] = ToByte(r / alpha);
                result[o + 3] = ToByte(255 * alpha / area);
            }
        }
        return result;
    }

    private static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private static byte Expand5(int value) => (byte)((value << 3) | (value >> 2));
}

/// <summary> An item icon as 32-bit pixels in B, G, R, A byte order (the layout of a 32bppArgb bitmap). </summary>
/// <param name="Width">Width in pixels</param>
/// <param name="Height">Height in pixels</param>
/// <param name="Bgra">Pixels, row by row, without padding</param>
public sealed record BoundlessItemIcon(int Width, int Height, byte[] Bgra);
