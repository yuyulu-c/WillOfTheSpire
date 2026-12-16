using Godot;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Relics;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// Slots refer to the frozen pre-transition deck, even after changing the sort.
internal sealed class CarrySelection(DuelMessage frame, Action<DuelMessage> submit)
{
    private readonly HashSet<int> kept = (frame.Indices ?? []).Select(i => (int)i).ToHashSet();
    private bool locked;
    public int Count => kept.Count;
    public bool Selected(int slot) => kept.Contains(slot);

    public bool Toggle(int slot)
    {
        if (locked || (uint)slot >= frame.Draw!.Length) return false;
        if (!kept.Remove(slot) && (kept.Count >= frame.Limit || !kept.Add(slot))) return false;
        Send(DuelKind.Mark);
        return true;
    }

    public void Lock()
    {
        if (locked) return;
        locked = true;
        Send(DuelKind.Lock);
    }

    private void Send(DuelKind kind) => submit(new DuelMessage
    {
        Kind = kind, Step = frame.Step, Indices = kept.Order().Select(i => checked((byte)i)).ToArray()
    });
}

internal sealed class ChapterDraft(DuelMessage frame, Action<DuelMessage> submit)
{
    private readonly bool zh = LocManager.Instance.Language is "zhs" or "zht";
    private readonly CarrySelection? carry = frame.Kind == DuelKind.Carry ? new(frame, submit) : null;
    private NativePileView? deck;
    private NativeChoices? choices;
    private Control parent = null!;
    private Label? timer;
    private int seconds;
    private bool confirmed;
    private string T(string cn, string en) => zh ? cn : en;

    private void Answer(DuelKind kind, int slot = 0)
    {
        if (confirmed || seconds <= 0 || choices is not { Alive: true, Inspector.Active: false }) return;
        confirmed = true;
        submit(new DuelMessage { Kind = kind, Step = frame.Step, Slot = (byte)slot });
    }

    private void ShowAvatars(NativeChoices ui)
    {
        var size = ui.Size;
        var options = frame.Options!;
        float width = size.X / options.Length;
        float step = Math.Min(312, width * .30f);
        for (int i = 0; i < options.Length; ++i)
        {
            int slot = i;
            var kit = AvatarKit.For(options[i]);
            float x = width * (i + .5f);
            var ids = new[] { kit.Attack, kit.Skill, kit.Special };
            for (int j = 0; j < ids.Length; ++j)
                ui.Card(ids[j], kit.Id, zh, new(x + step * (j - 1), size.Y * .46f),
                    Math.Min(step / 315, size.Y / 910), () => Answer(DuelKind.Pick, slot));
            var description = WillHud.Caption(ui.Root, width < 720 ? 18 : 23);
            description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            description.Position = new(i * width + 16, size.Y * .69f);
            description.Size = new(width - 32, size.Y * .14f);
            description.Text = T($"{kit.Relic} · {kit.Trait}", kit.English);
            NativeChoices.Button(ui.Root, T(kit.Name, kit.Id.ToString()), new(x, size.Y * .89f), width * .75f,
                i == 0 ? MegaInput.selectCard1 : MegaInput.selectCard2, () => Answer(DuelKind.Pick, slot));
        }
    }

    private void ShowTreasure(NativeChoices ui)
    {
        string name = frame.Treasure!;
        var size = ui.Size;
        var relic = ModelDb.GetByIdOrNull<RelicModel>(ModelId.Deserialize(name));
        if (relic is not null)
        {
            name = relic.Title.GetFormattedText();
            var icon = NRelic.CreateNonNull(relic, NRelic.IconSize.Large);
            ui.Root.AddChild(icon);
            icon.PivotOffset = icon.Size / 2;
            icon.Position = size * new Vector2(.5f, .42f) - icon.PivotOffset;
            icon.CreateTween().TweenProperty(icon, "scale", Vector2.One * 1.45f, .36)
                .From(Vector2.One * .35f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        }
        var description = WillHud.Caption(ui.Root, 28);
        description.Text = name;
        description.Position = new(0, size.Y * .55f);
        description.Size = new(size.X, 58);
        NativeChoices.Button(ui.Root, T($"争夺 · {frame.Gain} 金币", $"Contest · {frame.Gain} gold"),
            size * new Vector2(.35f, .74f), size.X * .27f, MegaInput.selectCard1, () => Answer(DuelKind.Pick));
        NativeChoices.Button(ui.Root, T("放弃", "Pass"), size * new Vector2(.65f, .74f), size.X * .27f,
            MegaInput.cancel, () => Answer(DuelKind.Pass));
    }

    public void Clock(int left)
    {
        seconds = left;
        deck?.Clock(left);
        if (timer is not null) timer.Text = $"{left}s";
    }

    public void Show(Control scene, int left)
    {
        parent = scene;
        seconds = left;
        Resize();
    }

    public void Resize()
    {
        Close();
        if (carry is not null)
        {
            deck = new NativePileView(frame, WillPile.Carry, zh, () => { }, _ => { }, _ => { }, carry);
            deck.Mount(parent);
        }
        else
        {
            choices = new NativeChoices(parent);
            bool chest = frame.Kind == DuelKind.Chest;
            choices.Banner(chest ? T("争夺宝箱", "Contest the chest") : T("选择本章化身", "Choose an avatar"));
            timer = WillHud.Caption(choices.Root, 27, true);
            timer.Size = new(120, 60);
            timer.Position = new(choices.Size.X - 132, 25);
            if (chest) ShowTreasure(choices);
            else ShowAvatars(choices);
        }
        Clock(seconds);
    }

    public void Close()
    {
        deck?.Close();
        deck = null;
        choices?.Close();
        choices = null;
        timer = null;
    }
}
