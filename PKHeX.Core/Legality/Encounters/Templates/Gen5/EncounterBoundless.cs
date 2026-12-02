using System;

namespace PKHeX.Core;

/// <summary>
/// Stand-in encounter for a Pokémon from the <see cref="BoundlessB2">Boundless Black 2</see> ROM hack.
/// </summary>
/// <remarks>
/// The hack replaces the wild, static and gift encounters of Black 2 / White 2 with its own (and adds most Pokémon released after Generation 5),
/// so PKHeX's encounter tables cannot be used to look up where a Pokémon came from.
/// This template matches any Pokémon of such a save, and mirrors what the Pokémon itself says about its origin.
/// </remarks>
public sealed record EncounterBoundless : IEncounterable
{
    public ushort Species { get; }
    public byte Form { get; }
    public byte LevelMin { get; }
    public byte LevelMax { get; }
    public bool IsEgg { get; }
    public byte Generation => 5;
    public EntityContext Context => EntityContext.Gen5;
    public GameVersion Version { get; }
    public bool IsShiny => false;
    public Shiny Shiny => Shiny.Random;

    public string Name => "Boundless Black 2 Encounter";
    public string LongName => "Boundless Black 2 Encounter (not verified against the hack's encounter data)";
    public ushort Location { get; }
    public ushort EggLocation { get; }
    public AbilityPermission Ability => AbilityPermission.Any12H;
    public Ball FixedBall => Ball.None;

    public EncounterBoundless(PKM pk)
    {
        Species = pk.Species;
        Form = pk.Form;
        LevelMin = pk.MetLevel;
        LevelMax = pk.CurrentLevel;
        IsEgg = pk.WasEgg;
        Version = pk.Version;
        Location = pk.MetLocation;
        EggLocation = pk.EggLocation;
    }

    public PKM ConvertToPKM(ITrainerInfo tr) => ConvertToPKM(tr, EncounterCriteria.Unrestricted);
    public PKM ConvertToPKM(ITrainerInfo tr, EncounterCriteria criteria) => throw new ArgumentException($"Cannot convert an {nameof(EncounterBoundless)} to PKM.");
}
