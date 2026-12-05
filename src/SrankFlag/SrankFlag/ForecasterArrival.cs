namespace SrankFlag;

internal static class ForecasterArrival
{
    internal const string Hunt = "天气预报机器人";
    internal const float Radius = 5f;
    private const float LandingHeightTolerance = 2f;

    // Map flags contain X/Z only. Passing directly above one must not stop the descent.
    internal static bool CanDismount(float horizontalDistance, bool airborne, float? heightFromLanding) =>
        horizontalDistance is >= 0f and <= Radius &&
        (!airborne || heightFromLanding is >= -LandingHeightTolerance and <= LandingHeightTolerance);
}
