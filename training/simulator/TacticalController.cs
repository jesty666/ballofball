using Ball.Domain;

namespace Ball.Training;

internal sealed record Perception(float[] Observation, bool[] Mask, int Main, int Partner, int Prey, int Threat, int Virus, int Food);

// These actuators are part of the training contract. The policy selects tactics;
// ordinary PlayerCommands still go through the unmodified authoritative simulation.
internal sealed class TacticalController
{
    public const int Farm = 0, Hunt = 1, Escape = 2, Harvest = 3, Deliver = 4, Merge = 5;
    readonly MatchSimulation sim;
    readonly int owner, role, seed, teamStart;
    int action, foodTarget = -1, nextFoodTick, nextSplitTick, nextDeliveryTick;
    bool growing;
    Perception? plan;
    V2 wander;
    public TacticalController(MatchSimulation sim, int owner, int role, int seed)
    {
        this.sim = sim; this.owner = owner; this.role = role; this.seed = seed; teamStart = owner / 5 * 5;
        growing = role == 4;
        float angle = ((owner * 97 + seed * 13) % 6283) / 1000f;
        wander = new V2(MathF.Cos(angle), MathF.Sin(angle));
    }
    int Main(int who)
    {
        int main = -1;
        for (int i = who * 16; i < (who + 1) * 16; i++) if (sim.Bodies[i].Active &&
            (main < 0 || sim.Bodies[i].Mass > sim.Bodies[main].Mass)) main = i;
        return main;
    }
    int Fragments(int who)
    {
        int n = 0; for (int i = who * 16; i < (who + 1) * 16; i++) if (sim.Bodies[i].Active) n++;
        return n;
    }
    int Partner()
    {
        if (role < 4) return Main(teamStart + (role ^ 1));
        int first = Main(teamStart), second = Main(teamStart + 2);
        if (first < 0) return second;
        if (second < 0) return first;
        return sim.PlayerMass[teamStart] <= sim.PlayerMass[teamStart + 2] ? first : second;
    }
    bool Donor => role == 1 || role == 3 || role == 4;
    static float Dot(V2 a, V2 b) => a.X * b.X + a.Y * b.Y;
    static float Unit(float x) => Math.Clamp(x, -1, 1);
    // Aggregate owner/team score can exceed the 30,000-per-cell limit.
    static float LogMass(float m) => Math.Clamp(MathF.Log(1 + Math.Max(0, m)) / MathF.Log(30001), 0, 1);
    static float Ratio(float a, float b) => Math.Clamp(MathF.Log(Math.Max(1, a) / Math.Max(1, b)) / 4, -1, 1);

    public Perception Observe()
    {
        int main = Main(owner), partner = Partner(), prey = -1, threat = -1, virus = -1, food = -1;
        var mask = new[] { false, true, true, true, true, true };
        if (main < 0) return new(new float[64], mask, main, partner, prey, threat, virus, food);
        Body self = sim.Bodies[main]; int fragments = Fragments(owner);
        if (Donor && self.Mass <= 32) { growing = true; nextDeliveryTick = Math.Max(nextDeliveryTick, sim.Tick + 25 * 4); }
        else if (Donor && growing && self.Mass >= 180 && sim.Tick >= nextDeliveryTick) growing = false;
        float preyScore = 0, threatScore = 0;
        for (int i = 0; i < sim.Bodies.Length; i++)
        {
            Body other = sim.Bodies[i];
            if (!other.Active || sim.Config.TeamId(other.Owner) == sim.Config.TeamId(owner)) continue;
            float d = (other.Position - self.Position).Length;
            if (d > 55 || sim.SpawnProtectionRemaining(other.Owner) > 0) continue;
            float gap = Math.Max(0, d - self.Radius - other.Radius);
            float score = other.Mass / (4 + gap * gap);
            if (self.Mass > other.Mass * 1.35f && score > preyScore) { prey = i; preyScore = score; }
            if (other.Mass > self.Mass * 1.3f && score > threatScore) { threat = i; threatScore = score; }
        }
        float virusDistance = 55 * 55, foodDistance = float.MaxValue;
        for (int i = 0; i < sim.Viruses.Length; i++) if (sim.VirusActive[i])
        {
            float d = (sim.Viruses[i] - self.Position).LengthSquared;
            if (d < virusDistance) { virus = i; virusDistance = d; }
        }
        var density = new float[8];
        for (int i = 0; i < sim.Config.FoodCount; i++) if (sim.Pellets[i].Active)
        {
            V2 delta = sim.Pellets[i].Position - self.Position; float d = delta.LengthSquared;
            if (d < foodDistance) { food = i; foodDistance = d; }
            if (d < 35 * 35)
            {
                int sector = (int)((MathF.Atan2(delta.Y, delta.X) + MathF.PI) / (2 * MathF.PI) * 8) % 8;
                density[sector] += 1f / 40;
            }
        }
        if (foodTarget < 0 || !sim.Pellets[foodTarget].Active || sim.Tick >= nextFoodTick)
        {
            foodTarget = food; nextFoodTick = sim.Tick + 60;
        }
        mask[Hunt] = role == 4 || prey < 0;
        mask[Escape] = threat < 0;
        mask[Deliver] = !Donor || growing || partner < 0 || self.Mass <= 32;
        mask[Merge] = fragments < 2;
        mask[Harvest] = !Donor || growing || partner < 0 || virus < 0 || self.Mass < 150 || self.Mass > 900 ||
            self.Mass < sim.VirusMass[virus] * 1.4f || (sim.Bodies[partner].Position - self.Position).Length > 32 ||
            sim.PlayerMass[sim.Bodies[partner].Owner] < self.Mass * 1.1f || threat >= 0 || fragments > 3 ||
            sim.SpawnProtectionRemaining(owner) > 0;
        var o = new List<float>(64)
        {
            Unit(self.Position.X / 125 - 1), Unit(self.Position.Y / 125 - 1),
            Unit(self.Velocity.X / 12), Unit(self.Velocity.Y / 12), LogMass(sim.PlayerMass[owner]), fragments / 16f,
            sim.SpawnProtectionRemaining(owner) / 3, sim.Remaining / 720
        };
        for (int r = 0; r < 5; r++) o.Add(r == role ? 1 : 0);
        o.Add(growing ? 1 : 0);
        AddBody(partner, true); // 6: relative partner position, range, mass, alive, mass ratio.
        int otherLeader = Main(teamStart + (role < 2 ? 2 : 0));
        if (otherLeader >= 0)
        {
            V2 d = sim.Bodies[otherLeader].Position - self.Position;
            o.Add(Unit(d.X / 55)); o.Add(Unit(d.Y / 55)); o.Add(LogMass(sim.PlayerMass[sim.Bodies[otherLeader].Owner])); o.Add(1);
        }
        else o.AddRange(new float[4]);
        AddBody(prey, false); AddBody(threat, false);
        if (virus >= 0)
        {
            V2 d = sim.Viruses[virus] - self.Position;
            o.Add(Unit(d.X / 55)); o.Add(Unit(d.Y / 55)); o.Add(Math.Min(1, d.Length / 55));
            o.Add(LogMass(sim.VirusMass[virus])); o.Add(1);
        }
        else o.AddRange(new float[5]);
        if (food >= 0)
        {
            V2 d = sim.Pellets[food].Position - self.Position;
            o.Add(Unit(d.X / 55)); o.Add(Unit(d.Y / 55)); o.Add(Math.Min(1, d.Length / 55));
        }
        else o.AddRange(new float[3]);
        o.AddRange(density.Select(v => Math.Min(1, v)));
        o.Add(partner < 0 ? 0 : Fragments(sim.Bodies[partner].Owner) / 16f);
        o.Add(partner < 0 ? 0 : sim.SpawnProtectionRemaining(sim.Bodies[partner].Owner) / 3);
        o.Add(self.Mass > 32 ? 1 : 0); o.Add(self.Mass > 36 && fragments < 16 ? 1 : 0);
        for (int a = 0; a < 6; a++) o.Add(a == action ? 1 : 0);
        float teamMass = sim.TeamMass[sim.Config.TeamId(owner)];
        o.Add(LogMass(teamMass)); o.Add(Ratio(teamMass, sim.TeamMass.Max()));
        if (o.Count != 64 || o.Any(v => !float.IsFinite(v) || Math.Abs(v) > 1.00001f)) throw new InvalidOperationException("observation contract");
        return new(o.ToArray(), mask, main, partner, prey, threat, virus, food);

        void AddBody(int id, bool aggregate)
        {
            if (id < 0) { o.AddRange(new float[6]); return; }
            Body b = sim.Bodies[id]; V2 d = b.Position - self.Position;
            o.Add(Unit(d.X / 55)); o.Add(Unit(d.Y / 55)); o.Add(Math.Min(1, d.Length / 55));
            o.Add(LogMass(aggregate ? sim.PlayerMass[b.Owner] : b.Mass)); o.Add(1); o.Add(Ratio(self.Mass, b.Mass));
        }
    }
    public int ScriptedAction(Perception p)
    {
        if (!p.Mask[Escape] && p.Main >= 0 && (sim.Bodies[p.Threat].Position - sim.Bodies[p.Main].Position).Length <
            sim.Bodies[p.Threat].Radius + sim.Bodies[p.Main].Radius + 22) return Escape;
        if (!p.Mask[Deliver] && (sim.Bodies[p.Partner].Position - sim.Bodies[p.Main].Position).Length < 45) return Deliver;
        if (!p.Mask[Harvest]) return Harvest;
        if (!p.Mask[Hunt] && (sim.Bodies[p.Prey].Position - sim.Bodies[p.Main].Position).Length < 28) return Hunt;
        if (!p.Mask[Merge] && Fragments(owner) > 5) return Merge;
        return Farm;
    }
    public void Select(int selected) { action = selected; plan = Observe(); }

    public PlayerCommand Command()
    {
        int mainId = Main(owner); if (mainId < 0 || plan == null) return new();
        Body main = sim.Bodies[mainId]; var p = plan;
        V2 target = main.Position + wander * 20;
        bool split = false, feed = false, exact = false;
        int intentionalVirus = -1;
        if (action == Escape && Live(p.Threat)) target = main.Position + (main.Position - sim.Bodies[p.Threat].Position).Normalized * 30;
        else if (action == Hunt && Live(p.Prey))
        {
            Body prey = sim.Bodies[p.Prey]; target = prey.Position + prey.Velocity * .35f;
            float gap = (prey.Position - main.Position).Length - prey.Radius - main.Radius;
            split = main.Mass > prey.Mass * 2.8f && gap < 12 && gap > 1 && sim.Tick >= nextSplitTick &&
                Fragments(owner) < 6 && sim.SpawnProtectionRemaining(prey.Owner) <= 0 && sim.SpawnProtectionRemaining(owner) <= 0;
        }
        else if (action == Harvest && p.Virus >= 0 && sim.VirusActive[p.Virus])
        { target = sim.Viruses[p.Virus]; intentionalVirus = p.Virus; }
        else if (action == Deliver && Live(p.Partner))
        {
            Body partner = sim.Bodies[p.Partner]; target = partner.Position + partner.Velocity * .1f;
            float distance = (target - main.Position).Length;
            bool edible = Fragments(owner) > 1 && sim.SpawnProtectionRemaining(owner) <= 0 && sim.SpawnProtectionRemaining(partner.Owner) <= 0;
            for (int i = owner * 16; i < (owner + 1) * 16 && edible; i++) if (sim.Bodies[i].Active && partner.Mass <= sim.Bodies[i].Mass * 1.35f) edible = false;
            V2 away = (main.Position - target).Normalized;
            V2 station = edible ? target : target + away * (main.Radius + partner.Radius + 1);
            if (distance < main.Radius + partner.Radius + 6 && main.Mass > 32)
            {
                // Direction is also the actual action's aiming vector. Do not fire while
                // steering away from the recipient or through a nearby hazard.
                exact = true;
                split = !edible && main.Mass > 36 && partner.Mass > main.Mass * .7f && Fragments(owner) < 16 &&
                    sim.Tick >= nextSplitTick && sim.SpawnProtectionRemaining(owner) <= 0 && sim.SpawnProtectionRemaining(partner.Owner) <= 0;
                feed = !split && !edible;
                if (edible) target = station;
            }
            else target = station;
        }
        else if (action == Merge) return new();
        else
        {
            if (foodTarget >= 0 && sim.Pellets[foodTarget].Active) target = sim.Pellets[foodTarget].Position;
            if (Donor && growing && Live(p.Partner))
            {
                Body partner = sim.Bodies[p.Partner]; V2 away = main.Position - partner.Position;
                if (away.Length < main.Radius + partner.Radius + 12) target = main.Position + (away.LengthSquared < .01f ? wander : away.Normalized) * 25;
            }
        }
        V2 direction = Steering(target);
        if (!exact) direction = Avoid(main, direction, intentionalVirus);
        else if (UnsafeRay(main, target)) { split = feed = false; direction = Avoid(main, direction, -1); }
        if (split) nextSplitTick = sim.Tick + (action == Deliver ? 5 : 20);
        return new PlayerCommand { Direction = direction, Split = split, Feed = feed, SplitRatio = .5f,
            HasSplitDirection = split, SplitDirection = direction, TargetRelativeFeed = feed };
    }
    bool Live(int id) => id >= 0 && sim.Bodies[id].Active;
    V2 Steering(V2 target)
    {
        float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
        for (int i = owner * 16; i < (owner + 1) * 16; i++) if (sim.Bodies[i].Active)
        {
            Body b = sim.Bodies[i]; float r = b.Radius;
            left = Math.Min(left, b.Position.X - r); right = Math.Max(right, b.Position.X + r);
            bottom = Math.Min(bottom, b.Position.Y - r); top = Math.Max(top, b.Position.Y + r);
        }
        V2 center = new((left + right) * .5f, (bottom + top) * .5f);
        float extent = Math.Max((right - left) * .375f, (top - bottom) * .5f);
        float view = Math.Clamp(extent * Math.Max(8 / MathF.Sqrt(Math.Max(.001f, extent)), 1.5f), 10, 100) * 1.1f;
        V2 delta = target - center;
        if (delta.Length < .7f) return new();
        return delta / Math.Max(view, delta.Length);
    }
    V2 Avoid(Body self, V2 direction, int intentionalVirus)
    {
        if (direction.LengthSquared < .0001f) return direction;
        float magnitude = direction.Length;
        V2 safe = direction.Normalized;
        // A stable tangent at obstacles avoids alternating left/right replans.
        int sign = ((owner + seed) & 1) == 0 ? 1 : -1;
        for (int i = 0; i < sim.Viruses.Length; i++) if (sim.VirusActive[i] && i != intentionalVirus && self.Mass > sim.VirusMass[i] * 1.25f)
        {
            V2 delta = self.Position - sim.Viruses[i]; float d = delta.Length;
            float radius = self.Radius + IngestionRules.Radius(sim.VirusMass[i]) + 3;
            if (d < radius + 7)
            {
                V2 away = d > .001f ? delta / d : wander;
                if (Dot(safe, away) < .5f)
                    safe = (away * 1.5f + new V2(-away.Y, away.X) * sign).Normalized;
            }
        }
        float margin = self.Radius + 2;
        if (self.Position.X < margin && safe.X < 0) safe.X = .4f;
        if (self.Position.X > 250 - margin && safe.X > 0) safe.X = -.4f;
        if (self.Position.Y < margin && safe.Y < 0) safe.Y = .4f;
        if (self.Position.Y > 250 - margin && safe.Y > 0) safe.Y = -.4f;
        return safe.Normalized * Math.Min(1, magnitude);
    }
    bool UnsafeRay(Body main, V2 target)
    {
        V2 delta = target - main.Position; float distance = delta.Length;
        if (distance < .01f) return false;
        V2 axis = delta / distance;
        for (int i = 0; i < sim.Viruses.Length; i++) if (sim.VirusActive[i])
        {
            V2 offset = sim.Viruses[i] - main.Position; float along = Dot(offset, axis);
            if (along > 0 && along < distance && (offset - axis * along).Length < main.Radius + IngestionRules.Radius(sim.VirusMass[i]) + 1) return true;
        }
        return false;
    }
}
