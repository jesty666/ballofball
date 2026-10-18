using System;
using System.IO;
using System.Threading;
using Concentus.Enums;
using Concentus.Structs;

namespace Ball.Network
{
    public static class VoiceCodec
    {
        // Explicit managed codecs work under IL2CPP without runtime native
        // library probing or dependence on the original game's SDK/service.
#pragma warning disable CS0618
        public static byte[] Encode(float[] input,int channels,int frequency,CancellationToken cancellation=default)
        {
            if(input==null||channels<1||channels>2||frequency<8000||frequency>96000||input.Length%channels!=0)
                throw new InvalidDataException("invalid_microphone_samples");
            int inputFrames=input.Length/channels;
            if(inputFrames>frequency*VoiceClipFormat.MaxSeconds)throw new InvalidDataException("voice_too_long");
            int count=(int)((long)inputFrames*VoiceClipFormat.SampleRate/frequency);
            if(count<VoiceClipFormat.MinSamples)throw new InvalidDataException("voice_too_short");
            var encoder=new OpusEncoder(VoiceClipFormat.SampleRate,1,OpusApplication.OPUS_APPLICATION_VOIP)
                {Bitrate=16000,UseVBR=false,UseDTX=false,Complexity=3,SignalType=OpusSignal.OPUS_SIGNAL_VOICE};
            int lookahead=encoder.Lookahead;
            int frames=(count+lookahead+VoiceClipFormat.FrameSamples-1)/VoiceClipFormat.FrameSamples;
            var source=new short[frames*VoiceClipFormat.FrameSamples];
            // Anti-alias by averaging source intervals when downsampling;
            // linear interpolation when the microphone runs below 16 kHz.
            for(int i=0;i<count;i++)
            {
                if((i&1023)==0)cancellation.ThrowIfCancellationRequested();
                double start=(double)i*frequency/VoiceClipFormat.SampleRate;
                double end=(double)(i+1)*frequency/VoiceClipFormat.SampleRate;
                double sum=0,weight=0;
                if(frequency>=VoiceClipFormat.SampleRate)
                    for(int n=(int)start;n<Math.Ceiling(end)&&n<inputFrames;n++)
                    {double w=Math.Min(end,n+1)-Math.Max(start,n);for(int c=0;c<channels;c++)sum+=input[n*channels+c]*w;weight+=w*channels;}
                else
                {
                    int first=Math.Min((int)start,inputFrames-1),next=Math.Min(first+1,inputFrames-1);double t=start-first;
                    for(int c=0;c<channels;c++)sum+=input[first*channels+c]*(1-t)+input[next*channels+c]*t;weight=channels;
                }
                double value=weight>0?sum/weight:0;
                if(double.IsNaN(value)||double.IsInfinity(value))throw new InvalidDataException("invalid_microphone_samples");
                source[i]=(short)Math.Round(Math.Max(-1,Math.Min(1,value))*32767);
            }
            var encoded=new byte[VoiceClipFormat.MaxBytes];encoded[0]=66;encoded[1]=86;encoded[2]=67;encoded[3]=49;
            VoiceClipFormat.Write32(encoded,4,count);VoiceClipFormat.Write16(encoded,8,lookahead);VoiceClipFormat.Write16(encoded,10,frames);
            var packet=new byte[VoiceClipFormat.MaxPacketBytes];int offset=VoiceClipFormat.HeaderBytes;
            for(int frame=0;frame<frames;frame++)
            {
                cancellation.ThrowIfCancellationRequested();
                int length=encoder.Encode(source,frame*VoiceClipFormat.FrameSamples,VoiceClipFormat.FrameSamples,packet,0,packet.Length);
                if(offset+length+2>encoded.Length)throw new InvalidDataException("voice_encoding_budget");
                VoiceClipFormat.Write16(encoded,offset,length);offset+=2;Buffer.BlockCopy(packet,0,encoded,offset,length);offset+=length;
            }
            Array.Resize(ref encoded,offset);VoiceClipFormat.Validate(encoded);return encoded;
        }
        public static float[] Decode(byte[] data,CancellationToken cancellation=default)
        {
            var info=VoiceClipFormat.Validate(data);var decoder=new OpusDecoder(VoiceClipFormat.SampleRate,1);
            var frame=new short[VoiceClipFormat.FrameSamples];var output=new float[info.Samples];int offset=VoiceClipFormat.HeaderBytes;
            for(int n=0;n<info.Frames;n++)
            {
                cancellation.ThrowIfCancellationRequested();int bytes=VoiceClipFormat.Read16(data,offset);offset+=2;
                int samples=decoder.Decode(data,offset,bytes,frame,0,frame.Length,false);offset+=bytes;
                if(samples!=frame.Length)throw new InvalidDataException("invalid_voice_decode_duration");
                for(int i=0;i<samples;i++)
                {int index=n*frame.Length+i-info.Lookahead;if(index>=0&&index<output.Length)output[index]=frame[i]/32768f;}
            }
            return output;
        }
#pragma warning restore CS0618
    }
}
