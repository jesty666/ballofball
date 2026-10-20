using System;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;

namespace Ball.Runtime
{
    // Observe committed gameplay only. Button presses and predicted bodies are
    // deliberately not sound sources: rejected actions must stay silent.
    public sealed class GameplayAudio : IDisposable
    {
        private static readonly System.Collections.Generic.List<GameplayAudio> live=new System.Collections.Generic.List<GameplayAudio>();
        public static void SuppressForVoice(bool suppress)
        {
            foreach(var audio in live)
            {
                audio.absorptionSource.mute=suppress;audio.feedSource.mute=suppress;audio.splitSource.mute=suppress;
            }
        }
        private readonly GameObject root;
        private readonly AudioSource absorptionSource,feedSource,splitSource;
        private readonly AudioClip absorptionClip,feedClip;
        private readonly SimulationActionAttempt[] localAttempts=new SimulationActionAttempt[SimulationActionTrace.MaxAttempts];
        private readonly SimulationBirth[] localBirths=new SimulationBirth[SimulationActionTrace.MaxBirths];
        private MatchSimulation localSimulation;
        private string roomId;
        private uint roomGeneration,sessionGeneration,lastState,lastReceipt;
        private int owner=-1,lastLocalTick=-1;
        private uint lastServerTick;
        private float nextAbsorption,nextFeed,nextSplit;
        private uint enemyIngestions;
        private bool primed,network,disposed,hasEnemyIngestions;

        public int PlayedAbsorptions { get; private set; }
        public int PlayedFeeds { get; private set; }
        public int PlayedSplits { get; private set; }

        public GameplayAudio()
        {
            // User-assigned meanings are intentional despite the source names.
            absorptionClip=Resources.Load<AudioClip>("Audio/Gameplay/normal_2_feed_01");
            feedClip=Resources.Load<AudioClip>("Audio/Gameplay/normal_2_divide");
            root=new GameObject("GameplayAudio");
            // The world/UI cameras are constructed in code without listeners.
            // Respect an already active listener when embedded in another scene.
            if(UnityEngine.Object.FindFirstObjectByType<AudioListener>()==null) root.AddComponent<AudioListener>();
            absorptionSource=CreateSource(absorptionClip,.32f);
            feedSource=CreateSource(feedClip,.27f);
            // Keep a split audible even while a feed voice is playing.
            splitSource=CreateSource(feedClip,.27f);
            live.Add(this);if(VoiceCapture.Active)SuppressForVoice(true);
        }

        private AudioSource CreateSource(AudioClip clip,float volume)
        {
            var source=root.AddComponent<AudioSource>();
            source.playOnAwake=false; source.loop=false; source.spatialBlend=0;
            source.volume=volume; source.clip=clip; source.priority=96;
            source.ignoreListenerPause=false; source.ignoreListenerVolume=false;
            return source;
        }

        // Call after Pump has committed a ready scene. Repeated rendering and
        // baseline retransmission do not replay a cumulative receipt window.
        public void ObserveNetwork(ReplicatedScene scene)
        {
            if(disposed) return;
            bool enabled=ApplyEffectsSetting();
            if(scene==null||!scene.Ready||scene.ControlledSlot<0||scene.ControlledSlot>=scene.Config.Players)
            { if(primed) Reset(); return; }
            int currentOwner=scene.ControlledSlot,currentSpawn=scene.SpawnVersions[currentOwner];
            bool changed=!primed||!network||roomId!=scene.RoomId||roomGeneration!=scene.RoomGeneration||
                sessionGeneration!=scene.SessionGeneration||owner!=currentOwner||scene.ServerTick<lastServerTick;
            if(changed)
            {
                Reset(); network=true; primed=true; roomId=scene.RoomId;
                roomGeneration=scene.RoomGeneration; sessionGeneration=scene.SessionGeneration;
                owner=currentOwner;
                hasEnemyIngestions=scene.HasEnemyBodyIngestions; enemyIngestions=scene.EnemyBodyIngestions;
                lastServerTick=scene.ServerTick; lastState=scene.StateId;
                PrimeReceipts(scene);
                return;
            }
            if(scene.StateId==lastState) return;
            bool fed=false,split=false;
            for(int i=0;i<scene.ActionBirthReceiptCount;i++)
            {
                ActionBirthReceiptSummary receipt;
                if(!scene.TryGetActionBirthReceipt(i,out receipt)||receipt.ReceiptSeq<=lastReceipt) continue;
                lastReceipt=receipt.ReceiptSeq;
                // A multi-fragment pulse has several children but one sound.
                // Post-step disappearance does not undo a genuine birth.
                if(receipt.SpawnVersion==(uint)currentSpawn&&receipt.Disposition==ActionDisposition.Executed&&receipt.BirthCount>0)
                {
                    if(receipt.Kind==ActionBirthKind.Feed) fed=true;
                    if(receipt.Kind==ActionBirthKind.Split) split=true;
                }
            }
            if(enabled&&fed) PlayFeed();
            if(enabled&&split) PlaySplit();
            if(enabled&&scene.ServerTick>lastServerTick&&hasEnemyIngestions&&scene.HasEnemyBodyIngestions&&
                scene.EnemyBodyIngestions>enemyIngestions) PlayAbsorption();
            // Absence on an older server is silent. Food/mass changes and
            // bodies leaving view never substitute for an enemy ingestion.
            hasEnemyIngestions=scene.HasEnemyBodyIngestions;enemyIngestions=scene.EnemyBodyIngestions;
            lastServerTick=scene.ServerTick; lastState=scene.StateId;
        }

        private void PrimeReceipts(ReplicatedScene scene)
        {
            for(int i=0;i<scene.ActionBirthReceiptCount;i++)
            {
                ActionBirthReceiptSummary receipt;
                if(scene.TryGetActionBirthReceipt(i,out receipt)&&receipt.ReceiptSeq>lastReceipt) lastReceipt=receipt.ReceiptSeq;
            }
        }

        // Call after each actual local Step, not from prediction/replay. Scoped
        // local steps expose exact births through CopyActionTrace. Unscoped
        // legacy Step has no producer trace, so it cannot safely attribute a
        // new pellet to this owner; enemy ingestion counters remain exact.
        public void ObserveLocal(MatchSimulation simulation,int player=0)
        {
            if(disposed) return;
            bool enabled=ApplyEffectsSetting();
            if(simulation==null||player<0||player>=simulation.Config.Players)
            { if(primed) Reset(); return; }
            int currentSpawn=simulation.SpawnVersions[player];uint currentIngestions=(uint)simulation.GetEnemyBodyIngestions(player);
            if(!primed||network||!ReferenceEquals(localSimulation,simulation)||owner!=player||simulation.Tick<lastLocalTick)
            {
                Reset(); primed=true; localSimulation=simulation; owner=player;
                enemyIngestions=currentIngestions; lastLocalTick=simulation.Tick; return;
            }
            if(simulation.Tick==lastLocalTick) return;
            simulation.CopyActionTrace(player,localAttempts,localBirths,out int attemptCount,out int birthCount);
            bool fed=false,split=false;
            for(int i=0;i<attemptCount;i++)
            {
                if(localAttempts[i].SpawnVersion!=currentSpawn||localAttempts[i].BirthCount<=0) continue;
                if(localAttempts[i].Kind==SimulationBirthKind.Feed&&localAttempts[i].FeedPulseOpened) fed=true;
                if(localAttempts[i].Kind==SimulationBirthKind.Split) split=true;
            }
            if(enabled&&fed) PlayFeed();
            if(enabled&&split) PlaySplit();
            if(enabled&&currentIngestions>enemyIngestions) PlayAbsorption();
            enemyIngestions=currentIngestions; lastLocalTick=simulation.Tick;
        }

        private bool ApplyEffectsSetting()
        {
            // SettingsPanel's existing game-effects toggle. There is currently
            // no independent effect-volume slider; global listener volume is
            // still respected and each short voice has a conservative level.
            bool enabled=PlayerPrefs.GetInt("audio.effects",1)!=0;
            if(!enabled) StopSources();
            return enabled;
        }

        public void ConfirmFeedClick(){if(!disposed&&ApplyEffectsSetting())PlayFeed();}
        private void PlayFeed()
        {
            if(Play(feedSource,feedClip,ref nextFeed,.10f)) PlayedFeeds++;
        }
        private void PlayAbsorption()
        {
            if(Play(absorptionSource,absorptionClip,ref nextAbsorption,.16f)) PlayedAbsorptions++;
        }
        private void PlaySplit()
        {
            if(Play(splitSource,feedClip,ref nextSplit,.10f)) PlayedSplits++;
        }
        private static bool Play(AudioSource source,AudioClip clip,ref float next,float minimumInterval)
        {
            float now=Time.unscaledTime;
            // One voice per effect, never a stack of PlayOneShot calls after a
            // network burst. A skipped receipt is still consumed exactly once.
            if(source==null||clip==null||source.isPlaying||now<next) return false;
            next=now+Mathf.Max(minimumInterval,clip.length);
            source.Play(); return true;
        }

        private void StopSources()
        {
            // Unity may destroy sources before BallApplication.OnDestroy.
            if(absorptionSource!=null) absorptionSource.Stop();
            if(feedSource!=null) feedSource.Stop();
            if(splitSource!=null) splitSource.Stop();
        }

        public void Reset()
        {
            if(disposed) return;
            StopSources();
            primed=network=false; localSimulation=null; roomId=null;
            roomGeneration=sessionGeneration=lastState=lastReceipt=lastServerTick=0;
            owner=-1; lastLocalTick=-1; enemyIngestions=0;hasEnemyIngestions=false; nextAbsorption=nextFeed=nextSplit=0;
        }
        public void Dispose()
        {
            if(disposed) return;
            Reset(); disposed=true;live.Remove(this);
            if(root!=null) { if(Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); }
        }
    }
}
