using Ball.Domain;
using System.Threading;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool trainingCamp;
        public bool TrainingCampActive {get{return trainingCamp&&Match!=null;}}
        public void StartTrainingCamp()
        {
            // Cancel in-flight home requests; the local session never needs
            // login, a room ticket, multiplayer transport or remote resources.
            CancelHomeServerProbe();DisposeCommunityNotifications();
            networkLifetime?.Cancel();networkLifetime?.Dispose();networkLifetime=new CancellationTokenSource();
            restoringSavedSession=false;activeRoom=null;networkSpectator=false;
            StartLocalMatch(TrainingCampRules.CreateConfiguration(),true);
        }
        private void AddTrainingBall()
        {
            if(!TrainingCampActive)return;
            ui.TrainingBallAdded(Match.AddTrainingBall());worldRenderer.Render(Match,1,0);ui.UpdateHud(Match,60,0);
        }
        private void ResetTrainingScore()
        {
            if(!TrainingCampActive)return;input.Clear();clock.Reset();Match.ResetTrainingScore();
            worldRenderer.SetMovementIndicator(-1,new V2());worldRenderer.Render(Match,1,0);ui.UpdateHud(Match,60,0);
        }
        private void ClearTrainingFragments()
        {
            if(!TrainingCampActive)return;input.Clear();clock.Reset();Match.ClearTrainingFragments();
            worldRenderer.SetMovementIndicator(-1,new V2());worldRenderer.Render(Match,1,0);ui.UpdateHud(Match,60,0);
        }
    }
}
