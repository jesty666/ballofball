using System;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed class FrameMetrics
    {
        private readonly float[] frames=new float[600],sorted=new float[600];
        private readonly float[] simulationFrames=new float[600],renderFrames=new float[600];
        private int count,gc;
        private int firstFoodRebuilds;
        private float elapsed,simulation,render,maximum;
        public void Add(float delta,float simulationMs,float renderMs,int tick,int bodies,int foodRebuilds)
        {
            if(count==0) { gc=GC.CollectionCount(0); firstFoodRebuilds=foodRebuilds; }
            simulationFrames[count]=simulationMs; renderFrames[count]=renderMs;
            frames[count++]=delta*1000; elapsed+=delta; simulation+=simulationMs; render+=renderMs; maximum=Mathf.Max(maximum,delta*1000);
            if(elapsed<5 && count<frames.Length) return;
            Array.Copy(frames,sorted,count); Array.Sort(sorted,0,count);
            Debug.Log("BALL_METRICS tick="+tick+" bodies="+bodies+" fps="+(count/elapsed).ToString("F1")+" frame_p50_ms="+sorted[(count-1)/2].ToString("F2")+" frame_p95_ms="+sorted[(int)((count-1)*.95f)].ToString("F2")+" frame_p99_ms="+sorted[(int)((count-1)*.99f)].ToString("F2")+" frame_max_ms="+maximum.ToString("F2")+" simulation_frame_ms="+(simulation/count).ToString("F3")+" render_cpu_ms="+(render/count).ToString("F3")+" gc0="+(GC.CollectionCount(0)-gc));
            Debug.Log("BALL_CPU_METRICS tick="+tick+" simulation_p95_ms="+Percentile(simulationFrames,.95f).ToString("F3")+" simulation_p99_ms="+Percentile(simulationFrames,.99f).ToString("F3")+" render_p95_ms="+Percentile(renderFrames,.95f).ToString("F3")+" render_p99_ms="+Percentile(renderFrames,.99f).ToString("F3")+" food_rebuilds="+(foodRebuilds-firstFoodRebuilds));
            count=0; elapsed=simulation=render=maximum=0;
        }
        private float Percentile(float[] values,float fraction)
        { Array.Copy(values,sorted,count); Array.Sort(sorted,0,count); return sorted[(int)((count-1)*fraction)]; }
    }
}
