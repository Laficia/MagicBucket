using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;

namespace SrankFlag;

internal static class NativeOptionLayout
{
    internal static float Width(string text, float maxWidth, float? fixedWidth = null) =>
        MathF.Ceiling(MathF.Max(48, fixedWidth ?? MathF.Min(maxWidth, NativeButtonStyle.Measure(text) + 42)));

    internal static void FitLabel(TextNode label, float width)
    {
        label.FontSize = 13;
        label.Width = MathF.Max(8, width - 24);
        label.Height = 24;
        label.RemoveTextFlags(TextFlags.AutoAdjustNodeSize);
        label.RemoveTextFlags(TextFlags.MultiLine);
        label.AddTextFlags(TextFlags.Ellipsis);
        while (label.FontSize > 10 && label.GetTextDrawSize(false).X > label.Width) label.FontSize--;
    }
}

internal sealed class NativeCheckOption : CheckboxNode
{
    private bool synchronizing;
    private bool? appliedSelection;
    private Vector4? color;
    private string? labelText;

    internal NativeCheckOption(Action changed)
    {
        DisableAutoResize = true;
        IsAutoResizeWidthEnabled = false;
        OnClick = _ =>
        {
            if (synchronizing) return;
            // The native box toggled even if the filter stays unchanged (e.g. “全部”).
            // Reconcile after ButtonClick, never between mouse-down and mouse-up.
            appliedSelection = null;
            changed();
        };
    }

    internal void Apply(string text, bool selected, float maxWidth, float? fixedWidth = null, Vector4? textColor = null)
    {
        float width = NativeOptionLayout.Width(text, maxWidth, fixedWidth);
        bool changed = labelText != text || Width != width || Height != 24;
        if (labelText != text) String = text;
        if (Width != width || Height != 24) Size = new(width, 24);
        if (changed) NativeOptionLayout.FitLabel(Label, Width);
        labelText = text;
        if (changed || color != textColor)
        {
            color = textColor;
            Repaint();
        }
        if (appliedSelection == selected) return;
        synchronizing = true;
        try
        {
            IsChecked = selected;
            appliedSelection = selected;
        }
        finally { synchronizing = false; }
    }

    private void Repaint()
    {
        if (Label != null) Label.TextColor = NativePalette.Text(color ?? NativeTheme.Text, NativeTheme.Text);
    }

    protected override void OnColorThemeChanged()
    {
        base.OnColorThemeChanged();
        Repaint();
    }
}

internal sealed class NativeRadioOption : RadioButtonNode
{
    private bool synchronizing;
    private bool? appliedSelection;
    private string? labelText;

    internal NativeRadioOption(Action changed) => Callback = () =>
    {
        if (synchronizing) return;
        appliedSelection = null;
        changed();
    };

    internal void Apply(string text, bool selected, float maxWidth)
    {
        float width = NativeOptionLayout.Width(text, maxWidth);
        if (labelText != text || Width != width || Height != 24)
        {
            if (labelText != text) String = text;
            if (Width != width || Height != 24) Size = new(width, 24);
            NativeOptionLayout.FitLabel(LabelNode, Width);
            LabelNode.Position = new(24, 0);
            LabelNode.TextColor = NativePalette.Text(NativeTheme.Text, NativeTheme.Text);
            labelText = text;
        }
        if (appliedSelection == selected) return;
        synchronizing = true;
        try
        {
            // The toolkit updates the separate selected-image node only in IsSelected.
            IsChecked = selected;
            IsSelected = selected;
            appliedSelection = selected;
        }
        finally { synchronizing = false; }
    }

    protected override void OnColorThemeChanged()
    {
        base.OnColorThemeChanged();
        if (LabelNode != null) LabelNode.TextColor = NativePalette.Text(NativeTheme.Text, NativeTheme.Text);
    }
}
