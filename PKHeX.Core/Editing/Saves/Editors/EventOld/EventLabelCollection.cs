using System.Collections.Generic;

namespace PKHeX.Core;

public sealed class EventLabelCollection
{
    public readonly IReadOnlyList<NamedEventWork> Work;
    public readonly IReadOnlyList<NamedEventValue> Flag;

    public EventLabelCollection(string game, int maxFlag = int.MaxValue, int maxValue = int.MaxValue)
    {
        var f = GameLanguage.GetStrings(game, GameInfo.CurrentLanguage, "flags");
        var c = GameLanguage.GetStrings(game, GameInfo.CurrentLanguage, "const");
        // The Boundless Black 2 labels also name the extended flags (0x3000-0x3FFF), which a save only has when its extension module is readable.
        Flag = EventLabelParsing.GetFlags(f, maxFlag, skipOutOfRange: game == "boundless");
        Work = EventLabelParsing.GetWork(c, maxValue);
    }
}
