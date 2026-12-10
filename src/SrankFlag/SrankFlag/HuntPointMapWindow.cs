using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;
using KamiToolKit.Enums;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;

namespace SrankFlag;

internal sealed record HuntMapTexture(uint Territory, uint MapId, uint SizeFactor, string Path)
{
    internal static HuntMapTexture? Resolve(IDataManager data, uint territoryId)
    {
        if (territoryId == 0 || data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId) is not { } territory ||
            territory.Map.RowId == 0 || territory.Map.ValueNullable is not { } map || map.SizeFactor == 0) return null;
        string? path = HuntPointProjection.TexturePath(map.Id.ExtractText());
        return path != null && data.FileExists(path) ? new(territoryId, map.RowId, map.SizeFactor, path) : null;
    }
}

internal sealed record HuntPointMapBoard(string Title, HuntMapTexture? Texture, IReadOnlyList<SpawnMapPoint> Points,
    string? NextLineLabel = null, string? RefreshStatus = null, string? HistoryLabel = null)
{
    internal string? RefreshMessage => RefreshStatus ?? (Points.Count > 0 && Points.All(p => p.Kind == SpawnPointKind.Candidate)
        ? "灰点为候选位置，当前没有有效排点。可手动获取最新状态。" : null);
}

internal sealed class HuntPointMapWindow(Action closed, Action<SpawnMapPoint> flag, ITextureProvider textures, Action<string> log,
    Action cycleLine, Action openClassic, Action refreshPoints, Action refreshNest, Action toggleHistory) : ResponsiveAddon
{
    private sealed class Pin : ButtonBase
    {
        private readonly ImGuiImageNode sprite;
        internal SpawnMapPoint? Point;
        private bool selected;

        internal Pin(IDalamudTextureWrap atlas, Action<SpawnMapPoint> click)
        {
            sprite = new ImGuiImageNode { Size = new(HuntPointMarkerAtlas.DisplaySize), Position = new(2),
                WrapMode = WrapMode.Stretch, TextureSize = new(HuntPointMarkerAtlas.Cell) };
            var owned = atlas.CreateWrapSharingLowLevelResource();
            try { sprite.LoadTexture(owned); } catch { owned.Dispose(); sprite.Dispose(); throw; }
            sprite.AttachNode(this);
            InitializeComponentEvents();
            Size = new(20);
            ShowClickableCursor = true;
            OnClick = () => { if (Point is { } point && IsVisible) click(point); };
            IsVisible = false;
        }

        internal void Set(SpawnMapPoint point, bool highlight)
        {
            if (Point == point && selected == highlight) return;
            if (Point != point)
                CollisionNode.TextTooltip = $"#{point.Id} · {point.Status}（{point.X:F1}, {point.Y:F1}） · 点击插旗";
            Point = point;
            selected = highlight;
            var tone = point.Kind switch { SpawnPointKind.Remaining => MarkerTone.Green, SpawnPointKind.Excluded => MarkerTone.Red, _ => MarkerTone.Unknown };
            sprite.TextureCoordinates = new(HuntPointMarkerAtlas.Offset(tone, highlight), 0);
        }
    }

    private HuntPointMapBoard? board;
    private SpawnMapPoint[] plotted = [];
    private readonly List<Pin> pins = [];
    private ImGuiImageNode? background;
    private IDalamudTextureWrap? pinAtlas;
    private bool pinAtlasFailed;
    private Task<IDalamudTextureWrap>? pendingTexture;
    private ThemedTextNode? title, description, refreshStatus;
    private TextButtonNode? previous, next, flagButton, changeLine, classic, refresh, nest, history;
    private Vector2 lastSize, loadedSize;
    private string? loadedPath;
    private bool textureFailed;
    private int selected = -1;
    private bool suppressClosed;
    protected override Vector2 MinimumSize => new(320, 300);

    protected unsafe override void OnSetup(AtkUnitBase* addon, Span<AtkValue> values)
    {
        background = new ImGuiImageNode { FitTexture = true, IsVisible = false };
        background.AttachNode(this);
        title = Text();
        description = Text();
        refreshStatus = Text();
        previous = Button("上一点", () => Select(-1));
        next = Button("下一点", () => Select(1));
        flagButton = Button("插旗", () => { if (selected >= 0 && selected < plotted.Length) flag(plotted[selected]); });
        changeLine = Button("切换分线", cycleLine);
        classic = Button("原版窗口", openClassic);
        refresh = Button("获取最新排点", refreshPoints);
        nest = Button("雀巢排点", refreshNest);
        history = Button("查看历史排点", toggleHistory);
        base.OnSetup(addon, values);
        PrepareMap();
    }

    private ThemedTextNode Text()
    {
        var text = new ThemedTextNode { TextColor = NativeTheme.Text };
        text.AttachNode(this);
        return text;
    }

    private TextButtonNode Button(string label, Action click)
    {
        var button = new TextButtonNode { OnClick = click };
        NativeButtonStyle.Prepare(button);
        NativeButtonStyle.InitHover(button);
        NativeButtonStyle.Apply(button, label, 100, 26, false);
        button.AttachNode(this);
        return button;
    }

    internal void Apply(HuntPointMapBoard value)
    {
        if (board is { } old && old.Title == value.Title && old.Texture == value.Texture && old.NextLineLabel == value.NextLineLabel &&
            old.RefreshStatus == value.RefreshStatus && old.HistoryLabel == value.HistoryLabel &&
            old.Points.SequenceEqual(value.Points)) return;
        bool sameLocation = board?.Texture == value.Texture && board?.Title == value.Title;
        int? selectedId = sameLocation && selected >= 0 && selected < plotted.Length ? plotted[selected].Id : null;
        board = value;
        plotted = value.Texture is { } map ? value.Points.Where(p => p.Territory == map.Territory &&
            HuntPointProjection.TryProject(p.X, p.Y, map.SizeFactor, out _)).OrderBy(p => p.Id).ToArray() : [];
        selected = Array.FindIndex(plotted, p => p.Id == selectedId);
        PrepareMap();
    }

    private void PrepareMap()
    {
        if (background == null) return;
        if (loadedPath != board?.Texture?.Path)
        {
            loadedPath = board?.Texture?.Path;
            loadedSize = Vector2.Zero;
            textureFailed = false;
            background.IsVisible = false;
            DiscardPendingTexture();
            if (loadedPath != null)
            {
                try
                {
                    pendingTexture = textures.GetFromGame(loadedPath).RentAsync();
                }
                catch (Exception ex) { OnTextureFailure(ex); }
            }
        }
        Layout();
    }

    private void DiscardPendingTexture()
    {
        if (pendingTexture is not { } abandoned) return;
        pendingTexture = null;
        _ = DisposeAbandonedTexture(abandoned);
    }

    private static async Task DisposeAbandonedTexture(Task<IDalamudTextureWrap> abandoned)
    {
        try { (await abandoned.ConfigureAwait(false)).Dispose(); } catch { }
    }

    private void OnTextureFailure(Exception error)
    {
        textureFailed = true;
        log($"[原生UI] 无法加载地图纹理 {loadedPath}：{error}");
    }

    private void Select(int delta)
    {
        if (plotted.Length == 0) return;
        selected = selected < 0 ? (delta < 0 ? plotted.Length - 1 : 0) : (selected + plotted.Length + delta) % plotted.Length;
        Layout();
    }

    private void ClickPin(SpawnMapPoint point)
    {
        int index = Array.IndexOf(plotted, point);
        if (index < 0) return;
        selected = index;
        Layout();
        flag(point);
    }

    private void Layout()
    {
        if (background == null || title == null || description == null || refreshStatus == null || previous == null || next == null ||
            flagButton == null || changeLine == null || classic == null || refresh == null || nest == null || history == null) return;
        lastSize = Size;
        var origin = ContentStartPosition;
        bool ready = loadedPath != null && loadedSize.X > 0 && loadedSize.Y > 0;
        bool controls = plotted.Length > 0 && ready;
        previous.IsVisible = next.IsVisible = flagButton.IsVisible = controls;
        flagButton.IsEnabled = selected >= 0;
        changeLine.IsVisible = !string.IsNullOrEmpty(board?.NextLineLabel);
        if (changeLine.IsVisible && changeLine.String.ToString() != board!.NextLineLabel)
            NativeButtonStyle.Apply(changeLine, board.NextLineLabel, BodyWidth, 26, false);
        float controlsWidth = previous.Width + next.Width + flagButton.Width + 12;
        bool newLine = controls && changeLine.IsVisible && controlsWidth + 6 + changeLine.Width > BodyWidth;
        float toolbarHeight = (controls || changeLine.IsVisible ? 32 : 0) + (newLine ? 32 : 0);
        var toolbar = new Vector2(origin.X, origin.Y + BodyHeight - toolbarHeight + 6);
        previous.Position = toolbar;
        next.Position = toolbar + new Vector2(previous.Width + 6, 0);
        flagButton.Position = next.Position + new Vector2(next.Width + 6, 0);
        changeLine.Position = toolbar + new Vector2(controls && !newLine ? controlsWidth + 6 : 0, newLine ? 32 : 0);

        var actionPosition = origin;
        void PlaceAction(TextButtonNode button)
        {
            if (actionPosition.X > origin.X && actionPosition.X + button.Width > origin.X + BodyWidth)
                actionPosition = new(origin.X, actionPosition.Y + 30);
            button.Position = actionPosition;
            actionPosition.X += button.Width + 6;
        }
        PlaceAction(refresh);
        PlaceAction(nest);
        PlaceAction(classic);
        history.IsVisible = !string.IsNullOrEmpty(board?.HistoryLabel);
        if (history.IsVisible)
        {
            if (history.String.ToString() != board!.HistoryLabel)
                NativeButtonStyle.Apply(history, board.HistoryLabel, BodyWidth, 26, false);
            PlaceAction(history);
        }

        title.String = board?.Title ?? "地图点位";
        title.Position = new Vector2(origin.X, actionPosition.Y + 30);
        description.String = loadedPath == null ? "当前地点没有可用的本地地图。" : !ready ? textureFailed ? "游戏地图纹理暂不可用。" : "正在读取游戏地图纹理…" :
            plotted.Length == 0 ? "当前地图没有可绘制的点位。" : selected < 0 ?
            pinAtlasFailed ? "圆点暂不可用，可用下方按钮选择点位。" : $"共 {plotted.Length} 点 · 绿：剩余　红：排除　灰：未核实" :
            $"#{plotted[selected].Id} · {plotted[selected].Status}（{plotted[selected].X:F1}, {plotted[selected].Y:F1}） · 共 {plotted.Length} 点";
        string? message = board?.RefreshMessage;
        refreshStatus.IsVisible = !string.IsNullOrWhiteSpace(message);
        float infoBottom = origin.Y + BodyHeight - toolbarHeight - 4;
        bool roomForWrap = infoBottom - title.Position.Y > 120;
        title.Fit(BodyWidth, 14, roomForWrap);
        description.Fit(BodyWidth, 13, roomForWrap);
        description.Position = new Vector2(origin.X, title.Position.Y + title.Height + 3);
        float top = description.Position.Y + description.Height + 4;
        if (refreshStatus.IsVisible)
        {
            refreshStatus.String = message!;
            refreshStatus.Fit(BodyWidth, 13, true);
            if (top + refreshStatus.Height > infoBottom) refreshStatus.Fit(BodyWidth, 13, false);
            refreshStatus.Position = new Vector2(origin.X, top);
            top += refreshStatus.Height + 4;
        }
        const float margin = 14;
        var rect = HuntPointProjection.Fit(new Vector2(BodyWidth - 2 * margin, origin.Y + BodyHeight - top - toolbarHeight - 2 * margin), loadedSize);
        var start = new Vector2(origin.X + margin, top + margin) + rect.Position;
        background.IsVisible = ready && rect.Size.X > 0;
        if (background.IsVisible)
        {
            background.Position = start;
            if (background.Size != rect.Size) background.Size = rect.Size;
        }
        for (int index = 0; index < pins.Count; index++)
        {
            var pin = pins[index];
            if (!(pin.IsVisible = background.IsVisible && index < plotted.Length)) continue;
            var point = plotted[index];
            if (!HuntPointProjection.TryProject(point.X, point.Y, board!.Texture!.SizeFactor, out var uv)) { pin.IsVisible = false; continue; }
            pin.Set(point, selected == index);
            pin.Position = start + uv * rect.Size - pin.Size * .5f;
        }
    }

    protected unsafe override void OnUpdate(AtkUnitBase* addon)
    {
        base.OnUpdate(addon);
        if (background == null) return;
        bool relayout = Size != lastSize;
        if (pendingTexture is { IsCompleted: true } finished)
        {
            pendingTexture = null;
            IDalamudTextureWrap? owned = null;
            try
            {
                owned = finished.GetAwaiter().GetResult();
                Vector2 size = owned.Size;
                if (size.X <= 0 || size.Y <= 0) throw new InvalidOperationException("地图纹理尺寸无效");
                background.LoadTexture(owned);
                owned = null;
                loadedSize = background.TextureSize = size;
            }
            catch (Exception ex) { OnTextureFailure(ex); }
            finally { owned?.Dispose(); }
            relayout = true;
        }
        if (!pinAtlasFailed && loadedSize != Vector2.Zero && pins.Count < plotted.Length)
        {
            try
            {
                pinAtlas ??= textures.CreateFromRaw(RawImageSpecification.Rgba32(HuntPointMarkerAtlas.Width, HuntPointMarkerAtlas.Cell),
                    HuntPointMarkerAtlas.Pixels, "魔法水桶地图圆点");
                int stop = Math.Min(pins.Count + 4, plotted.Length);
                while (pins.Count < stop)
                {
                    var pin = new Pin(pinAtlas, ClickPin);
                    pin.AttachNode(this);
                    pins.Add(pin);
                }
            }
            catch (Exception error) { pinAtlasFailed = true; log($"[原生UI] 无法创建地图圆点：{error}"); }
            relayout = true;
        }
        if (relayout) Layout();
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
        DiscardPendingTexture();
        pinAtlas?.Dispose(); pinAtlas = null; pinAtlasFailed = false;
        pins.Clear(); board = null; plotted = []; selected = -1; loadedPath = null; loadedSize = Vector2.Zero;
        background = null; title = description = refreshStatus = null; previous = next = flagButton = changeLine = classic = refresh = history = null;
        base.OnFinalize(addon);
    }
}
