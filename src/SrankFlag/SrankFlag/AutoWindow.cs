using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.BaseTypes;
using KamiToolKit.Nodes;
using TextNode = SrankFlag.ThemedTextNode;

namespace SrankFlag;

// Each queue window owns one set of controls for the lifetime of its native addon.
internal abstract class QueueWindowBody
{
    private readonly ScrollingNode<ResNode> scroll;
    protected float Y;
    protected float Width;

    protected QueueWindowBody(ResponsiveAddon owner, int scrollSpeed)
    {
        scroll = new() { AutoHideScrollBar = true, ScrollSpeed = scrollSpeed, IsVisible = false };
        scroll.AttachNode(owner);
    }

    protected T Attach<T>(T node) where T : NodeBase
    {
        node.AttachNode(scroll.ContentNode);
        return node;
    }

    protected TextNode Text(bool muted = false)
    {
        var node = new TextNode();
        if (muted) node.TextColor = new(.52f, .56f, .62f, 1);
        return Attach(node);
    }

    protected TextButtonNode Button(string label, Action click)
    {
        var node = new TextButtonNode { String = label, OnClick = click };
        NativeButtonStyle.Prepare(node);
        NativeButtonStyle.InitHover(node);
        return Attach(node);
    }

    protected void Begin(float bodyWidth)
    {
        Y = 0;
        Width = MathF.Floor(bodyWidth) - 12;
    }

    protected void Row(NodeBase node)
    {
        var position = new Vector2(0, Y);
        if (node.Position != position) node.Position = position;
        Y += node.Height + 6;
    }

    protected void Line(TextNode node, string text, uint font = 11)
    {
        node.String = text;
        node.Fit(Width, font, true);
        Row(node);
    }

    protected void Finish(Vector2 position, Vector2 viewport)
    {
        float height = MathF.Max(Y + 8, viewport.Y);
        bool changed = scroll.ContentNode.Height != height;
        if (changed) scroll.ContentNode.Height = height;
        if (scroll.Position != position) scroll.Position = position;
        // Setting Size already recalculates scroll parameters and restores the offset.
        if (scroll.Size != viewport) scroll.Size = viewport;
        else if (changed) scroll.ScrollBarNode.UpdateScrollParams();
        if (!scroll.IsVisible) scroll.IsVisible = true;
    }
}

internal sealed class AutoWindow(AutoWindowActions actions) : ResponsiveAddon
{
    internal const float W = 660, DefaultH = 430;
    internal const int PageSize = 16;
    private Controls? controls;
    internal bool SuppressClosed;

    protected unsafe override void OnSetup(AtkUnitBase* addon, Span<AtkValue> values)
    {
        controls = null;
        SetWindowSize(new(W, DefaultH));
        var body = new Controls(this, actions);
        base.OnSetup(addon, values);
        controls = body;
    }

    internal void Apply(AutoWindowSnapshot snapshot) => controls?.Apply(snapshot, ContentStartPosition, new(BodyWidth, BodyHeight));

    protected unsafe override void OnHide(AtkUnitBase* addon)
    {
        base.OnHide(addon);
        if (!SuppressClosed) actions.Closed();
    }

    protected unsafe override void OnFinalize(AtkUnitBase* addon)
    {
        controls = null;
        base.OnFinalize(addon);
    }

    private sealed class Controls : QueueWindowBody
    {
        private readonly TextNode hit1, hit2, worldCaption, queueTitle, pageLabel, hints, counts, status, skipped;
        private readonly TextButtonNode clearHit, selectAll, clearAll, previous, next, run;
        private readonly NativeRadioOption group, card;
        private readonly NativeCheckOption onlyOpen, hud, allWorlds;
        private readonly ThemedColorImageNode divider;
        private readonly NativeCheckOption[] worlds = new NativeCheckOption[16];
        private readonly string?[] worldNames = new string?[16];
        private readonly TextNode[] queueLines = new TextNode[6];
        private readonly NativeCheckOption[] hunts = new NativeCheckOption[PageSize];
        private readonly string?[] huntKeys = new string?[PageSize];
        private readonly TextNode[] huntStates = new TextNode[PageSize];

        internal Controls(AutoWindow owner, AutoWindowActions actions) : base(owner, 32)
        {
            hit1 = Text();
            hit2 = Text();
            clearHit = Button("知道了，清掉提示", actions.ClearHit);
            group = Attach(new NativeRadioOption(actions.GroupStyle));
            card = Attach(new NativeRadioOption(actions.CardStyle));
            onlyOpen = Attach(new NativeCheckOption(actions.ToggleOnlyOpen));
            hud = Attach(new NativeCheckOption(actions.ToggleHud));
            allWorlds = Attach(new NativeCheckOption(actions.ToggleAllWorlds));
            selectAll = Button("全选服", actions.SelectAllWorlds);
            clearAll = Button("清空服", actions.ClearWorlds);
            divider = Attach(new ThemedColorImageNode { Height = 1, Color = new(.24f, .26f, .3f, 1) });
            worldCaption = Text(muted: true);
            for (int i = 0; i < worlds.Length; i++)
            {
                int index = i;
                worlds[i] = Attach(new NativeCheckOption(() =>
                {
                    if (worldNames[index] is { Length: > 0 } name) actions.ToggleWorld(name);
                }));
            }
            queueTitle = Text(muted: true);
            for (int i = 0; i < queueLines.Length; i++) queueLines[i] = Text();
            pageLabel = Text();
            previous = Button("← 上一页", actions.PrevPage);
            next = Button("下一页 →", actions.NextPage);
            for (int i = 0; i < hunts.Length; i++)
            {
                int index = i;
                hunts[i] = Attach(new NativeCheckOption(() =>
                {
                    if (huntKeys[index] is { Length: > 0 } key) actions.ToggleHunt(key);
                }));
                huntStates[i] = Text(muted: true);
            }
            hints = Text(muted: true);
            run = Button("开始自动前往", actions.StartStop);
            counts = Text();
            status = Text();
            skipped = Text();
        }

        internal void Apply(AutoWindowSnapshot s, Vector2 position, Vector2 viewport)
        {
            Begin(viewport.X);
            hit1.IsVisible = hit2.IsVisible = clearHit.IsVisible = s.ShowHitBar;
            if (s.ShowHitBar)
            {
                Line(hit1, s.Hit1, 14);
                Line(hit2, s.Hit2);
                NativeButtonStyle.Apply(clearHit, "知道了，清掉提示", Width, 26, false);
                Row(clearHit);
            }

            group.Apply("分组", s.StyleGroup, 150);
            card.Apply("卡片", s.StyleCard, 150);
            Y = Flow(Width, Y, group, card);
            onlyOpen.Apply("只看开闸", s.OnlyOpen, 150);
            hud.Apply("触发悬浮窗", s.HudOpen, 150);
            allWorlds.Apply("全部服务器", s.AllWorlds, 150);
            Row(onlyOpen);
            Row(hud);
            Row(allWorlds);
            ApplyWorlds(s);

            Line(queueTitle, s.QueueTitle, 12);
            for (int i = 0; i < queueLines.Length; i++)
            {
                queueLines[i].IsVisible = i < s.QueueLines.Count;
                if (i < s.QueueLines.Count) Line(queueLines[i], s.QueueLines[i]);
            }
            ApplyHunts(s);

            bool canRun = s.RunLabel is not ("" or "开始自动前往") || s.Hunts.Exists(static hunt => hunt.Checked);
            NativeButtonStyle.RunButton(run, s.RunLabel, MathF.Min(210, Width), 28, canRun);
            Row(run);
            Line(counts, s.Counts);
            OptionalLine(hints, s.Hints);
            OptionalLine(status, s.Status);
            OptionalLine(skipped, s.Skipped);
            Finish(position, viewport);
        }

        private void ApplyWorlds(AutoWindowSnapshot s)
        {
            bool show = s.Ready && !s.AllWorlds;
            selectAll.IsVisible = clearAll.IsVisible = show;
            if (show)
            {
                NativeButtonStyle.Apply(selectAll, "全选服", 150, 24, false);
                NativeButtonStyle.Apply(clearAll, "清空服", 150, 24, false);
                Y = Flow(Width, Y, selectAll, clearAll);
            }
            divider.Width = Width;
            Row(divider);
            Line(worldCaption, s.WorldCaption);
            for (int i = 0; i < worlds.Length; i++)
            {
                string? name = show && i < s.Worlds.Count ? s.Worlds[i] : null;
                worldNames[i] = name;
                worlds[i].IsVisible = name != null;
                if (name != null)
                    worlds[i].Apply(name, i < s.WorldOn.Count && s.WorldOn[i], 140, textColor: ServerColors.ForWorld(name));
            }
            if (show) Y = Flow(Width, Y, worlds);
        }

        private void ApplyHunts(AutoWindowSnapshot s)
        {
            Line(pageLabel, $"选择要触发的 S · 共 {s.Hunts.Count} 只 · 第 {s.Page + 1}/{Math.Max(1, s.PageCount)} 页", 12);
            previous.IsVisible = s.Page > 0;
            next.IsVisible = s.Page + 1 < s.PageCount;
            NativeButtonStyle.Apply(previous, "← 上一页", 120, 24, false);
            NativeButtonStyle.Apply(next, "下一页 →", 120, 24, false);
            Y = Flow(Width, Y, previous, next);
            for (int i = 0; i < hunts.Length; i++)
            {
                int index = s.Page * PageSize + i;
                var hunt = (uint)index < (uint)s.Hunts.Count ? s.Hunts[index] : null;
                huntKeys[i] = hunt?.Key;
                hunts[i].IsVisible = huntStates[i].IsVisible = hunt != null;
                if (hunt == null) continue;
                hunts[i].Apply(hunt.Label, hunt.Checked, Width, Width);
                Row(hunts[i]);
                Line(huntStates[i], hunt.Right);
            }
        }

        private void OptionalLine(TextNode node, string text)
        {
            node.IsVisible = text.Length != 0;
            if (text.Length != 0) Line(node, text);
        }
    }
}
