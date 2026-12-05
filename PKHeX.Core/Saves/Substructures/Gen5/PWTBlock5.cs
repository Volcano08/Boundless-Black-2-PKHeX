using System;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PKHeX.Core;

/// <summary>
/// The Battle Institute block. It also keeps the Pokémon World Tournament win counters: one for each type of the
/// Type Expert Tournament, then one for every other tournament. The game opens tournaments from these counters.
/// </summary>
public sealed class PWTBlock5(SAV5B2W2 sav, Memory<byte> raw) : SaveBlock<SAV5B2W2>(sav, raw)
{
    /// <summary>Number of win counters, <see cref="PWTRecordID.Normal"/> to <see cref="PWTRecordID.MixMaster"/>.</summary>
    public const int RecordCount = (int)PWTRecordID.MixMaster + 1;

    /// <summary>The game stops counting wins here.</summary>
    public const ushort MaxRecord = 9999;

    /// <summary>
    /// The event flag "Entered Hall of Fame". The game's second reception desk checks it before it offers anything:
    /// that desk lists the Champions, Type Expert, Leaders, Rental Master and Mix Master tournaments (and the six that
    /// Boundless Black 2 adds), and until the flag is set it only says that special tournaments are being prepared.
    /// The Unova Leaders Tournament has no other condition.
    /// </summary>
    public const int HallOfFameFlag = 2400;

    /// <summary>World Leaders wins the original games ask for before the Champions Tournament opens.</summary>
    public const ushort ChampionsWinsOriginal = 10;

    /// <summary>World Leaders wins Boundless Black 2 asks for. Its code lowers the original 10 to a single win (seen in the game, version 1.0.9).</summary>
    public const ushort ChampionsWinsBoundless = 1;

    public ushort GetPWTRecord(int id) => GetPWTRecord((PWTRecordID)id);
    public void SetPWTRecord(int id, ushort value) => SetPWTRecord((PWTRecordID)id, value);

    public ushort GetPWTRecord(PWTRecordID id) => ReadUInt16LittleEndian(Data[GetRecordOffset(id)..]);
    public void SetPWTRecord(PWTRecordID id, ushort value) => WriteUInt16LittleEndian(Data[GetRecordOffset(id)..], value);

    private static int GetRecordOffset(PWTRecordID id)
    {
        if (id is < PWTRecordID.Normal or > PWTRecordID.MixMaster)
            throw new ArgumentOutOfRangeException(nameof(id));
        return 0x5C + ((int)id * 2);
    }

    /// <summary>World Leaders wins this save's game asks for before the Champions Tournament opens.</summary>
    public ushort ChampionsWinsRequired => SAV is SAV5B2W2Boundless ? ChampionsWinsBoundless : ChampionsWinsOriginal;

    /// <summary>Number of tournaments that Boundless Black 2 adds: <see cref="PWTTournament.KalosLeaders"/> to <see cref="PWTTournament.Professors"/>.</summary>
    public const int ExtraTournamentCount = 6;

    // The original win counters have no room for the six new tournaments. The hack counts their wins (and stops at 9999 like the game) in event works
    // of its save extension instead. Its code looks the work up in a table at ARM9 0x02219068, in the order Kalos, Alola, Heroes, Rivals, Villains,
    // Professors: the offsets 0xA0, 0xAC, 0xAE, 0xB0, 0xA8 and 0xAA into the EVNT chunk, that is works 0x5010, 0x5016, 0x5017, 0x5018, 0x5014 and 0x5015.
    // Seen in the game by recording a different number of wins for each tournament (version 1.0.9).
    private static ReadOnlySpan<int> ExtraWorks => [0x5010, 0x5016, 0x5017, 0x5018, 0x5014, 0x5015];

    /// <summary>Whether the tournament is one of the six that Boundless Black 2 adds (Kalos Leaders, Alola Leaders, Heroes, Rivals, Villains, Professors).</summary>
    public static bool IsExtraTournament(PWTTournament tournament) => tournament is >= PWTTournament.KalosLeaders and <= PWTTournament.Professors;

    /// <summary>The event work that counts the wins of one of the six extra tournaments.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tournament is not one of the six.</exception>
    public static int GetExtraWork(PWTTournament tournament)
    {
        if (!IsExtraTournament(tournament))
            throw new ArgumentOutOfRangeException(nameof(tournament), tournament, "Only the six tournaments of Boundless Black 2 have their wins in an event work.");
        return ExtraWorks[tournament - PWTTournament.KalosLeaders];
    }

    /// <summary>Whether the tournament exists in this save's game. The six extra ones only exist in Boundless Black 2.</summary>
    public bool Exists(PWTTournament tournament) => !IsExtraTournament(tournament) || SAV is SAV5B2W2Boundless;

    /// <summary>Whether the wins of the six extra tournaments can be read and written: a Boundless Black 2 save whose extension module is understood.</summary>
    public bool HasExtraWins => SAV is SAV5B2W2Boundless boundless && boundless.TryGetExtendedEventWork(ExtraWorks[0], out _);

    /// <summary>Wins in one of the six extra tournaments (0 when this save cannot hold them).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tournament is not one of the six.</exception>
    public ushort GetExtraWins(PWTTournament tournament)
    {
        var work = GetExtraWork(tournament);
        return SAV is SAV5B2W2Boundless boundless && boundless.TryGetExtendedEventWork(work, out var wins) ? wins : (ushort)0;
    }

    /// <summary>Sets the wins in one of the six extra tournaments. The game's counters stop at <see cref="MaxRecord"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tournament is not one of the six.</exception>
    /// <exception cref="InvalidOperationException">A value other than 0 when this save cannot hold the wins (not a Boundless Black 2 save, or no readable extension module).</exception>
    public void SetExtraWins(PWTTournament tournament, ushort wins)
    {
        var work = GetExtraWork(tournament);
        if (SAV is SAV5B2W2Boundless boundless)
            boundless.SetExtendedEventWork(work, wins);
        else if (wins != 0)
            throw new InvalidOperationException("Only a Boundless Black 2 save keeps wins for the six extra tournaments.");
    }

    /// <summary>Raises a counter to <paramref name="minimum"/> if it is lower. Returns whether it changed.</summary>
    public bool RaiseRecord(PWTRecordID id, ushort minimum)
    {
        if (GetPWTRecord(id) >= minimum)
            return false;
        SetPWTRecord(id, minimum);
        return true;
    }

    /// <summary>
    /// Opens the Champions Tournament by raising the World Leaders counter to the original games' 10 wins,
    /// which is enough for Boundless Black 2 as well. Returns whether anything changed. The desk that offers the
    /// tournament still needs <see cref="HallOfFameEntered"/>.
    /// </summary>
    public bool UnlockChampionsTournament() => RaiseRecord(PWTRecordID.World, ChampionsWinsOriginal);

    /// <summary>
    /// Raises the counters to the smallest values that open every tournament (the Champions Tournament gets the
    /// original games' 10 wins). The second desk also needs <see cref="HallOfFameEntered"/>, an event flag that this
    /// method leaves alone. Returns how many counters changed.
    /// </summary>
    public int UnlockAllTournaments()
    {
        int changed = 0;
        foreach (var id in OneWinRecords)
        {
            if (RaiseRecord(id, 1))
                changed++;
        }
        if (UnlockChampionsTournament())
            changed++;
        return changed;
    }

    // The tournaments that open once these have been won: Driftveil opens the Download, Rental and Mix tournaments,
    // Unova the other regions, all five regions the World Leaders and Type Expert tournaments, and the Rental / Mix wins the Master versions.
    private static ReadOnlySpan<PWTRecordID> OneWinRecords =>
    [
        PWTRecordID.Driftveil,
        PWTRecordID.Unova,
        PWTRecordID.Kanto,
        PWTRecordID.Johto,
        PWTRecordID.Hoenn,
        PWTRecordID.Sinnoh,
        PWTRecordID.Rental,
        PWTRecordID.Mix,
    ];

    /// <summary>Whether the "Entered Hall of Fame" event flag (<see cref="HallOfFameFlag"/>) is set.</summary>
    public bool HallOfFameEntered
    {
        get => SAV.EventWork.GetEventFlag(HallOfFameFlag);
        set => SAV.EventWork.SetEventFlag(HallOfFameFlag, value);
    }

    /// <summary>
    /// Whether the tournament is offered at the second reception desk, which waits for <see cref="HallOfFameEntered"/>.
    /// The first desk offers the Download, Driftveil, Rental and Mix tournaments and the first Driftveil match.
    /// </summary>
    public static bool UsesSecondDesk(PWTTournament tournament) => tournament switch
    {
        PWTTournament.Download or PWTTournament.Driftveil or PWTTournament.DriftveilFirst or PWTTournament.Rental or PWTTournament.Mix => false,
        _ => true,
    };

    /// <summary>Whether the player can pick the tournament at its desk: its rules are met (<see cref="IsOpen"/>) and, at the second desk, the Hall of Fame flag is set.</summary>
    public bool IsAvailable(PWTTournament tournament) => IsOpen(tournament) && (!UsesSecondDesk(tournament) || HallOfFameEntered);

    /// <summary>Whether the tournament's rules are met, going by the counters (and the Hall of Fame flag for the Unova Leaders). These are the game's own rules; the desk checks the flag on top of them, see <see cref="IsAvailable"/>.</summary>
    public bool IsOpen(PWTTournament tournament)
    {
        var driftveil = GetPWTRecord(PWTRecordID.Driftveil) != 0;
        var unova = GetPWTRecord(PWTRecordID.Unova) != 0;
        var allRegions = unova
            && GetPWTRecord(PWTRecordID.Kanto) != 0
            && GetPWTRecord(PWTRecordID.Johto) != 0
            && GetPWTRecord(PWTRecordID.Hoenn) != 0
            && GetPWTRecord(PWTRecordID.Sinnoh) != 0;

        return tournament switch
        {
            PWTTournament.Champions => GetPWTRecord(PWTRecordID.World) >= ChampionsWinsRequired,
            PWTTournament.TypeExpert => allRegions,
            PWTTournament.Download => driftveil,
            PWTTournament.Driftveil => driftveil,
            PWTTournament.UnovaLeaders => SAV.EventWork.GetEventFlag(HallOfFameFlag),
            PWTTournament.KantoLeaders or PWTTournament.JohtoLeaders or PWTTournament.HoennLeaders or PWTTournament.SinnohLeaders => unova,
            PWTTournament.WorldLeaders => allRegions,
            PWTTournament.DriftveilFirst => !driftveil,
            PWTTournament.Rental => driftveil,
            PWTTournament.RentalMaster => GetPWTRecord(PWTRecordID.Rental) != 0 && allRegions,
            PWTTournament.Mix => driftveil,
            PWTTournament.MixMaster => GetPWTRecord(PWTRecordID.Mix) != 0 && allRegions,

            // Boundless Black 2: the Kalos and Alola tournaments open like the regions, the other four like the World Leaders.
            PWTTournament.KalosLeaders or PWTTournament.AlolaLeaders => unova,
            PWTTournament.Heroes or PWTTournament.Rivals or PWTTournament.Villains or PWTTournament.Professors => allRegions,
            _ => false,
        };
    }

    /// <summary>Name of a counter: a type for the Type Expert Tournament, otherwise the tournament.</summary>
    public static string GetRecordName(PWTRecordID id) => id switch
    {
        PWTRecordID.Champion => "Champions Tournament",
        PWTRecordID.Driftveil => "Driftveil Tournament",
        PWTRecordID.Unova => "Unova Leaders Tournament",
        PWTRecordID.Kanto => "Kanto Leaders Tournament",
        PWTRecordID.Johto => "Johto Leaders Tournament",
        PWTRecordID.Hoenn => "Hoenn Leaders Tournament",
        PWTRecordID.Sinnoh => "Sinnoh Leaders Tournament",
        PWTRecordID.World => "World Leaders Tournament",
        PWTRecordID.Rental => "Rental Tournament",
        PWTRecordID.RentalMaster => "Rental Master Tournament",
        PWTRecordID.Mix => "Mix Tournament",
        PWTRecordID.MixMaster => "Mix Master Tournament",
        _ => id.ToString(),
    };

    /// <summary>Whether the counter belongs to the Type Expert Tournament (one per type) and not to a tournament of its own.</summary>
    public static bool IsTypeExpertRecord(PWTRecordID id) => id is >= PWTRecordID.Normal and <= PWTRecordID.Dark;

    /// <summary>The name the game's tournament menu uses.</summary>
    public static string GetTournamentName(PWTTournament tournament) => tournament switch
    {
        PWTTournament.Champions => "Champions",
        PWTTournament.TypeExpert => "Type Expert",
        PWTTournament.Download => "Download",
        PWTTournament.Driftveil => "Driftveil",
        PWTTournament.UnovaLeaders => "Unova Leaders",
        PWTTournament.KantoLeaders => "Kanto Leaders",
        PWTTournament.JohtoLeaders => "Johto Leaders",
        PWTTournament.HoennLeaders => "Hoenn Leaders",
        PWTTournament.SinnohLeaders => "Sinnoh Leaders",
        PWTTournament.WorldLeaders => "World Leaders",
        PWTTournament.DriftveilFirst => "Driftveil (first match)",
        PWTTournament.Rental => "Rental",
        PWTTournament.RentalMaster => "Rental Master",
        PWTTournament.Mix => "Mix",
        PWTTournament.MixMaster => "Mix Master",
        PWTTournament.KalosLeaders => "Kalos Leaders",
        PWTTournament.AlolaLeaders => "Alola Leaders",
        PWTTournament.Heroes => "Heroes",
        PWTTournament.Rivals => "Rivals",
        PWTTournament.Villains => "Villains",
        PWTTournament.Professors => "Professors",
        _ => tournament.ToString(),
    };
}
