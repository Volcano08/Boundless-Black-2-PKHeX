using System;
using System.Collections.Generic;
using System.Text;

namespace PKHeX.Core;

/// <summary>
/// What is wrong with a Pokémon in a "Boundless Black 2" save: data that the game does not check and cannot handle, see <see cref="BoundlessSaveGuard"/>.
/// </summary>
[Flags]
public enum BoundlessProblem : byte
{
    None = 0,

    /// <summary> A move ID is past the end of the game's move table (<see cref="BoundlessB2.MaxMoveID"/>). </summary>
    MoveOutsideTable = 1,

    /// <summary> The species ID is past the end of the game's species table (<see cref="BoundlessB2.RawSpeciesCount"/>). </summary>
    SpeciesOutsideTable = 2,
}

/// <summary>
/// A Pokémon in the party or in a box that has a <see cref="BoundlessProblem"/>.
/// </summary>
/// <param name="Location">Where it is, e.g. "Box 3, slot 12" or "Party slot 2".</param>
/// <param name="Species">Species the way PKHeX keeps it in memory: the National Dex number, or 0x8000 plus the ID the save stores if the hack has no such Pokémon.</param>
/// <param name="Problem">What is wrong with it.</param>
/// <param name="Detail">The IDs that are wrong, e.g. "move 921" or "species ID 1200".</param>
/// <param name="Repaired">If the moves the game does not have have been removed from the save data. A species the game does not have cannot be repaired.</param>
public readonly record struct BoundlessSlotIssue(string Location, ushort Species, BoundlessProblem Problem, string Detail, bool Repaired)
{
    public override string ToString()
    {
        var name = Species <= BoundlessB2.MaxSpeciesID
            ? SpeciesName.GetSpeciesName(Species, (int)LanguageID.English)
            : "Unknown Pokémon";
        var state = (Problem & BoundlessProblem.SpeciesOutsideTable) != 0
            ? "cannot be repaired, delete this Pokémon"
            : Repaired ? "removed" : "is removed when the save is exported";
        return $"{Location}: {name}, {Detail} ({state})";
    }
}

/// <summary>
/// Keeps Pokémon data out of the saves of the "Boundless Black 2" ROM hack that the game cannot handle.
/// </summary>
/// <remarks>
/// The game does not check what it reads from the PC: it uses the IDs as indexes into its own tables. A move ID past the end of the move table
/// (<see cref="BoundlessB2.MaxMoveID"/>) or a species ID past the end of the species table (<see cref="BoundlessB2.RawSpeciesCount"/>) makes it stop with its error
/// screen ("An error has occurred. Please turn off the power.") as soon as it shows that Pokémon, which in the box the PC opens on is the moment the PC is opened.
/// <para>
/// Found by trying it in an emulator: the move IDs 921, 1000, 2048 and 65535 and the species IDs 1086, 1200, 2000 and 32768 stop the game; the IDs up to the end of
/// the tables (919 / 1085) do not, nor do the moves the hack has not implemented (blank name, no data), nor held items, forms, balls, locations, natures,
/// abilities, languages, levels or eggs of any value. Only the Pokémon the cursor is on is read, so the game keeps working until the cursor reaches it.
/// </para>
/// <para>
/// <see cref="SAV5B2W2Boundless"/> removes such moves from every Pokémon written to the save and again from everything in the save when it is exported.
/// A species the game does not have cannot be repaired, it is only reported.
/// </para>
/// </remarks>
public static class BoundlessSaveGuard
{
    /// <summary> Checks if the game has a move table entry for the move ID. </summary>
    public static bool IsMoveInTable(ushort move) => move <= BoundlessB2.MaxMoveID;

    /// <summary> Checks if the game has a species table entry for the species (the National Dex number, as PKHeX keeps it in memory). </summary>
    public static bool IsSpeciesInTable(ushort species) => BoundlessB2.ToRaw(species) < BoundlessB2.RawSpeciesCount;

    /// <summary> Checks if the Pokémon knows a move the game does not have. </summary>
    public static bool HasMoveOutsideTable(PKM pk)
        => !IsMoveInTable(pk.Move1) || !IsMoveInTable(pk.Move2) || !IsMoveInTable(pk.Move3) || !IsMoveInTable(pk.Move4);

    /// <summary> Gets what is wrong with the Pokémon, as far as the game is concerned. </summary>
    /// <param name="pk">Pokémon with its species as PKHeX keeps it in memory (National Dex number).</param>
    public static BoundlessProblem GetProblems(PKM pk)
    {
        if (pk.Species == 0)
            return BoundlessProblem.None; // empty slot

        var result = BoundlessProblem.None;
        if (!IsSpeciesInTable(pk.Species))
            result |= BoundlessProblem.SpeciesOutsideTable;
        if (HasMoveOutsideTable(pk))
            result |= BoundlessProblem.MoveOutsideTable;
        return result;
    }

    /// <summary>
    /// Removes the moves the game does not have. The other moves keep their order, their PP and their PP Ups.
    /// A Pokémon that is left without any move gets the moves a wild Pokémon of its level has (or Pound), so it can still battle.
    /// </summary>
    /// <param name="pk">Pokémon to repair, with its species as PKHeX keeps it in memory (National Dex number). The checksum is not refreshed.</param>
    /// <returns>True if something was changed.</returns>
    public static bool RepairMoves(PKM pk)
    {
        if (!HasMoveOutsideTable(pk))
            return false;

        Span<ushort> moves = stackalloc ushort[4];
        Span<int> pp = stackalloc int[4];
        Span<int> ups = stackalloc int[4];

        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            var move = pk.GetMove(i);
            if (move == 0 || !IsMoveInTable(move))
                continue;
            moves[count] = move;
            pp[count] = GetPP(pk, i);
            ups[count] = GetPPUps(pk, i);
            count++;
        }

        if (count == 0)
        {
            var level = (byte)Math.Clamp((int)pk.CurrentLevel, 1, 100);
            BoundlessB2.GetEncounterMoves(pk.Species, pk.Form, level, moves);
            while (count < 4 && moves[count] != 0)
                count++;
            if (count == 0)
            {
                moves[0] = 1; // Pound
                count = 1;
            }
            for (int i = 0; i < count; i++)
            {
                pp[i] = GetBasePP(moves[i]);
                ups[i] = 0;
            }
        }

        for (int i = 0; i < 4; i++)
        {
            bool used = i < count;
            pk.SetMove(i, used ? moves[i] : (ushort)0);
            SetPP(pk, i, used ? pp[i] : 0);
            SetPPUps(pk, i, used ? ups[i] : 0);
        }
        return true;
    }

    // The PP table of the hack is used directly: it does not depend on which data tables are active.
    private static int GetBasePP(ushort move)
    {
        var table = BoundlessB2.MovePP;
        return move < table.Length ? table[move] : 0;
    }

    private static int GetPP(PKM pk, int index) => index switch
    {
        0 => pk.Move1_PP,
        1 => pk.Move2_PP,
        2 => pk.Move3_PP,
        _ => pk.Move4_PP,
    };

    private static int GetPPUps(PKM pk, int index) => index switch
    {
        0 => pk.Move1_PPUps,
        1 => pk.Move2_PPUps,
        2 => pk.Move3_PPUps,
        _ => pk.Move4_PPUps,
    };

    private static void SetPP(PKM pk, int index, int value)
    {
        switch (index)
        {
            case 0: pk.Move1_PP = value; break;
            case 1: pk.Move2_PP = value; break;
            case 2: pk.Move3_PP = value; break;
            default: pk.Move4_PP = value; break;
        }
    }

    private static void SetPPUps(PKM pk, int index, int value)
    {
        switch (index)
        {
            case 0: pk.Move1_PPUps = value; break;
            case 1: pk.Move2_PPUps = value; break;
            case 2: pk.Move3_PPUps = value; break;
            default: pk.Move4_PPUps = value; break;
        }
    }

    /// <summary> Describes the IDs of the Pokémon that the game does not have. </summary>
    internal static string Describe(PKM pk, BoundlessProblem problems)
    {
        var sb = new StringBuilder();
        if ((problems & BoundlessProblem.SpeciesOutsideTable) != 0)
            sb.Append("species ID ").Append(BoundlessB2.ToRaw(pk.Species));
        if ((problems & BoundlessProblem.MoveOutsideTable) != 0)
        {
            if (sb.Length != 0)
                sb.Append(", ");
            sb.Append("move ");
            bool first = true;
            for (int i = 0; i < 4; i++)
            {
                var move = pk.GetMove(i);
                if (IsMoveInTable(move))
                    continue;
                if (!first)
                    sb.Append(", ");
                sb.Append(move);
                first = false;
            }
        }
        return sb.ToString();
    }

    /// <summary> Gets a text for the person editing the save that lists the Pokémon the game cannot handle, or an empty text if there are none. </summary>
    public static string FormatReport(IReadOnlyList<BoundlessSlotIssue> issues)
    {
        if (issues.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("The game stops with its error screen when it shows a Pokémon that has a move or a species it does not have. In this save:");
        foreach (var issue in issues)
            sb.AppendLine("- " + issue);
        return sb.ToString().TrimEnd();
    }
}
