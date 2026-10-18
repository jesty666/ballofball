using Ball.Domain;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

// Offline, deterministic scenarios. Timings cover authority Step only, not the
// observer, serialization, a renderer or a network transport.
internal static class TeamAIEvaluation
{
    public static void Run(string output)
    {
        var rows=new List<object>();
        foreach(int seed in new[]{1973,8119,4357})
        foreach(var level in new[]{BotDifficulty.Legacy,BotDifficulty.Low,BotDifficulty.Medium,BotDifficulty.High})
        {
            const int ticks=18000,players=40;
            var sim=new MatchSimulation(new MatchConfig(GameMode.Teams,seed:seed,players:players,
                duration:720,playerStartMass:50,uniformStartMass:true,aiDifficulty:level));
            for(int owner=0;owner<players;owner++)sim.SetHumanControlled(owner,false);
            var commands=new PlayerCommand[players];var previous=new V2[players];var life=new int[players];
            var durations=new double[ticks];var reversals=new int[players];var travel=new float[players];
            var directions=(V2[])typeof(MatchSimulation).GetField("directions",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(sim)!;
            int[] main=new int[players];long allocated=0;int peakBodies=0;
            int[] goals=new int[Enum.GetValues<BotGoal>().Length];
            for(int tick=0;tick<ticks;tick++)
            {
                long before=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
                sim.Step(commands);
                durations[tick]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(tick>=250)allocated+=GC.GetAllocatedBytesForCurrentThread()-before;
                Array.Fill(main,-1);int active=0;
                for(int id=0;id<sim.Bodies.Length;id++)if(sim.Bodies[id].Active)
                {
                    active++;int owner=sim.Bodies[id].Owner;
                    if(main[owner]<0||sim.Bodies[id].Mass>sim.Bodies[main[owner]].Mass)main[owner]=id;
                }
                peakBodies=Math.Max(peakBodies,active);
                if(tick%5!=0)continue;
                for(int owner=0;owner<players;owner++)if(main[owner]>=0)
                {
                    var body=sim.Bodies[main[owner]];V2 direction=directions[owner];
                    bool sameLife=life[owner]==sim.SpawnVersions[owner];
                    if(sameLife&&direction.LengthSquared>.01f&&previous[owner].LengthSquared>.01f&&
                        direction.X*previous[owner].X+direction.Y*previous[owner].Y<-.5f)reversals[owner]++;
                    if(sameLife)travel[owner]+=body.Velocity.Length*.2f;
                    previous[owner]=direction;life[owner]=sim.SpawnVersions[owner];
                    goals[(int)sim.GoalForBot(owner)]++;
                }
            }
            var times=durations.Skip(250).Order().ToArray();
            int enemyFragments=0,eliminations=0,allBodies=0;
            for(int owner=0;owner<players;owner++)
            {var stats=sim.GetPlayerMatchStatistics(owner);enemyFragments+=sim.GetEnemyBodyIngestions(owner);eliminations+=stats.PlayerEliminations??0;allBodies+=stats.BodyIngestions??0;}
            var row=new {seed,level=level.ToString(),simulatedSeconds=sim.Elapsed,players,
                finalMass=Math.Round(sim.PlayerMass.Sum(),1),maxPlayerMass=Math.Round(sim.PlayerMass.Max(),1),
                enemyFragments,allBodyIngestions=allBodies,eliminations,splitActions=sim.AISplitActions,
                supportFeeds=sim.AISupportFeeds,harvests=sim.AIHarvests,transfers=sim.AITeamTransfers,
                recoveries=sim.AIRecoveries,peakBodies,averageTravel=Math.Round(travel.Average(),1),
                directionReversalsPerPlayerMinute=Math.Round(reversals.Sum()/(players*sim.Elapsed/60.0),2),
                p50StepMs=times[times.Length/2],p95StepMs=times[(int)(times.Length*.95)],
                p99StepMs=times[(int)(times.Length*.99)],maxStepMs=times[^1],
                allocatedBytesPerStep=allocated/(double)(ticks-250),
                goalSamples=Enum.GetValues<BotGoal>().ToDictionary(x=>x.ToString(),x=>goals[(int)x])};
            rows.Add(row);Console.WriteLine(JsonSerializer.Serialize(row));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output,JsonSerializer.Serialize(new {scenario="40 pure bots, uniform 50 start, 3400 food, 18 viruses; same seeds for all levels",rows},new JsonSerializerOptions {WriteIndented=true}));
    }
}
