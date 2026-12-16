using Godot;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Vfx.Cards;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// Native card holders live next to the player hand, never in its ActiveHolders.
// Explicit targets also work on the remote selector, which has no player hand.
internal sealed class HandMotion(Control layer, NCombatRoom? room, string? trail, bool zh,
    Func<PileType, Vector2?> remoteTarget)
{
    private sealed class Face(DrillCard id, NCard card, NHandCardHolder holder)
    {
        public readonly DrillCard Id = id;
        public readonly NCard Card = card;
        public readonly NHandCardHolder Holder = holder;
        public bool Retained;

        public void Move(Vector2 position, Vector2 scale, float degrees)
        {
            Holder.SetTargetPosition(position);
            Holder.SetTargetScale(scale);
            Holder.SetTargetAngle(degrees);
        }

        public void Release(Control parent)
        {
            var (pos, scale, angle) = (Holder.GlobalPosition, Holder.Scale, Holder.Rotation);
            Holder.Clear();
            Holder.QueueFree();
            parent.AddChild(Card);
            Card.GlobalPosition = pos;
            Card.Scale = scale;
            Card.Rotation = angle;
            Card.CardHighlight.AnimHideInstantly();
        }
    }

    private readonly List<Face> cards = [];
    private string Trail => trail ?? ModelDb.Character<Ironclad>().TrailPath;
    public int Count => cards.Count;
    public void Retain(int slot) => cards[slot].Retained = true;
    public Vector2 Position(int slot) => cards[slot].Holder.GlobalPosition;
    private Vector2 Screen => layer.GetViewportRect().Size;
    private float Factor => ScreenScale(Screen);
    private static float ScreenScale(Vector2 screen) => Math.Min(1f, Math.Min(screen.X / 1720, screen.Y / 970));

    internal static (Vector2 Center, Vector2 Scale, float Angle) Pose(Vector2 screen, int count,
        int index, int hover = -1, bool selected = false)
    {
        float factor = ScreenScale(screen);
        var origin = new Vector2(screen.X / 2, screen.Y - 72 * factor);
        var pos = HandPosHelper.GetPosition(count, index);
        var scale = HandPosHelper.GetScale(count);
        float angle = HandPosHelper.GetAngle(count, index);
        if (index == hover)
        {
            pos.Y = selected ? -216 : -164;
            scale = Vector2.One * (selected ? 0.94f : 1.06f);
            angle = 0;
        }
        else if (hover >= 0)
            pos.X += Math.Sign(index - hover) * (Math.Abs(index - hover) == 1 ? 62 : 26);
        return (origin + pos * factor, scale * factor, angle);
    }
    private readonly CardPile draw = new(PileType.Draw);
    private readonly CardPile inHand = new(PileType.Hand);
    private readonly CardPile discard = new(PileType.Discard);

    // Raising the focused card must not remove the hit area under a stationary
    // pointer at the bottom of the fan. Neighbours still own their original lanes.
    internal static int RestSlot(Vector2 screen, int count, Vector2 mouse)
    {
        int slot = -1;
        float nearest = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            var pose = Pose(screen, count, i);
            var delta = mouse - pose.Center;
            var local = delta.Rotated(-Mathf.DegToRad(pose.Angle)) / pose.Scale;
            float distance = Math.Abs(delta.X);
            if (Math.Abs(local.X) > 140 || Math.Abs(local.Y) > 192 || distance >= nearest) continue;
            nearest = distance;
            slot = i;
        }
        return slot;
    }

    public int Hit(Vector2 mouse)
    {
        int resting = RestSlot(Screen, Count, mouse);
        if (resting >= 0) return resting;
        int found = -1;
        float nearest = float.MaxValue;
        for (int i = 0; i < Count; ++i)
        {
            var face = cards[i];
            var local = face.Holder.GetGlobalTransform().AffineInverse() * mouse;
            if (Math.Abs(local.X) > 140 || Math.Abs(local.Y) > 192 || Math.Abs(local.X) >= nearest) continue;
            nearest = Math.Abs(local.X);
            found = i;
        }
        return found;
    }

    public void Drag(int slot, Vector2 mouse)
    {
        cards[slot].Move(mouse, Vector2.One * (.9f * Factor), 0);
    }

    public void Layout(int hover = -1, bool selected = false, int dealFrom = int.MaxValue)
    {
        for (int i = 0; i < Count; i++)
        {
            var node = cards[i];
            node.Holder.SetIndexLabel(i + 1);
            var (pos, scale, angle) = Pose(Screen, Count, i, hover, selected);
            node.Holder.ZIndex = i == hover ? 20 : i;
            if (i == hover && !selected)
            {
                node.Holder.SetScaleInstantly(scale);
                node.Holder.SetAngleInstantly(angle);
                node.Holder.SetTargetPosition(pos);
            }
            else if (i < dealFrom)
                node.Move(pos, scale, angle);
            else
            {
                node.Holder.CreateTween().TweenCallback(Callable.From(() =>
                {
                    if (!cards.Contains(node)) return;
                    SfxCmd.PlayCardSwooshSfx(inHand, draw);
                    node.Move(pos, scale, angle);
                })).SetDelay(.027 * (i - dealFrom));
            }
        }
    }

    public ulong Deal(DuelMessage frame)
    {
        var hand = frame.Hand!;
        if (Count > hand.Length || !cards.Select(c => c.Id).SequenceEqual(hand.Take(Count)))
            Clear();
        int firstNew = Count;
        if (frame.Shuffled && firstNew < hand.Length)
        {
            if (room is null) RemoteShuffle();
            else if (NCardFlyShuffleVfx.Create(discard, draw, Trail) is { } shuffle) room.Ui.AddChild(shuffle);
        }
        while (Count < hand.Length)
        {
            int index = Count;
            var id = hand[index];
            var card = WillCards.Create(id);
            // Never call SetDefaultTargets: that reads the real ActiveHolders list.
            var holder = NHandCardHolder.Create(card, room?.Ui.Hand!);
            var face = new Face(id, card, holder);
            cards.Add(face);
            layer.AddChild(face.Holder);
            WillCards.Paint(card, id, frame.Form, zh, false);
            if (room is null) WillCards.SetTargets(card, remoteTarget);
            face.Holder.Position = PileType.Draw.GetTargetPosition(card);
            holder.SetScaleInstantly(Vector2.One * .16f);
            holder.SetAngleInstantly(-36);
        }
        for (int i = 0; i < Count; ++i)
        {
            cards[i].Retained = (frame.Retained & (1 << i)) != 0;
            WillCards.SetCost(cards[i].Card, cards[i].Id, frame.Discount);
        }
        Indicate(frame.KeepOptions != 0 ? frame.KeepOptions : frame.Playable);
        Layout(dealFrom: firstNew);
        return firstNew == Count ? 0 : (ulong)(320 + 27 * (Count - firstNew - 1));
    }

    public void Indicate(ushort choices, int source = -1, int paid = -1)
    {
        for (int i = 0; i < Count; i++)
        {
            bool valid = (choices & (1 << i)) != 0;
            var face = cards[i];
            face.Holder.Modulate = i == paid ? new Color("ffd177") :
                face.Retained && source < 0 ? new Color("98f6ef") :
                valid || i == source ? Colors.White : new Color(.62f, .62f, .62f);
            WillCards.Highlight(face.Card, valid);
        }
    }

    public static ushort Payments(DuelMessage frame, int source, int paid)
    {
        var cards = frame.Hand!;
        ushort mask = 0;
        for (int i = 0; i < cards.Length; i++)
            if (i != source && i != paid && TurnDeck.ValidPayment(cards[source], cards[i], frame.Form))
                mask |= (ushort)(1 << i);
        return mask;
    }

    private void RemoteShuffle()
    {
        // NCardFlyShuffleVfx requires a combat room. Animate its native trail between
        // the two display buttons without firing any simulation pile events.
        if (remoteTarget(PileType.Discard) is not Vector2 start || remoteTarget(PileType.Draw) is not Vector2 end)
            return;
        var anchor = new Control { Position = start, MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(anchor);
        var path = NCardTrailVfx.Create(anchor, Trail);
        if (path is null) { anchor.QueueFree(); return; }
        layer.AddChild(path);
        SfxCmd.PlayCardSwooshSfx(draw, discard);
        var tween = anchor.CreateTween();
        tween.TweenMethod(Callable.From<float>(t =>
        {
            anchor.Position = start.Lerp(end, t) + Vector2.Up * (Screen.Y * .23f * 4 * t * (1 - t));
        }), 0f, 1f, .35);
        tween.TweenCallback(Callable.From(() => { _ = path.FadeOut(); }));
        tween.TweenInterval(.55);
        tween.TweenCallback(Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(path)) path.QueueFree();
            anchor.QueueFree();
        }));
    }

    public void Resolve(int slot, int payment, int extra)
    {
        if (slot >= Count) return;
        var face = cards[slot];
        if (face.Id.Base() == DrillCard.Dream && payment < 0)
            payment = cards.FindIndex(c => TurnDeck.IsAttack(c.Id));
        if (face.Id.Base() != DrillCard.Sink) extra = -1;
        foreach (int i in new[] { slot, payment, extra }.Where(i => i >= 0).Distinct().OrderDescending())
        {
            if (i == slot) cards.RemoveAt(i);
            else if (i < Count) Remove(i, true);
        }
        face.Release(layer);
        var node = face.Card;
        node.ZIndex = 30;
        node.AnimCardToPlayPile();
        Layout();
        // Give the play pose time to settle before handing the node to the game's VFX.
        node.CreateTween().TweenCallback(Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(node) && node.IsInsideTree())
                Fly(node, TurnDeck.Exhausts(face.Id), face.Id.Base() == DrillCard.Legacy);
        })).SetDelay(.24);
    }

    private void Remove(int index, bool burn)
    {
        var face = cards[index];
        cards.RemoveAt(index);
        face.Release(layer);
        Fly(face.Card, burn);
    }

    private void Fly(NCard card, bool burn, bool power = false)
    {
        try
        {
            // The game's power animation needs a real player owner. Will cards have none.
            if (!power && (room is null || room.IsInsideTree()))
            {
                Control effects = room is null ? layer : room.Ui;
                if (burn && NCardExhaustVfx.Create(card) is { } vfx)
                {
                    effects.AddChild(vfx);
                    _ = vfx.PlayAnimation();
                    return;
                }
                if (!burn && NCardFlyVfx.Create(card, PileType.Discard, false, Trail) is { } fly)
                {
                    // FlyVfx owns the card until it returns it to the game's pool.
                    if (card.GetParent() != effects) card.Reparent(effects);
                    SfxCmd.PlayCardSwooshSfx(discard, new CardPile(PileType.Play));
                    effects.AddChild(fly);
                    return;
                }
            }
            var tween = card.CreateTween().SetParallel().SetTrans(Tween.TransitionType.Quad);
            tween.TweenProperty(card, "position", power ? Screen * new Vector2(.5f, .18f) :
                burn ? card.Position + Vector2.Up * 90 : Screen - new Vector2(75, 80), .26);
            tween.TweenProperty(card, "scale", Vector2.One * .12f, .26);
            tween.TweenProperty(card, "modulate:a", 0, .26);
            tween.Chain().TweenCallback(Callable.From(() => card.QueueFreeSafely()));
        }
        catch (Exception error)
        {
            Log.Warn("[WillOfTheSpire] Card flight: " + error.Message);
            if (GodotObject.IsInstanceValid(card)) card.QueueFreeSafely();
        }
    }

    public void Discard()
    {
        while (Count > 0)
        {
            var face = cards[^1];
            if (!face.Retained) Remove(Count - 1, false);
            else
            {
                cards.RemoveAt(Count - 1);
                face.Release(layer);
                face.Card.QueueFreeSafely();
            }
        }
    }

    public void Clear()
    {
        foreach (var face in cards)
        {
            face.Release(layer);
            face.Card.QueueFreeSafely();
        }
        cards.Clear();
    }
}
