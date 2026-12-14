using System;
using System.Linq;

namespace SrankFlag;

public sealed partial class Plugin
{
    private static readonly (string Key, string Label)[] MainPatches =
    [
        ("ALL", "全部"), ("ARR", "2.0"), ("HW", "3.0"), ("SB", "4.0"),
        ("ShB", "5.0"), ("EW", "6.0"), ("DT", "7.0")
    ];

    private readonly MainFilters mainFilters = new();
    private long filterSaveDue;

    private void FiltersChanged()
    {
        // Text input can fire repeatedly. Refresh both views now, persist after typing stops.
        filterSaveDue = Environment.TickCount64 + 1200;
        InvalidateClassicMain();
        nativeHud?.ForceMainRefresh();
    }

    private MainActions BuildMainActions() => new()
    {
        OpenClassic = () => SetClassicUi(true),
        SelectRow = key => mainSelectedKey = key,
        OpenConditions = ToggleConditions,
        Search = text =>
        {
            if (text == mainFilters.Search) return;
            mainFilters.SetSearch(text);
            FiltersChanged();
        },
        ToggleOnlyOpen = () => { mainFilters.ToggleOpen(); FiltersChanged(); },
        Refresh = RefreshFromWindow,
        OpenAuto = () => autoRunOpen = !autoRunOpen,
        OpenSettings = () =>
        {
            settingsWindowOpen = !settingsWindowOpen;
            nativeHud?.ForceSettingsRefresh();
        },
        OpenHistory = () =>
        {
            historyWindowOpen = !historyWindowOpen;
            ApplyHistoryWindowNow();
        },
        OpenHidden = ToggleHiddenHunts,
        OpenSpawnAssist = ToggleSpawnAssist,
        ViewPointMap = OpenHuntDetailMap,
        OpenWatch = OpenConditionFloating,
        ToggleHuntFilter = ToggleHuntFilter,
        ToggleWatch = ToggleWatchHunt,
        StopAll = () => StopAll(),
        AllWorlds = () =>
        {
            mainFilters.SetWorlds(boardWorlds);
            FiltersChanged();
        },
        ClearWorlds = () => { mainFilters.SetWorlds([]); FiltersChanged(); },
        CurrentWorldOnly = () =>
        {
            string world = CurrentWorldName();
            if (!boardWorlds.Contains(world, StringComparer.Ordinal))
            {
                Print("当前角色不在所选大区，已保留服务器筛选。");
                return;
            }
            mainFilters.SetWorlds([world]);
            FiltersChanged();
        },
        ToggleWorld = world =>
        {
            if (!boardWorlds.Contains(world, StringComparer.Ordinal)) return;
            mainFilters.ToggleWorld(world);
            FiltersChanged();
        },
        TogglePatch = key => { mainFilters.SelectPatch(key, exclusive: false); FiltersChanged(); },
        SelectPatch = key => { mainFilters.SelectPatch(key, exclusive: true); FiltersChanged(); },
        SelectDc = SelectDc,
        Primary = MainPrimary,
        FlagPoint = MainFlagPoint,
        FlagAetheryte = FlagAetheryte,
        Expand = key =>
        {
            mainExpandedKey = key ?? "";
            nativeHud?.ForceMainRefresh();
        },
        Closed = () => QueueNativeWindowClose(() => mainWindowOpen = false)
    };

    private string BoardStatus()
    {
        if (boardCenters.Length == 0) return dataError;
        if (boardCenters.Length == 1) return boardCenters[0].RefreshStatus;
        int loading = boardCenters.Count(dc => dc.Fetching);
        if (loading > 0) return $"主站同步中 · 剩余 {loading} 区";
        var pending = boardCenters.Where(dc => dc.RefreshIncomplete).Select(dc => dc.dc).ToArray();
        return pending.Length == 0 ? $"主站已同步 {boardCenters.Length} 区" : "部分计时待确认 · " + string.Join("、", pending);
    }

    private MainSnapshot BuildMainSnapshot()
    {
        var data = srankData?.data;
        var result = new MainSnapshot
        {
            SelectedKey = mainSelectedKey,
            ExpandedKey = mainExpandedKey,
            Ready = data != null,
            Search = mainFilters.Search,
            OnlyOpen = mainFilters.OnlyOpen,
            Fetching = boardCenters.Any(dc => dc.Fetching),
            HiddenCount = Visibility.Hidden.Count,
            Status = BoardStatus(),
            DcSelected = boardFilterKey
        };
        result.Dcs.AddRange(availableDcs);
        result.SelectedDcs.UnionWith(selectedDcs);
        foreach (var (key, label) in MainPatches)
        {
            result.PatchKeys.Add(key);
            result.PatchLabels.Add(label);
            result.PatchOn.Add(mainFilters.PatchChecked(key));
        }
        if (data == null) return result;
        foreach (string world in boardWorlds)
        {
            result.Worlds.Add(world);
            result.WorldOn.Add(mainFilters.IncludesWorld(world));
        }

        result.WorldMenuLabel = $"服务器 {mainFilters.WorldCount}/{boardWorlds.Length}";
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var conditions = new MainConditionWindows(now);
        foreach (var center in boardCenters)
        foreach (var hunt in center.hunts)
        {
            bool visible = !Visibility.IsHidden(hunt.en);
            if (center == data) result.HuntFilters.Add(new(hunt.en, hunt.cn, visible));
            if (!visible || !mainFilters.Matches(hunt.patch, hunt.cn, hunt.en, hunt.map)) continue;

            foreach (var death in hunt.worlds)
            {
                // A maintenance restart can supply the anchor even without a recorded kill.
                if (!mainFilters.IncludesWorld(death.world)) continue;
                var gate = CalcState(hunt, death, now);
                if (!HuntWindowDisplay.Includes(gate.State, result.OnlyOpen)) continue;

                string world = death.world;
                var timer = conditions.BearTimer(hunt.en, gate.OpensAt);
                var row = new MainHuntRow
                {
                    Key = hunt.en + "\u0001" + world,
                    En = hunt.en,
                    World = world,
                    Cn = hunt.cn,
                    Map = hunt.map,
                    State = gate.State,
                    Pct = $"{Math.Round(gate.Pct)}%",
                    PctValue = gate.Pct,
                    EtaSeconds = gate.Eta,
                    Clock = gate.State == "cd" ? HuntWindowDisplay.Countdown(gate.Eta) : "00:00",
                    ConditionWindowLabel = timer.Label,
                    ConditionWindowActive = timer.Active,
                    Triggered = IsTriggered(hunt.en, world)
                };
                if (row.Key == mainExpandedKey)
                    FillMainDetail(row, hunt, conditions.Detail(hunt.en, gate.OpensAt));
                result.Hunts.Add(row);
            }
        }
        result.Hunts.Sort(MainHuntRow.CompareDefault);
        result.Counts = $"{mainFilters.WorldCount}服 · {(result.OnlyOpen ? "已开闸" : "未开闸")}{result.Hunts.Count}条";
        return result;
    }

    private void FillMainDetail(MainHuntRow row, HuntData hunt, MainConditionWindow condition)
    {
        row.Expanded = true;
        row.ConditionPhase = condition.Phase;
        row.Condition = condition.Timer;
        row.ConditionRange = condition.Range;
        row.HasPointMap = srankData?.points.ContainsKey(hunt.en) == true || liveMaps.ContainsKey(hunt.en);
        row.Watched = IsWatchingHunt(hunt.en, row.World);
        row.HasSpecial = HuntPreps.ContainsKey(hunt.cn);
        var points = GreensFor(hunt, row.World, out var scope, out string source, request: true);
        if (points.Count > 0)
        {
            string line = scope is { Instance: > 0 } ? $" · {scope.Value.Instance}线" : "";
            row.PointsHint = $"可踩绿点 {points.Count} 个 · {source}{line}";
        }
        else if (NoPointHunts.Contains(hunt.cn))
            row.PointsHint = "触发与点位无关 · 到大水晶等刷新";
        else if (PointHunts.Contains(hunt.cn) && hunt.cn != "顾尼图")
            row.PointsHint = source.Length == 0 ? "暂无限定排点" : $"{source} · 当前无可踩点";

        if (hunt.cn == "顾尼图")
        {
            row.Points = [new() { Label = "▶ 黑风海触发", Special = true }];
            return;
        }
        int count = Math.Min(14, points.Count);
        var buttons = new MainPointRow[count + 1];
        for (int i = 0; i < count; i++)
        {
            var point = points[i];
            buttons[i] = new()
            {
                Label = $"({point.X:0.0}, {point.Y:0.0})",
                X = point.X, Y = point.Y, Instance = scope?.Instance ?? 0
            };
        }
        buttons[count] = new() { Label = "⬡ 大水晶 · " + hunt.map, Aetheryte = true };
        row.Points = buttons;
    }
}
