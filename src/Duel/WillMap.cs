using Godot;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace WillOfTheSpire.Duel;

// The remote selector has no NRun. Reuse native map glyphs, not interactive
// NMapPoints or the map path builder, which consumes random numbers.
internal sealed class WillMap(Control parent, bool zh, Action close)
{
    private NativeChoices? page;
    public bool Open => page?.Alive == true;
    private string T(string cn, string en) => zh ? cn : en;

    internal static string? Icon(MapPointType kind) => kind switch
    {
        MapPointType.RestSite or MapPointType.Treasure or MapPointType.Unknown or
            MapPointType.Monster or MapPointType.Elite or MapPointType.Shop =>
            NNormalMapPoint.IconPath(NNormalMapPoint.IconName(kind)),
        _ => null
    };

    private string Name(MapPointType kind) => kind switch
    {
        MapPointType.RestSite => T("篝火", "Rest"),
        MapPointType.Treasure => T("宝箱", "Treasure"),
        MapPointType.Monster => T("战斗", "Fight"),
        MapPointType.Elite => T("精英", "Elite"),
        MapPointType.Shop => T("商店", "Shop"),
        MapPointType.Ancient => T("先古之民", "Ancient"),
        MapPointType.Boss => T("首领", "Boss"),
        _ => "?"
    };

    public void Show(RouteView route)
    {
        Close();
        var ui = page = new NativeChoices(parent);
        var size = ui.Size;
        ui.Banner(T($"第 {route.Act} 章 · 第 {route.Floor} 层", $"Act {route.Act} · Floor {route.Floor}"));
        var scroll = new ScrollContainer
        {
            Position = size * new Vector2(.05f, .19f),
            Size = size * new Vector2(.90f, .66f)
        };
        ui.Root.AddChild(scroll);
        var points = route.Points;
        int cols = 1 + points.Max(p => p.Column), rows = 1 + points.Max(p => p.Row);
        float width = Math.Max(scroll.Size.X - 24, cols * 104);
        float dy = Math.Max(84, (scroll.Size.Y - 8) / rows);
        var map = new Control { CustomMinimumSize = new(width, dy * rows) };
        scroll.AddChild(map);
        Vector2 At(RoutePoint p) => new((p.Column + .5f) * width / cols, (rows - p.Row - .5f) * dy);
        var gold = new Color("ffd471");
        var green = new Color("8eeac4");
        map.Draw += () =>
        {
            foreach (var p in points)
            foreach (byte child in p.Next)
            {
                var next = points[child];
                Vector2 a = At(p), b = At(next), inset = (b - a).Normalized() * 31;
                if (p.Visited && next.Visited)
                    map.DrawLine(a + inset, b - inset, green, 4, true);
                else
                    map.DrawDashedLine(a + inset, b - inset, new Color("bab7ae"), 2, 6);
            }
            if (route.Current != RouteView.NoPoint)
                map.DrawArc(At(points[route.Current]), 32, 0, Mathf.Tau, 48, gold, 4, true);
        };
        var textures = new Dictionary<MapPointType, Texture2D?>();
        for (int i = 0; i < points.Length; i++)
        {
            var point = points[i];
            string name = Name(point.Type);
            if (!textures.TryGetValue(point.Type, out var texture))
            {
                texture = Icon(point.Type) is string path && ResourceLoader.Exists(path)
                    ? ResourceLoader.Load<Texture2D>(path) : null;
                textures.Add(point.Type, texture);
            }
            var color = route.Current == i ? gold : point.Visited ? green : Colors.White;
            if (texture is not null)
            {
                var border = NNormalMapPoint.OutlinePath(NNormalMapPoint.IconName(point.Type));
                if (ResourceLoader.Exists(border))
                    map.AddChild(new TextureRect
                    {
                        Texture = ResourceLoader.Load<Texture2D>(border),
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                        Size = new(50, 50), Position = At(point) - new Vector2(25, 25),
                        Modulate = color, MouseFilter = Control.MouseFilterEnum.Ignore
                    });
                var icon = new TextureRect
                {
                    Texture = texture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    Size = new(46, 46), Position = At(point) - new Vector2(23, 23),
                    Modulate = color, TooltipText = name, MouseFilter = Control.MouseFilterEnum.Pass
                };
                map.AddChild(icon);
            }
            else
            {
                var text = WillHud.Caption(map, 18);
                text.Size = new(100, 50);
                text.Position = At(point) - text.Size / 2;
                text.Modulate = color;
            }
        }
        var traveled = WillHud.Caption(ui.Root, 21);
        traveled.Text = T("走过的路线", "Traveled route");
        traveled.Position = size * new Vector2(.25f, .876f);
        traveled.Size = new(size.X * .25f, size.Y * .08f);
        traveled.Modulate = green;
        var here = WillHud.Caption(ui.Root, 21);
        here.Text = T("当前位置", "Current location");
        here.Position = size * new Vector2(.5f, .876f);
        here.Size = traveled.Size;
        here.Modulate = gold;
        NativeChoices.Button(ui.Root, T("返回", "Back"), size * new Vector2(.865f, .91f),
            size.X * .21f, MegaInput.cancel, close);
        var focus = At(points[route.Current == RouteView.NoPoint ? 0 : route.Current]);
        Callable.From(() =>
        {
            if (page != ui || !ui.Alive) return;
            scroll.ScrollVertical = (int)Math.Max(0, focus.Y - scroll.Size.Y * .72f);
            scroll.ScrollHorizontal = (int)Math.Max(0, focus.X - scroll.Size.X * .5f);
        }).CallDeferred();
    }

    public void Close()
    {
        page?.Close();
        page = null;
    }
}
