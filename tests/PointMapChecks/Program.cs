using System.Numerics;
using SrankFlag;

int checks = 0;
void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
static bool Near(Vector2 lhs, Vector2 rhs) => Vector2.Distance(lhs, rhs) < .0001f;
Check(HuntPointProjection.TryProject(1, 1, 100, out var topLeft) && topLeft == Vector2.Zero, "map coordinate origin");
Check(HuntPointProjection.TryProject(21.425f, 11.2125f, 100, out var point) &&
    Near(point, new(.5f, .25f)), "100% map marker against the X/Z map scale");
Check(HuntPointProjection.TryProject(11.2125f, 6.10625f, 200, out point) &&
    Near(point, new(.5f, .25f)), "200% map uses its own scale");
Check(HuntPointProjection.TryProject(27.2f, 21.5f, 100, out point) &&
    Vector2.Distance(point * 512, new Vector2(328.382f, 256.940f)) < .02f,
    "Brontes candidate matches the helper's 512 px map");
foreach (var invalid in new[] { float.NaN, float.PositiveInfinity, .5f, 500f })
    Check(!HuntPointProjection.TryProject(invalid, 5, 100, out _), "off-map points must not become border markers");
Check(!HuntPointProjection.TryProject(3, 5, 0, out _), "missing size factor");
var wide = HuntPointProjection.Fit(new(700, 300), new(2048));
Check(wide == (new Vector2(200, 0), new Vector2(300)), "wide window must center square map");
var tall = HuntPointProjection.Fit(new(280, 650), new(2048, 1024));
Check(tall == (new Vector2(0, 255), new Vector2(280, 140)), "preserve non-square texture aspect ratio");
Check(HuntPointProjection.Fit(new(100), Vector2.Zero).Size == Vector2.Zero, "unavailable map texture");
Check(HuntPointProjection.TexturePath("s1f1/02") == "ui/map/s1f1/02/s1f102_m.tex" &&
    HuntPointProjection.TexturePath("") == null, "map identity preserves the sheet layer and does not guess a fallback");
static (byte R, byte G, byte B, byte A) Pixel(MarkerTone tone, bool selected, float x, float y)
{
    int col = (int)(HuntPointMarkerAtlas.Cell * (.5f + x / HuntPointMarkerAtlas.DisplaySize));
    int row = (int)(HuntPointMarkerAtlas.Cell * (.5f + y / HuntPointMarkerAtlas.DisplaySize));
    int address = 4 * (HuntPointMarkerAtlas.Width * row + HuntPointMarkerAtlas.Offset(tone, selected) + col);
    var pixels = HuntPointMarkerAtlas.Pixels;
    return (pixels[address], pixels[address + 1], pixels[address + 2], pixels[address + 3]);
}
foreach (var tone in Enum.GetValues<MarkerTone>())
{
    var center = Pixel(tone, false, 0, 0);
    Check(Pixel(tone, true, 0, 0) == center && center.A == 255, "selected marker retains its center color");
    Check(Pixel(tone, false, 5.5f, 0) == (0, 0, 0, 255) && Pixel(tone, true, 5.5f, 0) == (0, 0, 0, 255), "black outline persists");
    Check(Pixel(tone, false, 0, 6.5f).A == 0 && Pixel(tone, true, 0, 6.5f) == (255, 215, 0, 255), "selection uses a separate outer ring");
    Check(Pixel(tone, false, 5, 5).A == 0 && Pixel(tone, true, 7, 7).A == 0, "transparent corners rather than a square");
}
Check(Pixel(MarkerTone.Green, false, 0, 0) == (0, 255, 0, 255) && Pixel(MarkerTone.Red, true, 0, 0) is { R: 255, G: < 64 },
    "remaining stays green and excluded stays red");
Check(Pixel(MarkerTone.Unknown, false, 0, 0) != Pixel(MarkerTone.Green, false, 0, 0), "unknown does not imply remaining");
Console.WriteLine($"PASS: {checks} map projection, marker and layout checks.");
