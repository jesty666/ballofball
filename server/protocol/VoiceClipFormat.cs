using System;
using System.IO;

namespace Ball.Network
{
    // Short, complete Opus recordings. Media bytes travel over scoped HTTP;
    // only small announcements share the reliable gameplay connection.
    public static class VoiceClipFormat
    {
        public const int SampleRate=16000,FrameSamples=320,MaxSeconds=5,MinSamples=3200,MaxSamples=SampleRate*MaxSeconds;
        public const int HeaderBytes=12,MaxBytes=24*1024,MaxLookahead=1600,MaxPacketBytes=120,MaxFrames=255;
        public readonly struct Info
        {
            public readonly int Samples,Lookahead,Frames;
            public Info(int samples,int lookahead,int frames){Samples=samples;Lookahead=lookahead;Frames=frames;}
        }
        public static Info Validate(byte[] data)
        {
            if(data==null||data.Length<HeaderBytes||data.Length>MaxBytes||data[0]!=66||data[1]!=86||data[2]!=67||data[3]!=49)
                throw new InvalidDataException("invalid_voice_clip");
            int samples=Read32(data,4),lookahead=Read16(data,8),frames=Read16(data,10);
            if(samples<MinSamples||samples>MaxSamples||lookahead>MaxLookahead||frames<1||frames>MaxFrames||
                frames!=(samples+lookahead+FrameSamples-1)/FrameSamples)throw new InvalidDataException("invalid_voice_duration");
            int offset=HeaderBytes;
            for(int i=0;i<frames;i++)
            {
                if(offset+2>data.Length)throw new InvalidDataException("invalid_voice_packet");
                int bytes=Read16(data,offset);offset+=2;
                if(bytes<1||bytes>MaxPacketBytes||offset+bytes>data.Length||PacketSamples(data,offset,bytes)!=FrameSamples)
                    throw new InvalidDataException("invalid_voice_packet");
                offset+=bytes;
            }
            if(offset!=data.Length)throw new InvalidDataException("invalid_voice_trailing_data");
            return new Info(samples,lookahead,frames);
        }
        // RFC 6716 TOC duration. This bounds decoder work even for a forged
        // packet claiming a much shorter recording in the outer header.
        public static int PacketSamples(byte[] data,int offset,int length)
        {
            int config=data[offset]>>3;
            int frame=config>=16?(SampleRate<< (config&3))/400:config>=12?(SampleRate/100)<<(config&1):
                (config&3)==3?SampleRate*60/1000:(SampleRate/100)<<(config&3);
            int code=data[offset]&3;
            int count=code==0?1:code==3?(length>=2?data[offset+1]&63:0):2;
            return frame*count;
        }
        public static int Read16(byte[] value,int at)=>value[at]|value[at+1]<<8;
        public static int Read32(byte[] value,int at)=>value[at]|value[at+1]<<8|value[at+2]<<16|value[at+3]<<24;
        public static void Write16(byte[] value,int at,int number){value[at]=(byte)number;value[at+1]=(byte)(number>>8);}
        public static void Write32(byte[] value,int at,int number){Write16(value,at,number);Write16(value,at+2,number>>16);}
    }
}
