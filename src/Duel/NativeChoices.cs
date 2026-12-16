using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// The inspector belongs to NGame. Do not close a screen opened by anyone else.
internal sealed class WillInspection
{
    private NInspectCardScreen? screen;
    private int originalZ;
    public bool Active => GodotObject.IsInstanceValid(screen) && screen!.Visible;

    public void Open(List<CardModel> cards, int index, bool upgraded = false)
    {
        if (Active || index < 0 || index >= cards.Count) return;
        var inspector = NGame.Instance!.GetInspectCardScreen();
        if (inspector.Visible) return;
        screen = inspector;
        originalZ = screen.ZIndex;
        screen.ZIndex = Math.Max(200, originalZ);
        screen.VisibilityChanged += Visibility;
        screen.Open(cards, index, upgraded);
    }

    private void Visibility()
    {
        if (!Active) Release();
    }

    private void Release()
    {
        if (GodotObject.IsInstanceValid(screen))
        {
            screen!.VisibilityChanged -= Visibility;
            screen.ZIndex = originalZ;
        }
        screen = null;
    }

    public void Close()
    {
        if (Active) screen!.Close();
        Release();
    }
}

// One input scope per decision. Native controls own hover, clicks and controller
// focus; no player inventories, map actions or global overlay stack are involved.
internal sealed class NativeChoices
{
    public readonly ColorRect Root = new() { ZIndex = 40, Color = StsColors.screenBackdrop };
    public readonly WillInspection Inspector = new();
    public Vector2 Size => Root.Size;
    private readonly List<CardModel> previews = [];
    private bool closed;
    public bool Alive => !closed && GodotObject.IsInstanceValid(Root) && Root.IsVisibleInTree();

    public NativeChoices(Control parent)
    {
        parent.AddChild(Root);
        Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Root.Modulate = StsColors.transparentWhite;
        Root.CreateTween().TweenProperty(Root, "modulate", Colors.White, .14);
        NHotkeyManager.Instance?.AddBlockingScreen(Root);
        Root.TreeExiting += Unbind;
    }

    public static NCardRewardAlternativeButton Button(Control parent, string text, Vector2 center,
        float width, string key, Action select, bool enabled = true)
    {
        var button = NCardRewardAlternativeButton.Create(text, key);
        var anchor = new Control { Position = center, MouseFilter = Control.MouseFilterEnum.Ignore };
        parent.AddChild(anchor);
        button.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        button.Position = -button.Size / 2;
        anchor.AddChild(button);
        anchor.Scale = Vector2.One * Math.Min(1, width / Math.Max(1, button.Size.X));
        anchor.Position = center - (button.Position + button.Size / 2) * anchor.Scale;
        button.Released += _ => select();
        if (enabled) button.Enable();
        else
        {
            button.Disable();
            button.SelfModulate = Colors.Gray;
        }
        button.AnimateIn();
        return button;
    }

    public NCommonBanner Banner(string title)
    {
        // Take only the stock banner out of a never-mounted reward scene.
        var shell = PreloadManager.Cache.GetScene(NCardRewardSelectionScreen.AssetPaths.First())
            .Instantiate<NCardRewardSelectionScreen>();
        try
        {
            var banner = shell.GetNode<NCommonBanner>("UI/Banner");
            banner.GetParent().RemoveChild(banner);
            Root.AddChild(banner);
            banner.ChangeText(title);
            banner.AnimateIn();
            return banner;
        }
        finally { shell.Free(); }
    }

    public NPreviewCardHolder Card(DrillCard id, Avatar? form, bool zh, Vector2 at,
        float scale, Action pick, bool available = true)
    {
        var card = WillCards.Create(id);
        int index = previews.Count;
        previews.Add(card.Model!);
        var holder = NPreviewCardHolder.Create(card, false, true)
            ?? throw new InvalidOperationException("Missing card preview holder.");
        Root.AddChild(holder);
        holder.Position = at;
        holder.SetCardScale(Vector2.One * scale);
        WillCards.Paint(card, id, form, zh, false);
        holder.Pressed += _ =>
        {
            if (available && Alive && !Inspector.Active) pick();
        };
        holder.AltPressed += _ =>
        {
            if (Alive) Inspector.Open(previews.ToList(), index);
        };
        if (!available) holder.SelfModulate = Colors.Gray;
        holder.Modulate = available ? Colors.White : new Color(.54f, .54f, .54f);
        var appear = holder.CreateTween().SetParallel();
        appear.TweenProperty(holder, "position", at, .24).From(at + Vector2.Down * 60)
            .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic).SetDelay(.035 * index);
        appear.TweenProperty(holder, "modulate:a", 1, .18).From(0).SetDelay(.035 * index);
        return holder;
    }

    private void Unbind()
    {
        Inspector.Close();
        NHotkeyManager.Instance?.RemoveBlockingScreen(Root);
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        if (!GodotObject.IsInstanceValid(Root)) return;
        Root.Hide();
        Root.QueueFree();
        Unbind();
        Root.TreeExiting -= Unbind;
    }
}
