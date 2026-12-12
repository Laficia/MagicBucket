using System;
using System.Collections.Generic;

namespace SrankFlag;

internal static class NativeWindowLayout
{
    internal const float RowHeight = 28;
    internal const float BadgeSpace = 44;

    internal readonly record struct MainRow(float Top, float Height, float NameWidth, float TimeX, float TimeWidth)
    {
        internal float Bottom => Top + Height;
        internal bool ClockBelow => Height > RowHeight;
    }

    internal readonly record struct Main(float WorldX, float WorldWidth, float NameX, float NameWidth, float ProgressX, float ProgressWidth)
    {
        internal MainRow PlaceRow(float top, float nameWidth, float timeWidth, bool triggered)
        {
            float available = NameWidth - (triggered ? BadgeSpace : 0);
            if (timeWidth <= 0) return new(top, RowHeight, available, 0, 0);
            if (nameWidth + 5 + timeWidth <= available)
                return new(top, RowHeight, nameWidth, NameX + nameWidth + 5, timeWidth);
            return new(top, RowHeight + 21, available, NameX, timeWidth);
        }
    }

    // Row heights vary and expanded details leave a gap. Use the actual row edges,
    // including two rows of overscan, instead of dividing the scroll offset by 28.
    internal static (int First, int End) VisibleRows(List<MainRow> rows, float scroll, float height)
    {
        const float padding = 2 * RowHeight;
        int first = 0, end = rows.Count;
        while (first < end)
        {
            int mid = first + (end - first) / 2;
            if (rows[mid].Bottom < scroll - padding) first = mid + 1;
            else end = mid;
        }
        end = first;
        while (end < rows.Count && rows[end].Top <= scroll + height + padding) end++;
        return (first, end);
    }

    internal static Main MainColumns(float width, bool showConditionTime = false)
    {
        float world = Math.Clamp(width * .17f, 90, 180);
        float name = Math.Clamp(width * .25f, 94, 360);
        float nameX = 8 + world + 8;
        if (showConditionTime)
        {
            float progressReserve = Math.Clamp(width * .19f, 80, 170);
            float available = width - nameX - 8 - 42 - progressReserve;
            name = Math.Max(name, Math.Min(228, available));
        }
        float progressX = nameX + name + 8;
        return new Main(8, world, nameX, name, progressX, MathF.Max(48, width - progressX - 42));
    }
    internal static float[] HistoryColumns(float width) => [width*.22f,width*.31f,width*.20f,width*.12f,width*.15f];
}
