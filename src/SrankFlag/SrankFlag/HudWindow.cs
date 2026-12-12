using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;
using TextNode = SrankFlag.ThemedTextNode;

namespace SrankFlag;

internal sealed class HudWindow(HudActions actions) : ResponsiveAddon
{
    private Controls? controls;
    internal static Action<string>? Logger;
    internal bool SuppressClosed;

    protected unsafe override void OnSetup(AtkUnitBase* addon, Span<AtkValue> values)
    {
        controls = null;
        try
        {
            SetWindowSize(new(360, 300));
            var body = new Controls(this, actions);
            base.OnSetup(addon, values);
            controls = body;
        }
        catch (Exception ex)
        {
            try { Logger?.Invoke("[原生UI] 触发悬浮窗节点初始化失败，本窗暂不刷新：" + ex.Message); }
            catch { }
        }
    }

    internal void Apply(HudSnapshot snapshot) => controls?.Apply(snapshot, ContentStartPosition, new(BodyWidth, BodyHeight));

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
        private readonly TextNode badge, progress, job, map, next, status, hint;
        private readonly TextButtonNode primary, skip, stop, restart;

        internal Controls(HudWindow owner, HudActions actions) : base(owner, 24)
        {
            badge = Text();
            progress = Text();
            job = Text();
            map = Text();
            next = Text();
            status = Text();
            hint = Text();
            primary = Button("继续队列", actions.Primary);
            skip = Button("停止这只，去下一个", actions.Skip);
            stop = Button("停止整队", actions.Stop);
            restart = Button("重新开始", actions.Restart);
        }

        internal void Apply(HudSnapshot s, Vector2 position, Vector2 viewport)
        {
            Begin(viewport.X);
            badge.String = s.Badge;
            progress.String = s.Progress;
            badge.Fit(MathF.Min(90, Width * .35f), 14);
            progress.Fit(Width - badge.Width - 6, 12, true);
            Y = Flow(Width, Y, badge, progress);
            Line(job, s.Job, 18);
            Line(map, s.Map, 12);
            Line(next, s.Next, 12);
            Line(status, s.Status, 12);
            Line(hint, "关闭后可在「自动前往」勾选「触发悬浮窗」，或输入 /水桶 hud 重新打开。", 12);
            ActionRow(primary, s.Primary);
            ActionRow(skip, "停止这只，去下一个");
            ActionRow(stop, "停止整队");
            ActionRow(restart, "重新开始");
            Finish(position, viewport);
        }

        private void ActionRow(TextButtonNode button, string label)
        {
            NativeButtonStyle.Fixed(button, label, Width, 28, Vector4.One, NativeTheme.ButtonText);
            Row(button);
        }
    }
}
