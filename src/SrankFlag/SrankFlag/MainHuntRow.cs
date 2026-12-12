using System;
using System.Collections.Generic;

namespace SrankFlag;

internal sealed class MainHuntRow
{
    internal string Key = "";
    internal string En = "";
    internal string World = "";
    internal string Cn = "";
    internal string Map = "";
    internal double PctValue;
    internal double EtaSeconds;
    internal string State = "";
    internal string Pct = "";
    internal string Clock = "";
    internal string ConditionWindowLabel = "";
    internal bool ConditionWindowActive;
    internal bool Triggered;

    // Detail data is only populated for the expanded server/hunt pair.
    internal bool Expanded;
    internal bool Watched;
    internal bool HasSpecial;
    internal bool HasPointMap;
    internal string Condition = "";
    internal string ConditionRange = "";
    internal ConditionPhase ConditionPhase;
    internal string PointsHint = "";
    internal IReadOnlyList<MainPointRow> Points = [];

    internal static int CompareDefault(MainHuntRow left, MainHuntRow right)
    {
        // Open and closed rows are mutually exclusive. Legacy "over" follows "open".
        int comparison = (left.State == "over").CompareTo(right.State == "over");
        if (comparison == 0) comparison = left.EtaSeconds.CompareTo(right.EtaSeconds);
        if (comparison == 0) comparison = string.CompareOrdinal(left.Cn, right.Cn);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.World, right.World);
    }
}
