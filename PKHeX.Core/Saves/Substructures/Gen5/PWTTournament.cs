namespace PKHeX.Core;

/// <summary>
/// The tournaments of the Pokémon World Tournament, numbered the way the game's scripts and menus number them.
/// </summary>
public enum PWTTournament : byte
{
    Champions = 1,
    TypeExpert = 2,
    Download = 3,
    Driftveil = 4,
    UnovaLeaders = 5,
    KantoLeaders = 6,
    JohtoLeaders = 7,
    HoennLeaders = 8,
    SinnohLeaders = 9,
    WorldLeaders = 10,

    /// <summary>The first Driftveil Tournament, the one the game introduces the building with. It is only open until the first win.</summary>
    DriftveilFirst = 11,
    Rental = 12,
    RentalMaster = 13,
    Mix = 14,
    MixMaster = 15,

    // Added by Boundless Black 2.
    KalosLeaders = 16,
    AlolaLeaders = 17,
    Heroes = 18,
    Rivals = 19,
    Villains = 20,
    Professors = 21,
}
