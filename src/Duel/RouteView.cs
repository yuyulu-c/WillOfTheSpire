using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;

namespace WillOfTheSpire.Duel;

internal sealed record RoutePoint(byte Column, byte Row, MapPointType Type, bool Visited, byte[] Next);

// A projection of the already generated graph. No seed, room generation, history
// payloads, monster predictions, map votes or calls into the game's RNG.
internal sealed record RouteView(byte Act, byte Floor, byte Current, RoutePoint[] Points)
{
    private const int MaxNodes = 192;
    private const int MaxEdges = 512;
    public const byte NoPoint = byte.MaxValue;

    public static RouteView Capture(RunState run)
    {
        var map = run.Map;
        var points = map.GetAllMapPoints().Append(map.StartingMapPoint).Append(map.BossMapPoint);
        if (map.SecondBossMapPoint is { } second) points = points.Append(second);
        return From(points, run.VisitedMapCoords, run.CurrentMapCoord, run.CurrentActIndex + 1, run.ActFloor);
    }

    internal static RouteView From(IEnumerable<MapPoint> source, IEnumerable<MapCoord> path,
        MapCoord? current, int act, int floor)
    {
        var points = source.DistinctBy(p => p.coord).OrderBy(p => p.coord.row).ThenBy(p => p.coord.col).ToArray();
        if (points.Length is < 1 or > MaxNodes) throw new InvalidDataException("Unsupported map size");
        var lookup = points.Select((point, i) => (point.coord, Index: (byte)i))
            .ToDictionary(item => item.coord, item => item.Index);
        int x0 = points.Min(p => p.coord.col), y0 = points[0].coord.row;
        var visited = path.ToHashSet();
        var nodes = points.Select(p => new RoutePoint(checked((byte)(p.coord.col - x0)),
            checked((byte)(p.coord.row - y0)), p.PointType, visited.Contains(p.coord),
            p.Children.Select(next => lookup[next.coord]).Order().ToArray())).ToArray();
        byte here = current is MapCoord coord ? lookup[coord] : NoPoint;
        return new(checked((byte)act), checked((byte)floor), here, nodes);
    }

    private void Validate()
    {
        if (Act == 0 || Points.Length is < 1 or > MaxNodes || Current != NoPoint && Current >= Points.Length ||
            Points.Sum(p => p.Next.Length) > MaxEdges)
            throw new InvalidDataException("Invalid route header");
        var coords = new HashSet<(byte, byte)>();
        foreach (var p in Points)
        {
            if (p.Column >= 16 || p.Row >= 64 || !coords.Add((p.Column, p.Row)) ||
                !Enum.IsDefined(p.Type) || p.Next.Length > 16 || p.Next.Distinct().Count() != p.Next.Length ||
                p.Next.Any(i => i >= Points.Length || Points[i].Row <= p.Row))
                throw new InvalidDataException("Invalid route point");
        }
    }

    public void Write(PacketWriter writer)
    {
        Validate();
        writer.WriteByte(Act);
        writer.WriteByte(Floor);
        writer.WriteByte(Current);
        writer.WriteByte((byte)Points.Length);
        foreach (var p in Points)
        {
            writer.WriteByte(p.Column);
            writer.WriteByte(p.Row);
            writer.WriteByte((byte)((int)p.Type | (p.Visited ? 128 : 0)));
            writer.WriteByte((byte)p.Next.Length);
            foreach (byte index in p.Next) writer.WriteByte(index);
        }
    }

    public static RouteView Read(PacketReader reader)
    {
        byte act = reader.ReadByte(), floor = reader.ReadByte(), here = reader.ReadByte(), count = reader.ReadByte();
        if (count is < 1 or > MaxNodes) throw new InvalidDataException("Invalid route size");
        var points = new RoutePoint[count];
        int edges = 0;
        for (int i = 0; i < count; i++)
        {
            byte x = reader.ReadByte(), y = reader.ReadByte(), kind = reader.ReadByte(), n = reader.ReadByte();
            if (n > 16 || (edges += n) > MaxEdges) throw new InvalidDataException("Invalid route edges");
            var next = new byte[n];
            for (int j = 0; j < n; j++) next[j] = reader.ReadByte();
            points[i] = new(x, y, (MapPointType)(kind & 127), (kind & 128) != 0, next);
        }
        var route = new RouteView(act, floor, here, points);
        route.Validate();
        return route;
    }
}
