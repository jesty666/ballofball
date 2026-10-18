#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Globalization;
using System.IO;
using Ball.Domain;

namespace Ball.Runtime
{
    // Opt-in development capture. Allocate once, write only after measurement.
    internal sealed class FeedFrameCapture
    {
        private struct Row
        {
            public int frame,phase,slot,life,renderLife,activeCount;
            public uint tick,state;
            public double time;
            public bool rendered,authorityActive;
            public V2 authority,velocity,position;
            public float cameraX,cameraY,cameraSize;
        }
        private readonly Row[] rows=new Row[262144];
        public int Frames { get; private set; }
        public int Count { get; private set; }
        public int Dropped { get; private set; }
        public void Sample(BallApplication app,double elapsed,int phase)
        {
            var scene=app.ProfileConnection.Scene;
            var camera=app.ProfileCamera; var cameraPosition=camera.transform.position;
            int active=0;
            for(int index=scene.Config.FoodCount;index<scene.Pellets.Length;index++) {
                V2 point; int life;
                if(scene.Pellets[index].Active||app.TryProfileFeedVisual(index-scene.Config.FoodCount,out life,out point)) active++;
            }
            if(active==0) Add(new Row { frame=Frames,time=elapsed,phase=phase,slot=-1,activeCount=0,
                tick=scene.ServerTick,state=scene.StateId,cameraX=cameraPosition.x,cameraY=cameraPosition.y,cameraSize=camera.orthographicSize });
            for(int index=scene.Config.FoodCount;index<scene.Pellets.Length;index++) {
                var feed=scene.Pellets[index];
                V2 position; int slot=index-scene.Config.FoodCount,renderLife;
                bool rendered=app.TryProfileFeedVisual(slot,out renderLife,out position);
                if(!feed.Active&&!rendered) continue;
                Add(new Row { frame=Frames,time=elapsed,phase=phase,slot=slot,life=feed.LifeGeneration,renderLife=renderLife,activeCount=active,authorityActive=feed.Active,
                    tick=scene.ServerTick,state=scene.StateId,rendered=rendered,authority=feed.Position,velocity=feed.Velocity,
                    position=position,cameraX=cameraPosition.x,cameraY=cameraPosition.y,cameraSize=camera.orthographicSize });
            }
            Frames++;
        }
        private void Add(Row row) { if(Count<rows.Length) rows[Count++]=row; else Dropped++; }
        public void Write(string path)
        {
            using(var writer=new StreamWriter(path,false,new System.Text.UTF8Encoding(false),65536)) {
                writer.WriteLine("frame,elapsed_seconds,phase,slot,authority_life,render_life,observed_count,server_tick,state,authority_active,rendered,authority_x,authority_y,authority_vx,authority_vy,render_x,render_y,camera_x,camera_y,camera_size");
                for(int i=0;i<Count;i++) {
                    var r=rows[i]; writer.Write(r.frame);
                    Number(writer,r.time); Number(writer,r.phase); Number(writer,r.slot); Number(writer,r.life); Number(writer,r.renderLife); Number(writer,r.activeCount);
                    Number(writer,r.tick); Number(writer,r.state); Number(writer,r.authorityActive?1:0); Number(writer,r.rendered?1:0);
                    Number(writer,r.authority.X); Number(writer,r.authority.Y); Number(writer,r.velocity.X); Number(writer,r.velocity.Y);
                    Number(writer,r.position.X); Number(writer,r.position.Y); Number(writer,r.cameraX); Number(writer,r.cameraY); Number(writer,r.cameraSize); writer.WriteLine();
                }
            }
        }
        private static void Number(TextWriter writer,double value)
        { writer.Write(','); writer.Write(value.ToString("R",CultureInfo.InvariantCulture)); }
    }
}
#endif
