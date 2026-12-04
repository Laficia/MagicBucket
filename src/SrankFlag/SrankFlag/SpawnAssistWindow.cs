using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;

namespace SrankFlag;

internal sealed record AssistChoice(string Label, Action Click);
internal sealed record AssistLine(string Text, params AssistChoice[] Choices);
internal sealed record AssistBoard(string Title, int Tab, List<AssistLine> Lines);

internal sealed class SpawnAssistWindow(Action closed, Action<int> selectTab) : ResponsiveAddon
{
    private sealed class Row(ResNode root, ThemedTextNode text)
    {
        internal ResNode Root = root;
        internal ThemedTextNode Text = text;
        internal string Label = "";
        internal List<TextButtonNode> Buttons = [];
        internal AssistChoice[] Choices = [];
        internal float Top;
        internal bool Shown;
    }

    private static readonly string[] Names = ["施工", "地图点位", "尝试记录", "设置", "联机"];
    private readonly List<Row> rows = [];
    private float[] rowEnds = [];
    private readonly TextButtonNode[] tabs = new TextButtonNode[Names.Length];
    private ScrollingNode<ResNode>? scroll;
    private ResNode? header;
    private ThemedTextNode? title;
    private AssistBoard? lastBoard;
    private Vector2 lastSize;
    private int activeRows, firstShown, afterShown;
    private float lastScroll = float.NaN;
    private string previousTitle = "";
    private int previousTab = -1;
    private bool suppressClosed;

    protected unsafe override void OnSetup(AtkUnitBase* addon, Span<AtkValue> values)
    {
        scroll = new ScrollingNode<ResNode> { IsVisible = false, AutoHideScrollBar = true, ScrollSpeed = 32 };
        scroll.AttachNode(this);
        header = new ResNode { IsVisible = false };
        header.AttachNode(this);
        title = Text(header);
        for (int index = 0; index < Names.Length; index++)
        {
            int tab = index;
            tabs[index] = Button(header, () => selectTab(tab));
        }
        base.OnSetup(addon, values);
    }

    private static ThemedTextNode Text(ResNode parent)
    {
        var node = new ThemedTextNode { FontSize = 13, TextColor = NativeTheme.Text };
        node.AttachNode(parent);
        return node;
    }

    private static TextButtonNode Button(ResNode parent, Action click)
    {
        var node = new TextButtonNode { OnClick = click };
        NativeButtonStyle.Prepare(node);
        NativeButtonStyle.InitHover(node);
        node.AttachNode(parent);
        return node;
    }

    internal void Apply(AssistBoard board)
    {
        if (scroll == null || title == null || header == null) return;
        lastBoard = board;
        bool resized = lastSize != Size;
        lastSize = Size;
        float width = MathF.Floor(BodyWidth) - 14;
        bool changedView = board.Tab != previousTab || previousTitle != board.Title;
        if (changedView || resized)
        {
            title.String = board.Title;
            for (int index = 0; index < tabs.Length; index++)
                NativeButtonStyle.Apply(tabs[index], (board.Tab == index ? "● " : "") + Names[index], width, 26, index == board.Tab);
            previousTitle = board.Title;
            previousTab = board.Tab;
            title.Fit(width, 14, true);
            float headerHeight = Flow(width, Flow(width, 0, title), tabs);
            header.Size = new(BodyWidth, headerHeight);
            header.Position = ContentStartPosition;
        }
        bool layoutChanged = changedView || resized || activeRows != board.Lines.Count;
        for (int index = board.Lines.Count; index < activeRows; index++)
        {
            rows[index].Choices = [];
            ShowRow(rows[index], false);
        }
        activeRows = board.Lines.Count;
        if (rowEnds.Length < activeRows) Array.Resize(ref rowEnds, activeRows);
        while (rows.Count < activeRows)
        {
            var root = new ResNode { IsVisible = false };
            root.AttachNode(scroll.ContentNode);
            rows.Add(new Row(root, Text(root)));
        }
        float y = 0;
        for (int index = 0; index < activeRows; index++)
        {
            var row = rows[index];
            var line = board.Lines[index];
            bool measure = row.Root.Width != width || row.Label != line.Text || row.Choices.Length != line.Choices.Length;
            for (int slot = 0; !measure && slot < line.Choices.Length; slot++)
                measure = line.Choices[slot].Label != row.Choices[slot].Label;
            row.Choices = line.Choices;
            if (measure)
            {
                row.Label = line.Text;
                row.Text.String = line.Text;
                row.Text.Fit(width, 13, true);
                float localY = MathF.Ceiling(row.Text.Height) + 6, x = 0, lineHeight = 0;
                while (row.Buttons.Count < row.Choices.Length)
                {
                    int slot = row.Buttons.Count;
                    row.Buttons.Add(Button(row.Root, () => { if (row.Shown && slot < row.Choices.Length) row.Choices[slot].Click(); }));
                }
                for (int slot = 0; slot < row.Buttons.Count; slot++)
                {
                    var button = row.Buttons[slot];
                    if (!(button.IsVisible = slot < row.Choices.Length)) continue;
                    NativeButtonStyle.Apply(button, row.Choices[slot].Label, width, 26, false);
                    if (x > 0 && x + button.Width > width) { x = 0; localY += lineHeight + 6; lineHeight = 0; }
                    button.Position = new(x, localY);
                    x += button.Width + 6;
                    lineHeight = MathF.Max(lineHeight, button.Height);
                }
                row.Root.Size = new(width, MathF.Ceiling(localY + lineHeight + (lineHeight > 0 ? 6 : 0)));
                layoutChanged = true;
            }
            if (row.Top != y) row.Root.Position = new(0, y);
            row.Top = y;
            y += row.Root.Height;
            rowEnds[index] = y;
        }
        if (layoutChanged)
        {
            var viewport = new Vector2(MathF.Floor(BodyWidth), MathF.Max(1, MathF.Floor(BodyHeight - header.Height)));
            float contentHeight = MathF.Max(viewport.Y, y);
            bool heightChanged = scroll.ContentNode.Height != contentHeight;
            if (heightChanged) scroll.ContentNode.Height = contentHeight;
            if (scroll.Size != viewport) scroll.Size = viewport;
            else if (heightChanged) scroll.ScrollBarNode.UpdateScrollParams();
            scroll.Position = ContentStartPosition + new Vector2(0, header.Height);
            if (changedView) scroll.ScrollToTop();
            header.IsVisible = scroll.IsVisible = true;
            lastScroll = float.NaN;
            UpdateVisibleRows();
        }
    }

    private static void ShowRow(Row row, bool show)
    {
        if (row.Shown != show) row.Root.IsVisible = row.Shown = show;
    }

    private void UpdateVisibleRows()
    {
        if (scroll == null) return;
        float top = scroll.ScrollBarNode.ScrollPosition;
        if (top == lastScroll) return;
        lastScroll = top;
        var (first, after) = SpawnAssistViewport.Visible(rowEnds.AsSpan(0, activeRows), top, scroll.Height);
        for (int index = firstShown; index < afterShown; index++)
            if (index < first || index >= after) ShowRow(rows[index], false);
        for (int index = first; index < after; index++) ShowRow(rows[index], true);
        firstShown = first;
        afterShown = after;
    }

    protected unsafe override void OnUpdate(AtkUnitBase* addon)
    {
        base.OnUpdate(addon);
        if (lastBoard != null && lastSize != Size) Apply(lastBoard);
        else UpdateVisibleRows();
    }

    internal void CloseSilently()
    {
        suppressClosed = true;
        try { if (IsOpen) Close(); } finally { suppressClosed = false; }
    }
    protected unsafe override void OnHide(AtkUnitBase* addon)
    {
        base.OnHide(addon);
        if (!suppressClosed) closed();
    }
    protected unsafe override void OnFinalize(AtkUnitBase* addon)
    {
        rows.Clear(); previousTab = -1; scroll = null; title = null; header = null; lastBoard = null;
        firstShown = afterShown = activeRows = 0;
        lastScroll = float.NaN;
        lastSize = default;
        base.OnFinalize(addon);
    }
}
