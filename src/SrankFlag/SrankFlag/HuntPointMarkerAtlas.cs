using System;

namespace SrankFlag;

internal enum MarkerTone { Unknown, Green, Red }

internal static class HuntPointMarkerAtlas
{
    internal const int DisplaySize = 16;
    private const int Scale = 4;
    internal const int Cell = DisplaySize * Scale;
    internal const int Width = Cell * 6;
    internal static readonly byte[] Pixels = Draw();

    internal static int Offset(MarkerTone tone, bool selected) => (((int)tone * 2) + (selected ? 1 : 0)) * Cell;

    private static byte[] Draw()
    {
        var data = new byte[Width * Cell * 4];
        foreach (var tone in Enum.GetValues<MarkerTone>())
        {
            (byte r, byte g, byte b) = tone switch
            {
                MarkerTone.Green => ((byte)0, (byte)255, (byte)0),
                MarkerTone.Red => ((byte)255, (byte)49, (byte)53),
                _ => ((byte)208, (byte)214, (byte)220)
            };
            for (int state = 0; state < 2; state++)
            {
                int origin = Offset(tone, state == 1);
                for (int row = 0; row < Cell; row++)
                for (int col = 0; col < Cell; col++)
                {
                    float dx = (col + .5f - Cell / 2f) / Scale, dy = (row + .5f - Cell / 2f) / Scale;
                    float distance = MathF.Sqrt(dx * dx + dy * dy);
                    int index = ((origin + col) + row * Width) * 4;
                    float radius = state == 1 ? 7.5f : 6;
                    float coverage = Math.Clamp(.5f + (radius - distance) * Scale, 0, 1);
                    if (coverage <= 0) continue;
                    if (distance < 5)
                        (data[index], data[index + 1], data[index + 2]) = (r, g, b);
                    else if (distance >= 6 && state == 1)
                        (data[index], data[index + 1], data[index + 2]) = (255, 215, 0);
                    data[index + 3] = (byte)MathF.Round(255 * coverage);
                }
            }
        }
        return data;
    }
}
