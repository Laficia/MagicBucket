using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;
using TextNode = SrankFlag.ThemedTextNode;
using ColorImageNode = SrankFlag.ThemedColorImageNode;

namespace SrankFlag;

internal sealed class NativeHistoryWindow(HistoryActions actions) : ResponsiveAddon
{
    private static readonly Vector4 MutedText = new(.52f, .56f, .62f, 1);
    private static readonly Vector4 ListText = new(.86f, .89f, .94f, 1);
    private static readonly Vector4 KillRed = new(.9f, .34f, .36f, 1);
    private static readonly Vector4 SpawnGreen = new(.44f, .88f, .5f, 1);
    private static readonly Vector4 SonarGold = new(1, .8f, .3f, 1);
    private static readonly Vector4 SiteGray = new(.56f, .6f, .66f, 1);
    private static readonly Vector4 StripeA = new(.12f, .15f, .21f, .85f);
    private static readonly Vector4 StripeB = new(.18f, .21f, .28f, .85f);
    private static readonly (HistoryFilter Filter, string Label)[] Filters =
    [
        (HistoryFilter.All, "全部"), (HistoryFilter.KillOnly, "只看击杀"),
        (HistoryFilter.SpawnOnly, "只看出生"), (HistoryFilter.SonarOnly, "只看 Sonar"),
        (HistoryFilter.MainSiteOnly, "只看主站")
    ];
    private static readonly string[] Columns = ["时间", "怪名", "服务器", "事件", "来源"];

    internal static Action<string>? Logger;
    internal bool SuppressClosed;

    private readonly List<RowNodes> rows = new(SrankHistory.PageSize);
    private readonly NativeRadioOption[] filters = new NativeRadioOption[Filters.Length];
    private readonly TextNode[] headers = new TextNode[Columns.Length];
    private ScrollingNode<ResNode>? scroll;
    private TextNode? title, status, mapHint;
    private TextButtonNode? previous, next, clear, close;
    private long clearDeadline;
    private HistorySnapshot? lastSnapshot;
    private Vector2 lastSize;
    private float[] widths = [];

    private sealed class RowNodes(ColorImageNode background, TextNode[] cells)
    {
        private HistoryRecord? shown;

        internal void Hide()
        {
            if (shown == null) return;
            shown = null;
            background.IsVisible = false;
            foreach (var cell in cells) cell.IsVisible = false;
        }

        internal float Draw(HistoryRecord record, float width, float[] widths, float y)
        {
            // Snapshots reuse the same record objects until a new entry or filter changes the page.
            if (shown == record && background.Y == y && background.Width == width)
                return y + background.Height + 2;
            if (shown == null)
            {
                background.IsVisible = true;
                foreach (var cell in cells) cell.IsVisible = true;
            }
            if (record != shown)
            {
                cells[0].String = FormatTime(record.EventTime);
                cells[1].String = record.MonsterName;
                cells[2].String = record.ServerName;
                if (shown?.ServerName != record.ServerName) cells[2].TextColor = ServerColors.ForWorld(record.ServerName);
                bool kill = record.EventType == HistoryEventType.Kill;
                cells[3].String = kill ? "击杀" : "出生";
                if (shown?.EventType != record.EventType) cells[3].TextColor = kill ? KillRed : SpawnGreen;
                cells[4].String = record.Source switch
                {
                    HistorySource.Sonar => "Sonar", HistorySource.Bear => "熊站",
                    HistorySource.Nest => "雀巢", _ => "主站"
                };
                if (shown?.Source != record.Source) cells[4].TextColor = record.Source == HistorySource.Sonar ? SonarGold : SiteGray;
            }
            float height = LayoutCells(cells, widths, y);
            background.Position = new Vector2(0, y);
            background.Size = new Vector2(width, height);
            shown = record;
            return y + height + 2;
        }
    }

    protected unsafe override void OnSetup(AtkUnitBase* addon, Span<AtkValue> args)
    {
        try
        {
            SetWindowSize(new Vector2(700, 520));
            clearDeadline = 0;
            rows.Clear();
            scroll = new ScrollingNode<ResNode>
            {
                Position = ContentStartPosition, Size = new Vector2(BodyWidth, BodyHeight),
                AutoHideScrollBar = true, ScrollSpeed = 32
            };
            scroll.AttachNode(this);
            var content = scroll.ContentNode;
            title = AttachText(content, "S 怪历史记录", 14);
            for (int i = 0; i < Filters.Length; i++)
            {
                var filter = Filters[i].Filter;
                filters[i] = new NativeRadioOption(() => actions.SetFilter(filter));
                filters[i].AttachNode(content);
            }
            previous = AttachButton(content, "◀ 上一页", () => actions.PageBy(-1));
            next = AttachButton(content, "下一页 ▶", () => actions.PageBy(1));
            clear = AttachButton(content, "清空历史", TryClear);
            close = AttachButton(content, "关闭", actions.Closed);
            for (int i = 0; i < Columns.Length; i++) headers[i] = AttachText(content, Columns[i], 12, MutedText);
            status = AttachText(content, "", 11, MutedText);
            mapHint = AttachText(content, "", 11, MutedText);
            base.OnSetup(addon, args);
        }
        catch (Exception ex)
        {
            scroll = null;
            Logger?.Invoke("[SrankFlag.UI] [原生UI] 历史窗口节点初始化失败，本窗暂不刷新：" + ex.Message);
        }
    }

    private void EnsureRows(ResNode content, int count)
    {
        while (rows.Count < count)
        {
            var background = new ColorImageNode
            {
                IsRowSurface = true,
                Color = rows.Count % 2 == 0 ? StripeA : StripeB
            };
            background.AttachNode(content);
            var cells = new TextNode[Columns.Length];
            for (int i = 0; i < cells.Length; i++) cells[i] = AttachText(content, "", 12, ListText);
            rows.Add(new RowNodes(background, cells));
        }
    }

    private static float LayoutCells(TextNode[] cells, float[] widths, float y)
    {
        float x = 0, height = 24;
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            cell.Position = new Vector2(x + 3, y + 2);
            cell.Fit(widths[i] - 6, 12, wrap: true);
            height = MathF.Max(height, cell.Height + 4);
            x += widths[i];
        }
        return height;
    }

    private void TryClear()
    {
        long now = Environment.TickCount64;
        bool confirmed = clearDeadline != 0 && now < clearDeadline;
        clearDeadline = confirmed ? 0 : now + 5000;
        if (lastSnapshot != null) Apply(lastSnapshot);
        if (confirmed) actions.Clear();
    }

    internal void Apply(HistorySnapshot snapshot)
    {
        if (scroll == null || title == null || status == null || mapHint == null ||
            previous == null || next == null || clear == null || close == null) return;

        float width = MathF.Floor(BodyWidth - 12);
        if (clearDeadline != 0 && Environment.TickCount64 >= clearDeadline) clearDeadline = 0;
        bool armed = clearDeadline != 0;
        string clearText = armed ? "再点一次确认" : "清空历史";
        if (clear.String.ToString() != clearText) NativeButtonStyle.Apply(clear, clearText, 150, 26, armed);
        title.Fit(MathF.Max(100, width - clear.Width - close.Width - 12), 14);
        float y = Flow(width, 0, title, clear, close);
        for (int i = 0; i < filters.Length; i++)
            filters[i].Apply(Filters[i].Label, snapshot.Filter == Filters[i].Filter, width);
        y = Flow(width, y, filters);
        previous.IsVisible = snapshot.Page > 0;
        next.IsVisible = snapshot.Page + 1 < snapshot.PageCount;
        if (previous.IsVisible || next.IsVisible) y = Flow(width, y, previous, next);
        status.String = snapshot.Status;
        status.Fit(width, 11, true);
        y = Flow(width, y, status);
        var latest = snapshot.Rows.Count > 0 ? snapshot.Rows[0] : null;
        if (lastSnapshot == null || latest != (lastSnapshot.Rows.Count > 0 ? lastSnapshot.Rows[0] : null))
            mapHint.String = latest == null ? "暂无历史记录" : $"最近：{latest.MonsterName} · {latest.MapName}";
        mapHint.Fit(width, 11, true);
        y = Flow(width, y, mapHint);

        if (widths.Length == 0 || lastSize.X != Size.X) widths = NativeWindowLayout.HistoryColumns(width);
        y += LayoutCells(headers, widths, y) + 2;
        EnsureRows(scroll.ContentNode, snapshot.Rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            if (i >= snapshot.Rows.Count) rows[i].Hide();
            else y = rows[i].Draw(snapshot.Rows[i], width, widths, y);
        }
        UpdateScroll(scroll, y + 8);
        lastSize = Size;
        lastSnapshot = snapshot;
    }

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= 253402300800) return "--";
        return DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime().ToString("MM-dd HH:mm:ss");
    }

    protected unsafe override void OnUpdate(AtkUnitBase* addon)
    {
        base.OnUpdate(addon);
        if (lastSnapshot != null && (Size != lastSize || (clearDeadline != 0 && Environment.TickCount64 >= clearDeadline)))
            Apply(lastSnapshot);
    }

    protected unsafe override void OnHide(AtkUnitBase* addon)
    {
        clearDeadline = 0;
        lastSnapshot = null;
        base.OnHide(addon);
        if (!SuppressClosed) actions.Closed();
    }

    protected unsafe override void OnFinalize(AtkUnitBase* addon)
    {
        clearDeadline = 0;
        lastSnapshot = null;
        rows.Clear();
        Array.Clear(filters);
        Array.Clear(headers);
        title = status = mapHint = null;
        previous = next = clear = close = null;
        scroll = null;
        base.OnFinalize(addon);
    }
}
