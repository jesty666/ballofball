using System;
using Ball.Network;
using UnityEngine;

namespace Ball.Runtime
{
    // The same five-second lifetime on native Android and Unity desktop/iOS.
    internal sealed class VoiceCapture:IDisposable
    {
        private AudioClip clip;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject native;
#endif
        private bool active;
        public static bool Active{get;private set;}
        public int Frequency{get;private set;}=VoiceClipFormat.SampleRate;
        public int Channels{get;private set;}=1;
        public bool IsRunning
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if(native!=null)return native.Call<bool>("isRunning");
#endif
                return clip!=null&&Microphone.IsRecording(null);
            }
        }
        public static VoiceCapture Start()
        {
            var capture=new VoiceCapture();
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                capture.native=new AndroidJavaObject("org.cellgarden.offline.voice.MatchVoiceRecorder");
                if(!capture.native.Call<bool>("start")){capture.Dispose();return null;}
#else
                if(Microphone.devices.Length==0)return null;
                capture.clip=Microphone.Start(null,false,5,VoiceClipFormat.SampleRate);
                if(capture.clip==null)return null;
                capture.Frequency=capture.clip.frequency;capture.Channels=capture.clip.channels;
#endif
                capture.active=true;Active=true;
                // Silence this application's speakers before speech begins.
                // Restored on every stop/cancel path, respecting audio settings.
                GameplayAudio.SuppressForVoice(true);
                return capture;
            }
            catch{capture.Dispose();throw;}
        }
        public float[] Read(bool complete)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if(native!=null)
            {
                short[] pcm=native.Call<short[]>("finish");var samples=new float[pcm.Length];
                for(int i=0;i<pcm.Length;i++)samples[i]=pcm[i]/32768f;
                return samples;
            }
#endif
            if(clip==null)return Array.Empty<float>();
            int frames=Microphone.GetPosition(null);if(frames<=0&&complete)frames=clip.samples;
            frames=Math.Min(frames,clip.samples);Microphone.End(null);
            var output=new float[frames*clip.channels];
            if(!clip.GetData(output,0))throw new InvalidOperationException("microphone_read_failed");
            return output;
        }
        public void Dispose()
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if(native!=null){try{native.Call("cancel");}finally{native.Dispose();native=null;}}
#endif
                if(clip!=null){Microphone.End(null);UnityEngine.Object.Destroy(clip);clip=null;}
            }
            finally{if(active){active=false;Active=false;GameplayAudio.SuppressForVoice(false);}}
        }
    }
}
