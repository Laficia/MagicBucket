using System;
using System.Threading.Tasks;

namespace SrankFlag;

internal static class BearRefreshPolicy
{
    internal static bool UsesMainSite(string dc) => dc is "豆豆柴" or "莫古力" or "猫小胖" or "陆行鸟";

    internal static bool CanPoll(string dc, Task? request, TimeSpan elapsed, TimeSpan interval) =>
        UsesMainSite(dc) && request is not { IsCompleted: false } && elapsed >= interval;

    internal static bool CanStart(string dc, bool manual, TimeSpan sinceLastFetch) =>
        UsesMainSite(dc) && sinceLastFetch >= TimeSpan.FromSeconds(manual ? 10 : 60);
}
