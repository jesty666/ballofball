using System.Reflection;
using System.Text.Json;
using Ball.Domain;

internal static class MainProjectileOracleChecks
{
    internal static void Run()
    {
        string oraclePath=Path.Combine(AppContext.BaseDirectory,"Fixtures","main-projectile-motion.json");
        using var original=JsonDocument.Parse(File.ReadAllText(oraclePath));
        if(original.RootElement.GetProperty("flights").GetArrayLength()!=4)
            throw new InvalidOperationException("Native projectile fixture must contain all four flight scenarios");
        int comparisons=0;
        foreach(var flight in original.RootElement.GetProperty("flights").EnumerateArray())
        {
            bool feed=flight.GetProperty("kind").GetString()=="feed";
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,feedStopsAtBoundary:false));
            Array.Clear(simulation.VirusActive,0,simulation.VirusActive.Length);
            var nativeRows=flight.GetProperty("rows");
            if(nativeRows.GetArrayLength()!=101)
                throw new InvalidOperationException("Native projectile fixture must retain birth and all 100 subsequent ticks");
            var initial=nativeRows[0];
            V2 position=Vector(initial,"position_q20"),velocity=Vector(initial,"velocity_q20");
            if(feed)simulation.Pellets[0]=new Pellet {Active=true,Mass=14,Position=position,Previous=position,Velocity=velocity};
            else
            {
                simulation.VirusActive[0]=true;simulation.VirusMass[0]=100;
                simulation.Viruses[0]=simulation.VirusPrevious[0]=position;simulation.VirusVelocity[0]=velocity;
            }
            var move=typeof(MatchSimulation).GetMethod(feed?"MoveSpores":"MoveViruses",BindingFlags.Instance|BindingFlags.NonPublic)!;
            double largestPosition=0,largestVelocity=0;int? stopped=null;
            for(int tick=1;tick<nativeRows.GetArrayLength();tick++)
            {
                move.Invoke(simulation,null);
                V2 actualPosition=feed?simulation.Pellets[0].Position:simulation.Viruses[0];
                V2 actualVelocity=feed?simulation.Pellets[0].Velocity:simulation.VirusVelocity[0];
                var expected=nativeRows[tick];V2 nativePosition=Vector(expected,"position_q20");
                V2 nativeVelocity=expected.GetProperty("motion_active").GetBoolean()?Vector(expected,"velocity_q20"):new V2();
                largestPosition=Math.Max(largestPosition,(actualPosition-nativePosition).Length);
                largestVelocity=Math.Max(largestVelocity,(actualVelocity-nativeVelocity).Length);
                if(actualVelocity.LengthSquared==0&&!stopped.HasValue)stopped=tick;
                comparisons++;
            }
            int nativeStop=flight.GetProperty("stop_tick").GetInt32();
            // This is an explicitly bounded float model, not a bit-exact Q20
            // world. The final tiny step may straddle the stop gate by 1 tick.
            if(largestPosition>.0005||largestVelocity>.0011||!stopped.HasValue||Math.Abs(stopped.Value-nativeStop)>1)
                throw new Exception($"Main projectile motion mismatch {flight.GetProperty("kind")} border={flight.GetProperty("border")} pos={largestPosition} velocity={largestVelocity} stop={stopped}/{nativeStop}");
            Console.WriteLine($"MAIN_PROJECTILE_NATIVE_CASE kind={flight.GetProperty("kind")} border={flight.GetProperty("border")} position_error={largestPosition:G6} velocity_error={largestVelocity:G6} stop_tick={stopped}/{nativeStop}");
        }
        Console.WriteLine($"MAIN_PROJECTILE_NATIVE_ORACLE PASS motion_steps={comparisons} scenarios=4");
    }
    private static V2 Vector(JsonElement row,string field)
    {
        var values=row.GetProperty(field);
        return new V2(values[0].GetInt64()/1048576f,values[1].GetInt64()/1048576f);
    }
}
