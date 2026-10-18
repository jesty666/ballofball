using System;
using System.Collections.Generic;
using System.IO;
using Ball.Domain;
using Ball.Network.V1;

namespace Ball.Network
{
    public readonly struct MatchIngestionNotice
    {
        public readonly uint Tick, Bodies;
        public readonly int EaterSlot, VictimSlot;
        public readonly string EaterName, VictimName;
        public MatchIngestionNotice(uint tick, int eater, int victim, string eaterName, string victimName, uint bodies)
        { Tick=tick; EaterSlot=eater; VictimSlot=victim; EaterName=eaterName; VictimName=victimName; Bodies=bodies; }
    }

    public readonly struct MatchSocialNotice
    {
        public readonly uint Tick;
        public readonly int TargetSlot;
        public readonly SocialNoticeKind Kind;
        public readonly string ActorName;
        public MatchSocialNotice(uint tick,int target,SocialNoticeKind kind,string actorName)
        {Tick=tick;TargetSlot=target;Kind=kind;ActorName=actorName;}
    }

    // Exclusively owned by the foreground or background connection pump. Reliable session sequencing keeps
    // duplicates/resync from replaying notices; deadlines are server ticks,
    // not three seconds restarted whenever a packet or baseline arrives.
    public sealed class MatchFeedbackState
    {
        private readonly Queue<MatchIngestionNotice> notices=new Queue<MatchIngestionNotice>();
        private readonly Queue<MatchSocialNotice> socialNotices=new Queue<MatchSocialNotice>();
        private uint[] deadlines, spawns;
        public bool Initialized { get; private set; }
        public uint Sequence { get; private set; }
        public uint ServerTick { get; private set; }
        public int DroppedNotices { get; private set; }
        public int PendingNotices { get { return notices.Count; } }
        public int SpectatorCount { get; private set; }

        public bool Apply(MatchFeedback value, uint tick, int players)
        {
            if(value==null||players<1||players>64||value.Sequence==0||value.Sequence==uint.MaxValue)
                throw new InvalidDataException("Invalid match feedback identity");
            if(Initialized&&value.Sequence<=Sequence) return false;
            if(value.CalculateSize()>24*1024||value.Ingestions.Count>32||value.Protections.Count>players||value.Social.Count>8||value.SpectatorCount>16||
                (!Initialized?(value.Sequence!=1||!value.Initial||value.Ingestions.Count!=0||value.Social.Count!=0):
                    value.Initial||value.Sequence!=Sequence+1||tick<ServerTick||deadlines.Length!=players))
                throw new InvalidDataException("Invalid match feedback stream");
            var known=new MatchFeedback { Sequence=value.Sequence, Initial=value.Initial };
            if(value.HasSpectatorCount)known.SpectatorCount=value.SpectatorCount;
            ulong owners=0;
            foreach(var protection in value.Protections)
            {
                if(protection.OwnerSlot>=players||protection.SpawnVersion==0||protection.SpawnVersion>int.MaxValue||
                    protection.UntilTick<=tick||(ulong)protection.UntilTick>(ulong)tick+MatchSimulation.RespawnProtectionTicks||
                    (owners&(1UL<<(int)protection.OwnerSlot))!=0||!protection.Equals(new SpawnProtection {
                        OwnerSlot=protection.OwnerSlot,SpawnVersion=protection.SpawnVersion,UntilTick=protection.UntilTick }))
                    throw new InvalidDataException("Invalid spawn protection");
                owners|=1UL<<(int)protection.OwnerSlot; known.Protections.Add(protection);
            }
            foreach(var ingestion in value.Ingestions)
            {
                if(ingestion.EaterSlot>=players||ingestion.VictimSlot>=players||ingestion.EaterSlot==ingestion.VictimSlot||
                    ingestion.EventTick!=tick||ingestion.Bodies<1||ingestion.Bodies>MatchConfig.MaxFragments||
                    string.IsNullOrWhiteSpace(ingestion.EaterName)||string.IsNullOrWhiteSpace(ingestion.VictimName)||
                    ingestion.EaterName.Length>64||ingestion.VictimName.Length>64||
                    !ingestion.Equals(new IngestionNotice { EaterSlot=ingestion.EaterSlot,VictimSlot=ingestion.VictimSlot,
                        EaterName=ingestion.EaterName,VictimName=ingestion.VictimName,Bodies=ingestion.Bodies,EventTick=ingestion.EventTick }))
                    throw new InvalidDataException("Invalid ingestion notice");
                known.Ingestions.Add(ingestion);
            }
            foreach(var social in value.Social)
            {
                if(social.TargetSlot>=players||social.EventTick!=tick||
                    (social.Kind!=SocialNoticeKind.Watching&&social.Kind!=SocialNoticeKind.Joined)||
                    string.IsNullOrWhiteSpace(social.ActorName)||social.ActorName.Length>64||
                    !social.Equals(new SocialNotice {Kind=social.Kind,ActorName=social.ActorName,TargetSlot=social.TargetSlot,EventTick=social.EventTick}))
                    throw new InvalidDataException("Invalid social notice");
                known.Social.Add(social);
            }
            if(!known.Equals(value)) throw new InvalidDataException("Unknown match feedback metadata");
            // Validate the entire message before publishing any mutation.
            if(deadlines==null) { deadlines=new uint[players];spawns=new uint[players]; }
            Array.Clear(deadlines,0,players);Array.Clear(spawns,0,players);
            foreach(var protection in value.Protections)
            { deadlines[protection.OwnerSlot]=protection.UntilTick;spawns[protection.OwnerSlot]=protection.SpawnVersion; }
            foreach(var ingestion in value.Ingestions)
            {
                if(notices.Count>=64) { notices.Dequeue();DroppedNotices++; }
                notices.Enqueue(new MatchIngestionNotice(tick,(int)ingestion.EaterSlot,(int)ingestion.VictimSlot,
                    ingestion.EaterName,ingestion.VictimName,ingestion.Bodies));
            }
            foreach(var social in value.Social)
            {
                if(socialNotices.Count>=16){socialNotices.Dequeue();DroppedNotices++;}
                socialNotices.Enqueue(new MatchSocialNotice(tick,(int)social.TargetSlot,social.Kind,social.ActorName));
            }
            SpectatorCount=(int)value.SpectatorCount;
            Sequence=value.Sequence;ServerTick=tick;Initialized=true;return true;
        }
        public bool TryDequeueSocial(out MatchSocialNotice notice)
        {
            if(socialNotices.Count==0){notice=default;return false;}
            notice=socialNotices.Dequeue();return true;
        }
        public float ProtectionRemaining(int owner, int spawn, uint sceneTick)
        {
            if(!Initialized||owner<0||owner>=spawns.Length||spawns[owner]!=(uint)spawn) return 0;
            uint now=Math.Max(sceneTick,ServerTick);
            return deadlines[owner]>now?(deadlines[owner]-now)*MatchConfig.Step:0;
        }
        public bool TryDequeue(out MatchIngestionNotice notice)
        {
            if(notices.Count==0) { notice=default;return false; }
            notice=notices.Dequeue();return true;
        }
    }
}
