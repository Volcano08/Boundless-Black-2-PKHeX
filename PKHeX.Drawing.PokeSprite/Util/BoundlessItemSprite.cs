using System.Collections.Concurrent;
using System.Drawing;
using PKHeX.Core;

namespace PKHeX.Drawing.PokeSprite;

/// <summary>
/// Item sprites of the Boundless Black 2 ROM hack, built from the icons the game itself shows (see <see cref="BoundlessItemIcons"/>).
/// </summary>
/// <remarks>
/// The hack numbers its items differently from the official games and adds hundreds of its own (Mega Stones, Z-Crystals, ...),
/// many of which the official sprite set has no picture of. The game's own icons cover all of them.
/// </remarks>
internal static class BoundlessItemSprite
{
    // Images are shared like the ones in the resource file: they are only ever drawn from, never modified or disposed.
    private static readonly ConcurrentDictionary<int, Bitmap?> Cache = new();

    /// <summary> Gets the game's icon of the item, or null if the game shows none (or the ID is not an item). </summary>
    public static Bitmap? Get(int item) => Cache.GetOrAdd(item, Create);

    private static Bitmap? Create(int item)
    {
        if (!BoundlessItemIcons.TryGetIcon(item, out var icon))
            return null;
        return ImageUtil.GetBitmap(icon.Bgra, icon.Width, icon.Height);
    }
}
