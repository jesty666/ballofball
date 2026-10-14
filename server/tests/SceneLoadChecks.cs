using System.Diagnostics;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;
using System.Reflection;

internal static class SceneLoadChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private static ByteString ReferenceHash(uint tick, IEnumerable<Entity> entities, IEnumerable<PlayerView> players)
    {
        var canonical = new CanonicalState { ServerTick = tick, View = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 } };
        canonical.Entities.Add(entities.OrderBy(entity => entity.EntityId));
        canonical.Players.Add(players.OrderBy(player => player.Slot));
        return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
    }

    private static Envelope Baseline(Entity[] entities, PlayerView[] players, int food)
    {
        var message = new Envelope { ProtocolVersion = 1, RoomId = "SCENE-LOAD", RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = 1,
            Baseline = new SceneBaseline { StateId = 1, PlayersCount = (uint)players.Length, ControlledSlot = 0,
                Mode = players.Length == 50 ? "teams" : "free", DurationTicks = 22500, WorldSize = 250 * 1024,
                FoodCapacity = (uint)food, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
                SimulationVersion = "ball-domain-network-1", View = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 },
                StateSha256 = ReferenceHash(1, entities, players) } };
        message.Baseline.Entities.Add(entities.Reverse()); message.Baseline.Players.Add(players.Reverse());
        return message;
    }

    private static Envelope Delta(uint tick, Entity[] entities, PlayerView[] players)
    {
        return new Envelope { ProtocolVersion = 1, RoomId = "SCENE-LOAD", RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = tick,
            Delta = new Ball.Network.V1.SceneDelta { BaseStateId = tick - 1, StateId = tick,
                View = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 },
                StateSha256 = ReferenceHash(tick, entities, players) } };
    }

    public static void Run()
    {
        VerifyDynamicReentry();
        VerifyPresentationBatch();
        VerifyPumpPresentation();
        VerifyRecordIsolation();
        var roster = new[] { new PlayerView { Nickname = "球友", SpawnVersion = 1 } };
        var food = new Entity { EntityId = (2ul << 32) | 1, Kind = EntityKind.Food, LifeGeneration = 1,
            X = 12345, Y = 23456, Mass = 1024, Color = 2 };
        var scene = new ReplicatedScene(); scene.Apply(Baseline([food], roster, 1));
        int version = scene.StaticFoodVersion;
        var hidden = Delta(2, [], roster);
        hidden.Delta.Removals.Add(new EntityRemoval { EntityId = food.EntityId, LifeGeneration = food.LifeGeneration, Hidden = true });
        scene.Apply(hidden);
        Check(!scene.Pellets[0].Active && scene.StaticFoodVersion > version, "AOI food exit did not invalidate rendering");
        version = scene.StaticFoodVersion;
        var returnFood = Delta(3, [food], roster); returnFood.Delta.Upserts.Add(food);
        scene.Apply(returnFood);
        Check(scene.Pellets[0].Active && scene.StaticFoodVersion > version, "Same-generation food reentry did not invalidate rendering");
        version = scene.StaticFoodVersion;
        var recolored = food.Clone(); recolored.Color = 4;
        var colorDelta = Delta(4, [recolored], roster); colorDelta.Delta.Upserts.Add(recolored); scene.Apply(colorDelta);
        Check(scene.StaticFoodVersion > version && scene.Pellets[0].Color == 4, "Food visual change did not invalidate rendering");
        var badRemoval = Delta(5, [], roster);
        badRemoval.Delta.Removals.Add(new EntityRemoval { EntityId = food.EntityId, LifeGeneration = 2 });
        try { scene.Apply(badRemoval); throw new InvalidOperationException("Wrong generation removal was accepted"); }
        catch (InvalidOperationException error) when (error.Message == "Invalid entity removal") { }
        Check(scene.StateId == 4 && scene.Pellets[0].Active, "Rejected removal changed committed state");
        scene.Apply(Delta(5, [recolored], roster));
        Check(scene.StateId == 5 && scene.Pellets[0].Active, "Staging buffer failed to recover after rejection");
        Console.WriteLine("CLIENT_FOOD_AOI_CHECKS PASS same_generation_reentry visual_change atomic_generation_rejection");

        const int bodies = 800, foods = 2850, feeds = 600, frames = 180, warmup = 20;
        var records = new Entity[bodies + foods + feeds];
        var players = Enumerable.Range(0, 50).Select(slot => new PlayerView { Slot = (uint)slot,
            Nickname = "玩家" + slot, TeamId = slot / 5 + 1, SpawnVersion = 1, Mass = 16 * 100 * 1024u }).ToArray();
        for (int index = 0; index < records.Length; index++)
        {
            bool body = index < bodies, isFood = index >= bodies && index < bodies + foods;
            int slot = body ? index : index - bodies;
            records[index] = new Entity { EntityId = ((body ? 1ul : 2ul) << 32) | (uint)(slot + 1),
                Kind = body ? EntityKind.Body : isFood ? EntityKind.Food : EntityKind.Feed,
                OwnerSlot = body ? (uint)(index / 16) : 0, LifeGeneration = (uint)(index + 1),
                X = (index * 17917) % (250 * 1024), Y = (index * 12347) % (250 * 1024),
                Mass = body ? 100 * 1024u : isFood ? 1024u : 12 * 1024u,
                VelocityX = isFood ? 0 : -512, VelocityY = isFood ? 0 : 1024, Color = body ? 0 : (uint)(index % 6),
                MergeTick = body ? 5000u : 0 };
        }
        var first = Baseline(records, players, foods);
        var messages = new Envelope[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            var changes = new List<Entity>(bodies + feeds);
            for (int index = 0; index < records.Length; index++)
            {
                if (index >= bodies && index < bodies + foods) continue;
                var moved = records[index].Clone(); moved.X = (moved.X + 11) % (250 * 1024);
                moved.Y = (moved.Y + 17) % (250 * 1024); records[index] = moved; changes.Add(moved);
            }
            messages[frame] = Delta((uint)frame + 2, records, players);
            messages[frame].Delta.Upserts.Add(changes.Reverse<Entity>());
        }
        scene = new ReplicatedScene(); scene.Apply(first);
        for (int frame = 0; frame < warmup; frame++) scene.Apply(messages[frame]);
        var timings = new double[frames - warmup];
        long allocated = GC.GetAllocatedBytesForCurrentThread(); var clock = Stopwatch.StartNew();
        for (int frame = warmup; frame < frames; frame++)
        {
            long started = Stopwatch.GetTimestamp(); scene.Apply(messages[frame]);
            timings[frame - warmup] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        clock.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(scene.StateId == frames + 1 && scene.Bodies.Count(body => body.Active) == bodies &&
            scene.Pellets.Count(pellet => pellet.Active) == foods + feeds, "Full scene load did not commit all fragments and pellets");
        Array.Sort(timings);
        Console.WriteLine("CLIENT_SCENE_LOAD_BENCH PASS bodies=" + bodies + " food=" + foods + " feeds=" + feeds +
            " measured_states=" + timings.Length + " total_ms=" + clock.Elapsed.TotalMilliseconds.ToString("F2") +
            " p95_ms=" + timings[(int)(timings.Length * .95)].ToString("F3") +
            " allocated_bytes_per_commit=" + allocated / timings.Length + " baseline_bytes=" + first.CalculateSize());

        // Identical encoded packets include protobuf parsing as well as Apply.
        var packetBytes = messages.Select(message => message.ToByteArray()).ToArray();
        using var fixtureHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        fixtureHash.AppendData(first.ToByteArray());
        foreach (var packet in packetBytes) fixtureHash.AppendData(packet);
        string fingerprint = Convert.ToHexString(fixtureHash.GetHashAndReset());
        scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(first.ToByteArray()));
        for (int frame = 0; frame < warmup; frame++) scene.Apply(Envelope.Parser.ParseFrom(packetBytes[frame]));
        allocated = GC.GetAllocatedBytesForCurrentThread(); clock.Restart();
        for (int frame = warmup; frame < frames; frame++) {
            long started = Stopwatch.GetTimestamp();
            scene.Apply(Envelope.Parser.ParseFrom(packetBytes[frame]));
            timings[frame-warmup] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        clock.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(scene.StateId == frames+1 && scene.Bodies.Count(body => body.Active) == bodies, "Encoded replay did not commit");
        Array.Sort(timings);
        Console.WriteLine("CLIENT_PACKET_REPLAY_BENCH PASS fixture_sha256="+fingerprint+
            " measured_states="+timings.Length+" total_ms="+clock.Elapsed.TotalMilliseconds.ToString("F2")+
            " p95_ms="+timings[(int)(timings.Length*.95)].ToString("F3")+
            " allocated_bytes_per_commit="+allocated/timings.Length);
    }

    private static void VerifyDynamicReentry()
    {
        var roster = new[] { new PlayerView { Nickname="motion", SpawnVersion=1 } };
        var records = new[] {
            new Entity { EntityId=(1ul<<32)|1, Kind=EntityKind.Body, LifeGeneration=1, X=10*1024, Y=20*1024, Mass=100*1024 },
            new Entity { EntityId=(2ul<<32)|1, Kind=EntityKind.Feed, LifeGeneration=1, X=11*1024, Y=21*1024, Mass=12*1024 },
            new Entity { EntityId=(3ul<<32)|1, Kind=EntityKind.Virus, LifeGeneration=1, X=12*1024, Y=22*1024, Mass=100*1024 }
        };
        var scene=new ReplicatedScene(); scene.Apply(Baseline(records,roster,0));
        var hidden=Delta(2,[],roster);
        foreach(var record in records) hidden.Delta.Removals.Add(new EntityRemoval {
            EntityId=record.EntityId, LifeGeneration=record.LifeGeneration, Hidden=true });
        scene.Apply(hidden);
        foreach(var record in records) { record.X+=100*1024; record.Y+=80*1024; }
        var returned=Delta(3,records,roster); returned.Delta.Upserts.Add(records); scene.Apply(returned);
        Check(scene.Bodies[0].Previous.X==scene.Bodies[0].Position.X &&
            scene.Bodies[0].Previous.Y==scene.Bodies[0].Position.Y,
            "AOI body reentry interpolated from hidden position");
        Check(scene.Pellets[0].Previous.X==scene.Pellets[0].Position.X &&
            scene.Pellets[0].Previous.Y==scene.Pellets[0].Position.Y,
            "AOI feed reentry interpolated from hidden position");
        Check(scene.VirusPrevious[0].X==scene.Viruses[0].X && scene.VirusPrevious[0].Y==scene.Viruses[0].Y,
            "AOI virus reentry interpolated from hidden position");
        foreach(var record in records) record.X+=1024;
        var moved=Delta(4,records,roster); moved.Delta.Upserts.Add(records); scene.Apply(moved);
        Check(scene.Bodies[0].Previous.X==110 && scene.Pellets[0].Previous.X==111 && scene.VirusPrevious[0].X==112,
            "Continuous movement lost interpolation after AOI reentry");
        Console.WriteLine("CLIENT_DYNAMIC_AOI_CHECKS PASS body_feed_virus_same_generation_reentry continuous_motion");
    }

    private static void VerifyPresentationBatch()
    {
        var roster=new[] { new PlayerView { Nickname="batch", SpawnVersion=1 } };
        var records=new[] {
            new Entity { EntityId=(1ul<<32)|1, Kind=EntityKind.Body, LifeGeneration=1, X=10*1024, Y=20*1024, Mass=100*1024 },
            new Entity { EntityId=(2ul<<32)|1, Kind=EntityKind.Feed, LifeGeneration=1, X=10*1024, Y=20*1024, Mass=12*1024 },
            new Entity { EntityId=(3ul<<32)|1, Kind=EntityKind.Virus, LifeGeneration=1, X=10*1024, Y=20*1024, Mass=100*1024 }
        };
        var scene=new ReplicatedScene(); scene.Apply(Baseline(records,roster,0));
        void Move(uint tick,int x) {
            foreach(var record in records) record.X=x*1024;
            var delta=Delta(tick,records,roster); delta.Delta.Upserts.Add(records); scene.Apply(delta);
        }
        Move(2,14);
        scene.BeginPresentationFrame(.25f);
        Move(3,18); Move(4,22); Move(5,26); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==11 && scene.Pellets[0].Previous.X==11 && scene.VirusPrevious[0].X==11,
            "Burst skipped the previous displayed position");
        Check(scene.Bodies[0].Position.X==26 && scene.Pellets[0].Position.X==26 && scene.Viruses[0].X==26,
            "Presentation batch changed authoritative targets");
        scene.BeginPresentationFrame(.5f); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==11, "Idle frame restarted interpolation");

        scene.BeginPresentationFrame(.5f);
        var rejected=Delta(6,records,roster); rejected.Delta.StateSha256=ByteString.CopyFrom(new byte[32]);
        Reject(scene,rejected,"Scene hash mismatch"); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==11, "Rejected state changed presentation history");
        scene.BeginPresentationFrame(.5f); Move(6,30); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==18.5f, "Next commit did not continue the displayed trajectory");

        scene.BeginPresentationFrame(.5f);
        var hidden=Delta(7,[],roster);
        foreach(var record in records) hidden.Delta.Removals.Add(new EntityRemoval {
            EntityId=record.EntityId, LifeGeneration=record.LifeGeneration, Hidden=true });
        scene.Apply(hidden); Move(8,100); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==100 && scene.Pellets[0].Previous.X==100 && scene.VirusPrevious[0].X==100,
            "Hidden and reentered entity bridged presentation history within a burst");

        scene.BeginPresentationFrame(.5f);
        foreach(var record in records) record.LifeGeneration++;
        Move(9,120); Move(10,124); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==120 && scene.Pellets[0].Previous.X==120 && scene.VirusPrevious[0].X==120,
            "Reused slot inherited a retired life's displayed point");

        scene.BeginPresentationFrame(.5f);
        var eaten=Delta(11,[],roster);
        foreach(var record in records) eaten.Delta.Removals.Add(new EntityRemoval {
            EntityId=record.EntityId, LifeGeneration=record.LifeGeneration });
        scene.Apply(eaten); scene.EndPresentationFrame();
        Check(!scene.Bodies[0].Active && !scene.Pellets[0].Active && !scene.VirusActive[0],
            "Presentation batch revived consumed entities");
        records=records.Concat(new[] {
            new Entity { EntityId=(1ul<<32)|2, Kind=EntityKind.Body, LifeGeneration=1, X=125*1024, Y=20*1024, Mass=50*1024 },
            new Entity { EntityId=(2ul<<32)|2, Kind=EntityKind.Feed, LifeGeneration=1, X=126*1024, Y=20*1024, Mass=12*1024 }
        }).ToArray();
        scene.BeginPresentationFrame(1); var spawned=Delta(12,records,roster); spawned.Delta.Upserts.Add(records);
        scene.Apply(spawned); scene.EndPresentationFrame();
        Check(scene.Bodies[1].Previous.X==125 && scene.Pellets[1].Previous.X==126,
            "New split/feed interpolated from an empty slot");

        scene.BeginPresentationFrame(.5f);
        var baseline=Baseline(records,roster,0); baseline.BaselineId=2; baseline.ServerTick=baseline.Baseline.StateId=13;
        baseline.Baseline.StateSha256=ReferenceHash(13,records,roster); scene.Apply(baseline); scene.EndPresentationFrame();
        Check(scene.Bodies[0].Previous.X==scene.Bodies[0].Position.X && scene.Pellets[0].Previous.X==scene.Pellets[0].Position.X,
            "Replacement baseline reused prior presentation history");
        var next=Delta(14,records,roster); next.BaselineId=2; scene.Apply(next);
        Check(scene.StateId==14, "Presentation history corrupted canonical hashing");
        scene.BeginPresentationFrame(.5f); scene.EndPresentationFrame();
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) { scene.BeginPresentationFrame(.5f); scene.EndPresentationFrame(); }
        Check(GC.GetAllocatedBytesForCurrentThread()==allocated, "Presentation buffers allocated after warmup");
        Console.WriteLine("CLIENT_PRESENTATION_BATCH_CHECKS PASS burst_continuity rejection hidden_reentry life_reuse removal split_feed baseline canonical_hash zero_steady_allocations");
    }

    private static void VerifyPumpPresentation()
    {
        var roster=new[] { new PlayerView { Nickname="pump", SpawnVersion=1 } };
        var record=new Entity { EntityId=(1ul<<32)|1, LifeGeneration=1, X=10*1024, Y=20*1024, Mass=100*1024 };
        using var connection=new RoomConnection(); connection.Scene.Apply(Baseline([record],roster,0));
        var receivedType=typeof(RoomConnection).GetNestedType("Received",BindingFlags.NonPublic)!;
        var queue=typeof(RoomConnection).GetField("incoming",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(connection)!;
        var enqueue=queue.GetType().GetMethod("Enqueue")!;
        void Enqueue(uint tick,int x,bool invalidHash=false) {
            record.X=x*1024; var delta=Delta(tick,[record],roster); delta.Delta.Upserts.Add(record.Clone());
            if(invalidHash) delta.Delta.StateSha256=ByteString.CopyFrom(new byte[32]);
            var received=Activator.CreateInstance(receivedType)!;
            receivedType.GetField("Message")!.SetValue(received,delta);
            receivedType.GetField("Bytes")!.SetValue(received,0);
            enqueue.Invoke(queue,[received]);
        }
        Enqueue(2,14); connection.Pump();
        Enqueue(3,18); Enqueue(4,22); Enqueue(5,26); connection.Pump(.25f);
        Check(connection.Failure==null && !connection.Resynchronizing && connection.Scene.StateId==5 &&
            connection.Scene.Bodies[0].Previous.X==11 && connection.Scene.Bodies[0].Position.X==26,
            "Pump did not preserve displayed history across queued deltas");
        connection.Pump(.5f);
        Check(connection.Scene.Bodies[0].Previous.X==11,"Empty Pump restarted presentation");
        var outgoing=typeof(RoomConnection).GetField("outgoing",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(connection)!;
        byte[][] QueuedBytes() => ((Array)outgoing.GetType().GetMethod("ToArray")!.Invoke(outgoing,null)!).Cast<object>()
            .Select(item => (byte[])item.GetType().GetField("Bytes")!.GetValue(item)!).ToArray();
        var acknowledgments=QueuedBytes();
        Check(acknowledgments.Length==2 && acknowledgments.Select(bytes=>Envelope.Parser.ParseFrom(bytes).Committed.StateId)
            .SequenceEqual(new uint[] { 2,5 }), "Pump did not acknowledge the latest validated state cumulatively");
        Enqueue(6,30); Enqueue(7,34,true); connection.Pump(.5f);
        acknowledgments=QueuedBytes();
        Check(connection.Resynchronizing && connection.Scene.StateId==6 && connection.Scene.Bodies[0].Position.X==30 &&
            acknowledgments.Select(bytes=>Envelope.Parser.ParseFrom(bytes)).Where(message=>message.Committed!=null)
                .Select(message=>message.Committed.StateId).SequenceEqual(new uint[] {2,5,6}),
            "Cumulative ACK included a rejected state or lost the last validated commit");
        Console.WriteLine("CLIENT_PUMP_PRESENTATION_CHECKS PASS queued_deltas displayed_continuity idle_frame cumulative_validated_acks rejected_state_not_acked");
    }

    private static T UnknownField<T>(T value, MessageParser<T> parser) where T : IMessage<T>
    {
        using var buffer = new MemoryStream();
        buffer.Write(value.ToByteArray());
        using (var output = new CodedOutputStream(buffer, true)) {
            output.WriteTag(99, WireFormat.WireType.Varint); output.WriteUInt32(7); output.Flush();
        }
        return parser.ParseFrom(buffer.ToArray());
    }

    private static void Reject(ReplicatedScene scene, Envelope message, string reason)
    {
        uint state = scene.StateId; float position = scene.Bodies[0].Position.X;
        string name = scene.Names[0]; int foodVersion = scene.StaticFoodVersion;
        try { scene.Apply(message); throw new InvalidOperationException("Accepted invalid candidate: " + reason); }
        catch (InvalidOperationException error) when (error.Message == reason) { }
        Check(scene.StateId == state && scene.Bodies[0].Position.X == position && scene.Names[0] == name &&
            scene.StaticFoodVersion == foodVersion, "Rejected candidate changed visible state: " + reason);
    }

    private static void VerifyRecordIsolation()
    {
        var records = new[] {
            new Entity { EntityId=(1ul<<32)|1, LifeGeneration=1, Kind=EntityKind.Body, X=10240, Y=20480,
                VelocityX=512, VelocityY=-1024, Mass=100*1024, Color=3, MergeTick=700 },
            new Entity { EntityId=(2ul<<32)|1, LifeGeneration=1, Kind=EntityKind.Food, X=12345, Y=23456,
                Mass=1024, Color=2 },
            new Entity { EntityId=(2ul<<32)|2, LifeGeneration=1, Kind=EntityKind.Feed, X=32100, Y=43200,
                VelocityX=-512, VelocityY=1024, Mass=12*1024, Color=5 },
            new Entity { EntityId=(3ul<<32)|1, LifeGeneration=1, Kind=EntityKind.Virus, X=50100, Y=60300, Mass=100*1024 }
        };
        var roster = new[] { new PlayerView { Nickname="record isolation", Mass=100*1024, SpawnVersion=3, RespawnTicks=7, Bot=true } };
        var scene = new ReplicatedScene();
        var initial = Baseline(records.Select(e=>e.Clone()).ToArray(), roster.Select(p=>p.Clone()).ToArray(), 1);
        scene.Apply(initial);
        initial.Baseline.Entities[0].Mass=0; initial.Baseline.Players[0].Nickname="source changed";
        initial.Baseline.View.MaxX=1;
        scene.Apply(Delta(2,records,roster));
        Check(scene.Bodies[0].Position.X==10 && scene.Names[0]==roster[0].Nickname && scene.View.MaxX==250*1024,
            "Source baseline alias changed private state");

        for(uint tick=3;tick<=102;tick++)
        {
            bool populated=tick%2!=0;
            var next=records.Select(e=>e.Clone()).ToArray();
            foreach(var entity in next) {
                entity.X=populated?20480:0; entity.Y=populated?30720:0;
                entity.VelocityX=populated?1234:0; entity.VelocityY=populated?-987:0;
                entity.Mass=populated?15*1024u:1024u; entity.Color=populated?4u:0u;
                entity.MergeTick=populated?800u:0u; entity.LifeGeneration=populated?tick:tick-1;
            }
            var nextRoster=new[] { new PlayerView { Nickname=populated?"new name":"", Mass=populated?15*1024u:0u,
                SpawnVersion=populated?tick:0u, RespawnTicks=populated?4u:0u, Bot=populated } };
            var message=Delta(tick,next,nextRoster);
            message.Delta.Upserts.Add(next.Select(e=>e.Clone())); message.Delta.Players.Add(nextRoster[0].Clone());
            if(tick==3) {
                var unknownEntity=message.Clone();
                unknownEntity.Delta.Upserts[0]=UnknownField(unknownEntity.Delta.Upserts[0],Entity.Parser);
                Reject(scene,unknownEntity,"Unknown canonical entity fields");
                var unknownPlayer=message.Clone();
                unknownPlayer.Delta.Players[0]=UnknownField(unknownPlayer.Delta.Players[0],PlayerView.Parser);
                Reject(scene,unknownPlayer,"Unknown canonical player fields");
                var unknownView=message.Clone(); unknownView.Delta.View=UnknownField(unknownView.Delta.View,ViewRect.Parser);
                Reject(scene,unknownView,"Unknown canonical view fields");
            }
            if(tick%10==0) {
                var bad=message.Clone(); bad.Delta.StateSha256=ByteString.CopyFrom(new byte[32]);
                Reject(scene,bad,"Scene hash mismatch");
            }
            scene.Apply(message);
            Check(scene.Bodies[0].Position.X==next[0].X/1024f && scene.Bodies[0].Velocity.X==next[0].VelocityX/1024f &&
                scene.Bodies[0].MergeAt==next[0].MergeTick*MatchConfig.Step && scene.Pellets[0].Color==next[1].Color &&
                scene.Names[0]==nextRoster[0].Nickname && scene.SpawnVersions[0]==nextRoster[0].SpawnVersion,
                "Record replacement retained stale scalar fields");
            foreach(var entity in message.Delta.Upserts) { entity.Mass=0; entity.X=-1; }
            message.Delta.Players[0].Nickname="mutated after Apply"; message.Delta.View.MaxX=1;
            records=next; roster=nextRoster;
        }
        scene.Apply(Delta(103,records,roster));
        Check(scene.StateId==103 && scene.Names[0]=="", "Source delta alias corrupted a later commit");

        var replacement=Baseline(records,roster,1); replacement.BaselineId=2;
        replacement.ServerTick=replacement.Baseline.StateId=104;
        replacement.Baseline.StateSha256=ReferenceHash(104,records,roster);
        var badReplacement=replacement.Clone(); badReplacement.Baseline.StateSha256=ByteString.CopyFrom(new byte[32]);
        Reject(scene,badReplacement,"Scene hash mismatch"); scene.Apply(replacement);
        var nextDelta=Delta(105,records,roster); nextDelta.BaselineId=2; scene.Apply(nextDelta);
        Check(scene.BaselineId==2 && scene.StateId==105, "Rejected baseline prevented subsequent baseline/delta recovery");
        Console.WriteLine("CLIENT_RECORD_ISOLATION_CHECKS PASS source_mutation scalar_reset unknown_fields rejected_delta_and_baseline_recovery");
    }
}
