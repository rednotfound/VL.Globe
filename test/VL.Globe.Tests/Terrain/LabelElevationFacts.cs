using System.Text.RegularExpressions;
using VL.Globe.Engine.Gpu;
using VL.Globe.Tests.MapLibre;

namespace VL.Globe.Tests.Terrain;

// 2026-12-19, the Peak: labels on terrain were raised by the DEM at a place found with asin/atan2 in the shader, which
// fxc compiles to polynomials some 1e-4 rad off - hundreds of metres on the ground; THE PEAK read the DEM 260 m away
// and was drawn 110 m under the ridge it names. GlobeSymbol's and GlobeCircle's WorldOf replaced them. The GPU's own
// asin cannot be reproduced here, so: WorldOf as the shader computes it, in float, against Mercator in double; and
// no asin/atan2 left in the two lookups.
public class LabelElevationFacts
{
    // GlobeSymbol.sdsl / GlobeCircle.sdsl WorldOf, step by step in float
    static (float x, float y) WorldOf(float dx, float dy, float dz, System.Numerics.Vector3 lonRef)
    {
        float a = dx * lonRef.X - dz * lonRef.Y, b = dz * lonRef.X + dx * lonRef.Y;
        float t = a / b, dl;
        if (b > 0 && MathF.Abs(t) < 0.05f) { float t2 = t * t; dl = t * (1 - t2 * (1f / 3 - t2 * (0.2f - t2 / 7))); }
        else dl = MathF.Atan2(a, b);
        float y = Math.Clamp(dy, -0.9999999f, 0.9999999f);
        return (lonRef.Z + dl / 6.283185307f, 0.5f - 0.25f * MathF.Log((1 + y) / (1 - y)) / 3.141592654f);
    }

    [Theory]
    [InlineData(22.2726, 114.1520)]    // THE PEAK
    [InlineData(0.001, 0.001)]
    [InlineData(-33.8568, 151.2153)]
    [InlineData(59.9139, 10.7522)]
    [InlineData(71.1700, -8.2000)]
    [InlineData(35.3606, 138.7274)]    // Fuji
    public void ALabelFindsItsDemPixelWithinAMetre(double lat, double lon)
    {
        // every corner and the middle of the z14 tile a label stands on, against its centre's reference longitude
        double mx = (lon + 180) / 360, my = TileGeometry.MercatorY(lat);
        int n = 1 << 14, tx = (int)(mx * n), ty = (int)(my * n);
        var centre = Direction((tx + 0.5) / n, (ty + 0.5) / n);
        var lonRef = VectorRenderer.LonRef(new global::Stride.Core.Mathematics.Vector3((float)centre.x, (float)centre.y, (float)centre.z));
        double worst = 0;
        foreach (var (u, v) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0), (0.5, 0.5), (0.13, 0.71) })
        {
            double wx = (tx + u) / n, wy = (ty + v) / n;
            var d = Direction(wx, wy);
            var (gx, gy) = WorldOf((float)d.x, (float)d.y, (float)d.z, new System.Numerics.Vector3(lonRef.X, lonRef.Y, lonRef.Z));
            // metres on the ground: a unit of Mercator is the equator's length, shrunk by cos(lat)
            double metres = Math.Sqrt((gx - wx) * (gx - wx) + (gy - wy) * (gy - wy)) * 40075016.686 * Math.Cos(lat * Math.PI / 180);
            worst = Math.Max(worst, metres);
        }
        Assert.True(worst < 1, $"{worst:F2} m off");
    }

    [Theory]
    [InlineData("GlobeSymbol.sdsl", "GsElevation")]
    [InlineData("GlobeCircle.sdsl", "GcElevation")]
    public void TheElevationLookupsUseNoAsinOrAtan2(string file, string function)
    {
        var text = File.ReadAllText(Path.Combine(RenderHarness.RepoRoot(), "shaders", file));
        var body = Regex.Match(text, $@"float {function}\(float3 direction\)\s*\{{(.*?)\n    \}}", RegexOptions.Singleline);
        Assert.True(body.Success, $"{function} not found in {file}");
        Assert.Contains("WorldOf(", body.Groups[1].Value);
        Assert.DoesNotMatch(@"\b(asin|atan2|atan)\s*\(", body.Groups[1].Value);
    }

    // a place in Web Mercator to the unit sphere, Stride's axes (y north, lon 0 at +z)
    static (double x, double y, double z) Direction(double wx, double wy)
    {
        double lon = (wx - 0.5) * 2 * Math.PI, lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * wy)));
        return (Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat), Math.Cos(lat) * Math.Cos(lon));
    }
}
