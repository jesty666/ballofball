using System;
using System.IO;
using System.Threading;

namespace Ball.Network
{
    // Conservative speech cleanup, not a human/non-human classifier. Android
    // also supplies hardware/platform noise suppression where available.
    public static class VoiceSignal
    {
        public static float[] PrepareInput(float[] samples,int channels,int frequency,float gain,CancellationToken cancellation=default)
        {
            if(samples==null||channels<1||channels>2||frequency<8000||frequency>96000||samples.Length%channels!=0||samples.Length>(long)frequency*channels*5)
                throw new InvalidDataException("invalid_microphone_samples");
            gain=Gain(gain);
            var output=new float[samples.Length];var previous=new double[channels];var filtered=new double[channels];
            double alpha=Math.Exp(-2*Math.PI*80/frequency);
            int block=Math.Max(1,frequency/100)*channels;
            double envelope=0;
            for(int start=0;start<samples.Length;start+=block)
            {
                cancellation.ThrowIfCancellationRequested();
                int end=Math.Min(samples.Length,start+block);double energy=0;
                for(int i=start;i<end;i++)
                {
                    float value=samples[i];if(float.IsNaN(value)||float.IsInfinity(value))throw new InvalidDataException("invalid_microphone_samples");
                    int c=i%channels;double high=alpha*(filtered[c]+value-previous[c]);previous[c]=value;filtered[c]=high;
                    output[i]=(float)high;energy+=high*high;
                }
                double rms=Math.Sqrt(energy/Math.Max(1,end-start));
                // Quiet background is attenuated gently; no hard speech cuts.
                double target=Math.Min(1,rms/.0015);double from=envelope;
                envelope=target>envelope?target:envelope*.85+target*.15;
                for(int i=start;i<end;i++)output[i]=Limit(output[i]*gain*(float)(from+(envelope-from)*(i-start+1)/(end-start)));
            }
            return output;
        }
        public static float[] Playback(float[] samples,float gain)
        {
            gain=Gain(gain);var output=new float[samples.Length];
            for(int i=0;i<samples.Length;i++)output[i]=Limit(samples[i]*gain);
            return output;
        }
        private static float Gain(float gain)=>float.IsNaN(gain)||float.IsInfinity(gain)?1:Math.Max(0,Math.Min(2,gain));
        private static float Limit(float value)
        {
            if(float.IsNaN(value)||float.IsInfinity(value))return 0;
            float a=Math.Abs(value);
            return a<=.85f?value:Math.Sign(value)*(.85f+.15f*(1-(float)Math.Exp(-(a-.85f)/.15f)));
        }
    }
}
