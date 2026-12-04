using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin
{
    private readonly Dictionary<(uint Name, uint Base), (string Rank, string Name)> assistZoneMarks = [];
    private readonly Dictionary<(uint World, uint Zone, uint Instance, uint Name), uint> assistReportedEntities = [];
    private IDtrBarEntry? assistInstanceEntry;
    private (uint World, uint Zone, uint Instance) assistScanLocation;
    private uint assistCatalogZone, assistDisplayedInstance;
    private long assistNextPoll;
    private int assistObjectSlot;

    private void InitSpawnAssistAlerts(IDtrBar dtrBar)
    {
        assistInstanceEntry = dtrBar.Get("魔法水桶 · 当前分线");
        assistInstanceEntry.Shown = false;
    }

    private void DisposeSpawnAssistAlerts()
    {
        assistInstanceEntry?.Remove();
        assistInstanceEntry = null;
        assistZoneMarks.Clear();
        assistReportedEntities.Clear();
    }

    private void SetAssistInstance(uint instance)
    {
        if (assistDisplayedInstance == instance || assistInstanceEntry == null) return;
        assistDisplayedInstance = instance;
        if (instance > 0) assistInstanceEntry.Text = $"分线 {instance}";
        assistInstanceEntry.Shown = instance > 0;
    }

    private void LoadAssistZoneMarks(uint zone)
    {
        assistZoneMarks.Clear();
        var territory = dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone);
        if (territory is { } row && row.NotoriousMonsterTerritory.RowId != 0 &&
            row.NotoriousMonsterTerritory.ValueNullable is { } catalog)
        {
            int slot = 0;
            foreach (var link in catalog.NotoriousMonsters)
            {
                int current = slot++;
                if (link.RowId == 0 || link.ValueNullable is not { Rank: 3 } mark) continue;
                uint name = mark.BNpcName.RowId, baseId = mark.BNpcBase.RowId;
                bool special = name is 8915 or 10615 or 13406;
                if (name == 0 || baseId == 0 || (!special && current >= 5)) continue;
                var label = mark.BNpcName.ValueNullable?.Singular.ToString();
                if (!string.IsNullOrWhiteSpace(label)) assistZoneMarks[(name, baseId)] = (special ? "SS" : "S", label);
            }
        }
        assistCatalogZone = zone;
    }

    private void TickSpawnAssistAlerts(bool notifyNearby, bool showInstance)
    {
        long now = Environment.TickCount64;
        if (now < assistNextPoll) return;
        assistNextPoll = now + 250;
        if (!clientState.IsLoggedIn || (!notifyNearby && !showInstance) || IsZoning())
        {
            SetAssistInstance(0);
            assistScanLocation = default;
            if (!clientState.IsLoggedIn) assistReportedEntities.Clear();
            return;
        }
        var player = objectTable.LocalPlayer;
        if (player == null) { SetAssistInstance(0); assistScanLocation = default; return; }
        uint instance = clientState.Instance;
        SetAssistInstance(showInstance ? instance : 0);
        if (!notifyNearby) { assistScanLocation = default; return; }
        uint world = player.CurrentWorld.RowId, zone = clientState.TerritoryType;
        if (world == 0 || zone == 0) return;
        if (assistScanLocation != (world, zone, instance))
        {
            assistScanLocation = (world, zone, instance);
            assistObjectSlot = 0;
            assistNextPoll = now + 1000;
            return;
        }
        if (assistCatalogZone != zone)
        {
            try { LoadAssistZoneMarks(zone); }
            catch (Exception error)
            {
                assistZoneMarks.Clear();
                assistCatalogZone = zone;
                log.Warning(error, $"[魔法水桶] 无法读取地图 {zone} 的本地狩猎表");
            }
        }
        if (assistZoneMarks.Count == 0) return;
        int end = Math.Min(objectTable.Length, assistObjectSlot + 48);
        for (; assistObjectSlot < end; assistObjectSlot++)
        {
            if (objectTable[assistObjectSlot] is not IBattleNpc npc
                || !assistZoneMarks.TryGetValue((npc.NameId, npc.BaseId), out var mark)
                || npc.EntityId is 0 or 0xE0000000 || npc.IsDead || npc.CurrentHp == 0) continue;
            var key = (world, zone, instance, npc.NameId);
            if (assistReportedEntities.TryGetValue(key, out var previous) && previous == npc.EntityId) continue;
            assistReportedEntities[key] = npc.EntityId;
            string line = instance == 0 ? "" : $" · {instance}线";
            Print($"附近发现 {mark.Rank} 怪：{mark.Name}（{CurrentWorldName()}{line}）");
        }
        if (assistObjectSlot >= objectTable.Length) assistObjectSlot = 0;
    }
}
