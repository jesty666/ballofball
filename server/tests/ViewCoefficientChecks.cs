using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Produces real server envelopes for the Unity renderer checks as well as
// checking atomic client publication and old-server defaults on the wire.
internal static class ViewCoefficientChecks
{
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var spec = new RoomSpec("CAMERA", "CAMERA", 1, "free", 1, 0, 50, [new("owner", 0, "Camera")]);
        var configured = spec with { ViewCoe = 150 };
        Check(JsonSerializer.Deserialize<RoomSpec>(JsonSerializer.Serialize(configured))!.ViewCoe == 150,
            "Room camera coefficient did not survive checkpoint serialization");
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0,
            playerStartMass: 50, uniformStartMass: true));
        sim.SetHumanControlled(0, true);
        Array.Clear(sim.VirusActive);
        sim.Bodies[0].Position = sim.Bodies[0].Previous = new V2(100, 100);
        ViewSnapshot? previous = null;
        var scene = new ReplicatedScene();
        uint state = 0;

        Envelope Publish(string name, uint coefficient = 0)
        {
            var view = SceneReplication.Capture(sim, spec, 0, previous?.View);
            var message = new Envelope { ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1,
                SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = view.Tick };
            if (previous is null) message.Baseline = SceneReplication.Baseline(view, sim, 0, ++state, coefficient);
            else message.Delta = SceneReplication.Delta(previous, view, sim, state, ++state, compact: true, viewCoe: coefficient);
            byte[] bytes = message.ToByteArray();
            var parsed = Envelope.Parser.ParseFrom(bytes);
            if (parsed.Delta != null)
            {
                var bad = parsed.Clone(); bad.Delta.ViewCoe = 777; bad.Delta.StateSha256 = ByteString.Empty;
                uint oldCoefficient = scene.ViewCoe, oldState = scene.StateId;
                bool rejected = false;
                try { scene.Apply(bad); } catch (InvalidOperationException) { rejected = true; }
                Check(rejected && scene.ViewCoe == oldCoefficient && scene.StateId == oldState,
                    "Rejected state published camera metadata");
            }
            scene.Apply(parsed);
            Check(scene.ViewCoe == coefficient && Math.Abs(scene.ViewScale - (coefficient == 0 ? 1 : coefficient * .01f)) < .0001f,
                "Committed camera coefficient differs from server metadata");
            Check(scene.CreateAcknowledgment(message).Committed.StateSha256.Equals(view.Hash),
                "Camera metadata changed the canonical physics hash");
            File.WriteAllBytes(Path.Combine(directory, name + ".pb"), bytes);
            previous = view;
            return parsed;
        }
        void Tick()
        {
            sim.Step(new PlayerCommand { CenteredFeed = true });
            Array.Clear(sim.VirusActive);
        }

        Publish("default");
        Tick(); sim.Bodies[0].Position = sim.Bodies[0].Previous = new V2(120, 100);
        Publish("moved");
        Tick(); sim.Bodies[0].Mass = 900;
        Publish("grown");
        Tick(); Publish("half", 50);
        Tick(); Publish("double", 200);
        Tick(); var reset = Publish("reset");
        Check(scene.ViewScale == 1f, "Omitted old-server metadata did not restore the default");
        Tick();
        sim.Bodies[0].Mass = 30000;
        sim.Bodies[0].Position = sim.Bodies[0].Previous = new V2(120, 10);
        sim.Bodies[1] = sim.Bodies[0]; sim.Bodies[1].Generation++;
        sim.Bodies[1].Position = sim.Bodies[1].Previous = new V2(120, 240);
        var wide = Publish("wide");
        // A stale packet with a different coefficient must not change the view.
        var stale = reset.Clone(); stale.Delta.ViewCoe = 50;
        try { scene.Apply(stale); } catch (InvalidOperationException) { }
        Check(scene.StateId == wide.Delta.StateId && scene.ViewCoe == 0, "Stale delta changed the camera scale");
        // Same-session baseline replacement re-publishes its absolute metadata.
        var refresh = wide.Clone(); refresh.BaselineId = 2;
        refresh.Baseline = SceneReplication.Baseline(previous!, sim, 0, state + 1, 125);
        scene.Apply(Envelope.Parser.ParseFrom(refresh.ToByteArray()));
        Check(scene.ViewCoe == 125 && scene.ViewScale == 1.25f, "Replacement baseline lost the camera scale");
        Console.WriteLine("VIEW_COEFFICIENT_CHECKS PASS raw_wire baseline compact_delta reset atomic_rejection stale_preserved rebaseline checkpoint fixture=" + Path.GetFullPath(directory));
    }
}
