using System;

namespace SrankFlag;

internal static class HuntWindowDisplay
{
    internal static bool Includes(string state, bool open) => open ? state is "open" or "over" : state == "cd";

    internal static double OpenAt(double lastDeath, double cdHours) =>
        lastDeath + (cdHours > 0 ? cdHours : 84) * 3600;

    internal static (string State,double Eta,double Pct) Calculate(double lastDeath,double now,double cdH=0,double winH=0)
    {
        if(!double.IsFinite(lastDeath)||lastDeath<=0||!double.IsFinite(now))return ("unknown",0,0);
        double window=winH>=0?winH:48;
        double opens=OpenAt(lastDeath,cdH),ends=opens+window*3600;
        return CalculateWindow(opens, ends, now);
    }

    internal static (string State, double Eta, double Pct) CalculateWindow(double opens, double ends, double now)
    {
        if (!double.IsFinite(opens) || !double.IsFinite(ends) || !double.IsFinite(now) || opens <= 0 || ends < opens)
            return ("unknown", 0, 0);
        if(now<opens)return ("cd",opens-now,0);
        // Reaching the maximum respawn time does not close the gate. It stays
        // available at 100% until a new kill/maintenance record starts cooldown.
        return ("open",Math.Max(0,ends-now),ends>opens?Math.Clamp((now-opens)/(ends-opens)*100,0,100):100);
    }

    internal static string Countdown(double seconds)
    {
        if (!double.IsFinite(seconds)) return "时间未知";
        long total = (long)Math.Ceiling(Math.Max(0, seconds));
        return $"{total / 3600:00}:{total / 60 % 60:00}:{total % 60:00}";
    }
}
