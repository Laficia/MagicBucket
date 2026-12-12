using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;
using TextNode = SrankFlag.ThemedTextNode;

namespace SrankFlag;

internal sealed class SettingsWindow(SettingsActions actions) : ResponsiveAddon
{
    private static readonly Vector4 MutedText = new(.52f, .56f, .62f, 1);
    private static readonly (string Key, string Label, Func<SettingsSnapshot, bool> Read)[] Options =
    [
        ("main", "显示主窗口", s => s.ShowMain),
        ("auto", "显示自动前往窗口", s => s.ShowAuto),
        ("hud", "显示触发悬浮窗", s => s.ShowHud),
        ("conditions", "显示条件订阅窗口", s => s.ShowConditions),
        ("summon", "自动召唤随从", s => s.AutoSummon),
        ("leave", "独身自动退本", s => s.AutoLeave),
        ("return", "倒地自动确认返回", s => s.ConfirmReturn)
    ];

    internal bool SuppressClosed;

    private readonly List<NativeCheckOption> rows = new(Options.Length);
    private ScrollingNode<ResNode>? scroll;
    private TextNode? title, status, hint;
    private TextButtonNode? refresh, close;
    private SettingsSnapshot? lastSnapshot;
    private Vector2 lastSize;

    protected unsafe override void OnSetup(AtkUnitBase* addon, Span<AtkValue> args)
    {
        SetWindowSize(new Vector2(420, 430));
        scroll = new ScrollingNode<ResNode>
        {
            Position = ContentStartPosition,
            Size = new Vector2(BodyWidth, BodyHeight),
            AutoHideScrollBar = true
        };
        scroll.AttachNode(this);
        var content = scroll.ContentNode;
        title = AttachText(content, "魔法水桶 · 设置", 14, MutedText);
        rows.Clear();
        foreach (var option in Options)
        {
            var row = new NativeCheckOption(() => actions.Toggle(option.Key));
            row.AttachNode(content);
            rows.Add(row);
        }
        status = AttachText(content, "", 11, MutedText);
        refresh = AttachButton(content, "立即刷新数据", actions.Refresh);
        close = AttachButton(content, "关闭", actions.Closed);
        hint = AttachText(content, "配色跟随游戏主题 · 点击行切换选项", 11, MutedText);
        base.OnSetup(addon, args);
    }

    internal void Apply(SettingsSnapshot snapshot)
    {
        if (scroll == null || title == null || status == null || hint == null || refresh == null || close == null) return;
        float width = BodyWidth - 12;
        title.Fit(width, 14);
        float y = Flow(width, 0, title);
        for (int i = 0; i < rows.Count; i++)
        {
            var option = Options[i];
            rows[i].Apply(option.Label, option.Read(snapshot), width, width);
            y = Flow(width, y, rows[i]);
        }
        status.String = snapshot.Status;
        status.Fit(width, 11, true);
        y = Flow(width, y, status);
        y = Flow(width, y, refresh, close);
        hint.Fit(width, 11, true);
        y = Flow(width, y, hint);
        UpdateScroll(scroll, y + 8);
        lastSize = Size;
        lastSnapshot = snapshot;
    }

    protected unsafe override void OnUpdate(AtkUnitBase* addon)
    {
        base.OnUpdate(addon);
        if (lastSnapshot != null && lastSize != Size) Apply(lastSnapshot);
    }

    protected unsafe override void OnHide(AtkUnitBase* addon)
    {
        lastSnapshot = null;
        base.OnHide(addon);
        if (!SuppressClosed) actions.Closed();
    }

    protected unsafe override void OnFinalize(AtkUnitBase* addon)
    {
        lastSnapshot = null;
        rows.Clear();
        title = hint = status = null;
        refresh = close = null;
        scroll = null;
        base.OnFinalize(addon);
    }
}
