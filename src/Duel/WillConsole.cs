using Godot;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

internal sealed class WillConsole
{
    private readonly Control root = new() { TopLevel = true, ZIndex = 100 };
    private readonly Control scene = new();
    private readonly Control input = new() { MouseFilter = Control.MouseFilterEnum.Stop, FocusMode = Control.FocusModeEnum.All };
    private readonly HandMotion hand;
    private readonly WillGrid grid;
    private NativePileView? piles;
    private readonly WillHud? hud;
    private readonly Label message;
    private readonly bool remote;
    private readonly bool observer;
    private readonly Action<DuelMessage> send;
    private readonly SceneTree tree;
    private readonly bool zh = LocManager.Instance.Language is "zhs" or "zht";
    private readonly Control? previousFocus;
    private readonly Func<int, Rect2?>? hitbox;
    private DuelMessage view;
    private uint step;
    private bool ready, closed, down;
    private int selected = -1, hover = -1, seconds;
    private int aimed = -1, potion = -1;
    private int firstTarget = -1, firstPaid = -1;
    private DuelMessage? library;
    private WillMap? map;
    private RouteView? route;
    private uint mapRevision;
    private Control? mapButton;
    private ChapterDraft? draft;
    private Tween? intro;
    private Vector2 pressed;
    private NTargetingArrow? arrow;
    private Control? alternate;
    private readonly WillInspection handInspector = new();
    private ulong dealUntil;
    private ColorRect? pauseScreen;
    private long retryRefreshAt;
    private string T(string cn, string en) => zh ? cn : en;
    public bool Visible => !closed && GodotObject.IsInstanceValid(root) && root.IsVisibleInTree();
    public bool Dealing => Time.GetTicksMsec() < dealUntil;

    public WillConsole(Control parent, Action<DuelMessage> submit, NCombatRoom? room = null,
        Func<int, Rect2?>? hitbox = null, string? trail = null, bool remote = false, bool observer = false)
    {
        send = submit;
        this.remote = remote;
        this.observer = observer;
        this.hitbox = hitbox;
        tree = parent.GetTree();
        previousFocus = parent.GetViewport().GuiGetFocusOwner();
        root.Theme = parent.Theme;
        // Above the top bar in combat so its deck button cannot open the climber's cards.
        if (room is not null && NRun.Instance is { } run)
        {
            run.AddChild(root);
            parent.TreeExiting += Close;
            root.TreeExiting += () =>
            {
                if (GodotObject.IsInstanceValid(parent)) parent.TreeExiting -= Close;
            };
        }
        else parent.AddChild(root);
        root.AddChild(scene);
        root.AddChild(input);
        input.GuiInput += OnInput;
        root.Size = input.Size = scene.Size = root.GetViewportRect().Size;
        if (remote)
            scene.AddChild(new ColorRect { Size = root.Size, Color = new Color("101825a6") });
        hand = new HandMotion(scene, room, trail, zh, pile => hud?.RemoteTargetPosition(pile));
        grid = new WillGrid(root, zh, ShowPile, choice =>
            Submit(choice < 0 ? DuelKind.Pass : DuelKind.Claim, Math.Max(0, choice)));
        message = WillHud.Caption(scene, 30, true);
        message.Size = new(root.Size.X, 90);
        message.Position = new(0, root.Size.Y * .28f);
        if (remote || room is not null) hud = new WillHud(scene, room, zh, observer, remote);
        var viewport = root.GetViewport();
        viewport.SizeChanged += Resize;
        root.TreeExiting += () => viewport.SizeChanged -= Resize;
        if (remote)
        {
            Update(new() { Kind = DuelKind.Waiting });
        }
    }

    private void Resize()
    {
        if (closed || !root.IsInsideTree()) return;
        root.Size = input.Size = scene.Size = root.GetViewportRect().Size;
        message.Size = new(root.Size.X, 90);
        message.Position = new(0, root.Size.Y * .28f);
        if (remote && scene.GetChild(0) is ColorRect backdrop) backdrop.Size = root.Size;
        if (view.Kind == DuelKind.Turn)
        {
            CancelSelection();
            if (view.KeepOptions != 0 && !observer) OfferKeep();
            hand.Layout();
            hud?.Update(view, seconds);
        }
        if (grid.Open)
        {
            ClosePile();
            grid.Resize(seconds);
        }
        draft?.Resize();
        if (mapButton is not null) mapButton.Position = root.Size * new Vector2(.5f, .48f);
        if (map?.Open == true) OpenMap();
    }

    private void ShowPile(WillPile pile)
    {
        if (closed || piles?.Inspecting == true || grid.Inspecting || handInspector.Active) return;
        if (view.Kind == DuelKind.Turn && pile == WillPile.Deck && (observer || view.Deck is not { Length: > 0 })) return;
        var previous = piles?.Pile;
        ClosePile();
        if (previous == pile) return;
        CancelSelection();
        if (view.Kind == DuelKind.Turn && PileEntry.Empty(view, pile))
        {
            hud?.Empty(pile);
            return;
        }
        piles = new NativePileView(view, pile, zh, BackFromPile, ShowPile, index =>
        {
            if (!ready || view.Kind != DuelKind.Reward || piles?.Pile != WillPile.Forge) return;
            ClosePile();
            Submit(DuelKind.Claim, WillRun.Stop.Forge, index);
        });
        try { piles.Mount(root); }
        catch (Exception error)
        {
            Log.Error("[WillOfTheSpire] Opening native pile: " + error);
            BackFromPile();
        }
    }

    private void BackFromPile()
    {
        if (view.Kind == DuelKind.Library) ToggleBook();
        else ClosePile();
    }

    private void ClosePile()
    {
        if (piles is null) return;
        var previous = piles;
        piles = null;
        previous.Close();
        if (!closed && input.IsVisibleInTree()) input.GrabFocus();
    }

    public void SetRoute(DuelMessage message)
    {
        if (closed || !remote || !GodotObject.IsInstanceValid(root) ||
            message.Step <= mapRevision || message.Route is null) return;
        route = message.Route;
        mapRevision = message.Step;
        if (map?.Open == true) OpenMap();
        else UpdateMapButton();
    }

    private void UpdateMapButton()
    {
        if (!remote || route is null) return;
        if (mapButton is null && view.Kind == DuelKind.Waiting)
        {
            try
            {
                var button = NativeChoices.Button(root, T("查看地图", "Map"), root.Size * new Vector2(.5f, .48f),
                    root.Size.X * .22f, MegaInput.viewMap, () => ToggleMap());
                mapButton = button.GetParent<Control>();
            }
            catch (Exception error)
            {
                Log.Warn("[WillOfTheSpire] Map button: " + error.Message);
            }
        }
        if (mapButton is not null) mapButton.Visible = view.Kind == DuelKind.Waiting && map?.Open != true;
    }

    public bool ToggleMap()
    {
        if (closed || !remote || route is null || view.Kind != DuelKind.Waiting) return false;
        if (map?.Open == true) map.Close();
        else OpenMap();
        UpdateMapButton();
        return true;
    }

    private void OpenMap()
    {
        Show();
        map ??= new WillMap(root, zh, () => ToggleMap());
        try { map.Show(route!); }
        catch (Exception error)
        {
            map.Close();
            Log.Warn("[WillOfTheSpire] Map display: " + error.Message);
        }
    }

    public void ToggleBook(DuelMessage? local = null)
    {
        map?.Close();
        if (remote && (view.Selecting || view.Kind is DuelKind.Turn or DuelKind.Reward))
        {
            send(new() { Kind = DuelKind.Refresh, Step = step });
            return;
        }
        if (view.Kind == DuelKind.Library)
        {
            if (remote)
            {
                ClosePile();
                root.Hide();
                view = new() { Kind = DuelKind.Waiting };
                UpdateMapButton();
            }
            else Close();
            return;
        }
        if (view.Kind == DuelKind.Waiting && (local ?? library) is DuelMessage book)
        {
            view = book;
            UpdateMapButton();
            Show();
            ShowPile(WillPile.Deck);
        }
        else
        {
            UpdateMapButton();
            Show();
        }
    }

    public void Show()
    {
        if (closed || !GodotObject.IsInstanceValid(root)) return;
        root.Show();
        if (input.IsVisibleInTree()) input.GrabFocus();
    }

    public void LostClimber()
    {
        if (view.Kind == DuelKind.Finished) return;
        Update(new() { Kind = DuelKind.Finished, Step = uint.MaxValue });
        if (closed || !GodotObject.IsInstanceValid(root)) return;
        Show();
        message.Text = T("爬塔端连接中断 · 未判胜负", "Climber disconnected · No result");
        input.ReleaseFocus();
    }

    public void ShowController(LinkPhase phase)
    {
        if (view.Kind == DuelKind.Turn && hud is not null)
        {
            hud.Controller = phase;
            hud.Update(view, seconds);
        }
        else if (message.Visible && view.Kind == DuelKind.Waiting)
            message.Text = phase switch
            {
                LinkPhase.Delegated => T("尖塔意志 · 自动接管", "Will of the Spire · Autopilot"),
                LinkPhase.Waiting => T("等待意志连接", "Waiting for the Will to connect"),
                _ => T("等待尖塔意志选择", "Waiting for the Will")
            };
    }

    public void AllowClimberVote()
    {
        root.MouseFilter = scene.MouseFilter = input.MouseFilter = Control.MouseFilterEnum.Ignore;
        message.Hide();
    }

    public void WaitingForWill()
    {
        Show();
        message.Text = T("等待尖塔意志选择", "Waiting for the Will");
        message.Show();
    }

    public void Reveal(Avatar avatar)
    {
        var kit = AvatarKit.For(avatar);
        Show();
        message.Text = T($"{kit.Name} · {kit.Relic}\n{kit.Trait}", $"{avatar}\n{kit.English}");
        message.Show();
        message.Modulate = new Color(1, 1, 1, 0);
        intro = message.CreateTween();
        intro.TweenProperty(message, "modulate:a", 1, .22);
        intro.TweenInterval(1.25);
        intro.TweenProperty(message, "modulate:a", 0, .25);
    }

    public void Update(DuelMessage frame)
    {
        if (closed || !GodotObject.IsInstanceValid(root) || (step != 0 && frame.Step <= step)) return;
        if (frame.Kind == DuelKind.PotionUsed)
        {
            bool matching = view.Kind == DuelKind.Turn && frame.Step == step + 1;
            step = frame.Step;
            if (matching)
            {
                try { hud?.PotionUsed(frame.Slot, frame.Target); }
                catch (Exception error) { Log.Warn("[WillOfTheSpire] Potion animation: " + error.Message); }
            }
            return;
        }
        if (frame.Kind == DuelKind.Receipt)
        {
            bool matching = view.Kind == DuelKind.Reward && frame.Step == step + 1;
            step = frame.Step;
            if (matching)
            {
                try { grid.Receipt(frame); }
                catch (Exception error) { Log.Warn("[WillOfTheSpire] Receipt animation: " + error.Message); }
            }
            return;
        }
        step = frame.Step;
        SetPaused(false);
        if (frame.Kind == DuelKind.Library) { library = frame; return; }
        try
        {
            map?.Close();
            mapButton?.Hide();
            handInspector.Close();
            ClosePile();
            CancelSelection();
            ready = false;
            grid.Hide();
            draft?.Close();
            draft = null;
            intro?.Kill();
            intro = null;
            message.Modulate = Colors.White;
            if (frame.Selecting)
            {
                view = frame;
                Show();
                message.Hide();
                hud?.Hide();
                seconds = frame.Seconds;
                draft = new ChapterDraft(frame, send);
                draft.Show(root, seconds);
                return;
            }
            if (frame.Kind == DuelKind.Reveal)
            {
                view = frame;
                Reveal(frame.Form!.Value);
                return;
            }
            if (frame.Kind == DuelKind.ChestResult)
            {
                view = new() { Kind = DuelKind.Waiting };
                UpdateMapButton();
                Show();
                message.Text = frame.Gain > 0 ? T($"意志获得 {frame.Gain} 金币", $"Will gained {frame.Gain} gold")
                    : T("意志未获得宝箱遗物", "No relic for the Will");
                message.Show();
                return;
            }
            if (frame.Kind == DuelKind.Resolved)
            {
                hand.Resolve(frame.Slot, frame.Payment - 1, frame.Extra - 1);
                return;
            }
            view = frame;
            UpdateMapButton();
            bool turn = frame.Kind == DuelKind.Turn;
            bool reward = frame.Kind == DuelKind.Reward;
            message.Visible = !turn && !reward;
            if (!turn && !reward)
            {
                hand.Discard();
                if (remote)
                {
                    hud?.Hide();
                    message.Text = frame.Kind == DuelKind.Finished
                        ? T("试战已结束", "Drill ended") : T("等待爬塔者", "Waiting for the climber");
                    if (frame.Kind == DuelKind.Finished) input.ReleaseFocus();
                }
                return;
            }
            Show();
            seconds = frame.Seconds;
            if (turn)
            {
                hud!.Update(frame, seconds);
                var duration = hand.Deal(frame);
                dealUntil = Time.GetTicksMsec() + duration;
                if (frame.KeepOptions != 0 && !observer) OfferKeep();
            }
            else
            {
                hud?.Hide();
                grid.Show(frame, seconds);
                dealUntil = Time.GetTicksMsec();
            }
            ready = !observer;
        }
        catch (Exception error)
        {
            Log.Error("[WillOfTheSpire] Hand update failed: " + error);
            if (!remote) throw;
            // A failed remote render is not consent to pass. The authoritative
            // timeout still applies and F8 can request a fresh decision.
            ready = false;
            grid.Hide();
            draft?.Close();
            draft = null;
            hud?.Hide();
            Show();
            message.Text = T("意志界面未能载入", "Will view unavailable");
            message.Show();
        }
    }

    public void Synchronize(DuelMessage pulse)
    {
        if (!remote || closed || pulse.Step < step || !GodotObject.IsInstanceValid(root)) return;
        if (pulse.Step > step)
        {
            // A prior request can lose a race with the sender's rate limit. Keep
            // trying on later authoritative ticks until we receive the missing view.
            long now = System.Environment.TickCount64;
            if (now >= retryRefreshAt)
            {
                retryRefreshAt = now + 900;
                send(new() { Kind = DuelKind.Refresh, Step = pulse.Step });
            }
            return;
        }
        if (!view.Selecting && view.Kind is not (DuelKind.Turn or DuelKind.Reward)) return;
        Clock(Math.Min(seconds, pulse.Seconds));
        SetPaused(pulse.Paused);
    }

    private void SetPaused(bool paused)
    {
        if (paused == (pauseScreen is not null)) return;
        if (paused)
        {
            pauseScreen = new ColorRect
            {
                ZIndex = 90, Color = new Color(0, 0, 0, .65f), FocusMode = Control.FocusModeEnum.All,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            root.AddChild(pauseScreen);
            pauseScreen.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            var label = WillHud.Caption(pauseScreen, 32, true);
            label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            label.Text = T("爬塔端已暂停", "Climber paused");
            NHotkeyManager.Instance?.AddBlockingScreen(pauseScreen);
            pauseScreen.GrabFocus();
        }
        else
        {
            NHotkeyManager.Instance?.RemoveBlockingScreen(pauseScreen!);
            pauseScreen!.Hide();
            pauseScreen.QueueFree();
            pauseScreen = null;
            if (!closed && input.IsVisibleInTree()) input.GrabFocus();
        }
    }

    public void Clock(int value)
    {
        if (seconds == value) return;
        seconds = value;
        if (view.Kind == DuelKind.Turn) hud?.Update(view, value);
        if (grid.Open) grid.Clock(value);
        draft?.Clock(value);
    }

    private int TargetAt(Vector2 mouse)
    {
        if (remote) return hud!.RemoteTarget(mouse);
        if (hitbox is null) return -1;
        float nearest = float.MaxValue;
        int index = -1;
        for (int i = 0; i < view.Enemies!.Length; i++)
        {
            if (hitbox(i) is not Rect2 box || !box.HasPoint(mouse)) continue;
            float distance = box.GetCenter().DistanceSquaredTo(mouse);
            if (distance < nearest) (nearest, index) = (distance, i);
        }
        return index;
    }

    private void RemoveAlternate()
    {
        if (GodotObject.IsInstanceValid(alternate))
        {
            alternate!.Hide();
            alternate.QueueFree();
        }
        alternate = null;
    }

    private void Alternative(string label, Action action)
    {
        RemoveAlternate();
        var button = NativeChoices.Button(root, label, root.Size * new Vector2(.84f, .55f),
            root.Size.X * .24f, MegaInput.confirm, () =>
            {
                if (ready && !closed && !Dealing && pauseScreen is null && piles is null) action();
            });
        alternate = button.GetParent<Control>();
        alternate.ZIndex = 36;
    }

    private void OfferKeep()
    {
        message.Text = T("调度 · 保留一张牌", "Dispatch: retain a card");
        message.Show();
        Alternative(T("跳过", "Skip"), () => Submit(DuelKind.Keep, byte.MaxValue));
    }

    private void Pay(string prompt, bool optional)
    {
        message.Text = prompt;
        message.Show();
        hand.Indicate(HandMotion.Payments(view, selected, firstPaid), selected, firstPaid);
        if (optional)
            Alternative(T("直接结算", "Resolve"), () => Submit(DuelKind.Play, selected, firstTarget, firstPaid + 1));
    }

    private void CancelSelection()
    {
        RemoveAlternate();
        if (selected >= 0 && view.Kind == DuelKind.Turn) hand.Indicate(view.Playable);
        down = false;
        StopArrow();
        firstTarget = firstPaid = aimed = potion = -1;
        hud?.SelectPotion(-1);
        hud?.HoverPile(-1);
        hud?.Highlight(-1);
        if (selected >= 0 || hover >= 0) hand.Layout();
        selected = hover = -1;
        if (view.Kind == DuelKind.Turn) message.Hide();
    }

    private void Select(int slot, Vector2 point)
    {
        if (slot < 0 || slot >= hand.Count || (view.Playable & (1 << slot)) == 0) return;
        CancelSelection();
        selected = slot;
        down = true;
        pressed = point;
        hand.Layout(slot, true);
        if (view.Hand![slot].Base() == DrillCard.Dream)
        {
            Pay(T("选择要消耗的攻击牌", "Choose an Attack to exhaust"), false);
        }
        if (TurnDeck.NeedsTarget(view.Hand![slot])) StartArrow(hand.Position(slot));
    }

    private void StartArrow(Vector2 origin)
    {
        arrow = new NTargetingArrow { ZIndex = 35 };
        scene.AddChild(arrow);
        arrow.StartDrawingFrom(origin, false);
    }

    private void StopArrow()
    {
        if (GodotObject.IsInstanceValid(arrow))
        {
            arrow!.SetHighlightingOff();
            arrow.StopDrawing();
            arrow.QueueFree();
        }
        arrow = null;
    }

    private bool Trimming => selected >= 0 && view.Hand![selected].Base() == DrillCard.Tactics &&
        TurnDeck.Recipe(view.Form) == Tactic.Trim;

    private void Aim(Vector2 mouse)
    {
        if (selected < 0) return;
        var card = view.Hand![selected].Base();
        if (card == DrillCard.Dream || (firstTarget >= 0 && (TurnDeck.BurnChoice(card) || Trimming)))
        {
            int paid = hand.Hit(mouse);
            if (paid >= 0 && paid != selected && paid != firstPaid && TurnDeck.ValidPayment(card, view.Hand[paid], view.Form))
            {
                if (card == DrillCard.Sink && firstPaid < 0 && hand.Count > 2)
                {
                    firstPaid = paid;
                    Pay(T("可再消耗一张牌", "Exhaust one more card"), true);
                }
                else Submit(DuelKind.Play, selected, Math.Max(0, firstTarget),
                    (firstPaid >= 0 ? firstPaid : paid) + 1, firstPaid >= 0 ? paid + 1 : 0);
            }
            else CancelSelection();
            return;
        }
        if (!TurnDeck.NeedsTarget(card))
        {
            if (mouse.Y < root.Size.Y * .72f && Trimming && hand.Count > 1)
            {
                firstTarget = 0;
                hand.Layout(selected, true);
                Pay(T("精简 · 消耗一张多抽 1 张", "Trim: exhaust one to draw another"), true);
            }
            else if (mouse.Y < root.Size.Y * .72f) Submit(DuelKind.Play, selected);
            else CancelSelection();
            return;
        }
        int target = TargetAt(mouse);
        if (target < 0 || target == firstTarget) { CancelSelection(); return; }
        if (firstTarget < 0 && !EnemyView.ValidSource(view.Hand[selected], view.Enemies!, target))
        {
            message.Text = card == DrillCard.Defiance
                ? T("该目标本轮已获得不屈", "Already protected this round")
                : T("不能献祭最后一个主敌人", "Cannot sacrifice the last primary enemy");
            message.Show();
            return;
        }
        if (TurnDeck.TwoTargets(card) && view.Enemies!.Length > 1)
        {
            if (firstTarget >= 0) { Submit(DuelKind.Play, selected, firstTarget, extra: target + 1); return; }
            firstTarget = target;
            StopArrow();
            StartArrow(mouse);
            aimed = -1;
            message.Text = T("选择另一只怪物", "Choose another enemy");
            message.Show();
        }
        else if (TurnDeck.BurnChoice(card) && view.Hand.Where((_, i) => i != selected).Any(c => TurnDeck.ValidPayment(card, c)))
        {
            firstTarget = target;
            StopArrow();
            Pay(card == DrillCard.Shed ? T("选择要消耗的基础牌", "Choose a basic card to exhaust")
                : T("选择要消耗的牌", "Choose a card to exhaust"), card != DrillCard.Shed);
        }
        else Submit(DuelKind.Play, selected, target);
    }

    private void OnInput(InputEvent e)
    {
        if (!Visible || tree.Paused || pauseScreen is not null) return;
        var mouse = root.GetGlobalMousePosition();
        bool left = e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true };
        bool cancel = e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } or
            InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false };
        if (view.Selecting || grid.Inspecting || handInspector.Active || map?.Open == true) return;
        if (view.Kind is DuelKind.Waiting or DuelKind.Finished)
        {
            if (remote && (left || cancel)) root.Hide();
            return;
        }
        // Consume both edges. Like the native pile buttons, change screens on release.
        if (e is InputEventKey && (e.IsAction(MegaInput.endTurn) || e.IsAction(MegaInput.viewDrawPile)
            || e.IsAction(MegaInput.viewDiscardPile) || e.IsAction(MegaInput.viewExhaustPileAndTabRight)
            || e.IsAction(MegaInput.viewDeckAndTabLeft)))
            input.AcceptEvent();
        bool keyboard = e is InputEventKey { Pressed: true, Echo: false };
        bool released = e is InputEventKey { Pressed: false };
        int shortcut = released && e.IsActionReleased(MegaInput.viewDrawPile) ? 0 :
            released && e.IsActionReleased(MegaInput.viewDiscardPile) ? 1 :
            released && e.IsActionReleased(MegaInput.viewExhaustPileAndTabRight) ? 2 :
            released && e.IsActionReleased(MegaInput.viewDeckAndTabLeft) ? 3 : -1;
        if (piles?.Inspecting == true) return;
        if (piles is not null)
        {
            if (e is InputEventKey keyInPile && keyInPile.Keycode is >= Key.Key0 and <= Key.Key9)
                input.AcceptEvent();
            if (cancel || (shortcut == 3 && view.Kind != DuelKind.Turn))
            {
                input.AcceptEvent();
                BackFromPile();
            }
            else if (view.Kind == DuelKind.Turn && shortcut >= 0) ShowPile((WillPile)shortcut);
            return;
        }
        if (view.Kind == DuelKind.Turn && view.KeepOptions != 0)
        {
            if (!ready || Dealing) return;
            if (cancel)
                Submit(DuelKind.Keep, byte.MaxValue);
            else
            {
                int index = hand.Hit(mouse);
                if (e is InputEventMouseMotion && index != hover) hand.Layout(hover = index);
                if (left && index >= 0 && (view.KeepOptions & (1 << index)) != 0)
                    Submit(DuelKind.Keep, index);
            }
            return;
        }
        if (shortcut >= 0 && view.Kind == DuelKind.Turn && !Dealing)
        {
            ShowPile((WillPile)shortcut);
            return;
        }
        if (grid.Open)
        {
            if (ready && shortcut == 3) ShowPile(WillPile.Deck);
            return;
        }
        if (view.Kind != DuelKind.Turn || Dealing) return;
        if (cancel)
        {
            int slot = hand.Hit(mouse);
            if (selected < 0 && potion < 0 && e is InputEventMouseButton && slot >= 0 && slot < view.Hand!.Length)
                handInspector.Open(view.Hand.Select(card => WillCards.Model(card, view.Form, zh)).ToList(), slot);
            else CancelSelection();
            return;
        }
        if (e is InputEventMouseMotion && selected < 0 && potion < 0)
            hud!.HoverPile(hud.PileAt(mouse));
        if (potion >= 0)
        {
            int target = TargetAt(mouse);
            hud!.Highlight(target);
            if (target >= 0) arrow?.SetHighlightingOn(true);
            else arrow?.SetHighlightingOff();
            if (left || (down && e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }
                && pressed.DistanceTo(mouse) > 16))
            {
                if (target >= 0) Submit(DuelKind.Drink, potion, target);
                else CancelSelection();
            }
            return;
        }
        if (left && ready && selected < 0 && hud!.PotionAt(mouse) is int bottle && bottle >= 0)
        {
            CancelSelection();
            potion = bottle;
            pressed = mouse;
            down = true;
            hud.SelectPotion(bottle);
            StartArrow(mouse);
            message.Text = T("选择药水目标", "Choose a potion target");
            message.Show();
            return;
        }
        if (left && selected < 0 && hud!.PileAt(mouse) is int pile && pile >= 0)
        {
            ShowPile((WillPile)pile);
            return;
        }
        if (!ready) return;
        if (keyboard && e.IsActionPressed(MegaInput.endTurn))
        {
            Submit(DuelKind.Pass);
            return;
        }
        if (e is InputEventMouseMotion)
        {
            if (selected >= 0)
            {
                var card = view.Hand![selected];
                if (card.Base() == DrillCard.Dream || firstTarget >= 0 && (Trimming || TurnDeck.BurnChoice(card)))
                {
                    int candidate = hand.Hit(mouse);
                    if (candidate != hover) hand.Layout(hover = candidate);
                    return;
                }
                if (!TurnDeck.NeedsTarget(card) && card.Base() != DrillCard.Dream)
                    hand.Drag(selected, mouse);
                else if (card.Base() != DrillCard.Dream)
                {
                    int target = TargetAt(mouse);
                    if (target == aimed) return;
                    aimed = target;
                    hud?.Highlight(target);
                    if (target >= 0) arrow?.SetHighlightingOn(true);
                    else arrow?.SetHighlightingOff();
                }
            }
            else
            {
                int index = hand.Hit(mouse);
                if (index != hover) hand.Layout(hover = index);
            }
        }
        else if (left)
        {
            if (selected >= 0) Aim(mouse);
            else if (hud!.EndAt(mouse)) Submit(DuelKind.Pass);
            else Select(hand.Hit(mouse), mouse);
        }
        else if (down && e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
        {
            down = false;
            if (pressed.DistanceTo(mouse) > 16) Aim(mouse);
        }
        else if (e is InputEventKey { Pressed: true, Echo: false } key && key.Keycode >= Key.Key0 && key.Keycode <= Key.Key9)
        {
            input.AcceptEvent();
            int index = key.Keycode == Key.Key0 ? 9 : (int)key.Keycode - (int)Key.Key1;
            if (selected >= 0 && firstTarget >= 0) return;
            if (selected >= 0 && view.Hand![selected].Base() == DrillCard.Dream &&
                index < hand.Count && TurnDeck.IsAttack(view.Hand[index]))
                Submit(DuelKind.Play, selected, payment: index + 1);
            else Select(index, mouse);
            down = false;
        }
    }

    private void Submit(DuelKind kind, int slot = 0, int target = 0, int payment = 0, int extra = 0)
    {
        if (!ready) return;
        if (kind == DuelKind.Keep && slot < hand.Count) hand.Retain(slot);
        ready = false;
        RemoveAlternate();
        StopArrow();
        down = false;
        send(new() { Kind = kind, Step = step, Slot = (byte)slot, Target = (byte)target, Payment = (byte)payment, Extra = (byte)extra });
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        if (!GodotObject.IsInstanceValid(root)) return;
        try
        {
            SetPaused(false);
            map?.Close();
            handInspector.Close();
            CancelSelection();
            ClosePile();
            hand.Clear();
            draft?.Close();
            grid.Hide();
        }
        finally
        {
            try { hud?.Restore(); }
            finally
            {
                root.Hide();
                root.QueueFree();
                if (GodotObject.IsInstanceValid(previousFocus) && previousFocus!.IsVisibleInTree())
                    previousFocus.GrabFocus();
            }
        }
    }
}
