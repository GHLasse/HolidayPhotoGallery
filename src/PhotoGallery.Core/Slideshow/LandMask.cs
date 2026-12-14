using System.Text.Json;

namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// Which places are land and which are water, from the coarse world map that ships with the travel pages
/// (Assets/travel/land.json, Natural Earth 110 m). Good enough to tell a ferry crossing from a drive; small islands and
/// narrow straits are not in it.
/// </summary>
public sealed class LandMask
{
    private readonly List<Polygon> _polygons;

    private LandMask(List<Polygon> polygons) => _polygons = polygons;

    private sealed record Polygon(double MinLon, double MinLat, double MaxLon, double MaxLat, IReadOnlyList<(double Lon, double Lat)[]> Rings);

    /// <summary>Reads the land polygons of the world map GeoJSON (features whose kind is "land").</summary>
    public static LandMask FromGeoJson(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var polygons = new List<Polygon>();
        foreach (var feature in doc.RootElement.GetProperty("features").EnumerateArray())
        {
            if (!feature.TryGetProperty("properties", out var props) || !props.TryGetProperty("kind", out var kind) || kind.GetString() != "land")
                continue;
            var geometry = feature.GetProperty("geometry");
            var coordinates = geometry.GetProperty("coordinates");
            if (geometry.GetProperty("type").GetString() == "Polygon")
                polygons.Add(ReadPolygon(coordinates));
            else
                foreach (var polygon in coordinates.EnumerateArray())
                    polygons.Add(ReadPolygon(polygon));
        }
        return new LandMask(polygons);
    }

    /// <summary>A mask from rings given directly (for tests): each polygon is a list of rings, the first its outline.</summary>
    public static LandMask FromRings(IEnumerable<(double Lon, double Lat)[][]> polygons) =>
        new(polygons.Select(p => Build(p.ToList())).ToList());

    private static Polygon ReadPolygon(JsonElement rings) =>
        Build(rings.EnumerateArray().Select(r => r.EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToArray()).ToList());

    private static Polygon Build(List<(double Lon, double Lat)[]> rings)
    {
        double minLon = double.MaxValue, minLat = double.MaxValue, maxLon = double.MinValue, maxLat = double.MinValue;
        foreach (var (lon, lat) in rings[0])
        {
            minLon = Math.Min(minLon, lon);
            maxLon = Math.Max(maxLon, lon);
            minLat = Math.Min(minLat, lat);
            maxLat = Math.Max(maxLat, lat);
        }
        return new Polygon(minLon, minLat, maxLon, maxLat, rings);
    }

    /// <summary>Whether the point is on land (inside a land outline and not inside one of its holes).</summary>
    public bool IsLand(double latitude, double longitude)
    {
        foreach (var polygon in _polygons)
        {
            if (longitude < polygon.MinLon || longitude > polygon.MaxLon || latitude < polygon.MinLat || latitude > polygon.MaxLat)
                continue;
            var inside = false;
            foreach (var ring in polygon.Rings)
                if (Contains(ring, latitude, longitude))
                    inside = !inside;
            if (inside)
                return true;
        }
        return false;
    }

    /// <summary>The share of points along the straight way between two places that are water (0 to 1).</summary>
    public double WaterShare(double fromLat, double fromLon, double toLat, double toLon, int samples = 33)
    {
        samples = Math.Max(2, samples);
        var water = 0;
        for (var i = 0; i < samples; i++)
        {
            var f = (double)i / (samples - 1);
            if (!IsLand(fromLat + (toLat - fromLat) * f, fromLon + (toLon - fromLon) * f))
                water++;
        }
        return (double)water / samples;
    }

    private static bool Contains((double Lon, double Lat)[] ring, double lat, double lon)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var (xi, yi) = ring[i];
            var (xj, yj) = ring[j];
            if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }
}
