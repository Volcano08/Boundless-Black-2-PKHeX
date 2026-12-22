using System;
using System.Collections.Generic;
using static PKHeX.Core.InventoryType;

namespace PKHeX.Core;

/// <summary>
/// Bag of the "Boundless Black 2" ROM hack.
/// </summary>
/// <remarks>
/// Same save layout and pocket capacities as Black 2 / White 2 (the capacity table is in the ROM's ARM9 at 0xB0AD8: 310, 48, 109, 64, 83),
/// but the pockets are filled from the hack's item list.
/// </remarks>
public sealed class PlayerBag5Boundless : PlayerBag
{
    public const int CapacityItems = 310;
    public const int CapacityKeyItems = 83;
    public const int CapacityTMHMs = 109;
    public const int CapacityMedicine = 48;
    public const int CapacityBerries = 64;

    public override IReadOnlyList<InventoryPouch> Pouches { get; } = GetPouches(ItemStorage5Boundless.Instance);
    public override ItemStorage5Boundless Info => ItemStorage5Boundless.Instance;

    private static InventoryPouch[] GetPouches(ItemStorage5Boundless info) =>
    [
        new InventoryPouch4(0x000, 999, info, Items, CapacityItems),
        new InventoryPouch4(0x4D8, 001, info, KeyItems, CapacityKeyItems),
        new InventoryPouch5BoundlessTM(0x624, info, CapacityTMHMs),
        new InventoryPouch4(0x7D8, 999, info, Medicine, CapacityMedicine),
        new InventoryPouch4(0x898, 999, info, Berries, CapacityBerries),
    ];

    private InventoryPouch5BoundlessTM Machines => (InventoryPouch5BoundlessTM)GetPouch(TMHMs);

    public PlayerBag5Boundless(SAV5B2W2Boundless sav) : this(sav.Items.Data) => Machines.LoadExtended(sav);
    private PlayerBag5Boundless(ReadOnlySpan<byte> data) => Pouches.LoadAll(data);

    public override void CopyTo(SaveFile sav) => CopyTo((SAV5B2W2Boundless)sav);

    public void CopyTo(SAV5B2W2Boundless sav)
    {
        Pouches.SaveAll(sav.Items.Data);
        Machines.SaveExtended(sav);
    }
}
