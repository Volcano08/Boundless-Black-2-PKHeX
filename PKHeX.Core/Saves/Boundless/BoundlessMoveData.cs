using System;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// Move table of the "Boundless Black 2" ROM hack: the type of every move and whether the hack has implemented it yet.
/// </summary>
/// <remarks>
/// The hack ships the move table of the newest games (920 slots) but only implements some of the moves; it blanks the name and zeroes the data of the rest.
/// Everything here is read from <c>movedata_boundless.pkl</c>, which <c>extract_rom_data.py</c> generates from the ROM, so moves that a later version of the hack
/// implements are picked up by running the script again; no code has to change.
/// <para>
/// File layout: <c>'B' 'M'</c>, u16 version, u16 move count, u16 record size, then one record per move:
/// type, category, power, accuracy, PP, priority (signed), flags (bit 0 = the move exists in the game), reserved.
/// </para>
/// </remarks>
public static class BoundlessMoveData
{
    private const int HeaderSize = 8;
    private const int RecordSize = 8;
    private const int TypeOffset = 0;
    private const int FlagsOffset = 6;
    private const byte FlagImplemented = 1;

    private static readonly Lazy<byte[]> LazyTable = new(LoadTable);
    private static readonly Lazy<byte[]> LazyTypes = new(BuildTypes);

    /// <summary> Number of move slots in the hack's move table (highest move ID + 1). </summary>
    public static int Count => (LazyTable.Value.Length - HeaderSize) / RecordSize;

    /// <summary> Type of every move ID, using PKHeX's type numbering (0 Normal ... 17 Fairy). Unimplemented moves are 0. </summary>
    public static ReadOnlySpan<byte> Types => LazyTypes.Value;

    /// <summary> Checks if the hack has implemented the move, i.e. it has a name and data in the ROM. Move 0 (no move) and IDs outside the table are not moves. </summary>
    public static bool IsImplemented(ushort move)
    {
        if (move == 0 || move >= Count)
            return false;
        return (LazyTable.Value[GetOffset(move) + FlagsOffset] & FlagImplemented) != 0;
    }

    /// <summary> Gets the type of a move, or 0 (Normal) if it is not in the table. </summary>
    public static byte GetMoveType(ushort move)
    {
        var types = LazyTypes.Value;
        return move < types.Length ? types[move] : (byte)0;
    }

    private static int GetOffset(int move) => HeaderSize + (move * RecordSize);

    private static byte[] LoadTable()
    {
        var data = Util.GetBinaryResource("movedata_boundless.pkl");
        if (data.Length < HeaderSize || data[0] != (byte)'B' || data[1] != (byte)'M')
            throw new InvalidOperationException("movedata_boundless.pkl is not a Boundless Black 2 move table.");
        var count = ReadUInt16LittleEndian(data.AsSpan(4));
        var size = ReadUInt16LittleEndian(data.AsSpan(6));
        if (size != RecordSize || data.Length != HeaderSize + (count * RecordSize))
            throw new InvalidOperationException("movedata_boundless.pkl has an unexpected size.");
        return data;
    }

    private static byte[] BuildTypes()
    {
        var table = LazyTable.Value;
        var result = new byte[Count];
        for (int move = 0; move < result.Length; move++)
            result[move] = table[GetOffset(move) + TypeOffset];
        return result;
    }
}
