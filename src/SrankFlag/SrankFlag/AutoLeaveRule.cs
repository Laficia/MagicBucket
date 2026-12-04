namespace SrankFlag;

internal static class AutoLeaveRule
{
    internal const uint Territory = 1045;

    internal static bool Allows(uint territory, uint duty, uint job, int members, bool unrestricted, bool bound, bool zoning) =>
        territory == Territory && duty == 56 && job == 36 && members == 0 && unrestricted && bound && !zoning;
}
