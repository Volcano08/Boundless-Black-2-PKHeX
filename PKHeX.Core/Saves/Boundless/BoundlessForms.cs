using System;
using System.Collections.Generic;
using static PKHeX.Core.Species;

namespace PKHeX.Core;

/// <summary>
/// Form handling for the "Boundless Black 2" ROM hack.
/// </summary>
/// <remarks>
/// The hack numbers most forms exactly like the official games (Alolan/Galarian/Hisuian/Paldean forms, Mega Evolutions, Primal Reversion, ...),
/// so PKHeX's names for the newest games (<see cref="EntityContext.Gen9a"/>) apply.
/// Differences, found by comparing the ROM's personal data with the official tables:
/// <list type="bullet">
/// <item>Gigantamax is not a flag but an extra form with its own stats (+100 base stat total) - see <see cref="GigantamaxForms"/>.</item>
/// <item>A few species list their forms in another order (Slowbro, Greninja, Zygarde, Magearna, Minior, Pikachu).</item>
/// <item>Forms that only exist as battle visuals or in other regions' data (Alcremie decorations, Minior's seven meteor colors, ...) are collapsed.</item>
/// </list>
/// </remarks>
public static class BoundlessForms
{
    /// <summary> Gigantamax forms of the hack: species and the form index it uses for them. </summary>
    private static readonly (ushort Species, byte Form)[] GigantamaxForms =
    [
        ((ushort)Venusaur, 2), ((ushort)Charizard, 3), ((ushort)Blastoise, 2), ((ushort)Butterfree, 1),
        ((ushort)Pikachu, 15), ((ushort)Meowth, 3), ((ushort)Machamp, 1), ((ushort)Gengar, 2),
        ((ushort)Kingler, 1), ((ushort)Lapras, 1), ((ushort)Eevee, 1), ((ushort)Snorlax, 1),
        ((ushort)Garbodor, 1), ((ushort)Melmetal, 1), ((ushort)Rillaboom, 1), ((ushort)Cinderace, 1),
        ((ushort)Inteleon, 1), ((ushort)Corviknight, 1), ((ushort)Orbeetle, 1), ((ushort)Drednaw, 1),
        ((ushort)Coalossal, 1), ((ushort)Sandaconda, 1), ((ushort)Toxtricity, 2), ((ushort)Centiskorch, 1),
        ((ushort)Hatterene, 1), ((ushort)Grimmsnarl, 1), ((ushort)Alcremie, 1), ((ushort)Copperajah, 1),
        ((ushort)Duraludon, 1), ((ushort)Urshifu, 2), ((ushort)Urshifu, 3),
    ];

    /// <summary> Hack form index → form index in PKHeX (<see cref="EntityContext.Gen9a"/>) for species that order their forms differently. </summary>
    private static readonly (ushort Species, byte HackForm, byte Form)[] Reordered =
    [
        ((ushort)Slowbro, 1, 2),   // hack: Normal, Galar, Mega      PKHeX: Normal, Mega, Galar
        ((ushort)Slowbro, 2, 1),
        ((ushort)Greninja, 1, 3),  // hack: Normal, Mega, Ash, Active   PKHeX: Normal, Ash, Active, Mega
        ((ushort)Greninja, 2, 1),
        ((ushort)Greninja, 3, 2),
        ((ushort)Zygarde, 2, 3),   // hack: 50%, 10%, 50%-C, 10%-C, Complete, Mega   PKHeX: 50%, 10%, 10%-C, 50%-C, Complete, Mega
        ((ushort)Zygarde, 3, 2),
        ((ushort)Magearna, 1, 2),  // hack: Normal, Mega (no Original Color form)
        ((ushort)Minior, 1, 7),    // hack: Meteor, then the seven Core colors   PKHeX: seven Meteor colors, then the seven Core colors
        ((ushort)Minior, 2, 8),
        ((ushort)Minior, 3, 9),
        ((ushort)Minior, 4, 10),
        ((ushort)Minior, 5, 11),
        ((ushort)Minior, 6, 12),
        ((ushort)Minior, 7, 13),
    ];

    private const string GigantamaxName = "Gigantamax";

    /// <summary> Checks if the form is one of the hack's Gigantamax forms. </summary>
    public static bool IsGigantamax(ushort species, byte form)
    {
        foreach (var (s, f) in GigantamaxForms)
        {
            if (s == species && f == form)
                return true;
        }
        return false;
    }

    /// <summary> Gets the form index PKHeX uses (in its newest game context) for the hack's form. Gigantamax forms have no equivalent. </summary>
    public static byte GetOfficialForm(ushort species, byte form)
    {
        foreach (var (s, hack, official) in Reordered)
        {
            if (s == species && hack == form)
                return official;
        }
        return form;
    }

    /// <summary> How a form is drawn. </summary>
    public readonly record struct SpriteForm(byte Form, bool Gigantamax, bool Cosplay);

    /// <summary> Gets the form (as numbered by PKHeX's sprite resources) to draw for a hack form. </summary>
    public static SpriteForm GetSpriteForm(ushort species, byte form)
    {
        if (IsGigantamax(species, form))
            return new SpriteForm(species == (ushort)Urshifu && form == 3 ? (byte)1 : (byte)0, true, false);

        if (species == (ushort)Pikachu)
        {
            return form switch
            {
                1 => new SpriteForm(6, false, true), // Cosplay
                >= 2 and <= 6 => new SpriteForm((byte)(form - 1), false, true), // Rock Star, Belle, Pop Star, Ph.D., Libre
                >= 7 and <= 13 => new SpriteForm((byte)(form - 6), false, false), // Original ... Partner caps
                14 => new SpriteForm(9, false, false), // World cap
                _ => new SpriteForm(0, false, false),
            };
        }
        return new SpriteForm(GetOfficialForm(species, form), false, false);
    }

    /// <summary>
    /// Gets the names of the forms a species has in the hack, indexed by the form value stored in the Pokémon.
    /// </summary>
    public static string[] GetFormList(ushort species, IReadOnlyList<string> types, IReadOnlyList<string> forms, IReadOnlyList<string> genders)
    {
        var official = FormConverter.GetFormList(species, types, forms, genders, EntityContext.Gen9a);
        int count = BoundlessB2.Personal[species].FormCount;
        if (count <= 1)
        {
            // Same as the official games: these store a form even though the personal data lists a single one.
            return species is (ushort)Unown or (ushort)Mothim or (ushort)Scatterbug or (ushort)Spewpa
                ? official
                : [string.Empty];
        }

        var gen7 = FormConverter.GetFormList(species, types, forms, genders, EntityContext.Gen7);
        var result = new string[count];
        for (byte f = 0; f < result.Length; f++)
            result[f] = GetFormName(species, f, types, forms, genders, official, gen7);
        return result;
    }

    private static string GetFormName(ushort species, byte form, IReadOnlyList<string> types, IReadOnlyList<string> forms, IReadOnlyList<string> genders, string[] official, string[] gen7)
    {
        if (IsGigantamax(species, form))
        {
            var name = forms.Count > 1069 && forms[1069].Length != 0 ? forms[1069] : GigantamaxName;
            if (species == (ushort)Urshifu)
                return $"{name} ({official[form - 2]})";
            return name;
        }

        if (species == (ushort)Pikachu)
            return GetPikachuName(form, types, forms);
        if (species == (ushort)Minior && form == 0)
            return "Meteor";
        if (species == (ushort)Magearna && form == 1) // the hack has no Original Color form, so the official "Normal-Mega" label is just "Mega"
            return FormConverter.GetFormList((ushort)Venusaur, types, forms, genders, EntityContext.Gen9a)[1];

        var index = GetOfficialForm(species, form);
        if (index < official.Length && official[index].Length != 0)
            return official[index];
        if (index < gen7.Length && gen7[index].Length != 0)
            return gen7[index];
        return form == 0 ? types[0] : $"Form {form}";
    }

    private static string GetPikachuName(byte form, IReadOnlyList<string> types, IReadOnlyList<string> forms) => form switch
    {
        0 => types[0],
        1 => forms[734], // Cosplay
        2 => forms[729], // Rock Star
        3 => forms[730], // Belle
        4 => forms[731], // Pop Star
        5 => forms[732], // Ph.D.
        6 => forms[733], // Libre
        7 => forms[813], // Original Cap
        8 => forms[814], // Hoenn Cap
        9 => forms[815], // Sinnoh Cap
        10 => forms[816], // Unova Cap
        11 => forms[817], // Kalos Cap
        12 => forms[818], // Alola Cap
        13 => forms[1063], // Partner Cap
        14 => forms[1085], // World Cap
        _ => $"Form {form}",
    };
}
