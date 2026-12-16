using MegaCrit.Sts2.Core.Map;
using WillOfTheSpire.Duel;

internal static partial class Checks
{
    private static void RouteProjection()
    {
        static MapPoint Point(int x, int y, MapPointType kind) => new(x, y) { PointType = kind };
        var entry = Point(3, 0, MapPointType.Ancient);
        var left = Point(2, 1, MapPointType.Unknown);
        var right = Point(4, 1, MapPointType.Shop);
        var boss = Point(3, 2, MapPointType.Boss);
        var second = Point(3, 3, MapPointType.Boss);
        entry.AddChildPoint(right);
        entry.AddChildPoint(left);
        right.AddChildPoint(boss);
        left.AddChildPoint(boss);
        boss.AddChildPoint(second);

        var source = new[] { second, right, left, entry, entry, boss };
        var route = RouteView.From(source, [entry.coord, left.coord], left.coord, 3, 2);
        Assert(route.Points.Length == 5 && route.Current == 1 && route.Points[1].Visited &&
            !route.Points[2].Visited && route.Points[0].Next.SequenceEqual(new byte[] { 1, 2 }) &&
            route.Points[3].Next.Single() == 4, "stable map slots, visited path and second boss");
        var start = RouteView.From(source, [], null, 1, 0);
        Assert(start.Current == RouteView.NoPoint && start.Points.All(p => !p.Visited), "act before first move");
        foreach (var snapshot in new[] { route, start })
        {
            var frame = GameChecks.RoundTrip(new DuelMessage { Kind = DuelKind.Route, Step = 73, Route = snapshot });
            var copy = frame.Route!;
            Assert(!frame.Public && !frame.Selecting && copy.Points.Length == snapshot.Points.Length &&
                copy.Act == snapshot.Act && copy.Current == snapshot.Current && copy.Floor == snapshot.Floor,
                "route metadata does not enter decisions");
            for (int i = 0; i < copy.Points.Length; ++i)
            {
                var node = copy.Points[i];
                var item = snapshot.Points[i];
                Assert(node.Column == item.Column && node.Row == item.Row && node.Type == item.Type &&
                    node.Next.SequenceEqual(item.Next) && node.Visited == item.Visited, "wire map topology");
            }
        }
        Assert(entry.Children.Count == 2 && left.Children.Single() == boss &&
            left.PointType == MapPointType.Unknown && source[0] == second, "projection never mutates the live graph");
        foreach (var kind in Enum.GetValues<MapPointType>())
            if (kind is not (MapPointType.Unassigned or MapPointType.Ancient or MapPointType.Boss))
                Assert(!string.IsNullOrWhiteSpace(WillMap.Icon(kind)), "native glyph path");
        RouteView ReplaceFirst(RoutePoint point) => route with { Points = [point, .. route.Points.Skip(1)] };
        var a = route.Points[0];
        foreach (var invalid in new[]
        {
            route with { Current = 5 }, route with { Points = [] }, route with { Act = 0 },
            ReplaceFirst(a with { Type = (MapPointType)99 }), ReplaceFirst(a with { Next = [7] }),
            ReplaceFirst(a with { Next = [0] }), ReplaceFirst(a with { Next = [1, 1] }),
            ReplaceFirst(a with { Column = 16 }), ReplaceFirst(a with { Row = 64 }), ReplaceFirst(route.Points[1])
        })
        {
            try { GameChecks.RoundTrip(new DuelMessage { Kind = DuelKind.Route, Route = invalid }); }
            catch (InvalidDataException) { Assert(true, "bad route rejected"); continue; }
            throw new Exception("Invalid route accepted");
        }
        var exchange = new TurnExchange(5, _ => { });
        exchange.Choose(new() { Kind = DuelKind.Chest, Treasure = "RELIC.TEST", Gain = 40 });
        Assert(!exchange.Receive(new() { Kind = DuelKind.Route, Step = 1, Route = route }, 5) &&
            exchange.Receive(new() { Kind = DuelKind.Pass, Step = 1 }, 5), "map packet cannot travel, vote or consume a decision");
    }
}
