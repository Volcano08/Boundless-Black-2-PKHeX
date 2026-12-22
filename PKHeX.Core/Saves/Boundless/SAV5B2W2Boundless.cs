using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// Generation 5 <see cref="SaveFile"/> object for the "Boundless Black 2" ROM hack (see <see cref="BoundlessB2"/>).
/// </summary>
/// <remarks>
/// The hack's 1 MiB save is a normal Black 2/White 2 save with these differences:
/// <list type="bullet">
/// <item>The PC has 40 boxes: boxes 1-24 are in the vanilla location; boxes 25-40 follow the vanilla blocks at <see cref="ExtraBoxOffset"/>,
/// with their names/wallpapers in a block at <see cref="ExtraBoxInfoOffset"/>.</item>
/// <item>The block-checksum table (vanilla: 0x25F00) is moved to <see cref="ChecksumTableOffset"/> and lists 90 blocks.</item>
/// <item>The whole save is stored twice: a primary copy at 0 and a backup copy at <see cref="BackupOffset"/>. Both are kept identical when exporting.</item>
/// <item>Extra hack modules (extended Pokédex, Dex Nav) live outside the main save. The extended Pokédex module is <b>bound</b> to the main save by a SHA-256
/// digest; the game erases the whole save as "corrupted" if that digest does not match, so it is recomputed on every export (see <see cref="RebindModule"/>).</item>
/// <item>Species IDs above #649 are in a custom order; see <see cref="BoundlessB2"/>. Slots are translated to National Dex numbers on read and back on write.</item>
/// </list>
/// </remarks>
public sealed class SAV5B2W2Boundless : SAV5B2W2, IBoxDetailName, IBoxDetailWallpaper
{
    /// <summary> Size of the hack's save file. </summary>
    public const int SIZE_FILE = 0x100000;

    /// <summary> Offset of the backup copy of the main save. </summary>
    public const int BackupOffset = 0xC5000;

    /// <summary> Number of bytes (blocks, padding, checksum table and its footer) that make up one copy of the save. </summary>
    public const int CopyLength = 0x362C4;

    public const int ChecksumTableOffset = 0x36200;
    public const int ChecksumTableLength = 90 * 2;
    private const int ChecksumTableFooterCrc = ChecksumTableOffset + ChecksumTableLength + 0xE;

    public const int VanillaBoxCount = 24;
    public const int ExtraBoxCount = 16;
    public const int ExtraBoxOffset = 0x25F00;
    public const int ExtraBoxInfoOffset = 0x35F00;
    private const int ExtraBoxInfoLength = 0x290;
    private const int ExtraBoxStride = 0x1000;
    private const int ExtraBoxLength = 0xFF0;
    private const int ExtraBoxNameStride = 0x28;
    private const int ExtraBoxWallpaperOffset = 0x280;

    private readonly BlockInfoNDS[] BoundlessBlocks;

    public SAV5B2W2Boundless(Memory<byte> data) : base(data)
    {
        BoundlessB2.SwitchForNewSave(hack: true);
        BoundlessBlocks = BuildBlocks(Blocks.BlockInfo);
        ActiveModule = FindActiveModule();
    }

    private static BlockInfoNDS[] BuildBlocks(IReadOnlyList<BlockInfoNDS> vanilla)
    {
        var list = new List<BlockInfoNDS>(90 + 1);

        // Vanilla blocks 0..72 are unchanged, but their mirrored checksums now live in the relocated table.
        for (int i = 0; i < 73; i++)
        {
            var b = vanilla[i];
            list.Add(new BlockInfoNDS(b.Offset, b.Length, b.Offset + b.Length + 2, ChecksumTableOffset + (i * 2)));
        }

        // Boxes 25-40
        for (int i = 0; i < ExtraBoxCount; i++)
        {
            int ofs = ExtraBoxOffset + (i * ExtraBoxStride);
            list.Add(new BlockInfoNDS(ofs, ExtraBoxLength, ofs + ExtraBoxLength + 2, ChecksumTableOffset + ((73 + i) * 2)));
        }

        // Names/wallpapers of boxes 25-40
        list.Add(new BlockInfoNDS(ExtraBoxInfoOffset, ExtraBoxInfoLength, ExtraBoxInfoOffset + ExtraBoxInfoLength + 2, ChecksumTableOffset + (89 * 2)));

        // The checksum table itself (must be last; its checksum covers the values written above).
        list.Add(new BlockInfoNDS(ChecksumTableOffset, ChecksumTableLength, ChecksumTableFooterCrc, ChecksumTableFooterCrc));
        return list.ToArray();
    }

    public override IReadOnlyList<BlockInfo> AllBlocks => BoundlessBlocks;
    protected override SAV5B2W2 CloneInternal() => new SAV5B2W2Boundless(Data.ToArray()) { ActiveModule = ActiveModule };

    // Limits
    public override ushort MaxSpeciesID => BoundlessB2.MaxSpeciesID;
    public override ushort MaxMoveID => BoundlessB2.MaxMoveID;
    public override int MaxAbilityID => BoundlessB2.MaxAbilityID;
    public override int MaxItemID => BoundlessB2.MaxItemID;
    public override ReadOnlySpan<ushort> HeldItems => BoundlessB2.HeldItems;
    public override PlayerBag Inventory => new PlayerBag5Boundless(this);

    // Storage: 40 boxes
    public override int BoxCount => VanillaBoxCount + ExtraBoxCount;

    public override int GetBoxOffset(int box)
        => box < VanillaBoxCount ? base.GetBoxOffset(box) : ExtraBoxOffset + ((box - VanillaBoxCount) * ExtraBoxStride);

    private Span<byte> GetExtraBoxNameSpan(int box) => Data.Slice(ExtraBoxInfoOffset + ((box - VanillaBoxCount) * ExtraBoxNameStride), ExtraBoxNameStride);
    private int GetExtraBoxWallpaperOffset(int box) => ExtraBoxInfoOffset + ExtraBoxWallpaperOffset + (box - VanillaBoxCount);

    public new string GetBoxName(int box)
    {
        if (box < VanillaBoxCount)
            return base.GetBoxName(box);
        return box < BoxCount ? GetString(GetExtraBoxNameSpan(box)) : string.Empty;
    }

    public new void SetBoxName(int box, ReadOnlySpan<char> value)
    {
        if (box < VanillaBoxCount)
            base.SetBoxName(box, value);
        else if (box < BoxCount)
            SetString(GetExtraBoxNameSpan(box), value, 13, StringConverterOption.ClearZero);
    }

    public new int GetBoxWallpaper(int box)
    {
        if (box < VanillaBoxCount)
            return base.GetBoxWallpaper(box);
        return box < BoxCount ? Data[GetExtraBoxWallpaperOffset(box)] : 0;
    }

    public new void SetBoxWallpaper(int box, int value)
    {
        if (box < VanillaBoxCount)
            base.SetBoxWallpaper(box, value);
        else if (box < BoxCount)
            Data[GetExtraBoxWallpaperOffset(box)] = (byte)value;
    }

    // Species IDs are translated between the hack's numbering and National Dex numbers.
    protected override void DecryptPKM(Span<byte> data)
    {
        base.DecryptPKM(data);
        var raw = ReadUInt16LittleEndian(data[8..]);
        var nat = BoundlessB2.ToNational(raw);
        if (nat == raw)
            return;

        WriteUInt16LittleEndian(data[8..], nat);
        // Keep the in-memory checksum consistent with the translated data.
        WriteUInt16LittleEndian(data[6..], Checksums.Add16(data[8..PokeCrypto.SIZE_5STORED]));
    }

    // On the way into the save the species is translated to the hack's numbering and the moves the game does not have are removed (see BoundlessSaveGuard).
    protected override void WriteSlotStored(PKM pk, Span<byte> data, bool raw = false)
        => base.WriteSlotStored(PrepareForGame(pk), data, raw);

    protected override void WriteSlotParty(PKM pk, Span<byte> data, bool raw = false)
        => base.WriteSlotParty(PrepareForGame(pk), data, raw);

    private static PKM PrepareForGame(PKM pk)
    {
        var rawSpecies = BoundlessB2.ToRaw(pk.Species);
        bool translate = rawSpecies != pk.Species;
        bool repair = pk.Species != 0 && BoundlessSaveGuard.HasMoveOutsideTable(pk);
        if (!translate && !repair)
            return pk;

        var clone = pk.Clone();
        bool valid = clone.ChecksumValid;
        if (repair)
            BoundlessSaveGuard.RepairMoves(clone); // before the species is translated: the learnsets are indexed by National Dex number
        if (translate)
            clone.Species = rawSpecies;
        if (valid)
            clone.RefreshChecksum();
        return clone;
    }

    /// <summary>
    /// Looks through the party and all the boxes for Pokémon the game cannot handle (see <see cref="BoundlessSaveGuard"/>).
    /// </summary>
    /// <param name="repair">Removes the moves the game does not have from the save data. Anything else, a species the game does not have, is only reported.</param>
    /// <returns>One entry for every Pokémon with a problem. Healthy saves are never modified.</returns>
    public IReadOnlyList<BoundlessSlotIssue> CheckStorage(bool repair)
    {
        var result = new List<BoundlessSlotIssue>();
        for (int box = 0; box < BoxCount; box++)
        {
            for (int slot = 0; slot < BoxSlotCount; slot++)
            {
                var pk = GetBoxSlotAtIndex(box, slot);
                if (Inspect(pk, $"Box {box + 1}, slot {slot + 1}", repair, result))
                    WriteSlotStored(pk, GetBoxSlotSpan(box, slot), raw: true);
            }
        }
        for (int i = 0; i < PartyCount; i++)
        {
            var pk = GetPartySlotAtIndex(i);
            if (Inspect(pk, $"Party slot {i + 1}", repair, result))
                WriteSlotParty(pk, GetPartySlotSpan(i), raw: true);
        }
        return result;
    }

    // Returns true if the Pokémon was repaired and has to be written back (as it is: the write refreshes nothing).
    private static bool Inspect(PKM pk, string location, bool repair, List<BoundlessSlotIssue> issues)
    {
        var problems = BoundlessSaveGuard.GetProblems(pk);
        if (problems == BoundlessProblem.None)
            return false;

        var detail = BoundlessSaveGuard.Describe(pk, problems);
        bool fix = repair && (problems & BoundlessProblem.MoveOutsideTable) != 0;
        if (fix)
        {
            bool valid = pk.ChecksumValid;
            BoundlessSaveGuard.RepairMoves(pk);
            if (valid)
                pk.RefreshChecksum();
        }
        issues.Add(new BoundlessSlotIssue(location, pk.Species, problems, detail, fix));
        return fix;
    }

    /// <summary>
    /// What the last export repaired or could not repair (see <see cref="CheckStorage"/>), as a text for the person who edits the save. Empty if the save was fine.
    /// </summary>
    public string StorageReport { get; private set; } = string.Empty;

    // The vanilla Pokédex block only covers the first 649 species. The hack stores the rest in its own extension module (not edited here).
    protected override void SetDex(PKM pk)
    {
        if (pk.Species <= Legal.MaxSpeciesID_5)
            base.SetDex(pk);
    }

    public override bool GetCaught(ushort species) => species <= Legal.MaxSpeciesID_5 && base.GetCaught(species);
    public override bool GetSeen(ushort species) => species <= Legal.MaxSpeciesID_5 && base.GetSeen(species);

    // Checksums: refresh the block checksums, re-bind the extension module to the new contents, then mirror the primary copy into the backup copy.
    protected override void SetChecksums()
    {
        // The moves the game cannot handle are removed first, so that the checksums cover the repaired Pokémon.
        StorageReport = BoundlessSaveGuard.FormatReport(CheckStorage(repair: true));
        base.SetChecksums();
        RebindModule();
        MirrorToBackup();
    }

    public override bool ChecksumsValid => base.ChecksumsValid && IsModuleBindingValid;

    public override string ChecksumInfo
    {
        get
        {
            var info = base.ChecksumInfo;
            var issues = CheckStorage(repair: false);
            if (issues.Count != 0)
                info += Environment.NewLine + BoundlessSaveGuard.FormatReport(issues);
            if (ActiveModule < 0)
                return info + Environment.NewLine + "Boundless module: not found.";
            return info + Environment.NewLine + $"Boundless module binding @ {ActiveModule:X5}: " + (IsModuleBindingValid ? "Valid" : "Invalid");
        }
    }

    #region Extension-module binding

    /// <summary> Offset of the first of the two journaled copies of the extended-Pokédex module (<c>B2DEXEXT</c>). </summary>
    public const int ModuleOffsetA = 0x80000;

    /// <summary> Offset of the second of the two journaled copies of the extended-Pokédex module (<c>B2DEXEXT</c>). </summary>
    public const int ModuleOffsetB = 0xA0000;

    private const int ModuleHeaderSize = 0x80;
    private const int ModuleSequenceOffset = 0x14;
    private const int ModuleBindingOffset = 0x34; // SHA-256 of the main save, see ComputeBinding
    private const int ModuleHashOffset = 0x54;    // SHA-256 of the header (this field zeroed) + payload
    private const int ModuleMaxLength = 0x20000 - 0x10 - ModuleHeaderSize;
    private const int BoundBlockCount = 90;
    private const int DigestLength = 32;

    private static ReadOnlySpan<byte> ModuleMagic => "B2DEXEXT"u8;
    private static ReadOnlySpan<byte> BindingPrefix => "B2DEX-native-v2\0"u8;

    /// <summary> Offset of the module copy that is bound to this save (-1 if the save has no module). Only this copy is updated on export. </summary>
    private int ActiveModule = -1;

    private bool IsModule(int offset)
    {
        if (offset + ModuleHeaderSize > Data.Length)
            return false;
        var header = Data.Slice(offset, ModuleHeaderSize);
        if (!header[..ModuleMagic.Length].SequenceEqual(ModuleMagic))
            return false;
        if (ReadUInt16LittleEndian(header[8..]) != 1 || ReadUInt16LittleEndian(header[0xA..]) != ModuleHeaderSize)
            return false;
        return ReadUInt32LittleEndian(header[0xC..]) <= ModuleMaxLength;
    }

    /// <summary>
    /// Computes the digest that the game stores in the extension module to prove it belongs to this exact save:
    /// <c>SHA-256("B2DEX-native-v2\0" ‖ for each of the 90 blocks: u32 index ‖ u32 length ‖ block data ‖ checksum table incl. footer)</c>.
    /// </summary>
    /// <param name="result">Receives the 32-byte digest.</param>
    public void ComputeBinding(Span<byte> result)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(BindingPrefix);
        Span<byte> index = stackalloc byte[8];
        for (int i = 0; i < BoundBlockCount; i++)
        {
            var block = BoundlessBlocks[i];
            WriteUInt32LittleEndian(index, (uint)i);
            WriteUInt32LittleEndian(index[4..], (uint)block.Length);
            sha.AppendData(index);
            sha.AppendData(Data.Slice(block.Offset, block.Length));
        }
        sha.AppendData(Data.Slice(ChecksumTableOffset, ChecksumTableLength + 0x10));
        sha.GetHashAndReset(result);
    }

    private void ComputeModuleHash(int offset, Span<byte> result)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[ModuleHeaderSize];
        Data.Slice(offset, ModuleHeaderSize).CopyTo(header);
        header.Slice(ModuleHashOffset, DigestLength).Clear();
        sha.AppendData(header);
        var length = (int)ReadUInt32LittleEndian(Data[(offset + 0xC)..]);
        sha.AppendData(Data.Slice(offset + ModuleHeaderSize, length));
        sha.GetHashAndReset(result);
    }

    private int FindActiveModule()
    {
        Span<byte> expected = stackalloc byte[DigestLength];
        ComputeBinding(expected);
        int best = -1;
        uint bestSequence = 0;
        ReadOnlySpan<int> copies = [ModuleOffsetA, ModuleOffsetB];
        foreach (var offset in copies)
        {
            if (!IsModule(offset))
                continue;
            if (Data.Slice(offset + ModuleBindingOffset, DigestLength).SequenceEqual(expected))
                return offset; // exact match: this is the copy the game would load.

            var sequence = ReadUInt32LittleEndian(Data[(offset + ModuleSequenceOffset)..]);
            if (best < 0 || sequence > bestSequence)
            {
                best = offset;
                bestSequence = sequence;
            }
        }
        return best; // nothing matches (e.g. a save edited by a tool that did not know about the binding): repair the newest copy.
    }

    /// <summary> Updates the active module copy so that it is bound to the current contents of the main save. </summary>
    private void RebindModule()
    {
        if (ActiveModule < 0)
            return;

        Span<byte> digest = stackalloc byte[DigestLength];
        ComputeBinding(digest);
        digest.CopyTo(Data.Slice(ActiveModule + ModuleBindingOffset, DigestLength));
        ComputeModuleHash(ActiveModule, digest);
        digest.CopyTo(Data.Slice(ActiveModule + ModuleHashOffset, DigestLength));
    }

    /// <summary> Indicates if the active module copy is bound to the current contents of the main save (otherwise the game would erase the save). </summary>
    public bool IsModuleBindingValid
    {
        get
        {
            if (ActiveModule < 0)
                return false;
            Span<byte> digest = stackalloc byte[DigestLength];
            ComputeBinding(digest);
            if (!Data.Slice(ActiveModule + ModuleBindingOffset, DigestLength).SequenceEqual(digest))
                return false;
            ComputeModuleHash(ActiveModule, digest);
            return Data.Slice(ActiveModule + ModuleHashOffset, DigestLength).SequenceEqual(digest);
        }
    }

    #endregion

    #region Extended event flags

    // The hack raised the number of event flags the scripts can use. Flags below 0xBF8 are stored in the vanilla event block (EventWork5B2W2).
    // The new ranges are kept in the payload of the extension module, as "chunks" that the game's loader reads in a fixed order:
    //   payload[0x44DC]       u32 N: number of 0x14-byte records that precede the chunk stream
    //   payload[0x44E0 + N*0x14 ...]   ITEM(0x88) EVNT(0x188) FUSN(0x120) TMHM(0x48) RGNF(0x188) RGNV(0x248) HVAR(0x88), each optional (omitted when empty);
    //                         every chunk is: tag[4], version u16, data length u16, data. The stream must end exactly at the payload length.
    // EVNT data[0x00..0x80) = flags 0x3000-0x33FF (the rest of EVNT, 0x100 bytes, holds the event works 0x5000-0x507F, see "Extended event works"),
    // RGNF data[0x00..0x180) = flags 0x3400-0x3FFF,
    // RGNV data[0x200..0x240) = flags 0x4400-0x45FF (the first 0x200 bytes of RGNV hold the event works 0x5100-0x51FF).
    // The game's flag-address function (ARM9) has exactly these ranges: 0x4000-0x403F are temporary flags that are not saved and everything else
    // between 0xBF8 and 0x4600 has no storage at all. Within a byte, flag N is bit (N & 7) like every other flag array of the game.
    // The trainer-ID -> flag function of the hack sends trainers 0-816 to 0x5F0+ID (vanilla), 817-999 to 0x3200-0x32B6 and 1000+ to 0x4400+.

    /// <summary> Number of event flags exposed for a Boundless save when its module is readable (vanilla flags + the hack's extended ranges; flags in between have no storage). </summary>
    public const int ExtendedEventFlagCount = 0x4600;

    private const int PayloadRecordCountOffset = 0x44DC;
    private const int PayloadRecordsOffset = 0x44E0;
    private const int PayloadRecordSize = 0x14;
    private const int ChunkHeaderSize = 8;
    private const int GameMaxPayload = 0x5658; // the game's own save buffer limit for the module payload

    private enum Chunk { Item, Evnt, Fusn, Tmhm, Rgnf, Rgnv, Hvar }
    private const int ChunkCount = 7;
    private static ReadOnlySpan<byte> ChunkTags => "ITEMEVNTFUSNTMHMRGNFRGNVHVAR"u8;
    private static ReadOnlySpan<ushort> ChunkSize => [0x88, 0x188, 0x120, 0x48, 0x188, 0x248, 0x88]; // header + data

    private Span<byte> ModulePayload
    {
        get
        {
            if (ActiveModule < 0)
                return default;
            var length = (int)ReadUInt32LittleEndian(Data[(ActiveModule + 0xC)..]);
            return Data.Slice(ActiveModule + ModuleHeaderSize, length);
        }
    }

    /// <summary> Finds the chunks of the active module the same way the game does. Returns false if the layout is not one the game accepts. </summary>
    private bool TryReadChunks(Span<int> offsets, out int end)
    {
        offsets.Fill(-1);
        end = 0;
        var payload = ModulePayload;
        if (payload.Length < PayloadRecordsOffset)
            return false;

        long pos = PayloadRecordsOffset + ((long)ReadUInt32LittleEndian(payload[PayloadRecordCountOffset..]) * PayloadRecordSize);
        if (pos > payload.Length)
            return false;

        for (int i = 0; i < ChunkCount; i++)
        {
            int size = ChunkSize[i];
            if (pos + size > payload.Length)
                continue;
            if (!payload.Slice((int)pos, 4).SequenceEqual(ChunkTags.Slice(i * 4, 4)))
                continue;
            offsets[i] = (int)pos;
            pos += size;
        }
        end = (int)pos;
        return end == payload.Length;
    }

    /// <summary>
    /// Indicates if the extended event flags (0x3000-0x3FFF and 0x4400-0x45FF) and event works (0x5000-0x51FF, such as <see cref="GameCornerCoins"/>)
    /// can be read and written for this save, i.e. if the extension module and its chunk stream are understood.
    /// </summary>
    public bool HasExtendedEventFlags
    {
        get
        {
            Span<int> offsets = stackalloc int[ChunkCount];
            return TryReadChunks(offsets, out _);
        }
    }

    private static bool TryMapExtendedFlag(int flag, out Chunk chunk, out int bit)
    {
        if ((uint)(flag - 0x3000) < 0x400)
        {
            chunk = Chunk.Evnt;
            bit = flag - 0x3000;
            return true;
        }
        if ((uint)(flag - 0x3400) < 0xC00)
        {
            chunk = Chunk.Rgnf;
            bit = flag - 0x3400;
            return true;
        }
        if ((uint)(flag - 0x4400) < 0x200)
        {
            chunk = Chunk.Rgnv;
            bit = 0x1000 + (flag - 0x4400); // the flags are the last 0x40 bytes of the chunk's 0x240 data bytes
            return true;
        }
        chunk = default;
        bit = 0;
        return false;
    }

    /// <summary> Gets an event flag in the hack's extended ranges (0x3000-0x3FFF, 0x4400-0x45FF). Flags that the game has no storage for read as <c>false</c>. </summary>
    public bool GetExtendedEventFlag(int flag)
    {
        if (!TryMapExtendedFlag(flag, out var chunk, out var bit))
            return false;
        Span<int> offsets = stackalloc int[ChunkCount];
        if (!TryReadChunks(offsets, out _))
            return false;
        var offset = offsets[(int)chunk];
        if (offset < 0)
            return false; // chunk omitted: all flags clear
        return FlagUtil.GetFlag(ModulePayload, offset + ChunkHeaderSize + (bit >> 3), bit & 7);
    }

    /// <summary>
    /// Sets an event flag in the hack's extended ranges (0x3000-0x3FFF, 0x4400-0x45FF). Flags that the game has no storage for are ignored, like the game does.
    /// When the chunk that holds the flag is not in the module yet (the game only writes chunks that are not empty), it is created exactly as the game would.
    /// </summary>
    /// <exception cref="InvalidOperationException">The module is missing or its layout is not understood, so the flag cannot be stored safely.</exception>
    public void SetExtendedEventFlag(int flag, bool value)
    {
        if (!TryMapExtendedFlag(flag, out var chunk, out var bit))
            return;

        Span<int> offsets = stackalloc int[ChunkCount];
        if (!TryReadChunks(offsets, out var end))
        {
            if (!value)
                return;
            throw new InvalidOperationException($"Event flag {flag} (0x{flag:X}) cannot be stored: the Boundless module of this save is missing or has an unknown layout.");
        }

        var offset = offsets[(int)chunk];
        if (offset < 0)
        {
            if (!value)
                return; // clearing a flag of an omitted chunk: nothing to do
            offset = CreateChunk(chunk, offsets, end);
        }
        FlagUtil.SetFlag(ModulePayload, offset + ChunkHeaderSize + (bit >> 3), bit & 7, value);
    }

    /// <summary> Checks if the TM stored at this bit of the <c>TMHM</c> chunk is owned (see <see cref="BoundlessB2.ExtendedTMs"/>). </summary>
    public bool GetExtendedTM(int bit)
    {
        Span<int> offsets = stackalloc int[ChunkCount];
        if ((uint)bit >= (0x48 - ChunkHeaderSize) * 8 || !TryReadChunks(offsets, out _) || offsets[(int)Chunk.Tmhm] < 0)
            return false;
        return FlagUtil.GetFlag(ModulePayload, offsets[(int)Chunk.Tmhm] + ChunkHeaderSize + (bit >> 3), bit & 7);
    }

    /// <summary> Gives or takes away a TM of the <c>TMHM</c> chunk, creating the chunk if needed. </summary>
    public void SetExtendedTM(int bit, bool value)
    {
        Span<int> offsets = stackalloc int[ChunkCount];
        if ((uint)bit >= (0x48 - ChunkHeaderSize) * 8 || !TryReadChunks(offsets, out var end))
            return;
        var offset = offsets[(int)Chunk.Tmhm];
        if (offset < 0)
        {
            if (!value)
                return;
            offset = CreateChunk(Chunk.Tmhm, offsets, end);
        }
        FlagUtil.SetFlag(ModulePayload, offset + ChunkHeaderSize + (bit >> 3), bit & 7, value);
    }

    /// <summary> Inserts an empty chunk at its place in the stream (before the chunks that follow it) and returns its payload offset. </summary>
    private int CreateChunk(Chunk chunk, ReadOnlySpan<int> offsets, int end)
    {
        int size = ChunkSize[(int)chunk];
        if (end + size > GameMaxPayload || end + size > ModuleMaxLength)
            throw new InvalidOperationException("The Boundless module has no room for the data of this event flag.");

        int insertAt = end;
        for (int i = (int)chunk + 1; i < ChunkCount; i++)
        {
            if (offsets[i] < 0)
                continue;
            insertAt = offsets[i];
            break;
        }

        // The module area after the payload is erased flash; make room by moving the later chunks up.
        var area = Data.Slice(ActiveModule + ModuleHeaderSize, end + size);
        area.Slice(insertAt, end - insertAt).CopyTo(area[(insertAt + size)..]);
        var created = area.Slice(insertAt, size);
        created.Clear();
        ChunkTags.Slice((int)chunk * 4, 4).CopyTo(created);
        WriteUInt16LittleEndian(created[4..], 1);
        WriteUInt16LittleEndian(created[6..], (ushort)(size - ChunkHeaderSize));
        WriteUInt32LittleEndian(Data[(ActiveModule + 0xC)..], (uint)(end + size));
        return insertAt;
    }

    #endregion

    #region Extended event works and the Game Corner coins

    // The hack also raised the number of event works (the 16-bit variables of the scripts: IDs 0x4000 and up; vanilla ends at 0x41AE, see EventWork5B2W2).
    // Its replacement of the game's work-address function (EventWork_GetWorkPtr, ARM9 0x02019294 -> 0x02203D2C) keeps the vanilla works where they are and sends
    // the new IDs to the RAM images that the module's chunks are loaded into, so that they are saved with them:
    //   0x5000-0x507F   EVNT data[0x080..0x180)   (right after the 0x80 bytes of the flags 0x3000-0x33FF)
    //   0x5080-0x50BF   HVAR data[0x000..0x080)
    //   0x5100-0x51FF   RGNV data[0x000..0x200)   (right before the flags 0x4400-0x45FF)
    // Every other ID has no storage that is saved. (The chunk → RAM image mapping of EVNT was checked by loading a save in the game and reading RAM: work 0x5012
    // appears at EVNT data offset 0xA4.) The Game Corner of the hack keeps its coins in work 0x5012: its coin counter adds to / checks it, the prize counter
    // subtracts from it, the slot machines pay into it and the Bag's "Your Coins: N" message (Coin Case) shows it. Work 0x5013 counts bonus rounds in a row.

    /// <summary> Event work that holds the coins of the Game Corner (what the Coin Case holds). </summary>
    public const int GameCornerCoinsWork = 0x5012;

    /// <summary> The Coin Case "holds up to 50,000 coins" (item description); the Game Corner's coin counter says "Your Coin Case is full" when a purchase would go past it. </summary>
    public const int MaxGameCornerCoins = 50000;

    private static bool TryMapExtendedWork(int work, out Chunk chunk, out int offset)
    {
        if ((uint)(work - 0x5000) < 0x80)
        {
            chunk = Chunk.Evnt;
            offset = 0x80 + ((work - 0x5000) * sizeof(ushort));
            return true;
        }
        if ((uint)(work - 0x5080) < 0x40)
        {
            chunk = Chunk.Hvar;
            offset = (work - 0x5080) * sizeof(ushort);
            return true;
        }
        if ((uint)(work - 0x5100) < 0x100)
        {
            chunk = Chunk.Rgnv;
            offset = (work - 0x5100) * sizeof(ushort);
            return true;
        }
        chunk = default;
        offset = 0;
        return false;
    }

    /// <summary> Indicates if the game saves the event work with this ID in the extension module (0x5000-0x507F, 0x5080-0x50BF and 0x5100-0x51FF). </summary>
    public static bool IsExtendedEventWork(int work) => TryMapExtendedWork(work, out _, out _);

    /// <summary>
    /// Gets an event work in the hack's extended ranges (see <see cref="IsExtendedEventWork"/>).
    /// </summary>
    /// <param name="work">Event work ID as the scripts use it (0x5000 and up)</param>
    /// <param name="value">The value; 0 if the chunk that holds it is not in the module (the game only saves chunks that are not empty)</param>
    /// <returns>False if the game has no storage for this ID or the module of this save is missing or has a layout that is not understood.</returns>
    public bool TryGetExtendedEventWork(int work, out ushort value)
    {
        value = 0;
        if (!TryMapExtendedWork(work, out var chunk, out var offset))
            return false;
        Span<int> offsets = stackalloc int[ChunkCount];
        if (!TryReadChunks(offsets, out _))
            return false;

        var start = offsets[(int)chunk];
        if (start >= 0)
            value = ReadUInt16LittleEndian(ModulePayload[(start + ChunkHeaderSize + offset)..]);
        return true;
    }

    /// <summary>
    /// Sets an event work in the hack's extended ranges (see <see cref="IsExtendedEventWork"/>).
    /// When the chunk that holds it is not in the module yet (the game only writes chunks that are not empty), it is created exactly as the game would.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The game has no storage for this ID.</exception>
    /// <exception cref="InvalidOperationException">The module is missing or its layout is not understood, so a value other than 0 cannot be stored safely.</exception>
    public void SetExtendedEventWork(int work, ushort value)
    {
        if (!TryMapExtendedWork(work, out var chunk, out var offset))
            throw new ArgumentOutOfRangeException(nameof(work), work, "The game has no saved storage for this event work.");

        Span<int> offsets = stackalloc int[ChunkCount];
        if (!TryReadChunks(offsets, out var end))
        {
            if (value == 0)
                return;
            throw new InvalidOperationException($"Event work {work} (0x{work:X}) cannot be stored: the Boundless module of this save is missing or has an unknown layout.");
        }

        var start = offsets[(int)chunk];
        if (start < 0)
        {
            if (value == 0)
                return; // an omitted chunk is all zero already
            start = CreateChunk(chunk, offsets, end);
        }
        WriteUInt16LittleEndian(ModulePayload[(start + ChunkHeaderSize + offset)..], value);
    }

    /// <summary>
    /// Coins in the Coin Case of the Game Corner (0 to <see cref="MaxGameCornerCoins"/>; values above it are limited to it).
    /// Reading gives 0 when the save has no readable module. The game only lets the player use the coins while the Coin Case is in the bag.
    /// </summary>
    /// <exception cref="InvalidOperationException">Setting a value other than 0 when the module of this save is missing or not understood.</exception>
    public ushort GameCornerCoins
    {
        get => TryGetExtendedEventWork(GameCornerCoinsWork, out var coins) ? coins : (ushort)0;
        set => SetExtendedEventWork(GameCornerCoinsWork, (ushort)Math.Min((int)value, MaxGameCornerCoins));
    }

    #endregion

    private void MirrorToBackup()
    {
        var data = Data;
        data[..CopyLength].CopyTo(data.Slice(BackupOffset, CopyLength));
    }

    /// <summary> Checks if the copy of the save at <paramref name="offset"/> has a valid checksum table and block 0. </summary>
    public static bool IsValidCopy(ReadOnlySpan<byte> data, int offset)
    {
        if (data.Length < offset + CopyLength)
            return false;

        var table = data.Slice(offset + ChecksumTableOffset, ChecksumTableLength);
        var stored = ReadUInt16LittleEndian(data[(offset + ChecksumTableFooterCrc)..]);
        if (Checksums.CRC16_CCITT(table) != stored)
            return false;

        // Block 0 (box names/layout): data 0..0x3DF, checksum @ 0x3E2, mirrored in the table.
        var block0 = Checksums.CRC16_CCITT(data.Slice(offset, 0x3E0));
        if (block0 != ReadUInt16LittleEndian(data[(offset + 0x3E2)..]) || block0 != ReadUInt16LittleEndian(table))
            return false;

        // Trainer data must belong to Black 2 / White 2.
        var game = (GameVersion)data[offset + 0x19400 + 0x1F];
        return game is GameVersion.B2 or GameVersion.W2;
    }
}
