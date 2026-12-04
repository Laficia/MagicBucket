using System;

namespace SrankFlag;

internal static class SpawnAssistViewport
{
    internal static (int First, int After) Visible(ReadOnlySpan<float> rowEnds, float top, float height)
    {
        int first = 0, end = rowEnds.Length;
        while (first < end)
        {
            int middle = first + (end - first) / 2;
            if (rowEnds[middle] <= top) first = middle + 1; else end = middle;
        }
        int after = first;
        while (after < rowEnds.Length && (after == 0 ? 0 : rowEnds[after - 1]) < top + height) after++;
        return (first, after);
    }
}
