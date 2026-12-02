using System;
using System.Collections.Concurrent;
using System.Drawing;
using PKHeX.Core;

namespace PKHeX.Drawing.PokeSprite;

/// <summary>
/// Pokémon sprites of the Boundless Black 2 ROM hack, built from the icons the game itself shows (see <see cref="BoundlessPokeIcons"/>).
/// </summary>
/// <remarks>
/// The game's icons are 32×32 pixels. They are enlarged to the height of a sprite slot with nearest-neighbour sampling (so the pixel art stays sharp)
/// and centred, which makes them look like any other sprite to the code that layers items, shiny stars and flags over them.
/// </remarks>
internal static class BoundlessPokeSprite
{
    // Only the pixels are shared: callers may modify the bitmap they get (eggs fade the species sprite in place), so every call creates its own.
    private static readonly ConcurrentDictionary<(int Number, int Palette, int Width, int Height), byte[]> Cache = new();

    /// <summary> Creates an image of the game's icon of the Pokémon, or null if the game shows none (or the icons are not part of this build). </summary>
    /// <param name="species">National Dex number</param>
    /// <param name="form">Form value as stored in the Pokémon</param>
    /// <param name="gender">0 = male, 1 = female, 2 = genderless</param>
    /// <param name="width">Width of the sprite slot</param>
    /// <param name="height">Height of the sprite slot</param>
    public static Bitmap? Create(ushort species, byte form, byte gender, int width, int height)
    {
        if (!BoundlessPokeIcons.TryGetIcon(species, form, gender, false, out var icon))
            return null;
        var pixels = Cache.GetOrAdd((icon.Number, icon.Palette, width, height), static (_, args) => Scale(args.Icon, args.Width, args.Height), (Icon: icon, Width: width, Height: height));
        return ImageUtil.GetBitmap(pixels, width, height);
    }

    private static byte[] Scale(BoundlessPokeIcon icon, int width, int height)
    {
        const int source = BoundlessPokeIcons.Size;
        int size = Math.Min(width, height);
        int left = (width - size) / 2;
        int top = (height - size) / 2;

        var result = new byte[width * height * 4];
        for (int y = 0; y < size; y++)
        {
            int sourceY = (((2 * y) + 1) * source) / (2 * size); // the source pixel under the centre of the destination pixel
            for (int x = 0; x < size; x++)
            {
                int sourceX = (((2 * x) + 1) * source) / (2 * size);
                int sourceIndex = ((sourceY * source) + sourceX) * 4;
                int targetIndex = (((top + y) * width) + left + x) * 4;
                icon.Bgra.AsSpan(sourceIndex, 4).CopyTo(result.AsSpan(targetIndex, 4));
            }
        }
        return result;
    }
}
