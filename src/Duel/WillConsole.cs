using Godot;
using MegaCrit.Sts2.Core.Localization;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// The Will stays on the selection scene without creating a local vanilla Player.
internal sealed class WillConsole
{
    private readonly AcceptDialog window;
    private readonly Label status = new() { CustomMinimumSize = new Vector2(480, 40) };
    private readonly OptionButton targets = new();
    private readonly Button[] cards;
    private readonly Button pass;
    private readonly Action<DuelMessage> send;
    private readonly bool local;
    private DuelMessage latest;
    private readonly bool zh = LocManager.Instance.Language is "zhs" or "zht";
    private uint step;
    private bool ready;
    private string T(string cn, string en) => zh ? cn : en;

    public WillConsole(Control screen, Action<DuelMessage> send, bool local = false)
    {
        this.send = send;
        this.local = local;
        window = new AcceptDialog
        {
            Theme = screen.Theme, Exclusive = true,
            Title = local ? T("尖塔意志 · 单机双端模拟", "Will of the Spire | Loopback")
                : T("尖塔意志 · 双人试战", "Will of the Spire | Duel"),
            OkButtonText = local ? T("结束意志回合", "End Will turn") : T("收起（F8 恢复）", "Hide (F8 to reopen)")
        };
        screen.AddChild(window);
        var content = new VBoxContainer();
        window.AddChild(content);
        content.AddChild(status);
        content.AddChild(targets);
        cards = Enumerable.Range(0, 10).Select(i =>
        {
            var card = new Button();
            card.Pressed += () => Submit(DuelKind.Play, i);
            content.AddChild(card);
            return card;
        }).ToArray();
        pass = new Button { Text = T("结束意志回合", "End Will turn") };
        pass.Pressed += () => Submit(DuelKind.Pass, 0);
        content.AddChild(pass);
        if (local)
        {
            window.Confirmed += () => Submit(DuelKind.Pass, 0);
            window.Canceled += () => Submit(DuelKind.Pass, 0);
        }
        else Update(new() { Kind = DuelKind.Waiting });
    }

    public void Show()
    {
        if (GodotObject.IsInstanceValid(window) && !window.Visible && window.IsInsideTree())
            window.PopupCentered();
    }

    public void Update(DuelMessage view)
    {
        if (!GodotObject.IsInstanceValid(window) || (step != 0 && view.Step <= step)) return;
        step = view.Step;
        latest = view;
        ready = view.Kind == DuelKind.Turn;
        int previous = targets.Selected;
        targets.Clear();
        targets.Visible = ready;
        pass.Visible = ready && !local;
        if (local && !ready)
        {
            window.Hide();
            return;
        }
        if (local) window.GetOkButton().Disabled = false;
        pass.Disabled = false;
        foreach (var card in cards) card.Visible = false;
        if (!ready)
        {
            status.Text = view.Kind == DuelKind.Finished
                ? T("试战已结束，请返回主菜单", "Drill ended. Return to the main menu.")
                : T("等待爬塔者进入下一轮", "Waiting for the climber");
            Show();
            return;
        }

        Clock(view.Seconds);
        foreach (var e in view.Enemies!)
            targets.AddItem($"{targets.ItemCount + 1}. {e.Name}  HP {e.Hp}  " +
                T($"格挡 {e.Block} 力量 {e.Strength} 虚弱 {e.Weak} 易伤 {e.Vulnerable}",
                  $"Block {e.Block} STR {e.Strength} Weak {e.Weak} Vuln {e.Vulnerable}"));
        targets.Select(previous >= 0 && previous < targets.ItemCount ? previous : 0);
        for (int i = 0; i < view.Hand!.Length; i++)
        {
            cards[i].Visible = true;
            cards[i].Disabled = (view.Playable & (1 << i)) == 0;
            cards[i].Text = TrainingTurn.Describe(view.Hand[i], zh);
        }
        Show();
    }

    public bool Visible => GodotObject.IsInstanceValid(window) && window.Visible;

    public void Clock(int seconds)
    {
        var v = latest;
        string label = local ? T("剩余", "Left") : T("发牌时剩余", "At deal");
        var relic = v.Form switch
        {
            Avatar.CeremonialBeast => T($"仪式兽 · 踏地铜环    已打攻击 {v.Attacks}，第 2 张追加 2 临力、1 易伤",
                $"Beast | Attacks {v.Attacks}: second adds 2 temp STR and 1 Vulnerable"),
            Avatar.LagavulinMatriarch => T($"主母 · 浅眠    只打技能下轮 +1 费、+1 抽（攻击 {v.Attacks}，技能 {v.Skills}）",
                $"Matriarch | Skills only: +1 energy and draw next round ({v.Attacks} attacks, {v.Skills} skills)"),
            Avatar.WaterfallGiant => T($"瀑布巨人 · 泄压阀    压力 {v.Pressure}（跨轮保留）",
                $"Waterfall Giant | Pressure {v.Pressure} (carries between turns)"),
            _ => ""
        };
        status.Text = T($"第 {v.Round} 轮    能量 {v.Energy}    {label} {seconds} 秒",
            $"Round {v.Round}   Energy {v.Energy}   {label} {seconds}s") +
            (relic.Length == 0 ? "" : "\n" + relic);
    }

    private void Submit(DuelKind kind, int slot)
    {
        if (!ready || targets.Selected < 0) return;
        ready = false;
        if (local) window.GetOkButton().Disabled = true;
        pass.Disabled = true;
        foreach (var card in cards) card.Disabled = true;
        send(new DuelMessage
        {
            Kind = kind, Step = step, Slot = (byte)slot, Target = (byte)targets.Selected
        });
    }

    public void Close()
    {
        if (GodotObject.IsInstanceValid(window))
        {
            window.Hide();
            window.QueueFree();
        }
    }
}
