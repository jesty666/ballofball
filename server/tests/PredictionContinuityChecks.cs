using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

internal static class PredictionContinuityChecks
{
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }
    private static void Equal(float actual, float expected, string reason)
    { Check(Math.Abs(actual - expected) < .00001f, reason + $" actual={actual} expected={expected}"); }

    public static void Run()
    {
        var body = new Entity { EntityId=(1ul<<32)|1, Kind=EntityKind.Body, LifeGeneration=1,
            X=10*1024, Y=10*1024, Mass=100*1024, VelocityX=4*1024 };
        var player = new PlayerView { Nickname="continuity", SpawnVersion=1 };
        var scene = new ReplicatedScene(); scene.Apply(Baseline(body, player));
        var prediction = new NetworkPrediction();
        prediction.OnAuthoritativeState(1); prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0) });
        prediction.Advance(.05f);
        float visible = NetworkPrediction.PresentationPosition(scene.Bodies[0], 1, prediction).X;
        Equal(visible, 10.2f, "Fixture did not include the visible prediction offset");
        scene.BeginPresentationFrame(1, prediction);
        body=body.Clone(); body.X+=164;
        scene.Apply(Delta(2, [body], player)); scene.EndPresentationFrame(); prediction.OnAuthoritativeState(2);
        Equal(NetworkPrediction.PresentationPosition(scene.Bodies[0],0,prediction).X, visible,
            "A new constant-speed snapshot dropped the displayed prediction offset");
        prediction.Advance(.016f);
        Check(NetworkPrediction.PresentationPosition(scene.Bodies[0],.4f,prediction).X >= visible,
            "Constant-speed rendering moved backward after authority arrived");

        visible=NetworkPrediction.PresentationPosition(scene.Bodies[0],.4f,prediction).X;
        prediction.SetCommand(new PlayerCommand());
        Equal(NetworkPrediction.PresentationPosition(scene.Bodies[0],.4f,prediction).X, visible,
            "Releasing movement removed the display offset in one frame");
        float offset=prediction.Offset(scene.Bodies[0]).X;
        prediction.Advance(.01f);
        Check(prediction.Offset(scene.Bodies[0]).X >= 0 &&
            offset-prediction.Offset(scene.Bodies[0]).X <= .04001f,
            "A stop offset did not decay within its velocity bound");

        // The stop snapshot must preserve the final displayed point even
        // though its replicated velocity is zero and no offset remains.
        visible=NetworkPrediction.PresentationPosition(scene.Bodies[0],.5f,prediction).X;
        scene.BeginPresentationFrame(.5f,prediction);
        body=body.Clone(); body.X+=50; body.VelocityX=0;
        scene.Apply(Delta(3,[body],player)); scene.EndPresentationFrame(); prediction.OnAuthoritativeState(3);
        Equal(NetworkPrediction.PresentationPosition(scene.Bodies[0],0,prediction).X, visible,
            "Authoritative stopping snapped away from the visible origin");
        Equal(prediction.Offset(scene.Bodies[0]).X,0,"A stopped authority retained movement prediction");

        prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0) }); prediction.Advance(.1f);
        scene.BeginPresentationFrame(.5f,prediction);
        body=body.Clone(); body.LifeGeneration=2; body.X=100*1024; body.VelocityX=4*1024;
        scene.Apply(Delta(4,[body],player)); scene.EndPresentationFrame(); prediction.OnAuthoritativeState(4);
        Equal(scene.Bodies[0].Previous.X,100,"A replacement life inherited the old displayed origin");
        prediction.Advance(.04f);
        Equal(NetworkPrediction.PresentationPosition(scene.Bodies[0],0,prediction,newLife:true).X,100,
            "First render of a replacement life extrapolated an old command");

        scene.BeginPresentationFrame(.5f,prediction);
        var fragment=body.Clone(); fragment.EntityId=(1ul<<32)|2; fragment.LifeGeneration=1; fragment.X=150*1024;
        scene.Apply(Delta(5,[body,fragment],player)); scene.EndPresentationFrame(); prediction.OnAuthoritativeState(5);
        prediction.Advance(.04f);
        Equal(NetworkPrediction.PresentationPosition(scene.Bodies[1],0,prediction,newLife:true).X,150,
            "A newly split fragment inherited the previous movement offset");
        prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0), Feed=true }); prediction.Advance(.05f);
        Equal(prediction.Offset(scene.Bodies[0]).X,0,"Feed gained client action prediction");

        var spectator=new ReplicatedScene(); var watch=Baseline(body,player); watch.Baseline.ControlledSlot=-1;
        spectator.Apply(watch); prediction.Reset(); prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0) });
        prediction.Advance(.05f); spectator.BeginPresentationFrame(1,prediction);
        body=body.Clone(); body.X+=1024;
        spectator.Apply(Delta(2,[body],player)); spectator.EndPresentationFrame();
        Equal(spectator.Bodies[0].Previous.X,100,"Spectator presentation captured player prediction");
        CheckBufferedLead();
        Console.WriteLine("PREDICTION_CONTINUITY_CHECKS PASS final_display_origin constant_speed stop_decay stopped_authority new_life split_feed spectator buffered_owned_lead");
    }

    private static void CheckBufferedLead()
    {
        var body=new Body { Active=true, ExternalId=0, Generation=7, Velocity=new V2(4,0) };
        var prediction=new NetworkPrediction();
        prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0) });
        Equal(prediction.DisplayOffset(body,.08f,.016f,true).X,0,"New life inherited a buffered owned lead");
        for(int i=0;i<10;i++) prediction.DisplayOffset(body,.08f,.016f);
        float before=prediction.DisplayOffset(body,.08f,.016f).X;
        Equal(before,.32f,"Owned lead did not compensate the bounded interpolation delay");
        prediction.OnAuthoritativeState(19);
        Equal(prediction.DisplayOffset(body,.08f,.016f).X,before,"Snapshot arrival reset the owned lead");
        prediction.SetCommand(new PlayerCommand()); body.Velocity=new V2();
        float after=prediction.DisplayOffset(body,.08f,.016f).X;
        Check(after>0&&before-after<=.06401f,"Stopping authority removed the lead in one frame");
        for(int i=0;i<10;i++) prediction.DisplayOffset(body,.08f,.016f);
        Equal(prediction.DisplayOffset(body,.08f,.016f).X,0,"Owned stop correction did not settle");
        body.Velocity=new V2(-4,0); prediction.SetCommand(new PlayerCommand { Direction=new V2(-1,0) });
        after=prediction.DisplayOffset(body,1,.016f).X;
        Check(after>=-.06401f&&after<0,"Direction reversal jumped the lead");
        for(int i=0;i<12;i++) prediction.DisplayOffset(body,1,.016f);
        Equal(prediction.DisplayOffset(body,1,.016f).X,-.4f,"Owned lead exceeded its maximum prediction horizon");
        body.Generation++;
        Equal(prediction.DisplayOffset(body,.08f,.016f).X,0,"Replacement generation inherited a lead");
        prediction.Enabled=false;
        Equal(prediction.DisplayOffset(body,.08f,.016f).X,0,"Disabled prediction retained a lead");
    }

    private static ByteString Hash(uint tick, Entity[] bodies, PlayerView player)
    {
        var canonical=new CanonicalState { ServerTick=tick, View=new ViewRect { MaxX=250*1024,MaxY=250*1024 } };
        canonical.Entities.Add(bodies.OrderBy(value=>value.EntityId)); canonical.Players.Add(player);
        return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
    }
    private static Envelope Header(uint tick) => new() { ProtocolVersion=1,RoomId="CONTINUITY",RoomGeneration=1,
        SessionGeneration=1,SubscriptionGeneration=1,BaselineId=1,ServerTick=tick };
    private static Envelope Baseline(Entity body, PlayerView player)
    {
        var message=Header(1); message.Baseline=new SceneBaseline { StateId=1,PlayersCount=1,ControlledSlot=0,
            Mode="free",DurationTicks=22500,WorldSize=250*1024,StepMillis=40,CoordinateScale=1024,MassScale=1024,
            SimulationVersion=MatchSimulation.SimulationVersion,View=new ViewRect { MaxX=250*1024,MaxY=250*1024 },
            StateSha256=Hash(1,[body],player) };
        message.Baseline.Entities.Add(body); message.Baseline.Players.Add(player); return message;
    }
    private static Envelope Delta(uint tick, Entity[] bodies, PlayerView player)
    {
        var message=Header(tick); message.Delta=new Ball.Network.V1.SceneDelta { StateId=tick,BaseStateId=tick-1,
            View=new ViewRect { MaxX=250*1024,MaxY=250*1024 },StateSha256=Hash(tick,bodies,player) };
        message.Delta.Upserts.Add(bodies); return message;
    }
}
