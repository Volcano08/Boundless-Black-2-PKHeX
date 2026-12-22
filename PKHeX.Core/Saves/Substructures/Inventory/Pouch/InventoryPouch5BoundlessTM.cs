using System;
using System.Collections.Generic;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// TM &amp; HM pocket of the "Boundless Black 2" ROM hack.
/// </summary>
/// <remarks>
/// The game keeps TM01-TM95 and HM01-HM06 in the normal bag block. TM96 and up and HM07 are one owned/not-owned bit each in the <c>TMHM</c> chunk of the
/// extension module; when the game saves, it moves such a TM out of the bag block. The editor shows both as one pocket.
/// </remarks>
public sealed class InventoryPouch5BoundlessTM(int offset, IItemStorage info, int blockSlots)
    : InventoryPouch(InventoryType.TMHMs, info, 1, offset, blockSlots + BoundlessB2.ExtendedTMCount)
{
    private InventoryItem[] _items = [];
    private bool _hasBits;
    public override InventoryItem[] Items => _items;
    public override InventoryItem GetEmpty(int itemID = 0, int count = 0) => new() { Index = itemID, Count = count };

    public override void GetPouch(ReadOnlySpan<byte> data)
    {
        var items = new InventoryItem[PouchDataSize];
        int ctr = 0;
        var span = data[Offset..];
        for (int i = 0; i < blockSlots; i++)
        {
            var entry = span.Slice(i * 4, 4);
            items[ctr++] = GetEmpty(ReadUInt16LittleEndian(entry), ReadUInt16LittleEndian(entry[2..]));
        }
        while (ctr < items.Length)
            items[ctr++] = GetEmpty();
        _items = items;
    }

    /// <summary> Adds the TMs that are stored as bits, after <see cref="GetPouch"/>. </summary>
    public void LoadExtended(SAV5B2W2Boundless sav)
    {
        _hasBits = sav.HasExtendedEventFlags;
        if (!_hasBits)
            return;
        foreach (var (item, bit) in BoundlessB2.ExtendedTMs)
        {
            if (!sav.GetExtendedTM(bit) || HasItem(item))
                continue;
            var index = FindIndexFirstEmptySlot();
            _items[index] = GetEmpty(item, 1);
        }
    }

    /// <summary> Writes the bag block slots. TMs that live in the extension module are left out (see <see cref="SaveExtended"/>). </summary>
    public override void SetPouch(Span<byte> data)
    {
        var block = new List<InventoryItem>(PouchDataSize);
        foreach (var item in _items)
        {
            if (!_hasBits || !BoundlessB2.IsExtendedTM(item.Index))
                block.Add(item);
        }
        var span = data[Offset..];
        for (int i = 0; i < blockSlots; i++)
        {
            var item = i < block.Count ? block[i] : GetEmpty();
            var entry = span.Slice(i * 4, 4);
            WriteUInt16LittleEndian(entry, (ushort)item.Index);
            WriteUInt16LittleEndian(entry[2..], (ushort)item.Count);
        }
    }

    public void SaveExtended(SAV5B2W2Boundless sav)
    {
        if (!_hasBits)
            return;
        foreach (var (item, bit) in BoundlessB2.ExtendedTMs)
        {
            var owned = HasItem(item);
            if (sav.GetExtendedTM(bit) != owned)
                sav.SetExtendedTM(bit, owned);
        }
    }
}
