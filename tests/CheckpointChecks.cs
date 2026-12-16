using System.Text.Json;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using WillOfTheSpire;
using WillOfTheSpire.Lobby;
using WillOfTheSpire.Rules;

internal static partial class Checks
{
    private static void RefuseCheckpoint(Action attempt)
    {
        try { attempt(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or
            ArgumentException or InvalidOperationException or JsonException) { passed++; return; }
        throw new Exception("Unexpected checkpoint acceptance.");
    }

    private static void CheckpointInventory()
    {
        var run = new WillRun(null, new Random(42));
        RefuseCheckpoint(() => run.Capture());
        run.Advance(Region.Overgrowth, [Avatar.Vantom], Avatar.TheKin, []);
        var secret = WillRun.Restore(run.Capture());
        Assert(!secret.Revealed && secret.Reveal() == Avatar.TheKin && secret.Reveal() is null, "reveal exactly once");
        run.Reveal();
        var spoils = run.Victory(RoomType.Elite);
        RefuseCheckpoint(() => run.Capture());
        Assert(run.Finish(spoils, 1), "settle before saving");
        Assert(new WillRun.Stop(run, Visit.Rest).Take(WillRun.Stop.Forge, 3), "forge before checkpoint");
        Assert(new WillRun.Stop(run, Visit.Rest).Take(WillRun.Stop.Potion), "save brew");
        Assert(new WillRun.Stop(run, Visit.Rest).Take(2), "save one-time energy");
        var saved = run.Capture();
        var restored = WillRun.Restore(saved);
        Assert(saved.Deck[3].Upgraded() && restored.Deck.SequenceEqual(run.Deck) &&
            restored.Relics.SequenceEqual(run.Relics) && restored.Gold == 119 &&
            restored.Potions.SequenceEqual(run.Potions) && restored.Reveal() is null, "inventory, elite and reveal");
        saved.Deck[0] = DrillCard.Etch;
        Assert(restored.Deck[0] == run.Deck[0] && run.Deck[0] == DrillCard.Chorus, "no aliased arrays");
        RefuseCheckpoint(() => WillRun.Restore(saved));
        saved = run.Capture();
        RefuseCheckpoint(() => WillRun.Restore(saved with { Potions = new Brew[4] }));
        RefuseCheckpoint(() => WillRun.Restore(saved with { Relics = [(WillRelic)9] }));
        RefuseCheckpoint(() => WillRun.Restore(saved with { Rolls = int.MaxValue }));
        RefuseCheckpoint(() => WillRun.Restore(saved with { Deck = [.. saved.Deck, (DrillCard)255] }));
        RefuseCheckpoint(() => WillRun.Restore(saved with { Region = Region.Hive }));
        RefuseCheckpoint(() => WillRun.Restore(saved with { Gold = -1 }));
        for (int i = 0; i < 24; i++)
        {
            var left = run.StartCombat();
            var right = restored.StartCombat();
            Assert(left.Begin() && right.Begin() && left.Hand.SequenceEqual(right.Hand) &&
                left.Energy == right.Energy && right.Energy == 3 + run.Relics.Count(r => r == WillRelic.Ember) +
                (i == 0 ? 1 : 0), "same room draw and preparation consumed once");
            var a = run.Victory(RoomType.Monster);
            var b = restored.Victory(RoomType.Monster);
            Assert(a.Choices.SequenceEqual(b.Choices) && run.Finish(a, 0) && restored.Finish(b, 0), "same rewards");
            var shop = new WillRun.Stop(run, Visit.Merchant);
            var copy = new WillRun.Stop(restored, Visit.Merchant);
            Assert(shop.Choices.SequenceEqual(copy.Choices) && shop.Bottle == copy.Bottle &&
                shop.Stock == copy.Stock, "same shop");
            restored = WillRun.Restore(restored.Capture());
        }
        restored.Advance(Region.Hive, [Avatar.KnowledgeDemon], Avatar.KaiserCrab, [3, 10]);
        var second = WillRun.Restore(restored.Capture());
        Assert(!second.Revealed && second.Deck[^2] == DrillCard.Claw.Plus() &&
            second.Deck[^1] == DrillCard.Enlist, "inherited upgraded basic and previous special");
    }

    private static void CheckpointPolicy()
    {
        var solo = new Room(1, 1, _ => { });
        solo.Start(DraftMode.Random, [1, 2]);
        solo.Handle(new DraftMessage { Version = DraftMessage.Build, Kind = PacketKind.Reply, Revision = solo.Revision }, 2);
        solo.Draw();
        solo.SelectPractice(DrillMode.Expedition);
        solo.SelectCheckpoint(CheckpointMode.New);
        Assert(solo.BindPractice([6], 6)?.Checkpoint == CheckpointMode.New, "solo new slot opt-in");
        solo.SelectPractice(DrillMode.Loopback);
        solo.SelectCheckpoint(CheckpointMode.Resume);
        Assert(solo.BindPractice([6], 6)?.Checkpoint == CheckpointMode.Off, "not available in training");
        foreach (ulong will in new ulong[] { 1, 2 })
        {
            Room guest = null!;
            var host = new Room(1, 1, msg => guest.Handle(GameChecks.RoundTrip(msg), 1));
            guest = new Room(2, 1, msg => host.Handle(GameChecks.RoundTrip(msg), 2));
            host.Start(DraftMode.Volunteer, [1, 2]);
            var boss = will == 1 ? host : guest;
            var owner = will == 1 ? guest : host;
            boss.Volunteer(true);
            host.Draw();
            Assert(host.Winner == will && guest.Winner == will, "ordered roles");
            host.Consent();
            guest.Consent();
            var old = host.Revision;
            Assert(host.DuelReady && guest.DuelReady, "both consented to unsaved run");
            boss.SelectCheckpoint(CheckpointMode.Resume);
            Assert(old == host.Revision, "Will cannot load on behalf of climber");
            owner.SelectCheckpoint(CheckpointMode.Resume);
            Assert(host.Checkpoint == CheckpointMode.Resume && guest.Checkpoint == CheckpointMode.Resume &&
                !owner.DuelReady && !boss.Approved && host.Revision > old, "switch requires fresh approvals");
            host.Handle(new DraftMessage { Version = DraftMessage.Build, Kind = PacketKind.Consent,
                Revision = old, Checkpoint = CheckpointMode.Resume }, 2);
            host.Handle(new DraftMessage { Version = DraftMessage.Build, Kind = PacketKind.Consent,
                Revision = host.Revision, Checkpoint = CheckpointMode.New }, 2);
            Assert(!guest.Approved, "stale and wrong-policy votes refused");
            boss.Consent();
            owner.Consent();
            Assert(host.DuelReady && guest.DuelReady, "both agreed to same resume");
            host.Start(DraftMode.Random, [1, 2, 3]);
            Assert(!guest.DuelReady && guest.Checkpoint == CheckpointMode.Off, "membership invalidates policy");
        }
    }

    private static void CheckpointStorage()
    {
        var temp = Directory.CreateTempSubdirectory("will-check-");
        try
        {
            var seats = new RunSeats(new Roster(22, [33]), false, false) { Practice = DrillMode.Expedition };
            CheckpointFile Slot(string game = "test") => new(temp.FullName, "profile", game, seats);
            var file = Slot();
            var run = new WillRun(null, new Random(1));
            run.Advance(Region.Underdocks, [Avatar.SoulFysh], Avatar.WaterfallGiant, []);
            RefuseCheckpoint(() => file.Read());
            RefuseCheckpoint(() => file.Save(run, [1], 1, 3));
            file.Save(run, [10, 20], 0, 3);
            var previous = Slot();
            var data = previous.Read();
            Assert(data.World.SequenceEqual(new byte[] { 10, 20 }) && data.Floor == 3 &&
                data.Owner.Restore().Roster.Will == 22 && data.Owner.Restore().Roster.Climbers.Single() == 33 &&
                !WillRun.Restore(data.Will).Revealed, "paired room and roles from disk");
            RefuseCheckpoint(() => Slot("different").Read());
            var swapped = new CheckpointFile(temp.FullName, "profile", "test", seats with { Roster = new Roster(33, [22]) });
            Assert(swapped.FilePath != file.FilePath, "role-bound slot");
            File.Copy(file.FilePath, swapped.FilePath);
            RefuseCheckpoint(() => new CheckpointFile(temp.FullName, "profile", "test",
                seats with { Roster = new Roster(33, [22]) }).Read());
            RefuseCheckpoint(() => new CheckpointFile(temp.FullName, "second", "test", seats).Read());
            RefuseCheckpoint(() => CheckpointOwner.From(seats with { IsWill = true }));
            RefuseCheckpoint(() => CheckpointOwner.From(seats with { Roster = new Roster(22, [33, 44]) }));
            file.Save(run, [40], 0, 4);
            RefuseCheckpoint(() => previous.Save(run, [50], 0, 5));
            RefuseCheckpoint(() => previous.Finish());
            var reward = run.Victory(RoomType.Elite);
            RefuseCheckpoint(() => file.Save(run, [41], 0, 5));
            run.Finish(reward, null);
            Assert(Slot().Read().Floor == 4, "last settled slot intact after rejected saves");
            Slot().Finish();
            Assert(Slot().Read().Floor == 4, "unstarted new run does not replace old slot");
            var damaged = File.ReadAllBytes(file.FilePath);
            damaged[^2] ^= 4;
            File.WriteAllBytes(file.FilePath, damaged);
            RefuseCheckpoint(() => Slot().Read());
            File.WriteAllBytes(file.FilePath, damaged[..10]);
            RefuseCheckpoint(() => Slot().Read());
            var replacement = Slot();
            replacement.Save(run, [44], 0, 5);
            replacement.Finish();
            RefuseCheckpoint(() => Slot().Read());
            RefuseCheckpoint(() => replacement.Save(run, [42], 0, 6));
            var practice = seats with { Roster = new Roster(2, [1]), IsSoloDrill = true };
            new CheckpointFile(temp.FullName, "profile", "test", practice).Save(run, [2], 0, 3);
            var redrawn = new CheckpointFile(temp.FullName, "profile", "test",
                practice with { Roster = new Roster(1, [2]) });
            Assert(redrawn.Read().Owner.Restore().Roster.Will == 2, "solo restores original virtual seats");
            RefuseCheckpoint(() => new CheckpointFile(temp.FullName, "profile", "test",
                practice with { Practice = DrillMode.AgainstWill }).Read());
        }
        finally
        {
            foreach (var file in temp.EnumerateFiles()) file.Delete();
            temp.Delete();
        }
    }

    private static void NativeCheckpoint()
    {
        var world = new SerializableRun
        {
            GameMode = GameMode.Standard, Players = [new() { NetId = NetSingleplayerGameService.defaultNetId }],
            Acts = [new(), new(), new()], VisitedMapCoords = [new MapCoord(1, 2)]
        };
        CheckpointHooks.Validate(world, 0, 1);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(world, JsonSerializationUtility.GetTypeInfo(world));
        var decoded = JsonSerializer.Deserialize(bytes, JsonSerializationUtility.GetTypeInfo<SerializableRun>())!;
        CheckpointHooks.Validate(decoded, 0, 1);
        Assert(decoded.VisitedMapCoords.SequenceEqual(world.VisitedMapCoords), "native game JSON metadata");
        RefuseCheckpoint(() => CheckpointHooks.Validate(decoded, 0, 2));
        RefuseCheckpoint(() => CheckpointHooks.Validate(decoded, 1, 1));
        decoded.Players.Add(new() { NetId = 23 });
        RefuseCheckpoint(() => CheckpointHooks.Validate(decoded, 0, 1));
    }
}
