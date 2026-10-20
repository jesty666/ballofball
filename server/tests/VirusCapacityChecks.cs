using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;

public static class VirusCapacityChecks
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static readonly JsonSerializerOptions Json=new(){IncludeFields=true,IgnoreReadOnlyProperties=true};
    private static readonly PlayerCommand Keep=new(){KeepLastDirection=true};
    private static int checks;
    private static readonly (InteractionSchedule Schedule,DecayPolicy Decay)[] Policies={
        (InteractionSchedule.LegacyGlobal,DecayPolicy.Legacy),(InteractionSchedule.MainPerBallV1,DecayPolicy.Legacy),
        (InteractionSchedule.LegacyGlobal,DecayPolicy.SporeFloor30),(InteractionSchedule.MainPerBallV1,DecayPolicy.SporeFloor30)};

    public static void Run()
    {
        checks=0;
        CheckPolicies();CheckNativeBoundaries();CheckNewbornAndReuse();CheckLegacySnapshotsAndPending();
        CheckCheckpointAndReplay();CheckHighSlotAI();CheckAtomicRejection();CheckCapacityLimit();CheckLegacyBytes();
        Console.WriteLine($"VIRUS_CAPACITY_CHECKS PASS checks={checks} native_boundaries=63,64,128 native_multifeed=121+107 " +
            "newborn_phase life_reuse legacy_snapshot pending1100 exact_restore ai_high_slot atomic_restore full_replay native_trailer legacy_bytes");
    }
    private static MatchConfig Config(InteractionSchedule schedule=InteractionSchedule.MainPerBallV1,
        DecayPolicy decay=DecayPolicy.Legacy,VirusCapacityPolicy capacity=VirusCapacityPolicy.ExpandBlocks64V1,bool dynamic=true)
        =>new(GameMode.Free,seed:1973,players:2,foodCount:0,minimumViruses:0,uniformStartMass:true,
            dynamicFeedExpansion:dynamic,interactions:schedule,decay:decay,virusCapacity:capacity);
    private static MatchSimulation World(MatchConfig? config=null)
    {
        var simulation=new MatchSimulation(config??Config());
        for(int owner=0;owner<simulation.Config.Players;owner++)simulation.SetHumanControlled(owner,true);
        return simulation;
    }
    private static MatchSimulation Empty(InteractionSchedule schedule=InteractionSchedule.MainPerBallV1,
        VirusCapacityPolicy capacity=VirusCapacityPolicy.ExpandBlocks64V1)
    {
        var simulation=World(Config(schedule,capacity:capacity));Array.Clear(simulation.Bodies);Array.Clear(simulation.Pellets);
        typeof(MatchSimulation).GetField("worldEntityGeneration",Private)!.SetValue(simulation,10000);
        return simulation;
    }
    private static object? Invoke(MatchSimulation simulation,string name,params object[] arguments)
    {
        try{return typeof(MatchSimulation).GetMethod(name,Private)!.Invoke(simulation,arguments);}
        catch(TargetInvocationException e)when(e.InnerException!=null){ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
    }
    private static void Grow(MatchSimulation simulation,int capacity)=>Invoke(simulation,"EnsureVirusCapacity",capacity);
    private static void Wheel(MatchSimulation simulation,int slot,int life,float mass=100,float x=180,float y=180)
    {
        simulation.VirusActive[slot]=true;simulation.VirusMass[slot]=mass;simulation.VirusGenerations[slot]=life;
        simulation.Viruses[slot]=simulation.VirusPrevious[slot]=new V2(x,y);simulation.VirusVelocity[slot]=new V2();
    }
    private static void Feed(MatchSimulation simulation,int slot,int life,float x=100.1f,float y=100.1f,float vx=1,float vy=0)
        =>simulation.Pellets[simulation.Config.FoodCount+slot]=new Pellet{Active=true,Mass=14,LifeGeneration=life,SpawnTick=-1,
            Position=new V2(x,y),Previous=new V2(x,y),Velocity=new V2(vx,vy)};
    private static void Advance(MatchSimulation simulation)
    {
        if(simulation.Config.Interactions==InteractionSchedule.MainPerBallV1)Invoke(simulation,"AdvanceMainWorldProjectiles");
        else Invoke(simulation,"FeedViruses");
    }
    private static int Active(MatchSimulation simulation)=>simulation.VirusActive.Count(a=>a);
    private static byte[] Hash(MatchSimulation simulation){using var hasher=new ReplayStateHasher();return hasher.Hash(simulation);}
    private static byte[] Hash(MatchConfig config,MatchSimulationCheckpoint checkpoint){using var hasher=new ReplayStateHasher();return hasher.Hash(config,checkpoint);}
    private static void Check(bool value,string reason){checks++;if(!value)throw new InvalidOperationException("Virus capacity: "+reason);}
    private static void Near(float actual,float expected,string reason)=>Check(Math.Abs(actual-expected)<.0004f,$"{reason}: {actual} != {expected}");
    private static void Reject<T>(Action action,string reason)where T:Exception
    {try{action();}catch(T){checks++;return;}throw new InvalidOperationException("Virus capacity: "+reason);}

    private static void CheckPolicies()
    {
        Check(new MatchConfig(GameMode.Free).VirusCapacity==VirusCapacityPolicy.Legacy64,"Default configuration changed");
        Check(TrainingCampRules.CreateConfiguration().VirusCapacity==VirusCapacityPolicy.Legacy64,"Historical training factory changed");
        Check(TrainingCampRules.CreateConfiguration(VirusCapacityPolicy.ExpandBlocks64V1).VirusCapacity==VirusCapacityPolicy.ExpandBlocks64V1,"Training opt-in lost");
        foreach(var policy in new[]{(VirusCapacityPolicy)(-1),(VirusCapacityPolicy)2})
        {
            Reject<ArgumentOutOfRangeException>(()=>Config(capacity:policy),"Unknown constructor policy accepted");
            Reject<ArgumentOutOfRangeException>(()=>VirusCapacityRules.GetCapacityLimit(policy),"Unknown policy limit accepted");
        }
        foreach(int count in new[]{0,1,63,65,127,9999,10001,int.MaxValue})
            Check(!VirusCapacityRules.IsValidCapacity(VirusCapacityPolicy.ExpandBlocks64V1,count),"Malformed capacity shape accepted");
        foreach(int count in new[]{64,128,192,9984,10000})
            Check(VirusCapacityRules.IsValidCapacity(VirusCapacityPolicy.ExpandBlocks64V1,count),"Legal V1 capacity rejected");
        Check(VirusCapacityRules.IsValidCapacity(VirusCapacityPolicy.Legacy64,64)&&!VirusCapacityRules.IsValidCapacity(VirusCapacityPolicy.Legacy64,128),"Legacy capacity changed");
        foreach(var policy in Policies)
        {
            var legacy=World(Config(policy.Schedule,policy.Decay,VirusCapacityPolicy.Legacy64));
            var expanded=World(Config(policy.Schedule,policy.Decay));
            Check(legacy.Viruses.Length==64&&expanded.Viruses.Length==64,"Capacity selected by another physics policy");
            Check(!SimulationStateCodec.ConfigurationFingerprint(legacy.Config).SequenceEqual(SimulationStateCodec.ConfigurationFingerprint(expanded.Config)),"Capacity missing from configuration identity");
        }
    }
    private static void CheckNativeBoundaries()
    {
        // Frozen original ARM64 output: wheel-capacity-native.json SHA256
        // A2C3585EA256F9490D27B6A643EC08AA2CFC2B4BAFE473429E4D1A7426396B9C.
        foreach(var row in new (int Before,int Feeds,int After,int Capacity,long ParentRaw,long ChildRaw)[]{(63,1,64,64,112197632L,112197632L),
            (64,1,65,128,112197632L,112197632L),(128,1,129,192,112197632L,112197632L),
            (64,2,65,128,126877696L,112197632L)})
        {
            var simulation=Empty();Grow(simulation,row.Before);
            typeof(MatchSimulation).GetField("worldEntityGeneration",Private)!.SetValue(simulation,1000+row.Before);
            for(int slot=0;slot<row.Before;slot++)Wheel(simulation,slot,1001+slot);
            Wheel(simulation,0,1001,200,100.1f,100.1f);
            byte[] random=simulation.CaptureCheckpoint().RandomOperations;
            for(int feed=0;feed<row.Feeds;feed++)Feed(simulation,feed,10+feed,vx:feed==0?1:0,vy:feed==1?1:0);
            Advance(simulation);
            Check(Active(simulation)==row.After&&simulation.Viruses.Length==row.Capacity,"Original native capacity boundary differs");
            Check(simulation.VirusMass[0]==row.ParentRaw/1048576f&&simulation.VirusMass[row.Before]==row.ChildRaw/1048576f,"Original native parent/child mass differs");
            Check(simulation.VirusGenerations[row.Before]==1001+row.Before,"Birth did not allocate a fresh ID");
            Check(random.SequenceEqual(simulation.CaptureCheckpoint().RandomOperations),"Storage growth consumed RNG");
            for(int slot=0;slot<row.Before;slot++)Check(simulation.VirusGenerations[slot]==1001+slot,"Growth rewrote existing life IDs");
            Near(simulation.VirusVelocity[row.Before].X,32.04245853424072f,"New child velocity differs");
            Near(simulation.Viruses[row.Before].X,102.2549877166748f,"New child birth position differs");
            if(row.Feeds==2)Near(simulation.VirusVelocity[0].Y,9.287351608276367f,"Second feed did not apply to mother");
            foreach(int slot in Enumerable.Range(0,row.Feeds))Check(!simulation.Pellets[slot].Active,"Accepted feed remains active");
        }
        foreach(var policy in Policies)
        {
            var legacy=Empty(policy.Schedule,VirusCapacityPolicy.Legacy64);
            for(int slot=0;slot<64;slot++)Wheel(legacy,slot,1001+slot);
            Wheel(legacy,0,1001,200,100.1f,100.1f);Feed(legacy,0,10);Advance(legacy);
            Check(legacy.Viruses.Length==64&&Active(legacy)==64&&legacy.VirusMass[0]==214,"Legacy full-pool behavior changed");
            var expanded=Empty(policy.Schedule);for(int slot=0;slot<64;slot++)Wheel(expanded,slot,1001+slot);
            Wheel(expanded,0,1001,200,100.1f,100.1f);Feed(expanded,0,10);Advance(expanded);
            Check(expanded.Viruses.Length==128&&Active(expanded)==65&&expanded.VirusMass[0]==107,"V1 depends on interaction/decay selection");
        }
    }
    private static void CheckNewbornAndReuse()
    {
        var simulation=Empty();for(int slot=0;slot<64;slot++)Wheel(simulation,slot,1001+slot);
        Wheel(simulation,0,1001,200,100.1f,100.1f);Feed(simulation,0,10);Feed(simulation,1,11,x:104,vx:0);
        Advance(simulation);
        Check(simulation.Pellets[1].Active&&simulation.VirusMass[64]==107,"Newborn ate during the captured birth phase");
        Check(simulation.Viruses[64].X==simulation.VirusPrevious[64].X&&simulation.Viruses[64].Y==simulation.VirusPrevious[64].Y,"Newborn flew during birth phase");
        var player=simulation.Bodies[0];player.Active=true;player.Owner=0;player.Generation=1;player.OrderKey=1;player.Mass=300;
        player.Position=player.Previous=simulation.Viruses[64];simulation.Bodies[0]=player;
        Invoke(simulation,"PrepareMainInteractionGrids");Invoke(simulation,"ResolveMainGridIngestion",0);
        Check(!simulation.VirusActive[64],"Later player grid omitted the high-slot newborn");
        simulation=Empty();
        for(int birth=0;birth<65;birth++)Check(simulation.ApplySceneDelta(SceneDelta.AddWheel(birth,180,180,100)),"Scene AddWheel failed to grow");
        int old1=simulation.VirusGenerations[1],old3=simulation.VirusGenerations[3];
        simulation.VirusActive[1]=simulation.VirusActive[3]=false;
        Check(simulation.ApplySceneDelta(SceneDelta.AddWheel(100,100,100,100))&&simulation.ApplySceneDelta(SceneDelta.AddWheel(101,100,100,100)),"Freed slots were not reused");
        Check(simulation.Viruses.Length==128&&simulation.VirusGenerations[1]>old1&&simulation.VirusGenerations[3]>old3&&simulation.VirusGenerations[1]!=simulation.VirusGenerations[3],"Reuse inherited an old life or grew a nonfull pool");
        simulation.Viruses[1]=simulation.VirusPrevious[1]=simulation.Viruses[64]=simulation.VirusPrevious[64]=new V2(100.1f,100.1f);
        Feed(simulation,0,7);Advance(simulation);
        Check(simulation.VirusMass[64]==114&&simulation.VirusMass[1]==100,"Reused low slot overtook an older high-slot life");
    }
    private static void CheckLegacySnapshotsAndPending()
    {
        var simulation=Empty(InteractionSchedule.LegacyGlobal);Grow(simulation,128);
        simulation.VirusMass[0]=200;simulation.Viruses[0]=new V2(100.1f,100.1f);
        Wheel(simulation,64,1,100,200,200);Feed(simulation,0,2);Advance(simulation);
        Check(simulation.Pellets[0].Active&&simulation.VirusMass[0]==200,"Slot64 aliased the inactive slot0 snapshot bit");
        Feed(simulation,0,2,x:200,y:200);Advance(simulation);
        Check(!simulation.Pellets[0].Active&&simulation.VirusMass[64]==114,"High-slot legacy life was not traversed");
        simulation=Empty(InteractionSchedule.LegacyGlobal);Grow(simulation,1100);Invoke(simulation,"EnsureDynamicFeedCapacity",1100);
        for(int slot=0;slot<1100;slot++)
        {
            float x=5+(slot%35)*7,y=5+(slot/35)*7;
            Wheel(simulation,slot,slot+1,200,x,y);Feed(simulation,slot,2000+slot,x,y,vx:0);
        }
        Advance(simulation);
        Check(Active(simulation)==2200&&simulation.Viruses.Length==2240,"More than1024 pending breaks lost children");
        Check(Enumerable.Range(0,1100).All(slot=>simulation.VirusMass[slot]==107)&&
            simulation.Pellets.Take(1100).All(p=>!p.Active),"Large pending batch changed per-parent mass or consumption");
        Check(((int[])typeof(MatchSimulation).GetField("wheelBreakSlots",Private)!.GetValue(simulation)!).Length>=1100,"Pending scratch did not grow");
    }
    private static void CheckCheckpointAndReplay()
    {
        foreach(var policy in Policies)foreach(int capacity in new[]{64,128,192,10000})foreach(bool native in new[]{false,true})
        {
            var simulation=World(Config(policy.Schedule,policy.Decay));Grow(simulation,capacity);
            if(native)simulation.Step(new[]{Native(),Keep});
            typeof(MatchSimulation).GetField("worldEntityGeneration",Private)!.SetValue(simulation,10000);
            simulation.VirusMass[capacity-1]=17;simulation.VirusGenerations[capacity-1]=99;
            simulation.Viruses[capacity-1]=new V2(23,24);simulation.VirusPrevious[capacity-1]=new V2(22,24);
            var checkpoint=JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(simulation.CaptureCheckpoint(),Json),Json)!;
            var restored=World(simulation.Config);restored.RestoreCheckpoint(checkpoint);
            Check(restored.Viruses.Length==capacity&&Hash(restored).SequenceEqual(Hash(simulation))&&Hash(simulation.Config,checkpoint).SequenceEqual(Hash(simulation)),"Exact checkpoint/hash roundtrip differs");
            Check(restored.VirusMass[capacity-1]==17&&restored.VirusPrevious[capacity-1].X==22,"Inactive slot history lost");
            var bytes=SimulationBaseline.Capture(simulation,5,2).Encode();var decoded=SimulationBaseline.Decode(bytes);
            Check(bytes.SequenceEqual(decoded.Encode())&&Hash(decoded.Restore()).SequenceEqual(Hash(simulation)),"Full baseline roundtrip differs");
            Check(decoded.Restore().Viruses.Length==capacity,"Baseline compacted inactive capacity");
            using var recorder=new SimulationFrameRecorder(simulation,7,1);using var replay=new ConfirmedSimulationReplay(7);
            Check(replay.InstallBaseline(recorder.CaptureBaseline()),"V1 confirmed baseline rejected");
            for(int tick=0;tick<3;tick++)
            {
                var frame=recorder.Step(new[]{Keep,Keep});
                Check(replay.Receive(SimulationFrame.Decode(frame.Encode())).Disposition==SimulationReplayDisposition.Applied&&
                    replay.PhysicsHash.SequenceEqual(Hash(simulation)),"V1 confirmed frame/hash differs");
            }
        }
        var fresh=World();var small=fresh.CaptureCheckpoint();var grown=World();Grow(grown,192);grown.RestoreCheckpoint(small);
        Check(grown.Viruses.Length==64&&Hash(grown).SequenceEqual(Hash(fresh)),"Restoring64 into192 retained live capacity");
        Grow(grown,65);Check(grown.Viruses.Length==128,"Growth after exact shrinking skipped a block");
        var team=World(new MatchConfig(GameMode.Teams,players:40,foodCount:0,minimumViruses:18,aiDifficulty:BotDifficulty.High,
            interactions:InteractionSchedule.MainPerBallV1,decay:DecayPolicy.SporeFloor30,virusCapacity:VirusCapacityPolicy.ExpandBlocks64V1));
        byte[] longest=SimulationBaseline.Capture(team,9,1).Encode();int ruleLength=BinaryPrimitives.ReadInt32LittleEndian(longest.AsSpan(24));
        Check(ruleLength>128&&ruleLength<=256&&SimulationBaseline.Decode(longest).Restore().Config.VirusCapacity==VirusCapacityPolicy.ExpandBlocks64V1,"Longest legal rule suffix cannot read its own baseline");
        byte[] valid=SimulationBaseline.Capture(fresh,1,1).Encode();
        Reject<InvalidDataException>(()=>SimulationBaseline.Decode(valid[..^1]),"Truncated V1 baseline accepted");
        Reject<InvalidDataException>(()=>SimulationBaseline.Decode(valid.Concat(new byte[]{0}).ToArray()),"Trailing V1 baseline accepted");
        byte[] bad=(byte[])valid.Clone();int suffix=Find(bad,Encoding.UTF8.GetBytes("-viruspool1"));bad[suffix+10]=(byte)'2';
        Reject<InvalidDataException>(()=>SimulationBaseline.Decode(bad),"Unknown capacity suffix accepted");
    }
    private static void CheckHighSlotAI()
    {
        var config=new MatchConfig(GameMode.Teams,players:10,foodCount:0,minimumViruses:0,aiDifficulty:BotDifficulty.High,
            interactions:InteractionSchedule.MainPerBallV1,virusCapacity:VirusCapacityPolicy.ExpandBlocks64V1);
        var source=World(config);Grow(source,192);var checkpoint=source.CaptureCheckpoint();checkpoint.WorldEntityGeneration=1000;
        checkpoint.BotPlans[0].Goal=BotGoal.Harvest;checkpoint.BotPlans[0].Target=128;checkpoint.BotPlans[0].TargetGeneration=100;
        checkpoint.BotTeamPlans[0].Virus=128;checkpoint.BotTeamPlans[0].VirusGeneration=100;
        var restored=World(config);restored.RestoreCheckpoint(checkpoint);
        Check(restored.Viruses.Length==192&&restored.CaptureCheckpoint().BotPlans[0].Target==128,"Valid high-slot AI candidate rejected against old live64");
        byte[] baseline=SimulationBaseline.Capture(restored,1,1).Encode();
        Check(SimulationBaseline.Decode(baseline).Restore().CaptureCheckpoint().BotTeamPlans[0].Virus==128,"AI high-slot pair plan lost in full replay");
        checkpoint.BotPlans[0].Target=192;byte[] before=Hash(restored);var arrays=Arrays(restored);
        Reject<ArgumentException>(()=>restored.RestoreCheckpoint(checkpoint),"Out-of-candidate AI target accepted");
        Check(before.SequenceEqual(Hash(restored))&&arrays.Zip(Arrays(restored)).All(pair=>ReferenceEquals(pair.First,pair.Second)),"Invalid AI candidate mutated live state");
    }
    private static void ResizeCheckpoint(MatchSimulationCheckpoint c,int capacity)
    {
        Array.Resize(ref c.Viruses,capacity);Array.Resize(ref c.VirusPrevious,capacity);Array.Resize(ref c.VirusVelocity,capacity);
        Array.Resize(ref c.VirusMass,capacity);Array.Resize(ref c.VirusActive,capacity);Array.Resize(ref c.VirusGenerations,capacity);
    }
    private static Array[] Arrays(MatchSimulation s)=>new Array[]{s.Pellets,s.FeedProducerSlots,s.Viruses,s.VirusPrevious,s.VirusVelocity,s.VirusMass,s.VirusActive,s.VirusGenerations};
    private static void CheckAtomicRejection()
    {
        var simulation=World();var changes=new Action<MatchSimulationCheckpoint>[] {
            c=>c.VirusCapacityPolicy=2,c=>c.VirusCapacityPolicy=null,c=>ResizeCheckpoint(c,65),c=>ResizeCheckpoint(c,10048),
            c=>c.VirusMass=new float[64],c=>c.VirusPrevious=null!,c=>c.VirusMass[0]=float.NaN,
            c=>c.VirusVelocity[0]=new V2(float.PositiveInfinity,0),
            c=>{c.VirusActive[0]=true;c.VirusMass[0]=100;c.VirusGenerations[0]=0;},
            c=>{c.VirusActive[0]=true;c.VirusMass[0]=100;c.VirusGenerations[0]=c.WorldEntityGeneration+1;},
            c=>{c.VirusActive[0]=c.VirusActive[1]=true;c.VirusMass[0]=c.VirusMass[1]=100;c.VirusGenerations[0]=c.VirusGenerations[1]=1;c.WorldEntityGeneration=2;},
            c=>c.RandomOperations=new byte[]{2},c=>c.AITargets[0]=c.Bodies.Length,c=>c.PlayerBodyIngestions[0]=-1,
            c=>c.FeedProducerSlots![0]=simulation.Config.Players,c=>c.NativePowerRaw=new[]{1,-1}
            ,c=>c.WorldEntityGeneration=-1,c=>c.VirusGenerations[0]=-1
        };
        foreach(var change in changes)
        {
            var candidate=simulation.CaptureCheckpoint();ResizeCheckpoint(candidate,128);
            Array.Resize(ref candidate.Pellets,candidate.Pellets.Length+128);candidate.FeedProducerSlots=new int[candidate.Pellets.Length];
            change(candidate);byte[] before=Hash(simulation);var arrays=Arrays(simulation);
            Reject<ArgumentException>(()=>simulation.RestoreCheckpoint(candidate),"Malformed candidate accepted");
            Check(before.SequenceEqual(Hash(simulation))&&arrays.Zip(Arrays(simulation)).All(pair=>ReferenceEquals(pair.First,pair.Second)),"Rejected candidate changed hash, capacity or array reference");
        }
        var old=World(Config(capacity:VirusCapacityPolicy.Legacy64));var legacy=old.CaptureCheckpoint();
        Check(VirusCapacityRules.ValidateCheckpoint(legacy)==64,"Missing policy did not mean legacy64");
        legacy.VirusCapacityPolicy=0;Check(VirusCapacityRules.ValidateCheckpoint(legacy)==64,"Explicit zero policy rejected");
        Reject<ArgumentException>(()=>Hash(simulation.Config,legacy),"Hasher relabelled legacy64 as V1");
        var v1=simulation.CaptureCheckpoint();Reject<ArgumentException>(()=>Hash(old.Config,v1),"Hasher relabelled V1 as legacy64");
        ResizeCheckpoint(legacy,128);Reject<ArgumentException>(()=>VirusCapacityRules.ValidateCheckpoint(legacy),"Legacy checkpoint allowed more than64");
    }
    private static void CheckCapacityLimit()
    {
        var simulation=Empty();Grow(simulation,9984);Wheel(simulation,0,1,100,20,20);
        var positions=simulation.Viruses;Grow(simulation,9985);
        Check(simulation.Viruses.Length==10000&&simulation.VirusGenerations[0]==1&&simulation.Viruses[0].X==20,"Final capacity block lost history or exceeded10000");
        Check(!ReferenceEquals(positions,simulation.Viruses),"Final block did not grow");
        for(int slot=0;slot<10000;slot++)Wheel(simulation,slot,slot+1);
        Wheel(simulation,0,1,200,100.1f,100.1f);Feed(simulation,0,2);
        Reject<InvalidOperationException>(()=>Advance(simulation),"Full10000 pool silently dropped a child");
        Check(simulation.VirusMass[0]==200&&simulation.Pellets[0].Active&&Active(simulation)==10000,"Capacity failure consumed a feed before reserving its child");
        Reject<InvalidOperationException>(()=>simulation.ApplySceneDelta(SceneDelta.AddWheel(20000,20,20,100)),"Scene import silently dropped a full-pool birth");
    }
    private static PlayerCommand Native()=>new(){HasNativeSteering=true,NativeWay=360,NativePower=100,Direction=NativeSteeringRules.DecodeDirection(360,100)};
    private static int Find(byte[] bytes,byte[] needle)
    {for(int offset=0;offset<=bytes.Length-needle.Length;offset++)if(bytes.AsSpan(offset,needle.Length).SequenceEqual(needle))return offset;throw new InvalidOperationException("Missing byte pattern");}

    private static readonly string FrozenImages="""
0-0.fingerprint F7B2787D742A1982740F79EF31D5B90C19CA3231CFF38514708CCB5B0C3312DA
0-0.native.baseline 39EC1EC438BB49AA4F69A4C93A53BB49A71677649EBA7E9F67807467E2A45EA2
0-0.native.livehash FA004038818F32C9AF538826CF8E4456DBE08C6CCA1847FB79E5829CF3DE5417
0-0.native.owned 81EC8468B5E9DA1CB32B944D60CFEF87F7DC40361D186FA6874178D7BC2D06FE
0-0.raw.baseline 04DB5CD7AED4E9BEB94A293CAA0A55DFCB19F58427E5D434EBB2A4DF726633C5
0-0.raw.livehash AB0561E96D7AEFF01F6D0A9D5C687FCB268DD1428E2F461AC6CBD97B6BE7684D
0-0.raw.owned 0EE34BFEB1B45D331B0F255A27E78C01E07756475A05BFC6753E54C62329AFD2
0-1.fingerprint 303D343C691DBB1F1A4CB69FAB3DFF698F96D0C1DF5AB7E9604D49F5952644F9
0-1.native.baseline 4A62128E1C6FBBBBBAD0DCAA48EC68628C8EB41CDA880D8C775C0BD6CE59F8EC
0-1.native.livehash 9E7F7EEA3486B06B1487EC2913CB5544033646427006609467D5029F10080643
0-1.native.owned 999F628ABCF86A755CF049C8299A270DEB5C2147E90795B0B279ABABF7975750
0-1.raw.baseline 63A953EABC8DDA998C84C2A6FF4BEDAF3F58995EC8658B247FC14641A1E8776E
0-1.raw.livehash B33DC1C47AED0E5453C9D8CB5E0C4B8CC71914863CAEA7014A63039E51D59057
0-1.raw.owned E6562FED37EA8F95E40A9C310A84117E71C62CEED035B2357D5DD895DDE7BCE8
1-0.fingerprint 167EEED1F785B6E6F0E3ABD7111D0C00B64C23C53130A0232C89E321D4B94BA1
1-0.native.baseline 6A90277695573B6303450D8DECA2C714DE36D3F9BE7F0882820BE30C8D9FBAA9
1-0.native.livehash 10E99ECC102F5043C0101C84A1EC3F5204161EB3EA901E5ED574B4BC0EA07C48
1-0.native.owned 379A9B27F507DAF5DCB7386BC265F64092A82E634B60D2488CE21EC90683BD22
1-0.raw.baseline 9FE32F959574ECCDB9CA6724BF1A4E72AFC2770EEC008E4FBBB6269E80270994
1-0.raw.livehash 2FB76C66CC14C0AF6BB25DBAE0F2E63F1A0536FB610FAF7E0840E3C09AF5AD16
1-0.raw.owned 3F0C354594301B04140037466CA06C4D4606D9A238EF2BE91E4B8FA2C206E215
1-1.fingerprint 6698E24AF7F2439A9A7F43882346E9A709AB02A59AC0091598DAC91AC406DFF4
1-1.native.baseline 6DCC8D75AFA9DCD64069146B62DF977CE80DAAA24F4F35F04626693180189B45
1-1.native.livehash D9F0C19BC2BF1F83FD4697DC8E2EAEBFD3F55A931B331242C0D2F85868E4D5BF
1-1.native.owned 35D1746568A5D62E8F28714DC1F622AB1FF6F6C3301AB0C26C1345309AA8502B
1-1.raw.baseline 541BE9F4838C1CF687664B8D79A1488DD86A58E44C21C1F74804018310C98604
1-1.raw.livehash EA9248207AA447D415ACC405E008B6BE8E27CA3B9463FBEF04D5B0C95A1B9F36
1-1.raw.owned 848E918629DC903789D8F6378630C785178A1B18D50480E7A45F4BDFE8B49EFF
frame-codec1 0ADE459A64CECBECD78A595EED52E29EA6CF3AA1D2713346535E470AD045EA64
frame-codec2 05E465327423D44ABC54D6C69A3DBFE8ECB0EAD8B82F8020090203896804FC0A
frame-codec3 7D5F802AE144B0F0BF0CD6AE519C9E62BE1A9705F4990087D04C57BDB9855450
frame-codec4 641805268EEB4A8AC85855BA9EFBD0FA9E0258A36E63625BD6009CBC243C0281
owned-codec1 DDF1481C138517F271AF8D19707539B3A59A4E5855A3FA01C14880D9FD04ECEC
""";
    private static void CheckLegacyBytes()
    {
        var frozen=FrozenImages.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>line.Trim().Split(' ')).ToDictionary(parts=>parts[0],parts=>parts[1]);
        void Image(string name,byte[] bytes)=>Check(Convert.ToHexString(SHA256.HashData(bytes))==frozen[name],"Historical binary image changed: "+name);
        foreach(var policy in Policies)
        {
            string name=((int)policy.Schedule)+"-"+((int)policy.Decay);
            var simulation=World(Config(policy.Schedule,policy.Decay,VirusCapacityPolicy.Legacy64,dynamic:false));
            Image(name+".fingerprint",SimulationStateCodec.ConfigurationFingerprint(simulation.Config));
            foreach(bool native in new[]{false,true})
            {
                string stage=name+(native?".native":".raw");
                simulation.Step(new[]{native?Native():new PlayerCommand{Direction=new V2(.3f,.2f)},Keep});
                Image(stage+".baseline",SimulationBaseline.Capture(simulation,7,3).Encode());
                Image(stage+".livehash",Hash(simulation));Image(stage+".owned",simulation.CaptureOwnedState(0).Encode());
            }
        }
        var codec1=World(new MatchConfig(GameMode.Free,seed:1973,players:2,foodCount:0,minimumViruses:0,
            uniformStartMass:true,dynamicFeedExpansion:false,feedStopsAtBoundary:false));
        Image("owned-codec1",codec1.CaptureOwnedState(0).Encode());
        for(int format=1;format<=4;format++)
        {
            var command=format==4?Native():new PlayerCommand{Direction=new V2(.3f,.2f),FeedClick=format==2,
                FeedClickDirection=format==2?new V2(.25f,-.5f):new V2(),FeedClickMilliseconds=format==2?1234:0,FastHeldFeed=format==3};
            var frame=new SimulationFrame(3,1,0,new[]{command},new[]{true},new SimulationInputIdentity[1],new byte[32],new byte[32],new byte[32]);
            Image("frame-codec"+format,frame.Encode());
        }
    }
}
