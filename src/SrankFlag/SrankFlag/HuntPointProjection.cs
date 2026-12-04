using System;
using System.Numerics;

namespace SrankFlag;

internal static class HuntPointProjection
{
    internal static string? TexturePath(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : $"ui/map/{key}/{key.Replace("/", "")}_m.tex";

    internal static bool TryProject(float mapX, float mapY, uint sizeFactor, out Vector2 uv)
    {
        // Match the flag-to-texture projection used by RankSSpawnHelper's hunt map.
        uv = (new Vector2(mapX, mapY) - Vector2.One) * (sizeFactor * 0.01f / 40.85f);
        return sizeFactor > 0 && uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1;
    }

    internal static (Vector2 Position, Vector2 Size) Fit(Vector2 available, Vector2 texture)
    {
        if (available.X <= 0 || available.Y <= 0 || texture.X <= 0 || texture.Y <= 0) return default;
        var size = texture * MathF.Min(available.X / texture.X, available.Y / texture.Y);
        return ((available - size) / 2, size);
    }
}
