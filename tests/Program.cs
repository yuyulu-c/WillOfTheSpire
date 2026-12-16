using System.Reflection;
using System.Runtime.Loader;
using WillOfTheSpire.Lobby;
using WillOfTheSpire.Rules;
using WillOfTheSpire.Duel;

// Only the local test executable resolves game DLLs. None are copied to the mod.
var dir = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
    .Single(a => a.Key == "GameData").Value!;
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    var path = Path.GetFullPath(Path.Combine(dir, name.Name + ".dll"));
    return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
};
Checks.Run();
foreach (var mod in args) Checks.VerifyModFolder(mod);

internal static partial class Checks
{
    private static int passed;
    private static void Assert(bool ok, string scenario)
    {
        if (!ok) throw new Exception(scenario);
        ++passed;
    }

    private static void Reject(Action attempt)
    {
        try { attempt(); }
        catch (ArgumentException) { passed++; return; }
        throw new Exception("Unexpected acceptance");
    }

    public static void Run()
    {
        var cases = new (string Name, Action Check)[]
        {
            ("Game manifest and initializer", GameChecks.Manifest),
            ("Roster and volunteer rules", Roles),
            ("Real packets and simulated host/client exchange", Network),
            ("Avatar eligibility and deck transfer", Decks),
            ("New run roster binding", Seating),
            ("Solo selection through first Will hand", Activation),
            ("Boss turns and combat piles", Turns),
            ("Two-party duel consent and turn exchange", Duel),
            ("Avatar cards, relics and turn boundaries", AvatarRules),
            ("In-process duel transport with native game packets", Loopback),
            ("Permanent deck and elite rewards", Progression),
            ("Reward and resolution message contracts", RewardWire),
            ("Merchant, camp, price and expiry rules", Stops),
            ("Upgrade, potion, power and inventory lifecycle", Inventory),
            ("Regional bosses, three-act inheritance and upgraded copies", Chapters),
            ("All 54 three-act routes with per-round card conservation", Routes),
            ("Tactics recipes, payment, retention and expiry", TacticsChecks),
            ("Twelve kits and multi-target payment packets", KitChecks),
            ("Reward cards and localized names", GrowthCards),
            ("Four 48-battle campaigns with real message serialization", Campaign),
            ("Sacrifice, lethal damage and target exclusions", Protection),
            ("Private chapter decisions, sync and reveal", PrivateDraft),
            ("Visible intents and solo challenger activation", IntentProjection),
            ("Handoff during active decisions, AI plays twelve kits", Pilot),
            ("Chest arbitration and single payment", Treasure),
            ("Pile snapshots, localization and deck ordering", PileViews),
            ("Sorted forge selection through real packets", SortedForge),
            ("Native choice slot mapping, carry and payments", ChoiceViews),
            ("Authoritative clocks and private view recovery", ClockRecovery),
            ("Private receipts after settled decisions", Receipts),
            ("Local pauses, late frames and potion confirmations", FinalAction),
            ("Portrait catalog and PNG boundaries", Portraits),
            ("Read-only routes, native map glyphs and graph limits", RouteProjection),
            ("Chapter inventory, reveal and repeatable room RNG", CheckpointInventory),
            ("Host/guest checkpoint negotiation and stale consent", CheckpointPolicy),
            ("Atomic paired saves, corruption, races and retirement", CheckpointStorage),
            ("Game JSON checkpoint and room boundary", NativeCheckpoint),
            ("Session heartbeats, stale responses and handoff", PulseRecovery),
            ("Control return across private decisions and AI payments", LiveRecovery),
            ("Native action queues with two to four projected seats", NativeQueues),
            ("Native HUD and animation contracts", GameChecks.Visuals),
            ("Harmony targets", GameChecks.Hooks)
        };
        foreach (var item in cases)
        {
            item.Check();
            Console.WriteLine("PASS  " + item.Name);
        }
        Console.WriteLine($"Passed {cases.Length} groups ({passed} rule assertions + game contract checks).");
    }

    private static void Activation()
    {
        var room = new Room(1, 1, _ => { });
        void Start(params ulong[] ids)
        {
            room.Start(DraftMode.Volunteer, ids);
            foreach (ulong id in ids.Skip(1))
                room.Handle(new DraftMessage
                {
                    Version = DraftMessage.Build, Revision = room.Revision, Kind = PacketKind.Reply
                }, id);
        }

        Start(1, 2);
        room.SelectPractice(DrillMode.Loopback);
        Assert(room.Practice is null, "draft required");
        room.Draw();
        Assert(room.Winner.HasValue && room.BindPractice([99], 99) is null, "drawing alone is not opt-in");
        foreach (var mode in Enum.GetValues<DrillMode>())
        {
            room.SelectPractice(mode);
            room.Refresh();
            var seats = room.BindPractice([99], 99) ?? throw new Exception("Lost selection " + mode);
            Assert(seats.IsSoloDrill && seats.Practice == mode && seats.Roster.Will == room.Winner,
                "selection captured without reading the dialog");
            Assert(seats.UsesLoopback == (mode != DrillMode.Direct), "correct console");
            if (!seats.UsesLoopback) continue;
            var deck = new TurnDeck(new Random(0), seats.Form);
            Assert(deck.Begin() && deck.HasPlay, "first Will turn can start");
            DuelMessage view = default;
            var link = new LoopbackLink(seats.Roster.Will, frame => view = frame);
            link.Exchange.Offer(deck, [new EnemyView("A", 25, 0, 0, 0, 0)]);
            Assert(view is { Kind: DuelKind.Turn, Round: 1, Energy: 3, Hand.Length: 5, Playable: > 0 }
                && view.Form == seats.Form, "playable first offer");
        }
        Assert(room.BindPractice([98], 99) is null && room.BindPractice([99, 1], 99) is null,
            "wrong player or roster");
        room.SelectPractice(null);
        Assert(room.BindPractice([99], 99) is null, "explicit opt-out");
        room.SelectPractice((DrillMode)100);
        Assert(room.Practice is null, "unknown mode");
        room.SelectPractice(DrillMode.Loopback);
        Start(1, 2);
        room.Draw();
        Assert(room.BindPractice([99], 99) is null, "redraft clears opt-in");
        Start(1, 2, 3);
        room.Draw();
        room.SelectPractice(DrillMode.Loopback);
        Assert(room.Winner.HasValue && room.Practice is null, "two seats only");
    }

    private static void Roles()
    {
        var draft = new Draft(0);
        Reject(() => draft.Reset(DraftMode.Random, [0,0]));
        Reject(() => draft.Reset(DraftMode.Random, [1,2]));
        Reject(() => draft.Reset(DraftMode.Random, [0,1,2,3,4]));
        draft.Reset(DraftMode.Random, [0]);
        Assert(!draft.CanDraw, "one seat");
        var rng = new Random(100);
        for (int size = 2; size <= 4; size++)
        {
            ulong[] ids = Enumerable.Range(0,size).Select(i => (ulong)i).ToArray();
            foreach (var mode in new[] { DraftMode.Random, DraftMode.Volunteer })
            for (int mask = 0; mask < (1 << size); mask++)
            {
                draft.Reset(mode, ids);
                foreach (var id in ids)
                    draft.Receive(id, draft.Revision, true, (mask & (1 << (int)id)) != 0);
                var roster = draft.Draw(rng);
                Assert(!draft.CanDraw && !roster.Climbers.Contains(roster.Will) &&
                    roster.Climbers.Count == size-1, "role isolation");
                Assert(roster.HealthPercent == new[] {100,175,250}[size-2] &&
                    roster.AllowCoopRewards == (size > 2), "scaling");
                Assert(mode == DraftMode.Random || mask == 0 || (mask & (1 << (int)roster.Will)) != 0,
                    "volunteer restriction");
            }
        }
    }

    private static void Network()
    {
        const ulong h = 0, c = 76561199000000001, d = ulong.MaxValue;
        var queue = new Queue<(ulong From, DraftMessage Message)>();
        Room New(ulong id) => new(id,h,m => queue.Enqueue((id,GameChecks.RoundTrip(m))));
        var host = New(h);
        var clients = new[] {New(c), New(d)};
        void Pump()
        {
            int remaining = 30;
            while (queue.TryDequeue(out var pair))
            {
                if (--remaining < 0) throw new Exception("Packet loop");
                if (pair.From == h)
                    foreach (var client in clients) client.Handle(pair.Message,h);
                else host.Handle(pair.Message,pair.From);
            }
        }

        host.Start(DraftMode.Volunteer,[h,c,d]);
        Assert(!host.CanDraw, "await all");
        var old = queue.Peek().Message;
        Pump();
        Assert(host.CanDraw, "handshake");
        clients[0].Volunteer(true);
        Pump();
        host.Handle(new DraftMessage { Kind = PacketKind.Acknowledge, Version = DraftMessage.Build,
            Revision = host.Revision }, c);
        Assert(host.Seats.Single(s => s.Id == c).Volunteer, "late acknowledgement preserves signup");
        host.Handle(new DraftMessage { Kind = PacketKind.Reply, Version = DraftMessage.Build,
            Revision = host.Revision - 1 }, c);
        Assert(host.Seats.Single(s => s.Id == c).Volunteer, "stale reply ignored");
        clients[0].Draw();
        Assert(clients[0].Winner is null, "host only");
        host.Draw();
        Pump();
        Assert(clients.All(x => x.Winner == c) && host.Winner == c, "same winner");
        clients[0].Handle(old,h);
        Assert(clients[0].Winner == c, "late snapshot");
        host.Start(DraftMode.Random,[h,c]);
        var bad = new DraftMessage { Kind=PacketKind.Reply, Version=99, Revision=host.Revision };
        host.Handle(bad,c);
        Assert(!host.CanDraw && host.Winner is null, "version gate");
        bad.Version = DraftMessage.Build;
        host.Handle(bad,d);
        Assert(!host.CanDraw, "not a member");
        Pump();
        Assert(host.CanDraw && clients[0].Winner is null, "new roster");
        host.Start(DraftMode.Volunteer,[h,c]);
        Pump();
        host.Volunteer(true);
        host.Draw();
        Pump();
        Assert(clients[0].Winner == 0, "zero is a valid ID");
        host.Start(DraftMode.Volunteer,[h,c,d]);
        Assert(host.Winner is null && !host.CanDraw && !host.Seats.Any(s => s.Volunteer),
            "join invalidates draft");
        Pump();
        clients[1].Refresh();
        Pump();
        Assert(host.CanDraw && clients[1].Seats.Count == 3, "late join resync");
        var forged = old;
        forged.Revision = 100;
        clients[1].Handle(forged,c);
        Assert(clients[1].Revision == host.Revision, "only host sends snapshots");
        host.Start(DraftMode.Off,[h,c]);
        Pump();
        Assert(clients[0].Mode == DraftMode.Off && !host.CanDraw, "off");
    }

    private static void Duel()
    {
        const ulong h = 0, c = 76561199000000001;
        foreach (var will in new[] {h, c})
        {
            var events = new Queue<(ulong Sender, DraftMessage Message)>();
            var host = new Room(h, h, m => events.Enqueue((h,GameChecks.RoundTrip(m))));
            var client = new Room(c, h, m => events.Enqueue((c,GameChecks.RoundTrip(m))));
            void Flush()
            {
                int budget = 40;
                while (events.TryDequeue(out var item))
                {
                    if (--budget < 0) throw new Exception("Duel handshake loop");
                    (item.Sender == h ? client : host).Handle(item.Message,item.Sender);
                }
            }
            host.Start(DraftMode.Volunteer, [h,c]);
            Flush();
            (will == h ? host : client).Volunteer(true);
            Flush();
            host.Draw();
            Flush();
            Assert(!host.DuelReady && !client.DuelReady && host.Winner == will, "opt-in only");
            host.Consent();
            Flush();
            Assert(!host.DuelReady && !client.DuelReady && host.Approved && !client.Approved,
                "one-sided opt-in");
            var request = new DraftMessage { Kind = PacketKind.Consent, Revision = host.Revision,
                Version = DraftMessage.Build };
            host.Handle(request,1234);
            request.Revision--;
            host.Handle(request,c);
            Assert(!host.DuelReady, "ignore outsider and stale consent");
            client.Consent();
            Flush();
            Assert(host.DuelReady && client.DuelReady, "agreed");
            var remote = will == h ? c : h;
            Assert(RunSeats.Bind(host.Winner,host.Seats,[h,c],remote,false) is
                { IsWill: false, Roster.Climbers.Count: 1 }, "climber has a one-person party");
            Assert(RunSeats.Bind(client.Winner,client.Seats,[c,h],will,false) is
                { IsWill: true }, "controller is not in party");

            var deck = new TurnDeck(new Random(9));
            deck.Begin();
            DuelMessage view = default;
            var wire = new TurnExchange(will, msg => view = GameChecks.RoundTrip(msg));
            EnemyView[] enemies = [new("目标甲", 32, 2, -1, 1, 0), new("Target B", 20, 0, 1, 0, 2)];
            wire.Offer(deck,enemies);
            Assert(view.Hand!.Length == 5 && view.Enemies!.Length == 2 && view.Energy == 3,
                "visible state");
            var cmd = GameChecks.RoundTrip(new DuelMessage
                { Kind = DuelKind.Play, Step = view.Step, Slot = 2, Target = 1 });
            Assert(!wire.Receive(cmd,remote) && !wire.Receive(view,will), "role and command check");
            Assert(!wire.Receive(cmd with { Slot = 5 },will) &&
                !wire.Receive(cmd with { Target = 2 },will), "invalid selection");
            Assert(wire.Receive(cmd,will) && !wire.Receive(cmd,will), "one action per step");
            Assert(wire.Take() is { Slot: 2, Target: 1 } && !wire.Take().HasValue, "once only");
            Assert(deck.TryPlay(cmd.Slot,true,out var card) && card == view.Hand[2], "consume actual card");
            wire.Offer(deck,enemies);
            Assert(view.Energy == 2 && !wire.Receive(cmd,will), "old selection ignored");
            Assert(wire.Receive(GameChecks.RoundTrip(new DuelMessage
                { Kind = DuelKind.Pass, Step = view.Step }),will), "pass");
            wire.End();
            Assert(!wire.Take().HasValue && view.Kind == DuelKind.Waiting, "expiry cancels queued action");
            wire.End(true);
            Assert(view.Kind == DuelKind.Finished, "end");
            host.Start(DraftMode.Random,[h,c]);
            Flush();
            Assert(!host.DuelReady && !client.DuelReady && !client.Approved, "reset clears opt-in");
        }
    }

    private static void Seating()
    {
        Seat[] seats = [new(0,true), new(42,true)];
        var host = RunSeats.Bind(0,seats,[42,0],0,false);
        Assert(host is { IsWill: true, IsSoloDrill: false } &&
            host.Roster.Climbers.SequenceEqual(new ulong[] {42}), "host may be Will");
        var peer = RunSeats.Bind(0,seats,[0,42],42,false);
        Assert(peer is { IsWill: false, IsSoloDrill: false } && peer.Roster.HealthPercent == 100,
            "client retains correct role");
        Assert(RunSeats.Bind(42,seats,[42,0],42,false) is { IsWill: true }, "client Will");
        Assert(RunSeats.Bind(null,seats,[42,0],0,false) is null, "draft not drawn");
        Assert(RunSeats.Bind(0,seats,[42,0,50],0,false) is null, "late join");
        Assert(RunSeats.Bind(0,seats,[43,0],0,false) is null, "seat replaced");
        Assert(RunSeats.Bind(0,seats,[42,0],88,false) is null, "no local player");
        Assert(RunSeats.Bind(0,seats,[42,0],0,true) is null, "never drill with two players");
        Assert(RunSeats.Bind(0,seats,[123],123,true) is {IsSoloDrill:true}, "independent test seats");
        Assert(RunSeats.Bind(0,[new(0,true),new(42,false)],[0,42],0,false) is null, "wrong build");
    }

    private static void Turns()
    {
        var deck = new TurnDeck(new Random(31));
        int prepareCount = 0;
        bool boosted = false;
        for (int round = 1; round <= 6; ++round)
        {
            Assert(deck.Begin() && !deck.Begin() && deck.Round == round, "prevent overlapping turns");
            Assert(deck.Energy == (boosted ? 5 : 3) && deck.Hand.Count == 5, "energy and refill");
            boosted = false;
            int targetCard = deck.Hand.ToList().FindIndex(c => c != DrillCard.Prepare);
            int before = deck.Energy;
            Assert(!deck.TryPlay(targetCard,false,out _) && deck.Energy == before && deck.Hand.Count == 5,
                "invalid target is free");
            Assert(!deck.TryPlay(-1,true,out _) && !deck.TryPlay(5,true,out _), "invalid hand index");
            int prep = deck.Hand.ToList().IndexOf(DrillCard.Prepare);
            if (prep >= 0)
            {
                Assert(deck.TryPlay(prep,false,out var card) && card == DrillCard.Prepare, "no target needed");
                prepareCount++;
                boosted = true;
            }
            while (deck.Energy > 0)
                Assert(deck.TryPlay(0,true,out _), "legal play");
            Assert(!deck.TryPlay(0,true,out _), "no overdraft");
            deck.End();
            Assert(deck.DrawCount + deck.DiscardCount + deck.ExhaustCount == 11, "pile conservation");
        }
        Assert(prepareCount == 1 && deck.ExhaustCount == 1, "exhaust persists through reshuffles");
        deck = new TurnDeck(new Random(31));
        deck.Begin();
        deck.Tick(59.5);
        Assert(deck.Active && deck.ExhaustCount == 0 && deck.Remaining == 0.5, "new fight");
        deck.Tick(0.5);
        Assert(!deck.Active && deck.Hand.Count == 0 && !deck.TryPlay(0,true,out _), "timeout");
        deck.End();
        Assert(deck.DiscardCount == 5, "late close is idempotent");
    }

    private static void Decks()
    {
        var first = Chapter.Candidates(Region.Overgrowth,Avatar.TheKin);
        Assert(first.Count == 2 && first.Contains(Avatar.Vantom), "region");
        Assert(Chapter.Candidates(Region.Glory,Avatar.Queen,Avatar.TestSubject).Single()
            == Avatar.Aeonglass, "double boss");
        Reject(() => Chapter.Candidates(Region.Hive, Avatar.Queen));
        Reject(() => Chapter.BuildDeck(Region.Hive, Avatar.Queen, []));
        Reject(() => Chapter.Candidates(Region.Glory, Avatar.Queen, Avatar.Queen));
        var a = Chapter.BuildDeck(Region.Overgrowth,Avatar.Vantom,[]).ToArray();
        Assert(a.Length == 11, "first");
        a[5] = a[5] with { Upgraded = true };
        var b = Chapter.BuildDeck(Region.Hive,Avatar.TheInsatiable,a,5,10,0,1,2);
        Assert(b.Count == 14 && b[9].Upgraded && b[9].Origin == Avatar.TheInsatiable &&
            b[10] == a[10], "second and signature");
        var c = Chapter.BuildDeck(Region.Glory,Avatar.Queen,b,9,10);
        Assert(c.Count == 10 && c[8].Upgraded && c[8].Origin == Avatar.Queen &&
            c[9].Origin == Avatar.Vantom, "third");
        Assert(Chapter.BuildDeck(Region.Glory,Avatar.Queen,b).Count == 8, "skip");
        Assert(Chapter.BuildDeck(Region.Glory,Avatar.Queen,b,0,1,2,3,4,5,6,7).Count == 16, "max");
        Reject(() => Chapter.BuildDeck(Region.Glory,Avatar.Queen,b,0,0));
        Reject(() => Chapter.BuildDeck(Region.Hive,Avatar.KaiserCrab,a,0,1,2,3,4,5));
        Reject(() => Chapter.BuildDeck(Region.Hive,Avatar.KaiserCrab,a,-1));
    }
}
