using System;
using System.Collections.Generic;
using System.Linq;

namespace SrankFlag;

internal enum CounterEventKind { Kill, Gather, Discard, CraftHq, Manual }

internal readonly record struct CounterScope(string World, uint Territory, int Instance)
{
    internal bool Valid => !string.IsNullOrWhiteSpace(World) && Territory != 0 && Instance is >= 0 and <= 9;
}

internal static class CounterItemLog
{
    internal static TriggerCounterRule? Match(uint territory, uint messageId, int encodedItem, int quantity)
    {
        if (encodedItem <= 0 || encodedItem >= 2_000_000) return null;
        bool highQuality = encodedItem >= 1_000_000;
        uint itemId = (uint)(highQuality ? encodedItem - 1_000_000 : encodedItem);
        return messageId switch
        {
            720 => CounterRules.Match(territory, CounterEventKind.Discard, itemId, quantity),
            1049 or 1050 => CounterRules.Match(territory, CounterEventKind.Gather, itemId, quantity),
            1157 when highQuality => CounterRules.Match(territory, CounterEventKind.CraftHq, itemId, quantity),
            _ => null
        };
    }
}

internal sealed record TriggerCounterRule(string Key, string HuntEn, string Label, uint Territory, int Goal,
    CounterEventKind Kind, uint Subject = 0, int StackSize = 0);

internal static class CounterRules
{
    internal static IReadOnlyList<TriggerCounterRule> All { get; } = Array.AsReadOnly<TriggerCounterRule>(
    [
        new("earth", "Minhocao", "土元精", 147, 100, CounterEventKind.Kill, 113),
        new("chimera", "Leucrotta", "亚拉戈奇美拉", 402, 50, CounterEventKind.Kill, 3540),
        new("hydra", "Leucrotta", "小海德拉", 402, 50, CounterEventKind.Kill, 3580),
        new("vouivre", "Leucrotta", "美拉西迪亚薇薇尔飞龙", 402, 50, CounterEventKind.Kill, 3556),
        new("flower", "Gandarewa", "星极花", 400, 50, CounterEventKind.Gather, 12634),
        new("ore", "Gandarewa", "皇金矿", 400, 50, CounterEventKind.Gather, 12536),
        new("eggs-fate", "Senmurv", "连续完成龙卵引起的战争", 398, 5, CounterEventKind.Manual),
        new("clionid", "Okina", "无壳观梦螺", 613, 100, CounterEventKind.Kill, 5751),
        new("yumemi", "Okina", "观梦螺", 613, 100, CounterEventKind.Kill, 5750),
        new("leshy", "Udumbara", "莱西", 612, 100, CounterEventKind.Kill, 5671),
        new("diakka", "Udumbara", "狄亚卡", 612, 100, CounterEventKind.Kill, 5685),
        new("trash", "Salt and Light", "舍弃任意物品", 621, 50, CounterEventKind.Discard),
        new("doll", "Ixtab", "破裂的隆卡人偶", 817, 100, CounterEventKind.Kill, 8598),
        new("weed", "Ixtab", "破裂的隆卡石蒺藜", 817, 100, CounterEventKind.Kill, 8599),
        new("vessel", "Ixtab", "破裂的隆卡器皿", 817, 100, CounterEventKind.Kill, 8789),
        new("cotton", "Forgiven Pedantry", "矮人棉", 814, 50, CounterEventKind.Gather, 27759),
        new("rail", "Tyger", "舍弃秧鸡胸脯肉", 813, 1, CounterEventKind.Discard, 27850),
        new("thinker", "Ruminator", "思考之物", 959, 100, CounterEventKind.Kill, 10463),
        new("wanderer", "Ruminator", "彷徨之物", 959, 100, CounterEventKind.Kill, 10461),
        new("weeper", "Ruminator", "叹息之物", 959, 100, CounterEventKind.Kill, 10462),
        new("flowering", "Sphatika", "阿输陀花", 957, 100, CounterEventKind.Kill, 10701),
        new("pisaca", "Sphatika", "毕舍遮", 957, 100, CounterEventKind.Kill, 10697),
        new("vajra", "Sphatika", "金刚尾", 957, 100, CounterEventKind.Kill, 10698),
        new("bird-eggs", "Ophioneus", "一次舍弃5枚厄尔庇斯之鸟蛋", 961, 1, CounterEventKind.Discard, 36256, 5),
        new("fishmeal", "Neyoozoteel", "一次舍弃50份鱼粉", 1189, 1, CounterEventKind.Discard, 7767, 50),
        new("flame-fate", "Sansheya", "连续完成恶魔的火种——饮火魔", 1190, 3, CounterEventKind.Manual),
        new("steak", "Atticus the Primogenitor", "制作 HQ 犎牛牛排", 1191, 1, CounterEventKind.CraftHq, 44091),
    ]);
    internal static readonly IReadOnlyDictionary<string, TriggerCounterRule> ByKey = All.ToDictionary(rule => rule.Key, StringComparer.Ordinal);

    internal static TriggerCounterRule? Match(uint territory, CounterEventKind kind, uint subject, int quantity)
    {
        if (kind == CounterEventKind.Manual || subject == 0 || quantity <= 0) return null;
        foreach (var rule in All)
            if (rule.Territory == territory && rule.Kind == kind && (rule.Subject == 0 || rule.Subject == subject)
                && (rule.StackSize == 0 || rule.StackSize == quantity)) return rule;
        return null;
    }
}
