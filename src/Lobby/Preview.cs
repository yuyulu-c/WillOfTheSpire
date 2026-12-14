using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using WillOfTheSpire.Rules;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Runs;

namespace WillOfTheSpire.Lobby;

internal sealed class Preview : IDisposable
{
    public NCharacterSelectScreen Screen { get; }
    private readonly LobbyLink? link;
    private readonly Room room;
    private readonly bool chinese = LocManager.Instance.Language is "zhs" or "zht";
    private int simulatedCount = 2;
    private AcceptDialog? window;
    private Label status = null!;
    private Button volunteer = null!;
    private Button draw = null!;
    private Button reset = null!;
    private Button[] bots = [];
    private Button? drill;
    private OptionButton? practice;
    private Button? duel;
    private uint? armedRevision;

    internal RunSeats? Pair(StartRunLobby lobby)
    {
        if (disposed || link is null || !room.DuelReady || !ReferenceEquals(lobby, Screen.Lobby) ||
            lobby.GameMode != GameMode.Standard || lobby.IsCustom) return null;
        return RunSeats.Bind(room.Winner, room.Seats, link.Members(), room.Local, false);
    }

    internal RunSeats? Capture(StartRunLobby lobby, List<Player> players)
    {
        if (disposed || !ReferenceEquals(lobby, Screen.Lobby) || room.Winner is null ||
            !room.IsCompatible) return null;
        bool solo = link is null;
        if (solo && (armedRevision != room.Revision || lobby.NetService.Type != NetGameType.Singleplayer ||
            lobby.GameMode != GameMode.Standard || lobby.IsCustom)) return null;
        var seats = RunSeats.Bind(room.Winner, room.Seats, players.Select(p => p.NetId),
            lobby.NetService.NetId, solo);
        if (!solo || seats is null || practice is null) return seats;
        return seats with { Practice = (DrillMode)practice.GetSelectedId() };
    }

    public Preview(NCharacterSelectScreen screen, LobbyLink? link)
    {
        Screen = screen;
        this.link = link;
        room = link?.Room ?? new Room(1, 1, _ => { });
        room.Changed += Render;
        screen.TreeExiting += Dispose;
    }

    private string T(string zh, string en) => chinese ? zh : en;

    public void Show()
    {
        if (disposed || !GodotObject.IsInstanceValid(Screen)) return;
        if (window is null) Build();
        room.Refresh();
        Render();
        window!.PopupCentered();
    }

    private void Build()
    {
        window = new AcceptDialog
        {
            Title = T("尖塔意志 · 身份预演", "Will of the Spire | Role preview"),
            Exclusive = true, Theme = Screen.Theme, OkButtonText = T("关闭", "Close")
        };
        Screen.AddChild(window);
        var content = new VBoxContainer();
        window.AddChild(content);
        content.AddThemeConstantOverride("separation", 12);
        content.AddChild(new Label { Text = link is null
            ? T("单机模拟 · 双边试战仅支持双席位普通新局", "Solo drill | Two seats, new standard runs only")
            : T("多人 · 仅双人普通局可双方确认试战", "Multiplayer | Duel requires both players to opt in") });
        status = new Label { CustomMinimumSize = new Vector2(460, 152) };
        content.AddChild(status);

        var actions = Row(content);
        if (room.IsHost)
        {
            Add(actions, T("全员随机", "Random"), () => Start(DraftMode.Random));
            Add(actions, T("自愿报名", "Volunteer pool"), () => Start(DraftMode.Volunteer));
        }
        volunteer = Add(actions, "", () => room.Volunteer(!room.Seats.Single(s => s.Id == room.Local).Volunteer));
        draw = Add(actions, T("抽取", "Draw"), room.Draw);
        reset = Add(actions, T("重置", "Reset"), () => Start(DraftMode.Off));
        if (!room.IsHost) Add(actions, T("刷新", "Refresh"), room.Refresh);
        if (link is not null)
            duel = Add(Row(content), "", room.Consent);

        if (link is null)
        {
            var sim = Row(content);
            sim.AddChild(new Label { Text = T("模拟席位", "Seats") });
            foreach (int count in new[] { 2, 3, 4 })
                Add(sim, count.ToString(), () =>
                {
                    simulatedCount = count;
                    Start(room.Mode == DraftMode.Off ? DraftMode.Volunteer : room.Mode);
                });
            var row = Row(content);
            bots = Enumerable.Range(2, 3).Select(n => Add(row, "", () =>
            {
                var seat = room.Seats[n - 1];
                Reply(seat.Id, !seat.Volunteer);
            })).ToArray();
            practice = new OptionButton();
            practice.AddItem(T("原双边试战 · 训练牌组", "Direct | Training"), (int)DrillMode.Direct);
            practice.AddItem(T("单机双端模拟 · 训练牌组", "Loopback | Training"), (int)DrillMode.Loopback);
            practice.AddItem(T("单机双端模拟 · 仪式兽（连击）", "Loopback | Ceremonial Beast"), (int)DrillMode.Beast);
            practice.AddItem(T("单机双端模拟 · 乐加维林主母（浅眠）", "Loopback | Lagavulin Matriarch"), (int)DrillMode.Matriarch);
            practice.AddItem(T("单机双端模拟 · 瀑布巨人（压力）", "Loopback | Waterfall Giant"), (int)DrillMode.Giant);
            practice.Select(0);
            content.AddChild(practice);
            drill = Add(Row(content), "", () =>
            {
                armedRevision = armedRevision == room.Revision ? null : room.Revision;
                Render();
            });
            Start(DraftMode.Volunteer);
        }
    }

    private static HBoxContainer Row(VBoxContainer parent)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        return row;
    }

    private static Button Add(HBoxContainer row, string text, Action callback)
    {
        var button = new Button { Text = text };
        button.Pressed += callback;
        row.AddChild(button);
        return button;
    }

    private void Start(DraftMode mode)
    {
        var ids = link?.Members() ?? Enumerable.Range(1, simulatedCount).Select(i => (ulong)i).ToArray();
        if (ids.Length is < 1 or > 4 || !ids.Contains(room.Local)) return;
        room.Start(mode, ids);
        if (link is null)
            foreach (var id in ids.Skip(1)) Reply(id, false);
    }

    private void Reply(ulong id, bool value) => room.Handle(new DraftMessage
    {
        Kind = PacketKind.Reply, Version = DraftMessage.Build, Revision = room.Revision, Volunteer = value
    }, id);

    private void Render()
    {
        if (window is null) return;
        if (drill is not null)
        {
            drill.Visible = room.Winner.HasValue && room.Seats.Count == 2 &&
                Screen.Lobby is { GameMode: GameMode.Standard, IsCustom: false };
            practice!.Visible = drill.Visible;
            practice.Disabled = armedRevision == room.Revision;
            drill.Text = armedRevision == room.Revision
                ? T("已启用双边试战（不存档）· 点击取消", "Drill enabled (no save) | Cancel")
                : T("启用双边试战（本局不存档）", "Enable solo drill (no run save)");
        }
        bool enabled = room.Mode != DraftMode.Off && room.IsCompatible;
        if (duel is not null)
        {
            duel.Visible = enabled && room.Winner.HasValue && room.Seats.Count == 2 &&
                Screen.Lobby is { GameMode: GameMode.Standard, IsCustom: false };
            duel.Disabled = room.Approved;
            duel.Text = room.DuelReady
                ? T("双人试战已确认 · 关闭后正常准备（不存档）", "Duel confirmed | Close and ready up (no save)")
                : room.Approved ? T("等待对方确认", "Waiting for partner")
                : T("同意双人试战（本局不存档）", "Accept duet drill (no save)");
        }
        bool open = enabled && room.Winner is null;
        bool signup = open && room.Mode == DraftMode.Volunteer;
        volunteer.Visible = signup;
        volunteer.Text = room.Seats.Any(s => s.Id == room.Local && s.Volunteer)
            ? T("取消报名", "Withdraw") : T("我要报名", "Join pool");
        draw.Visible = room.IsHost && open;
        draw.Disabled = !room.CanDraw;
        reset.Visible = room.IsHost && enabled;
        for (int i = 0; i < bots.Length; ++i)
        {
            bots[i].Visible = signup && i + 1 < room.Seats.Count;
            if (bots[i].Visible)
                bots[i].Text = $"P{i + 2} " + (room.Seats[i + 1].Volunteer
                    ? T("取消", "Withdraw") : T("报名", "Join"));
        }
        if (!enabled)
        {
            status.Text = !room.IsCompatible ? T("版本不一致", "Build mismatch")
                : room.IsHost ? T("选择一种抽取方式", "Select a draft mode")
                : T("等待房主开启预演", "Waiting for the host");
            return;
        }

        var lines = new List<string> { room.Mode == DraftMode.Volunteer
            ? T("自愿报名 · 无人报名则全员随机", "Volunteers | Empty pool includes everyone")
            : T("全员随机", "All seats eligible") };
        int number = 0;
        foreach (var seat in room.Seats)
        {
            string role = room.Winner.HasValue
                ? (seat.Id == room.Winner ? T("尖塔意志", "Spire Will") : T("爬塔者", "Climber"))
                : !seat.Compatible ? T("等待同版本响应", "Waiting for matching build")
                : seat.Volunteer ? T("已报名", "Volunteer") : T("已连接", "Connected");
            lines.Add($"P{++number}  {role}" + (seat.Id == room.Local ? T("  (你)", "  (You)") : ""));
        }
        if (room.Winner.HasValue)
            lines.Add(T("拟用生命倍率", "Planned HP") + $": {Roster.Scale(number - 1)}%");
        status.Text = string.Join("\n", lines);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        room.Changed -= Render;
        link?.Dispose();
        if (GodotObject.IsInstanceValid(Screen)) Screen.TreeExiting -= Dispose;
        if (GodotObject.IsInstanceValid(window)) window!.QueueFree();
    }

    private bool disposed;
}
