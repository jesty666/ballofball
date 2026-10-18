using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Ball.Network.V1;

namespace Ball.Network
{
    public readonly struct RoomVoiceNotice
    {
        public readonly VoiceNotice Value;
        public readonly uint Tick;
        public readonly long ArrivedAt;
        public RoomVoiceNotice(VoiceNotice value,uint tick,long arrivedAt){Value=value;Tick=tick;ArrivedAt=arrivedAt;}
    }
    // Exclusively owned by the normal/background connection pump. The runtime
    // never reads this object until the background worker has been joined.
    public sealed class RoomVoiceState
    {
        private readonly Queue<RoomVoiceNotice> notices=new Queue<RoomVoiceNotice>();
        private readonly Dictionary<string,VoiceNotice> seen=new Dictionary<string,VoiceNotice>();
        private readonly Queue<string> seenOrder=new Queue<string>();
        public bool Ready{get;private set;}
        public bool CanSpeak{get;private set;}
        public bool FloorControl{get;private set;}
        public ulong FloorRevision{get;private set;}
        public int FloorSpeakerSlot{get;private set;}=-1;
        public string FloorSpeakerName{get;private set;}
        public bool FloorPlayback{get;private set;}
        private long floorDeadline;
        private VoiceFloor lastFloor;
        public bool FloorBusy{get{return FloorSpeakerSlot>=0&&Stopwatch.GetTimestamp()<floorDeadline;}}
        public string AccessToken{get;private set;}
        public int PendingCount{get{return notices.Count;}}
        public int DroppedNotices{get;private set;}
        public void Configure(VoiceSession value)
        {
            if(value==null||!Hex(value.AccessToken,64)||value.MaxDurationMillis!=5000||value.MaxBytes!=VoiceClipFormat.MaxBytes||
                !value.Equals(new VoiceSession{AccessToken=value.AccessToken,CanSpeak=value.CanSpeak,MaxDurationMillis=value.MaxDurationMillis,MaxBytes=value.MaxBytes,FloorControl=value.FloorControl}))
                throw new InvalidDataException("Invalid voice session");
            if(Ready&&(AccessToken!=value.AccessToken||CanSpeak!=value.CanSpeak||FloorControl!=value.FloorControl))throw new InvalidDataException("Changed voice session");
            AccessToken=value.AccessToken;CanSpeak=value.CanSpeak;FloorControl=value.FloorControl;Ready=true;
        }
        public void ApplyFloor(VoiceFloor value,int players,long arrivedAt=0)
        {
            if(!Ready||!FloorControl||value==null||value.Revision==0||
                value.Busy&&(value.SpeakerSlot>=players||string.IsNullOrWhiteSpace(value.SpeakerName)||value.SpeakerName.Length>64||value.RemainingMillis<1||value.RemainingMillis>15000)||
                !value.Busy&&(value.SpeakerSlot!=0||value.SpeakerName.Length!=0||value.RemainingMillis!=0||value.Playback)||
                !value.Equals(new VoiceFloor{Revision=value.Revision,Busy=value.Busy,SpeakerSlot=value.SpeakerSlot,SpeakerName=value.SpeakerName,RemainingMillis=value.RemainingMillis,Playback=value.Playback}))
                throw new InvalidDataException("Invalid voice floor");
            if(value.Revision<FloorRevision)return;
            if(value.Revision==FloorRevision){if(!value.Equals(lastFloor))throw new InvalidDataException("Changed voice floor revision");return;}
            lastFloor=value.Clone();FloorRevision=value.Revision;FloorSpeakerSlot=value.Busy?(int)value.SpeakerSlot:-1;FloorSpeakerName=value.SpeakerName;FloorPlayback=value.Playback;
            floorDeadline=(arrivedAt==0?Stopwatch.GetTimestamp():arrivedAt)+(long)(value.RemainingMillis*(double)Stopwatch.Frequency/1000);
        }
        private static bool Hex(string text,int length)
        {
            if(text==null||text.Length!=length)return false;
            foreach(char c in text)if(!(c>='0'&&c<='9'||c>='a'&&c<='f'))return false;
            return true;
        }
        public void Enqueue(VoiceNotice value,uint tick,int players,long arrivedAt)
        {
            if(!Ready||value==null||!Hex(value.ClipId,32)||value.SpeakerSlot>=players||string.IsNullOrWhiteSpace(value.SpeakerName)||
                value.SpeakerName.Length>64||value.Samples<VoiceClipFormat.MinSamples||value.Samples>VoiceClipFormat.MaxSamples||value.Sha256.Length!=32||
                !value.Equals(new VoiceNotice{ClipId=value.ClipId,SpeakerSlot=value.SpeakerSlot,SpeakerName=value.SpeakerName,Samples=value.Samples,Sha256=value.Sha256}))
                throw new InvalidDataException("Invalid voice notice");
            VoiceNotice previous;
            if(seen.TryGetValue(value.ClipId,out previous))
            {if(!previous.Equals(value))throw new InvalidDataException("Changed voice clip identity");return;}
            var copy=value.Clone();seen.Add(value.ClipId,copy);seenOrder.Enqueue(value.ClipId);
            if(seen.Count>128)seen.Remove(seenOrder.Dequeue());
            if(notices.Count>=4){notices.Dequeue();DroppedNotices++;}
            notices.Enqueue(new RoomVoiceNotice(copy,tick,arrivedAt==0?Stopwatch.GetTimestamp():arrivedAt));
        }
        public bool TryDequeue(out RoomVoiceNotice notice)
        {if(notices.Count==0){notice=default;return false;}notice=notices.Dequeue();return true;}
        public void DiscardNotices(){DroppedNotices+=notices.Count;notices.Clear();}
        public void Reset(){Ready=false;CanSpeak=false;FloorControl=false;FloorRevision=0;FloorSpeakerSlot=-1;FloorSpeakerName=null;FloorPlayback=false;lastFloor=null;floorDeadline=0;AccessToken=null;notices.Clear();seen.Clear();seenOrder.Clear();DroppedNotices=0;}
    }
}
