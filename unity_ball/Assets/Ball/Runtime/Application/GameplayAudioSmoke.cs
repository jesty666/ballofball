#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;

namespace Ball.Runtime
{
    // Isolated real Domain + Unity AudioSource checks; no account or room API.
    public sealed class GameplayAudioSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Configuration { public string reportPath,outputDirectory,networkFixtureDirectory; }
        [Serializable] private sealed class Report
        {
            public bool passed,cleanupPassed;
            public bool networkFixturesChecked;
            public string stage="setup",failure,platform,unityVersion;
            public string scope="Actual local Domain steps, scoped birth traces, Resources clips and Unity AudioSource.Play. Optional verified binary scene commits are offline protocol fixtures, not live server/reconnect or physical speaker/audibility acceptance.";
            public string[] checks;
            public float absorptionClipSeconds,feedAndSplitClipSeconds;
        }
        private Configuration config;
        private readonly Report report=new Report();
        private readonly List<string> checks=new List<string>();
        private bool savedEffects,hadEffects,restoredEffects,outputReady;
        private int originalEffects;
        private GameplayAudio currentAudio;
        private static readonly V2 Origin=new V2(125,125),Right=new V2(1,0);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            string[] args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,"-ballGameplayAudioSmoke");
            if(index<0)return;
            if(index+1>=args.Length||!Path.IsPathRooted(args[index+1]))throw new InvalidOperationException("Absolute gameplay audio smoke configuration path required");
            string path=Path.GetFullPath(args[index+1]);
            if(new FileInfo(path).Length>16384)throw new InvalidOperationException("Gameplay audio smoke configuration too large");
            var fixture=new GameObject("GameplayAudioSmoke").AddComponent<GameplayAudioSmoke>();
            fixture.config=JsonUtility.FromJson<Configuration>(File.ReadAllText(path));
            Application.runInBackground=true;
        }
        private static void Require(bool value,string code) {if(!value)throw new InvalidOperationException(code);}
        private static T AudioField<T>(GameplayAudio audio,string name) where T:UnityEngine.Object
        {
            var field=typeof(GameplayAudio).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
            Require(field!=null,"missing_audio_field_"+name);return (T)field.GetValue(audio);
        }
        private static void Sounds(GameplayAudio audio,int absorption,int feed,int split,string code)
        {Require(audio.PlayedAbsorptions==absorption&&audio.PlayedFeeds==feed&&audio.PlayedSplits==split,code);}
        private static void Playing(GameplayAudio audio,bool absorption,bool split=false)
        {
            var source=AudioField<AudioSource>(audio,absorption?"absorptionSource":split?"splitSource":"feedSource");
            string path=absorption?"Audio/Gameplay/normal_2_feed_01":"Audio/Gameplay/normal_2_divide";
            Require(source!=null&&source.clip==Resources.Load<AudioClip>(path)&&source.isPlaying,"expected_real_source_clip_not_playing");
            Require(!source.loop&&source.spatialBlend==0&&!source.playOnAwake,"effect_source_configuration_changed");
        }
        private static async Task Quiet(GameplayAudio audio)
        {
            float length=Mathf.Max(AudioField<AudioClip>(audio,"absorptionClip").length,AudioField<AudioClip>(audio,"feedClip").length);
            await Task.Delay(Mathf.CeilToInt((Mathf.Max(length,.16f)+.08f)*1000));
            Require(!AudioField<AudioSource>(audio,"absorptionSource").isPlaying&&!AudioField<AudioSource>(audio,"feedSource").isPlaying&&
                !AudioField<AudioSource>(audio,"splitSource").isPlaying,"previous_voice_not_finished");
        }
        private async Task Case(string name,Func<GameplayAudio,Task> run)
        {
            report.stage=name;PlayerPrefs.SetInt("audio.effects",1);
            using(var audio=new GameplayAudio())
            {
                currentAudio=audio;
                foreach(string field in new[]{"absorptionClip","feedClip"})
                {
                    var clip=AudioField<AudioClip>(audio,field);Require(clip!=null&&clip.length>0,"missing_or_empty_"+field);
                    clip.LoadAudioData();double end=Time.realtimeSinceStartupAsDouble+5;
                    while(clip.loadState==AudioDataLoadState.Loading&&Time.realtimeSinceStartupAsDouble<end)await Task.Delay(10);
                    Require(clip.loadState==AudioDataLoadState.Loaded,"audio_data_not_loaded_"+field);
                }
                report.absorptionClipSeconds=AudioField<AudioClip>(audio,"absorptionClip").length;
                report.feedAndSplitClipSeconds=AudioField<AudioClip>(audio,"feedClip").length;
                await run(audio);checks.Add(name);
            }
            currentAudio=null;await Task.Yield();
        }
        private static Body Ball(int owner,int slot,float mass,V2 position)
        {return new Body{Active=true,Owner=owner,Generation=slot+10,Mass=mass,Position=position,Previous=position,MergeAt=1000};}
        private static MatchSimulation World(string arrangement,float mass=1000)
        {
            bool team=arrangement=="teammate";int food=arrangement=="food"?1:0;
            var sim=new MatchSimulation(new MatchConfig(team?GameMode.Teams:GameMode.Free,seed:4417,duration:120,
                players:3,foodCount:food,playerStartMass:mass,teamIds:team?new[]{1,1,2}:null,uniformStartMass:true));
            var cp=sim.CaptureCheckpoint();cp.Tick=100;cp.Generation=100;cp.WorldEntityGeneration=100;
            Array.Clear(cp.Bodies,0,cp.Bodies.Length);Array.Clear(cp.Pellets,0,cp.Pellets.Length);Array.Clear(cp.VirusActive,0,cp.VirusActive.Length);
            for(int owner=0;owner<3;owner++){cp.HumanControlled[owner]=true;cp.ProtectionUntil[owner]=0;cp.FeedAt[owner]=0;}
            cp.Bodies[0]=Ball(0,0,mass,Origin);cp.Bodies[16]=Ball(1,16,100,new V2(220,220));cp.Bodies[32]=Ball(2,32,100,new V2(30,30));
            if(arrangement=="food"||arrangement=="spore")
                cp.Pellets[0]=new Pellet{Active=true,Mass=food==1?1:14,Position=Origin,Previous=Origin,SpawnTick=-1,LifeGeneration=5};
            if(arrangement=="merge")
            {cp.Bodies[0].MergeAt=0;cp.Bodies[1]=Ball(0,1,100,Origin);cp.Bodies[1].MergeAt=0;}
            if(arrangement=="enemy"||team)
            {cp.Bodies[16]=Ball(1,16,100,Origin);cp.Bodies[17]=Ball(1,17,100,new V2(220,220));}
            cp.Bodies[0].Velocity=cp.Bodies[0].LastVelocity=new V2(7,0);
            sim.RestoreCheckpoint(cp);return sim;
        }
        private static SimulationActionTrace Step(MatchSimulation sim,bool split=false,bool feed=false)
        {
            var commands=new PlayerCommand[sim.Config.Players];var sources=new SimulationActionSource[sim.Config.Players];
            commands[0]=new PlayerCommand{Direction=Right,Split=split,HasSplitDirection=split,SplitDirection=Right,SplitRatio=split?.5f:0,Feed=feed};
            uint sequence=(uint)sim.Tick+1;sources[0]=new SimulationActionSource(1,split?sequence:0,feed?1u:0,feed?sequence:0);
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);sim.Step(commands,sources);return sim.CaptureActionTrace(0);
        }
        private static int Count(MatchSimulation sim,int owner)
        {int count=0;for(int slot=owner*16;slot<(owner+1)*16;slot++)if(sim.Bodies[slot].Active)count++;return count;}
        private async Task RunChecks()
        {
            await Case("feed_click_short_tap_latch_hold_and_sound",async audio=>{
                var input=new GameInput {FeedClicksEnabled=true,TouchDirection=new V2(1,0)};
                await Task.Delay(70);input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();
                var click=input.Consume(null,new V2());Require(click.FeedClick&&!click.Feed&&!input.Consume(null,new V2()).FeedClick,"short_click_latch_lost_or_repeated");
                input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();Require(!input.Consume(null,new V2()).FeedClick,"strict_click_deadline_ignored");
                await Task.Delay(70);input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();Require(input.Consume(null,new V2()).FeedClick,"next_legal_click_missing");
                input.SetFeedPressed(true);
                input.Poll();Require(!input.Consume(null,new V2()).Feed,"hold_started_before_80ms");
                await Task.Delay(90);input.Poll();Require(input.Consume(null,new V2()).Feed,"held_policy_did_not_resume");
                input.SetFeedPressed(false);input.Poll();Require(!input.Consume(null,new V2()).Feed,"release_did_not_stop_hold");
                input.Clear();Require(!input.Consume(null,new V2()).FeedClick,"clear_replayed_click");
                audio.ConfirmFeedClick();Sounds(audio,0,1,0,"confirmed_click_sound_missing");Playing(audio,false);
                PlayerPrefs.SetInt("audio.effects",0);audio.ConfirmFeedClick();Sounds(audio,0,1,0,"muted_click_played");
            });
            foreach(string kind in new[]{"food","spore","merge","teammate"})
                await Case(kind+"_silent",audio=>{
                    var sim=World(kind);float before=sim.PlayerMass[0];audio.ObserveLocal(sim);Step(sim);audio.ObserveLocal(sim);
                    if(kind=="food"||kind=="spore")Require(!sim.Pellets[0].Active&&sim.PlayerMass[0]>before,"food_or_spore_not_really_consumed");
                    if(kind=="merge")Require(Count(sim,0)==1&&Mathf.Abs(sim.PlayerMass[0]-before)<.001f,"own_merge_not_really_completed");
                    if(kind=="teammate")Require(!sim.Bodies[16].Active&&sim.Bodies[17].Active&&sim.PlayerMass[0]>before,"teammate_fragment_not_really_consumed");
                    Require(sim.GetEnemyBodyIngestions(0)==0,"non_enemy_changed_enemy_counter");Sounds(audio,0,0,0,"non_enemy_sound");return Task.CompletedTask;
                });
            foreach(float mass in new[]{1000f,30000f})
                await Case(mass==30000?"enemy_at_mass_cap":"enemy_fragment_without_elimination",audio=>{
                    var sim=World("enemy",mass);audio.ObserveLocal(sim);Step(sim);audio.ObserveLocal(sim);
                    Require(!sim.Bodies[16].Active&&sim.Bodies[17].Active&&sim.GetPlayerMatchStatistics(0).PlayerEliminations==0&&sim.GetEnemyBodyIngestions(0)==1,"enemy_fragment_fixture_failed");
                    if(mass==30000)Require(sim.PlayerMass[0]==30000,"mass_cap_fixture_gained_mass");
                    Sounds(audio,1,0,0,"enemy_fragment_sound_missing");Playing(audio,true);return Task.CompletedTask;
                });
            await Case("valid_split_shared_clip_duplicate_and_reset",async audio=>{
                var sim=World("split",400);audio.ObserveLocal(sim);var trace=Step(sim,split:true);audio.ObserveLocal(sim);
                Require(trace.SplitAttempted&&trace.BirthCount==1&&Count(sim,0)==2,"valid_split_did_not_really_birth");Sounds(audio,0,0,1,"valid_split_sound_missing");Playing(audio,false,true);
                await Quiet(audio);for(int i=0;i<8;i++)audio.ObserveLocal(sim);Sounds(audio,0,0,1,"duplicate_local_tick_replayed_split");
                audio.Reset();audio.ObserveLocal(sim);Step(sim);audio.ObserveLocal(sim);Sounds(audio,0,0,1,"reset_replayed_old_split");
                Require(Step(sim,split:true).BirthCount>0,"second_split_failed");audio.ObserveLocal(sim);Sounds(audio,0,0,2,"new_split_after_reset_was_lost");Playing(audio,false,true);
            });
            await Case("invalid_split_silent",audio=>{
                var sim=World("split",30);audio.ObserveLocal(sim);var trace=Step(sim,split:true);audio.ObserveLocal(sim);
                Require(trace.SplitAttempted&&trace.BirthCount==0&&Count(sim,0)==1,"invalid_split_fixture_birthed");Sounds(audio,0,0,0,"invalid_split_sound");return Task.CompletedTask;
            });
            await Case("valid_feed_existing_clip",audio=>{
                var sim=World("feed");audio.ObserveLocal(sim);var trace=Step(sim,feed:true);audio.ObserveLocal(sim);
                Require(trace.FeedPulseOpened&&trace.BirthCount>0,"feed_did_not_really_birth");Sounds(audio,0,1,0,"valid_feed_sound_missing");Playing(audio,false);return Task.CompletedTask;
            });
            await Case("muted_enemy_consumed_without_catchup",async audio=>{
                var sim=World("enemy");audio.ObserveLocal(sim);PlayerPrefs.SetInt("audio.effects",0);Step(sim);audio.ObserveLocal(sim);Sounds(audio,0,0,0,"muted_enemy_played");
                PlayerPrefs.SetInt("audio.effects",1);await Quiet(audio);audio.ObserveLocal(sim);Step(sim);audio.ObserveLocal(sim);Sounds(audio,0,0,0,"unmute_replayed_enemy");
                sim.Bodies[17].Position=sim.Bodies[17].Previous=sim.Bodies[0].Position;Step(sim);audio.ObserveLocal(sim);
                Require(sim.GetEnemyBodyIngestions(0)==2&&!sim.Bodies[17].Active,"new_enemy_after_unmute_not_consumed");Sounds(audio,1,0,0,"new_enemy_after_unmute_lost");Playing(audio,true);
                await Quiet(audio);for(int i=0;i<8;i++)audio.ObserveLocal(sim);Sounds(audio,1,0,0,"duplicate_local_tick_replayed_enemy");
                audio.Reset();audio.ObserveLocal(sim);Step(sim);audio.ObserveLocal(sim);Sounds(audio,1,0,0,"reset_replayed_old_enemy_count");
            });
            await Case("muted_split_consumed_without_catchup",async audio=>{
                var sim=World("split",400);audio.ObserveLocal(sim);PlayerPrefs.SetInt("audio.effects",0);
                Require(Step(sim,split:true).BirthCount>0,"muted_split_fixture_failed");audio.ObserveLocal(sim);Sounds(audio,0,0,0,"muted_split_played");
                PlayerPrefs.SetInt("audio.effects",1);await Quiet(audio);audio.ObserveLocal(sim);Step(sim);audio.ObserveLocal(sim);Sounds(audio,0,0,0,"unmute_replayed_split");
                Require(Step(sim,split:true).BirthCount>0,"new_split_after_unmute_not_born");audio.ObserveLocal(sim);Sounds(audio,0,0,1,"new_split_after_unmute_lost");Playing(audio,false,true);
            });
            if(!string.IsNullOrWhiteSpace(config.networkFixtureDirectory))await NetworkFixtures();
        }
        private Envelope FixtureMessage(string name)
        {
            Require(Path.IsPathRooted(config.networkFixtureDirectory),"absolute_network_fixture_directory_required");
            string path=Path.Combine(config.networkFixtureDirectory,name+".bin");
            Require(new FileInfo(path).Length<=1024*1024,"network_fixture_too_large");
            return Envelope.Parser.ParseFrom(File.ReadAllBytes(path));
        }
        private async Task NetworkFixtures()
        {
            await Case("verified_network_commits_duplicate_and_reconnect",async audio=>{
                var scene=new ReplicatedScene{AllowEnemyBodyIngestions=true};scene.Apply(FixtureMessage("initial"));
                Require(scene.HasEnemyBodyIngestions&&scene.EnemyBodyIngestions==0,"network_initial_counter_missing");
                audio.ObserveNetwork(scene);float mass=scene.PlayerMass[scene.ControlledSlot];
                scene.Apply(FixtureMessage("food"));Require(scene.EnemyBodyIngestions==0&&scene.PlayerMass[scene.ControlledSlot]>mass,"network_food_fixture_not_mass_gain_only");
                audio.ObserveNetwork(scene);Sounds(audio,0,0,0,"network_food_sound");
                scene.Apply(FixtureMessage("enemy"));Require(scene.EnemyBodyIngestions==1,"network_enemy_fixture_counter_wrong");
                audio.ObserveNetwork(scene);Sounds(audio,1,0,0,"network_enemy_sound_missing");Playing(audio,true);
                await Quiet(audio);scene.Apply(FixtureMessage("enemy"));for(int i=0;i<8;i++)audio.ObserveNetwork(scene);Sounds(audio,1,0,0,"network_duplicate_observe_replayed");
                if(File.Exists(Path.Combine(config.networkFixtureDirectory,"muted-enemy.bin")))
                {
                    PlayerPrefs.SetInt("audio.effects",0);scene.Apply(FixtureMessage("muted-enemy"));
                    Require(scene.EnemyBodyIngestions==2,"network_muted_fixture_counter_wrong");audio.ObserveNetwork(scene);Sounds(audio,1,0,0,"network_muted_enemy_played");
                    PlayerPrefs.SetInt("audio.effects",1);await Quiet(audio);audio.ObserveNetwork(scene);Sounds(audio,1,0,0,"network_unmute_replayed");
                    checks.Add("verified_network_muted_enemy_consumed");
                }
                var resumed=new ReplicatedScene{AllowEnemyBodyIngestions=true};resumed.Apply(FixtureMessage("reconnect"));
                Require(resumed.SessionGeneration!=scene.SessionGeneration&&resumed.EnemyBodyIngestions>=1,"network_reconnect_fixture_not_new_session_history");
                audio.ObserveNetwork(resumed);await Quiet(audio);audio.ObserveNetwork(resumed);Sounds(audio,1,0,0,"new_session_baseline_replayed_history");
                report.networkFixturesChecked=true;
            });
        }
        private void RestoreEffects()
        {
            if(!savedEffects||restoredEffects)return;
            if(hadEffects)PlayerPrefs.SetInt("audio.effects",originalEffects);else PlayerPrefs.DeleteKey("audio.effects");
            restoredEffects=true;
        }
        private async void Start()
        {
            report.platform=Application.platform.ToString();report.unityVersion=Application.unityVersion;
            try
            {
                Require(config!=null,"configuration_missing");
                if(string.IsNullOrWhiteSpace(config.outputDirectory)&&!string.IsNullOrWhiteSpace(config.reportPath))config.outputDirectory=Path.GetDirectoryName(config.reportPath);
                Require(!string.IsNullOrWhiteSpace(config.outputDirectory)&&Path.IsPathRooted(config.outputDirectory),"absolute_output_directory_required");
                Directory.CreateDirectory(config.outputDirectory);
                if(string.IsNullOrWhiteSpace(config.reportPath))config.reportPath=Path.Combine(config.outputDirectory,"report.json");
                Require(Path.IsPathRooted(config.reportPath),"absolute_report_path_required");Directory.CreateDirectory(Path.GetDirectoryName(config.reportPath));outputReady=true;
                hadEffects=PlayerPrefs.HasKey("audio.effects");originalEffects=PlayerPrefs.GetInt("audio.effects",1);savedEffects=true;
                await RunChecks();report.passed=true;report.stage="complete";
            }
            catch(Exception error){report.failure=error.GetType().Name+": "+error.Message;Debug.LogError("BALL_GAMEPLAY_AUDIO_SMOKE "+report.stage+" "+report.failure);}
            finally
            {
                currentAudio?.Dispose();currentAudio=null;RestoreEffects();
                report.cleanupPassed=restoredEffects&&PlayerPrefs.HasKey("audio.effects")==hadEffects&&(!hadEffects||PlayerPrefs.GetInt("audio.effects")==originalEffects);
                report.passed=report.passed&&report.cleanupPassed;report.checks=checks.ToArray();
                if(outputReady)File.WriteAllText(config.reportPath,JsonUtility.ToJson(report,true));
                Debug.Log("BALL_GAMEPLAY_AUDIO_SMOKE "+(report.passed?"PASS":"FAIL")+" checks="+checks.Count);Application.Quit(report.passed?0:1);
            }
        }
        private void OnDestroy(){currentAudio?.Dispose();currentAudio=null;RestoreEffects();}
    }
}
#endif
