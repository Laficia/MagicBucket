using System;
using System.Collections.Generic;

namespace SrankFlag;

internal readonly record struct MainConditionWindow(ConditionPhase Phase, string Timer, string Range);
internal readonly record struct MainConditionTimer(string Label, bool Active);

// Per-snapshot presentation. Weather and ET forecasts are shared, while each world's
// earliest usable instant still depends on its own kill or maintenance record.
internal sealed class MainConditionWindows(double now)
{
    private readonly Dictionary<long, string> clocks = new();
    private static readonly MainConditionWindow Manual = WithoutWindow(ConditionPhase.Manual);
    private static readonly MainConditionWindow Unknown = WithoutWindow(ConditionPhase.Unknown);

    internal MainConditionTimer BearTimer(string hunt, double gateOpensAt)
    {
        if (Opportunity(hunt, gateOpensAt) is not { } chance)
            return new("", false);
        bool active = now >= chance.Start;
        long seconds = (long)Math.Floor((active ? chance.Window.End : chance.Start) - now);
        if (!clocks.TryGetValue(seconds, out var clock))
            clocks.Add(seconds, clock = HuntWindowDisplay.Countdown(seconds));
        return new(clock, active);
    }

    internal MainConditionWindow Detail(string hunt, double gateOpensAt)
    {
        if (!ConditionForecast.HasSpec(hunt)) return Manual;
        if (Opportunity(hunt, gateOpensAt) is not { } chance) return Unknown;
        var (start, window) = chance;
        var time = now < start
            ? new ConditionTime(ConditionPhase.Waiting, Math.Floor(start - now))
            : new ConditionTime(ConditionPhase.Active, Math.Floor(window.End - now));
        string range = ConditionClock.RangeText(start, window.End);
        if (start > window.Start)
            range = "本服可尝试 · " + range + "\n原始条件窗 · " + ConditionClock.RangeText(window.Start, window.End);
        return new(time.Phase, ConditionClock.TimerText(time), range);
    }

    private (double Start, ConditionForecast.Window Window)? Opportunity(string hunt, double gateOpensAt)
    {
        // The display uses Unix time at UTC+8. Ignore malformed remote timestamps.
        var window = ConditionForecast.BearWindow(hunt, Math.Max(now, gateOpensAt));
        if (window is not { } valid || valid.End > 253402271999) return null;
        return (Math.Max(valid.Start, gateOpensAt), valid);
    }

    private static MainConditionWindow WithoutWindow(ConditionPhase phase) =>
        new(phase, ConditionClock.TimerText(new(phase, 0)), "");
}
