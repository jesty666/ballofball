using Ball.Domain;
using System.Reflection;

// Native outputs: evidence/native-selfmerge-move-prefix-oracle.json, restored
// image SHA-256 9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e.
// Move/EatSelf/removeBall/SetScore/RawSqrt/renewal run as original instructions;
// only guest allocation/copy/free is stubbed. The last motion case executes two
// full Moves with owner=null and speed scale 1; only its merge timing is compared.
internal static class MainSelfMergeOracleChecks
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly MethodInfo Separation = typeof(MatchSimulation).GetMethod("OwnSeparation",PrivateInstance)!;
    private static readonly MethodInfo MoveBodies = typeof(MatchSimulation).GetMethod("MoveBodies",PrivateInstance)!;
    private static readonly MethodInfo RadiusRaw = typeof(MatchSimulation).Assembly.GetType("Ball.Domain.NativeMergeClock")!
        .GetMethod("RadiusRaw",BindingFlags.NonPublic|BindingFlags.Static)!;

    internal static void Run()
    {
        // The current smaller ball does not reverse receiver/target roles.
        CheckPrefix(new[]{50f,100f},1000,new[]{0,0},new[]{100f,100f},
            new[]{50f,100f},new[]{true,true},new[]{0,0},new long[]{1572860,2186973},0);
        CheckPrefix(new[]{100f,50f},1000,new[]{0,0},new[]{100f,100f},
            new[]{150f,50f},new[]{true,false},new[]{20317,0},new long[]{2663046,1572860},0);
        // A live renewal can block the next sibling in the same traversal.
        CheckPrefix(new[]{100f,50f,50f},1000,new[]{0,0,0},new[]{100f,100f,100f},
            new[]{150f,50f,50f},new[]{true,false,true},new[]{20317,0,2999},new long[]{2663046,1572860,1572860},0);
        // Very old deadlines can still permit another merge after renewal.
        CheckPrefix(new[]{100f,50f,50f},100000,new[]{0,0,0},new[]{100f,100f,100f},
            new[]{200f,50f,50f},new[]{true,false,false},new[]{43709,0,2999},new long[]{3066069,1572860,1572860},0);
        // Preserve force accumulated before a later sibling changes radius.
        CheckPrefix(new[]{100f,50f,50f},1000,new[]{0,200000,0},new[]{100f,103.5f,100f},
            new[]{150f,50f,50f},new[]{true,true,false},new[]{20317,12999,0},new long[]{2663046,1572860,1572860},-287229/1048576f);

        var crossing=Create(new[]{100f,50f},40,new[]{0,0},new[]{100f,101.7f});
        crossing.Bodies[0].Velocity=new V2(10,0);
        Check(!IngestionRules.CanMerge(100,crossing.Bodies[0].Position,50,crossing.Bodies[1].Position),"Crossing starts outside native near gate");
        MoveBodies.Invoke(crossing,null);
        Check(crossing.Bodies[0].Active&&!crossing.Bodies[1].Active&&crossing.Bodies[0].Mass==150,
            "First-half movement did not reach the second-half self-merge probe");
        Check(Milliseconds(crossing.Bodies[0].MergeAt)==20317,"Crossing merge renewal differs from native Move");

        // Public fixed-step path must use the same per-half timing.
        var fullStep=Create(new[]{100f,50f},0,new[]{0,0},new[]{100f,101.7f});
        fullStep.Bodies[0].Velocity=new V2(10,0);
        fullStep.Step(new PlayerCommand{Direction=new V2(.7f,0)});
        Check(fullStep.Bodies[0].Mass==150&&!fullStep.Bodies[1].Active,
            "Whole-tick path retained the removed global-only self-merge schedule");
        Console.WriteLine("MAIN_SELF_MERGE_NATIVE_ORACLE PASS native_cases=6 current_receiver renewal_chain force_order halfstep_window public_step");
    }

    private static void CheckPrefix(float[] masses,int now,int[] deadlines,float[] x,
        float[] expectedMass,bool[] expectedActive,int[] expectedDeadlines,long[] expectedRadii,float expectedForce)
    {
        var simulation=Create(masses,now,deadlines,x);
        V2 force=(V2)Separation.Invoke(simulation,new object[]{0})!;
        Check(Math.Abs(force.X-expectedForce)<.0001f&&Math.Abs(force.Y)<.000001f,
            "Move self-merge traversal changed prior protected sibling force");
        for(int i=0;i<masses.Length;i++)
        {
            Body body=simulation.Bodies[i];
            long radius=(long)RadiusRaw.Invoke(null,new object[]{body.Mass})!;
            Check(body.Mass==expectedMass[i]&&body.Active==expectedActive[i]&&
                Milliseconds(body.MergeAt)==expectedDeadlines[i]&&radius==expectedRadii[i],
                $"Native self-merge prefix mismatch now={now} slot={i}: mass={body.Mass} active={body.Active} deadline={Milliseconds(body.MergeAt)} radiusRaw={radius}");
        }
    }

    private static MatchSimulation Create(float[] masses,int now,int[] deadlines,float[] x)
    {
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0,uniformStartMass:true));
        Array.Clear(simulation.Bodies); Array.Clear(simulation.VirusActive);
        for(int i=0;i<masses.Length;i++)
            simulation.Bodies[i]=new Body{Active=true,Owner=0,Mass=masses[i],Position=new V2(x[i],100),Previous=new V2(x[i],100),MergeAt=deadlines[i]/1000f,Generation=i+1};
        typeof(MatchSimulation).GetProperty("Tick")!.SetValue(simulation,now/40);
        ((V2[])typeof(MatchSimulation).GetField("directions",PrivateInstance)!.GetValue(simulation)!)[0]=new V2(.7f,0);
        ((V2[])typeof(MatchSimulation).GetField("movementTargets",PrivateInstance)!.GetValue(simulation)!)[0]=new V2(110,100);
        typeof(MatchSimulation).GetMethod("UpdateMass",PrivateInstance)!.Invoke(simulation,null);
        return simulation;
    }
    private static long Milliseconds(float value) { return (long)Math.Round(value*1000d); }
    private static void Check(bool condition,string message) { if(!condition)throw new InvalidOperationException(message); }
}
