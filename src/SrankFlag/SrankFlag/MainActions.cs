using System;

namespace SrankFlag;

internal sealed class MainActions
{
    internal required Action<string> Search { get; init; }
    internal required Action ToggleOnlyOpen { get; init; }
    internal required Action Refresh { get; init; }
    internal required Action OpenAuto { get; init; }
    internal required Action StopAll { get; init; }
    internal required Action AllWorlds { get; init; }
    internal required Action ClearWorlds { get; init; }
    internal required Action CurrentWorldOnly { get; init; }
    internal required Action<string> ToggleWorld { get; init; }
    internal required Action<string> TogglePatch { get; init; }
    internal required Action<string> SelectDc { get; init; }
    internal required Action<string> SelectPatch { get; init; }
    internal required Action OpenSettings { get; init; }
    internal required Action OpenHistory { get; init; }
    internal required Action OpenConditions { get; init; }
    internal required Action OpenWatch { get; init; }
    internal required Action OpenHidden { get; init; }
    internal required Action OpenSpawnAssist { get; init; }
    internal required Action OpenClassic { get; init; }
    internal required Action<string> SelectRow { get; init; }
    internal required Action<string, string> ViewPointMap { get; init; }
    internal required Action<string> ToggleHuntFilter { get; init; }
    internal required Action<string, string> ToggleWatch { get; init; }
    internal required Action<string, string> Primary { get; init; }
    internal required Action<string, string, uint, float, float> FlagPoint { get; init; }
    internal required Action<string, string> FlagAetheryte { get; init; }
    internal required Action<string> Expand { get; init; }
    internal required Action Closed { get; init; }
}
