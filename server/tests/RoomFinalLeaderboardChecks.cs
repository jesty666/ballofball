using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class RoomFinalLeaderboardChecks
{
    public static async Task Run()
    {
        CheckCompleteBoard();
        CheckTeamBoard();
        CheckReturnedSeatBoard();
        await CheckNaturalEndPersistence();
        Console.WriteLine("ROOM_FINAL_LEADERBOARD_CHECKS PASS final_all_seats immutable_departures team_totals natural_end outbox_restart no_shutdown_finish");
    }
    private static void CheckCompleteBoard()
    {
        var spec = new RoomSpec("board-start", "BOARD", 1, "free", 3, 0, 400,
            [new MemberSpec("first", 0, "首位"), new MemberSpec("second", 1, "第二位")]);
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,playerStartMass:400,uniformStartMass:true));
        var ledger = new RoomPlayerHistoryLedger(spec, 1000);
        bool rejected = false;
        try { ledger.FreezeFinalLeaderboard(simulation,2000); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected,"Playing match produced a final board");
        var departure = ledger.CompleteMember(simulation,"first","left",1500);
        var body = simulation.Bodies[0]; body.Mass = 1200; simulation.Bodies[0] = body;
        simulation.Finish();
        ledger.CompleteAll(simulation,"finished",2000);
        var board = ledger.FreezeFinalLeaderboard(simulation,2000);
        Check(board.Rows.Length == 3 && board.Rows.Select(row=>row.PlayerSlot).Distinct().Count()==3,"Missing AI or player slot");
        Check(board.Rows.Single(row=>row.PlayerSlot==0) is {AccountId:"first",IsAi:true,FinalMass:1200,Rank:1},"Final board reused early departure rank/mass");
        Check(board.Rows.Single(row=>row.PlayerSlot==2) is {AccountId:null,IsAi:true,Nickname:"球友3"},"AI identity does not match the scene roster");
        Check(ledger.Snapshot().Results.Single(result=>result.AccountId=="first")==departure && departure.FinalMass==400,
            "Final board overwrote frozen personal departure");
        Check(ReferenceEquals(board,ledger.FreezeFinalLeaderboard(simulation,3000)),"Finished board was not frozen exactly once");
        var restored = new RoomPlayerHistoryLedger(spec,null,ledger.CaptureCheckpoint(),ledger.Snapshot());
        Check(restored.Snapshot().Leaderboard==board,"Admission or outbox restore lost final board");
    }
    private static void CheckReturnedSeatBoard()
    {
        var spec=new RoomSpec("returned-board","RETURNED-BOARD",1,"free",3,0,100,[new("returner",0,"旧名")]);
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,uniformStartMass:true,playerStartMass:100));
        var ledger=new RoomPlayerHistoryLedger(spec,1000);
        var left=ledger.CompleteMember(simulation,"returner","left",1500);
        ledger.AddParticipant(new("replacement",0,"西瓜"));
        ledger.SetCurrentSeats([new("replacement",0,"西瓜"),new("returner",1,"青蛙")],["returner"]);
        simulation.SetHumanControlled(0,true);simulation.SetHumanControlled(1,true);simulation.Finish();
        ledger.CompleteAll(simulation,"finished",2000);
        var board=ledger.FreezeFinalLeaderboard(simulation,2000);
        Check(board.Rows.Single(row=>row.PlayerSlot==1) is {AccountId:"returner",Nickname:"青蛙",IsAi:false},"Returned final seat lost current identity");
        Check(ledger.Snapshot().Results.Single(result=>result.AccountId=="returner")==left,"Returning rewrote departure result");
        Check(ledger.Snapshot().FinalSeats!.Single(member=>member.AccountId=="returner") is {PlayerSlot:1,Nickname:"青蛙"},"Host outbox omitted final seat authority");
    }
    private static void CheckTeamBoard()
    {
        var spec = new RoomSpec("team-board-start","TEAM-BOARD",1,"teams",40,0,400,[new MemberSpec("captain",0,"队长")]);
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Teams,players:40,foodCount:0,playerStartMass:400,uniformStartMass:true));
        var body = simulation.Bodies[5*16]; body.Mass=800; simulation.Bodies[5*16]=body;
        simulation.Finish();
        var board = new RoomPlayerHistoryLedger(spec,1000).FreezeFinalLeaderboard(simulation,2000);
        Check(board.Rows.Length==40 && board.Teams.Length==8,"Team board omitted teams or members");
        Check(board.Teams.Single(team=>team.TeamId==2) is {Rank:1,FinalMass:2400},"Wrong winning team total");
        Check(board.Rows.Where(row=>row.TeamId==2).All(row=>row.Rank==1),"Team members disagree with team rank");
        Check(board.Teams.Where(team=>team.TeamId!=2).All(team=>team.Rank==2),"Tied team ranks were rewritten as unique placements");
    }
    private static async Task CheckNaturalEndPersistence()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ball-final-board-"+Guid.NewGuid().ToString("N"));
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Warning));
        var spec=new RoomSpec("natural-board-start","NATURAL-BOARD",1,"free",3,0,400,[new MemberSpec("player",0,"玩家")]);
        try
        {
            await using var store=new RoomCheckpointStore(directory);
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,playerStartMass:400,uniformStartMass:true));
            var checkpoint=simulation.CaptureCheckpoint(); checkpoint.Tick=22499;
            var admission=new RoomAdmissionCheckpoint {History=new RoomHistoryCheckpoint{StartedAtUnixMs=1000}};
            var actor=new RoomActor(spec,logs.CreateLogger("final-board"),store,checkpoint,admission);
            DateTime deadline=DateTime.UtcNow.AddSeconds(3);
            RoomHistorySnapshot? terminal;
            do { await Task.Delay(10); terminal=store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId); }
            while(terminal?.Leaderboard is null && DateTime.UtcNow<deadline);
            Check(terminal?.Leaderboard is {Phase:"finished",Tick:22500} && terminal.Leaderboard.Rows.Length==3,
                "Natural end did not persist complete final board");
            await actor.DisposeAsync();
            var board=store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Leaderboard!;
            // A stale pre-finish outbox retry cannot erase the final board.
            store.PlayerHistory.Save(new RoomHistorySnapshot(1,spec,1000,[]));
            Check(store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Leaderboard==board ||
                store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Leaderboard!.Rows.Length==board.Rows.Length,
                "Stale outbox save erased final board");
            store.Delete(spec.RoomId);
            Check(store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Leaderboard!.Rows.Length==3,"Room deletion erased final board");
            var liveSpec=spec with{RoomId="LIVE-NO-BOARD",RequestId="live-no-board-start"};
            var live=new RoomActor(liveSpec,logs.CreateLogger("live-board"),store);
            await live.StopAsync(false);
            Check(store.PlayerHistory.Read(liveSpec.RoomId,1,liveSpec.RequestId)!.Leaderboard is null,
                "Nonpersisting stop manufactured final board");
        }
        finally { if(Directory.Exists(directory)) Directory.Delete(directory,true); }
    }
    private static void Check(bool condition,string message)
    {if(!condition) throw new InvalidOperationException(message);}
}
