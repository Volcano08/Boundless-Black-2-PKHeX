using System;

namespace PKHeX.Core;

/// <summary>
/// Item storage for the "Boundless Black 2" ROM hack (see <see cref="BoundlessB2"/>).
/// </summary>
/// <remarks>
/// The hack keeps the item IDs of Black 2 / White 2 (0-638) and appends its own items.
/// Which pocket an item goes to is read from the ROM's item data, so every list here is exactly what the game uses.
/// </remarks>
public sealed class ItemStorage5Boundless : IItemStorage
{
    public static readonly ItemStorage5Boundless Instance = new();

    public bool IsLegal(InventoryType type, int itemIndex, int itemCount) => BoundlessB2.GetPouchType(itemIndex) == type;

    public ReadOnlySpan<ushort> GetItems(InventoryType type) => BoundlessB2.GetPouchItems(type);
}
