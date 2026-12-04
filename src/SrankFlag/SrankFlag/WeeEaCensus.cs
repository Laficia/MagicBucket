using System;
using System.Collections.Generic;
using System.Numerics;

namespace SrankFlag;

internal sealed class WeeEaCensus(Vector3 playerPosition, bool includeOwners)
{
    internal const uint Territory = 960;
    internal const uint CompanionId = 423;

    internal int WeeEaCount { get; private set; }
    internal int OtherCount { get; private set; }
    private readonly HashSet<uint>? ownerIds = includeOwners ? [] : null;

    internal void Observe(Vector3 position, uint baseId, string? fallbackName, uint ownerId)
    {
        float x = position.X - playerPosition.X, z = position.Z - playerPosition.Z;
        if (!(x * x + z * z <= 100)) return;

        if (baseId == CompanionId || (baseId == 0 && fallbackName == "小异亚"))
        {
            WeeEaCount++;
            if (ownerId is not (0 or 0xE0000000)) ownerIds?.Add(ownerId);
        }
        else OtherCount++;
    }

    internal List<string> KnownOwners(Func<uint, string?> resolve)
    {
        List<string> names = [];
        if (ownerIds != null)
            foreach (var id in ownerIds)
                if (resolve(id) is { Length: > 0 } name) names.Add(name);
        return names;
    }
}
