using Ball.Domain;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private PlayerCommand[] localAudioCommands;
        private SimulationActionSource[] localAudioSources;

        private void StepLocalWithAudio(PlayerCommand command)
        {
            if(localAudioCommands==null||localAudioCommands.Length!=Match.Config.Players)
            {
                localAudioCommands=new PlayerCommand[Match.Config.Players];
                localAudioSources=new SimulationActionSource[Match.Config.Players];
            }
            // Action-source identities enable the existing observational birth
            // trace. They do not change the local commands or simulation RNG.
            uint step=(uint)Match.Tick+1;
            localAudioCommands[0]=command;
            localAudioSources[0]=new SimulationActionSource(1,command.Split?step:0,command.Feed?1u:0,command.Feed?step:0);
            Match.Step(localAudioCommands,localAudioSources);
            gameplayAudio?.ObserveLocal(Match);
            foreach(var ingestion in Match.LastIngestions)
                if(ingestion.EnemyEliminated)
                ui.ShowIngestion(PlayerIdentity.Name(ingestion.Eater),PlayerIdentity.Name(ingestion.Victim),(uint)ingestion.Tick,1,ingestion.Eater,ingestion.Victim);
        }
    }
}
