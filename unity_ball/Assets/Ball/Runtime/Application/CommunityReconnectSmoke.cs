#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Explicit temporary-account integration fixture. No automatic startup,
    // user-key access, stored passwords or production-server administration.
    public sealed partial class CommunityReconnectSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Configuration { public string endpoint,reportPath,outputDirectory;public bool audioOnly,participationOnly,polishOnly,voiceOnly,voicePlaybackOnly,spectatingOnly; }
        [Serializable] private sealed class Report
        {
            public bool passed,cleanupPassed;
            public string stage="setup",failure,platform,unityVersion;
            public string scope="Opt-in real Unity UI + business API + live room transport using two random MemoryStore accounts. Reflective suspension/close hooks are not a real OS-background or physical Escape-key test. Screenshots require visual review; this is not performance/WAN acceptance.";
            public string[] checks,screenshots;
            public double actualTransportDisconnectedSeconds,backgroundMaintainedSeconds;
            public int feedSoundsBefore,feedSoundsAfter,invalidFeedSoundsBefore,invalidFeedSoundsAfter;
            public int splitSoundsBefore,splitSoundsAfter;
            public bool ipv6Udp,pinnedWatch,lateJoinScene;
            public int lateJoinSlot,fixturePeerHeartbeats;
            public float matchDurationSeconds;
        }
        private Configuration config;
        private readonly Report report=new Report();
        private readonly List<string> checks=new List<string>(),screenshots=new List<string>();
        private readonly List<BusinessClient> clients=new List<BusinessClient>();
        private readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        private BallApplication app;
        private string originalRoundName;
        private string originalStoredRoundName;
        private bool hadStoredRoundName;
        private bool outputReady,complete;
        private double deadline;
        private CancellationTokenSource peerPresenceCancellation;
        private Task peerPresenceTask;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            string[] args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,"-ballCommunityReconnectSmoke");
            if(index<0) return;
            if(index+1>=args.Length) throw new InvalidOperationException("Community smoke configuration path required");
            string path=Path.GetFullPath(args[index+1]);
            if(new FileInfo(path).Length>16384) throw new InvalidOperationException("Community smoke configuration too large");
            var fixture=new GameObject("CommunityReconnectSmoke").AddComponent<CommunityReconnectSmoke>();
            fixture.config=JsonUtility.FromJson<Configuration>(File.ReadAllText(path));
            Application.runInBackground=true;
        }
        private static double Now {get{return Time.realtimeSinceStartupAsDouble;}}
        private static void Require(bool value,string code) {if(!value)throw new InvalidOperationException(code);}
        private T Field<T>(string name)
        {
            var field=typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
            Require(field!=null,"missing_application_field_"+name);return (T)field.GetValue(app);
        }
        private void Set(string name,object value)
        {
            var field=typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
            Require(field!=null,"missing_application_field_"+name);field.SetValue(app,value);
        }
        private object Invoke(string name,params object[] arguments)
        {
            var method=typeof(BallApplication).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic);
            Require(method!=null,"missing_application_method_"+name);
            try{return method.Invoke(app,arguments);}
            catch(TargetInvocationException error){throw error.InnerException??error;}
        }
        private static T Named<T>(string name) where T:Component
        {
            foreach(var item in FindObjectsOfType<T>()) if(item.name==name&&item.gameObject.activeInHierarchy)return item;
            return null;
        }
        private async Task Wait(Func<bool> predicate,string code,double seconds=20)
        {
            if(peerPresenceTask?.IsFaulted==true)peerPresenceTask.GetAwaiter().GetResult();
            double stop=Math.Min(deadline,Now+seconds);
            while(!predicate())
            {
                if(peerPresenceTask?.IsFaulted==true)peerPresenceTask.GetAwaiter().GetResult();
                if(complete||Now>=stop)throw new TimeoutException(code);await Task.Delay(20,lifetime.Token);
            }
        }
        private async Task StartFixturePeerPresence(BusinessClient peer)
        {
            // The second MemoryStore client represents an online companion,
            // but has no BallApplication.Update to renew its 15s lobby lease.
            // Only that peer is maintained: the real application's primary
            // must still lose HTTP presence during background recovery tests.
            Require(peer!=null&&peer.LoggedIn&&!ReferenceEquals(peer,Field<BusinessClient>("business")),
                "presence_fixture_must_not_renew_application_client");
            peerPresenceCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            await peer.Heartbeat(peerPresenceCancellation.Token);report.fixturePeerHeartbeats++;
            peerPresenceTask=KeepFixturePeerOnline(peer,peerPresenceCancellation.Token);
            checks.Add("fixture_non_application_peer_only_5s_presence_lease");
        }
        private async Task KeepFixturePeerOnline(BusinessClient peer,CancellationToken cancellation)
        {
            while(true)
            {
                await Task.Delay(5000,cancellation);
                await peer.Heartbeat(cancellation);report.fixturePeerHeartbeats++;
            }
        }
        private async Task Click(string name)
        {
            Button button=null;await Wait(()=> (button=Named<Button>(name))!=null&&button.IsInteractable(),"button_"+name);
            button.onClick.Invoke();await Task.Delay(50,lifetime.Token);
        }
        private ScreenUI UI {get{return Field<ScreenUI>("ui");}}
        private async Task Capture(string name)
        {
            var completion=new TaskCompletionSource<bool>();
            StartCoroutine(CaptureFrame(name,error=>{if(error==null)completion.TrySetResult(true);else completion.TrySetException(error);}));
            Task done=await Task.WhenAny(completion.Task,Task.Delay(5000,lifetime.Token));
            Require(done==completion.Task,"screenshot_end_of_frame_timeout");await completion.Task;
            screenshots.Add(name);
        }
        private IEnumerator CaptureFrame(string name,Action<Exception> finish)
        {
            yield return new WaitForEndOfFrame();Texture2D pixels=null;Exception failure=null;
            try
            {
                pixels=ScreenCapture.CaptureScreenshotAsTexture();Require(pixels!=null,"screen_capture_missing");
                File.WriteAllBytes(Path.Combine(config.outputDirectory,name),pixels.EncodeToPNG());
            }
            catch(Exception error){failure=error;}
            finally{if(pixels!=null)Destroy(pixels);}
            finish(failure);
        }
        private BusinessClient NewClient(MemoryBusinessSessionStore store)
        {var client=new BusinessClient(this,config.endpoint,store);clients.Add(client);return client;}
        private static void SetRoundNameInMemory(string value)
        {
            // The fixture must not persist or replace the user's round name.
            typeof(PlayerIdentity).GetField("playerName",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,value);
            typeof(PlayerIdentity).GetMethod("UpdateSkin",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        }
        private async Task Attach(BusinessClient client)
        {
            Invoke("DisposeCommunityNotifications");app.ShowHome();
            Field<BusinessClient>("business")?.Dispose();Set("business",client);Set("businessEndpoint",client.Endpoint);
            Field<CancellationTokenSource>("networkLifetime")?.Cancel();Set("networkLifetime",new CancellationTokenSource());
            app.ShowHome();await Task.Delay(50,lifetime.Token);
        }
        private async Task AssertMembership(BusinessClient client,RoomDto room)
        {
            var me=await client.Me(lifetime.Token);
            Require(me.room!=null&&me.room.id==room.id&&me.room.generation==room.generation,"recovery_left_or_replaced_room");
        }
        private async Task ResumeOffer(BusinessClient client)
        {
            await (Task)Invoke("OfferUnfinishedNetworkMatch",client);
            await Wait(()=>Named<Button>("ResumeMatchDialogPrimary")!=null,"cold_restore_resume_offer");
            await Capture("resume-offer-"+screenshots.Count+".png");await Click("ResumeMatchDialogPrimary");
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"resume_ready",30);
        }
        private async Task Invitations(BusinessClient inviter,BusinessClient recipient)
        {
            report.stage="invitations";
            await inviter.Follow(recipient.Session.account.id,true,lifetime.Token);
            await recipient.Follow(inviter.Session.account.id,true,lifetime.Token);
            var party=await inviter.CreateParty("邀请者本轮名",lifetime.Token);
            var first=await inviter.InvitePartyFriend(recipient.Session.account.id,lifetime.Token);
            var immediate=await inviter.InvitePartyFriend(recipient.Session.account.id,lifetime.Token);
            Require(first.id==immediate.id&&first.createdAt==immediate.createdAt&&first.updatedAt==immediate.updatedAt&&first.expiresAt==immediate.expiresAt,
                "inside_five_seconds_not_idempotent");
            checks.Add("pending_invite_inside_5s_id_timestamp_expiry_idempotent");
            await Wait(()=>UI.PartyInvitationNotificationVisible,"home_invite_notification");
            var card=Named<RectTransform>("PartyInvitationNotification");
            Require(card!=null&&card.parent.name=="SafeArea"&&card.rect.width<=501&&card.rect.height<=215,"invitation_not_small_safe_area_card");
            Require(Named<Text>("InvitationInviterName")?.text==inviter.Session.account.username,"invitation_wrong_inviter_identity");
            await Capture("invitation-home.png");
            Invoke("OpenNetworkRankings");
            await Wait(()=>Named<Button>("GlobalRankingRow0")!=null&&UI.PartyInvitationNotificationVisible,"rankings_invite_survives_page_clear");
            await Capture("invitation-rankings.png");await Click("GlobalRankingRow0");
            await Wait(()=>Field<ProfileDto>("currentProfile")!=null,"ranking_real_profile");
            await Capture("ranking-profile.png");await Click("返回");
            await Wait(()=>Field<bool>("networkRankingsVisible")&&Named<Button>("GlobalRankingRow0")!=null,"ranking_profile_back");
            checks.Add("small_invitation_card_home_rankings_clear_and_real_profile_roundtrip");
            // Keep it pending for the refresh check, then exercise both actions.
            double delay=Math.Max(0,first.resendAvailableAt-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+100);
            if(delay>0)await Task.Delay((int)Math.Min(6000,delay),lifetime.Token);
            var refreshed=await inviter.InvitePartyFriend(recipient.Session.account.id,lifetime.Token);
            Require(refreshed.id==first.id&&refreshed.updatedAt>first.updatedAt&&refreshed.expiresAt>first.expiresAt,"pending_5s_resend_not_refreshed");
            await Wait(()=>UI.PartyInvitationNotificationVisible&&Field<string>("visibleInvitationVersion")==first.id+":"+refreshed.updatedAt,
                "new_pending_invitation_revision_not_displayed");
            checks.Add("pending_invite_after_5s_same_id_new_notification_revision");
            await Wait(()=>UI.PartyInvitationNotificationVisible&&!Field<bool>("invitationActionRunning"),"reject_card_ready");
            await Click("RejectPartyInvitationNotification");
            await Wait(()=>!Field<bool>("invitationActionRunning"),"reject_response");
            var outgoing=await inviter.OutgoingPartyInvites(lifetime.Token);
            // The public outgoing list exposes pending, unexpired rows only;
            // it does not provide terminal/rejected invitation history.
            Require(!Array.Exists(outgoing.invites??Array.Empty<PartyInviteDto>(),x=>x.id==first.id),"toast_reject_retained_pending_invite");
            delay=Math.Max(0,refreshed.resendAvailableAt-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+100);
            if(delay>0)await Task.Delay((int)Math.Min(6000,delay),lifetime.Token);
            var second=await inviter.InvitePartyFriend(recipient.Session.account.id,lifetime.Token);
            Require(second.status=="pending","second_invite_not_pending");
            await Wait(()=>UI.PartyInvitationNotificationVisible&&!Field<bool>("invitationActionRunning"),"new_card_after_rejection");
            await Click("AcceptPartyInvitationNotification");
            await Wait(()=>Field<bool>("networkPartyVisible")&&!Field<bool>("networkOperation")&&Field<PartyDto>("currentParty")?.id==party.id,"toast_accept_party");
            var current=await recipient.Party(lifetime.Token);
            Require(current.party?.id==party.id&&Array.Exists(current.party.members,m=>m.accountId==recipient.Session.account.id),"toast_accept_not_persisted");
            await Capture("invitation-accepted-team.png");checks.Add("notification_reject_and_accept_real_party_membership");
            await PartyNickname(recipient,inviter);
            await recipient.LeaveParty(lifetime.Token);await inviter.LeaveParty(lifetime.Token);app.ShowHome();
        }
        private async Task PartyNickname(BusinessClient self,BusinessClient teammate)
        {
            report.stage="party_editable_nickname";
            await Wait(()=>!Field<bool>("networkOperation")&&Named<InputField>("PartyRoundNickname")!=null,"party_nickname_input");
            var field=Named<InputField>("PartyRoundNickname");
            Require(field.interactable,"party_member_nickname_disabled");
            field.ActivateInputField();
            await Wait(()=>field!=null&&field.isFocused,"party_nickname_focus");
            field.text="指南针";
            await teammate.UpdatePartyNickname("地球",lifetime.Token);
            await Wait(()=>!Field<bool>("networkOperation")&&Array.Exists(Field<PartyDto>("currentParty").members,
                member=>member.accountId==teammate.Session.account.id&&member.roundNickname=="地球"),"teammate_nickname_poll");
            Require(field!=null&&field.isFocused&&field.text=="指南针","party_poll_destroyed_focused_draft");
            field.DeactivateInputField();
            await Wait(()=>!Field<bool>("networkOperation")&&!Field<bool>("partyNicknameNeedsSync")&&PlayerIdentity.PlayerName=="指南针",
                "party_nickname_commit_and_sync");
            var saved=await self.Party(lifetime.Token);
            Require(Array.Exists(saved.party.members,m=>m.accountId==self.Session.account.id&&m.roundNickname=="指南针")&&
                Array.Exists(saved.party.members,m=>m.accountId==teammate.Session.account.id&&m.roundNickname=="地球"),"party_edit_overwrote_teammate_or_not_saved");
            await Capture("party-edited-skins.png");
            checks.Add("editable_member_nickname_preserves_focused_draft_during_real_poll_and_syncs_only_self");
            field=Named<InputField>("PartyRoundNickname");field.ActivateInputField();
            await Wait(()=>field.isFocused,"party_member_focus_before_leader_match");
            await teammate.MatchParty("地球",lifetime.Token);
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"focused_member_follows_leader_match",35);
            Require(Field<RoomConnection>("roomConnection").Scene.Names[Field<RoomConnection>("roomConnection").Scene.ControlledSlot]=="指南针",
                "focused_member_match_changed_saved_round_name");
            var teamRoom=Field<RoomDto>("activeRoom");Invoke("LeaveNetworkGameplay");
            await teammate.Leave(teamRoom.id,lifetime.Token);
            await Wait(()=>Field<bool>("networkPartyVisible")&&!Field<bool>("networkOperation")&&Field<PartyDto>("currentParty").state=="idle","party_returns_after_focused_member_match");
            checks.Add("focused_party_member_still_follows_captain_match_through_automatic_poll");
            await teammate.LeaveParty(lifetime.Token);
            await Wait(()=>!Field<bool>("networkOperation")&&Field<PartyDto>("currentParty").leaderId==self.Session.account.id,"party_leadership_transfer");
            field=Named<InputField>("PartyRoundNickname");field.text="草莓";field.onEndEdit.Invoke(field.text);
            Invoke("StartPartyMatch");
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"edited_name_team_match",35);
            var scene=Field<RoomConnection>("roomConnection").Scene;
            Require(scene.Names[scene.ControlledSlot]=="草莓"&&scene.TeamCount==8,"edited_party_name_not_in_authoritative_match");
            checks.Add("edited_party_nickname_reaches_actual_eight_team_match_authoritative_roster");
            Invoke("LeaveNetworkGameplay");
            await Wait(()=>Field<bool>("networkPartyVisible")&&!Field<bool>("networkOperation"),"edited_party_match_exit");
        }
        private async Task SplitAudio()
        {
            report.stage="split_audio";
            var connection=Field<RoomConnection>("roomConnection");var scene=connection.Scene;
            Require(scene.HasEnemyBodyIngestions,"new_sound_capability_not_negotiated");
            var audio=Field<GameplayAudio>("gameplayAudio");var input=Field<GameInput>("input");
            report.splitSoundsBefore=audio.PlayedSplits;
            uint before=0;
            for(int i=0;i<scene.ActionBirthReceiptCount;i++)if(scene.TryGetActionBirthReceipt(i,out var receipt))before=Math.Max(before,receipt.ReceiptSeq);
            var trace=new List<string>();
            Action<Ball.Network.V1.SplitFrame> submitted=split=>trace.Add("submitted="+split.ActionSeq);
            Action<ReplicatedScene,double> committed=(state,time)=>{
                for(int i=0;i<state.ActionBirthReceiptCount;i++)if(state.TryGetActionBirthReceipt(i,out var receipt)&&receipt.ReceiptSeq>before)
                    trace.Add("tick="+state.ServerTick+" receipt="+receipt.ReceiptSeq+" kind="+receipt.Kind+" disposition="+receipt.Disposition+
                        " births="+receipt.BirthCount+" spawn="+receipt.SpawnVersion+" currentSpawn="+state.SpawnVersions[state.ControlledSlot]+" sounds="+audio.PlayedSplits);
            };
            connection.SplitSubmitted+=submitted;connection.SceneCommitted+=committed;
            // Native input actions use previous movement history. Establish
            // real motion before asking the host to execute the split.
            input.SetProfileCommand(new PlayerCommand {Direction=new V2(1,0)});
            await Task.Delay(350,lifetime.Token);input.QueueProfileSplit();
            try
            {
                await Wait(()=>audio.PlayedSplits>report.splitSoundsBefore,"executed_split_no_audio",6);
                bool executed=false;scene=Field<RoomConnection>("roomConnection").Scene;
                for(int i=0;i<scene.ActionBirthReceiptCount;i++)if(scene.TryGetActionBirthReceipt(i,out var receipt)&&receipt.ReceiptSeq>before&&
                    receipt.Kind==Ball.Network.V1.ActionBirthKind.Split&&receipt.Disposition==Ball.Network.V1.ActionDisposition.Executed&&receipt.BirthCount>0)executed=true;
                Require(executed,"split_sound_without_authority_birth");
                report.splitSoundsAfter=audio.PlayedSplits;
                await Task.Delay((int)((Math.Max(.1,Resources.Load<AudioClip>("Audio/Gameplay/normal_2_divide").length)+.1)*1000),lifetime.Token);
                audio.ObserveNetwork(scene);
                Require(audio.PlayedSplits==report.splitSoundsAfter,"repeated_authority_split_played_twice");
                checks.Add("real_network_split_birth_audio_once_and_negotiated_enemy_ingestion_metadata");
            }
            finally{
                File.WriteAllLines(Path.Combine(config.outputDirectory,"split-audio-events.txt"),trace);
                connection.SplitSubmitted-=submitted;connection.SceneCommitted-=committed;input.ReleaseProfileControl();
            }
        }
        private async Task<RoomDto> StartRoom(BusinessClient primary,BusinessClient peer)
        {
            report.stage="room_nickname";SetRoundNameInMemory("本轮临时昵称");app.ShowHome();
            Invoke("ShowNetworkCreate");Invoke("CreateNetworkRoom","free","社区恢复验证",true);
            await Wait(()=>Field<RoomDto>("activeRoom")!=null&&Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation"),"created_room");
            var room=Field<RoomDto>("activeRoom");
            Require(Array.Exists(room.members,m=>m.accountId==primary.Session.account.id&&m.nickname==PlayerIdentity.PlayerName),"round_name_overwritten_by_account_on_create");
            await peer.Join(room.id,0,"队友临时昵称",lifetime.Token);await peer.Ready(room.id,true,0,lifetime.Token);
            Invoke("SetNetworkReady",true,0);
            await Wait(()=>Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation")&&Array.Exists(Field<RoomDto>("activeRoom").members,m=>m.accountId==primary.Session.account.id&&m.ready),"host_ready");
            Invoke("StartNetworkRoom");
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"live_room_baseline",30);
            room=Field<RoomDto>("activeRoom");var scene=Field<RoomConnection>("roomConnection").Scene;
            Require(scene.Names[scene.ControlledSlot]==PlayerIdentity.PlayerName&&PlayerIdentity.PlayerName!=primary.Session.account.nickname,"round_name_not_in_authoritative_roster");
            Require(!UI.PartyInvitationNotificationVisible,"gameplay_invitation_overlay_visible");
            await Capture("live-round-nickname.png");checks.Add("actual_main_create_ready_start_and_authoritative_round_nickname");return room;
        }
        private async Task<RoomDto> Participation(BusinessClient primary,BusinessClient peer)
        {
            report.stage="profile_watch_join";SetRoundNameInMemory("草莓");
            var room=await peer.Create("free","部署联机验证",true,"地球",lifetime.Token);
            await peer.Ready(room.id,true,0,lifetime.Token);room=await peer.Start(room.id,lifetime.Token);
            Require(room.capacity==50,"production_free_capacity_not_50");
            if(config.polishOnly)await ConnectCompanion(peer,room);
            Invoke("OpenNetworkProfile",peer.Session.account.id,(UnityEngine.Events.UnityAction)app.ShowHome);
            await Wait(()=>Field<ProfileDto>("currentProfile")?.game?.canWatch==true&&Named<Button>("ProfileWatchGame")!=null,"real_profile_game_actions");
            Require(Named<Button>("ProfileJoinGame")!=null,"real_profile_join_button_missing");
            await Capture("profile-game-actions.png");await Click("ProfileWatchGame");
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<bool>("networkSpectator")&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"pinned_watch_ready",30);
            var connection=Field<RoomConnection>("roomConnection");
            var target=Array.Find(room.members,member=>member.accountId==peer.Session.account.id);
            Require(connection.Scene.ObservedSlot==target.playerSlot&&connection.Scene.ControlledSlot==-1,"watch_initial_target_changed");
            Require(Named<Button>("‹")==null&&Named<Button>("›")==null&&Named<Button>("SpectatorJoinGame")!=null,"watch_switch_or_join_ui_incorrect");
            bool rejected=false;Action<string> onError=code=>rejected|=code=="watch_target_locked";
            connection.ProtocolError+=onError;connection.Watch((target.playerSlot+1)%50,901);
            await Wait(()=>rejected,"server_allowed_watch_switch");connection.ProtocolError-=onError;
            await Task.Delay(500,lifetime.Token);Require(connection.Scene.ObservedSlot==target.playerSlot,"watch_target_changed_after_rejection");
            report.pinnedWatch=true;checks.Add("real_profile_watch_initial_target_server_switch_rejection_and_join_button");
            await Capture("pinned-spectator.png");await Click("SpectatorJoinGame");
            await Wait(()=>app.Route==AppRoute.Gameplay&&!Field<bool>("networkSpectator")&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true&&
                Field<RoomConnection>("roomConnection").Scene.ControlledSlot>=0,"spectator_upgrade_player",30);
            connection=Field<RoomConnection>("roomConnection");var scene=connection.Scene;
            var socket=(System.Net.Sockets.UdpClient)typeof(RoomConnection).GetField("udpSocket",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(connection);
            report.ipv6Udp=connection.UsesUdp&&socket?.Client.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6;
            report.lateJoinSlot=scene.ControlledSlot;report.matchDurationSeconds=scene.Config.Duration;
            Require(report.ipv6Udp&&scene.Config.Players==50&&scene.Config.Duration==720&&scene.ControlledSlot!=target.playerSlot&&
                scene.Names[scene.ControlledSlot]=="草莓","late_join_authority_roster_rules_or_ipv6_incorrect");
            await AssertMembership(primary,room);report.lateJoinScene=true;
            await Wait(()=>connection.HasRoundTripSample,"new_domain_latency_sample");
            await Capture("late-join-gameplay.png");checks.Add("actual_ipv6_udp_spectator_upgrade_50_seats_720_seconds_round_name_latency_and_me_membership");
            return room;
        }
        private async Task FeedAudio()
        {
            report.stage="feed_audio";
            Require(Resources.Load<AudioClip>("Audio/Gameplay/normal_2_feed_01")!=null&&Resources.Load<AudioClip>("Audio/Gameplay/normal_2_divide")!=null,"gameplay_audio_resource_missing");
            Require(PlayerPrefs.GetInt("audio.effects",1)!=0,"fixture_requires_existing_effects_toggle_on");
            var audio=Field<GameplayAudio>("gameplayAudio");var input=Field<GameInput>("input");
            report.feedSoundsBefore=audio.PlayedFeeds;
            input.SetProfileCommand(new PlayerCommand {Direction=new V2(1,0)});await Task.Delay(350,lifetime.Token);
            input.SetProfileCommand(new PlayerCommand {Direction=new V2(1,0),Feed=true});
            try
            {
                await Wait(()=>audio.PlayedFeeds>report.feedSoundsBefore,"executed_feed_no_audio",5);
                report.feedSoundsAfter=audio.PlayedFeeds;
                await Wait(()=>{
                    var s=Field<RoomConnection>("roomConnection").Scene;bool alive=false;
                    foreach(var body in s.Bodies)if(body.Active&&body.Owner==s.ControlledSlot){alive=true;if(body.Mass>32)return false;}
                    return alive;
                },"feed_to_native_mass_limit",6);
                // Hold at native invalid mass, with current/saved motion still
                // present. Require actual NoBirth receipts, not just no sound.
                uint receipt=0;var scene=Field<RoomConnection>("roomConnection").Scene;
                for(int i=0;i<scene.ActionBirthReceiptCount;i++)if(scene.TryGetActionBirthReceipt(i,out var r))receipt=Math.Max(receipt,r.ReceiptSeq);
                report.invalidFeedSoundsBefore=audio.PlayedFeeds;
                await Wait(()=>
                {
                    var s=Field<RoomConnection>("roomConnection").Scene;bool noBirth=false,validBirth=false;
                    for(int i=0;i<s.ActionBirthReceiptCount;i++)
                        if(s.TryGetActionBirthReceipt(i,out var r)&&r.ReceiptSeq>receipt)
                        {
                            receipt=Math.Max(receipt,r.ReceiptSeq);
                            if(r.Kind!=Ball.Network.V1.ActionBirthKind.Feed)continue;
                            validBirth|=r.Disposition==Ball.Network.V1.ActionDisposition.Executed&&r.BirthCount>0;
                            noBirth|=r.Disposition==Ball.Network.V1.ActionDisposition.NoBirth;
                        }
                    // A real food gain can enable another valid feed. That is
                    // not a silent-rejection interval: start a fresh boundary.
                    if(validBirth){report.invalidFeedSoundsBefore=audio.PlayedFeeds;return false;}
                    return noBirth;
                },"invalid_feed_no_authority_receipt",3);
                report.invalidFeedSoundsAfter=audio.PlayedFeeds;
                Require(report.invalidFeedSoundsAfter==report.invalidFeedSoundsBefore,"no_birth_feed_played_sound");
                checks.Add("real_gameinput_feed_authority_birth_audio_and_mass_limit_no_birth_silent");
            }
            finally{input.ReleaseProfileControl();}
        }
        private async Task Recovery(BusinessClient client,MemoryBusinessSessionStore store,RoomDto room)
        {
            report.stage="short_background_connection_preserved";
            var kept=Field<RoomConnection>("roomConnection");
            uint keptSession=kept.Scene.SessionGeneration,keptTick=kept.Scene.ServerTick;
            var audio=Field<GameplayAudio>("gameplayAudio");
            int feed=audio.PlayedFeeds,split=audio.PlayedSplits,absorb=audio.PlayedAbsorptions;
            Invoke("OnApplicationPause",true);
            Require(ReferenceEquals(kept,Field<RoomConnection>("roomConnection"))&&kept.IsBackgroundMaintenanceActive,"background_worker_not_started");
            double backgroundStart=Now;
            while(Now-backgroundStart<6.2)
            {
                Require(kept.IsBackgroundMaintenanceActive&&kept.Failure==null,"short_background_transport_failed");
                Require(audio.PlayedFeeds==feed&&audio.PlayedSplits==split&&audio.PlayedAbsorptions==absorb,"background_played_audio");
                await Task.Delay(100,lifetime.Token);
            }
            report.backgroundMaintainedSeconds=Now-backgroundStart;
            Invoke("OnApplicationPause",false);
            Require(ReferenceEquals(kept,Field<RoomConnection>("roomConnection"))&&!kept.IsBackgroundMaintenanceActive&&
                kept.Scene.SessionGeneration==keptSession&&kept.Scene.ServerTick>keptTick+100&&!Field<bool>("reconnecting"),"background_resume_changed_session_or_stalled");
            Require(audio.PlayedFeeds==feed&&audio.PlayedSplits==split&&audio.PlayedAbsorptions==absorb,"background_return_replayed_audio");
            checks.Add("exclusive_background_worker_6s_same_session_advancing_scene_no_audio_or_reconnect");
            report.stage="long_transport_recovery";
            var old=Field<RoomConnection>("roomConnection");uint oldSession=old.Scene.SessionGeneration;int oldSlot=old.Scene.ControlledSlot;
            // Explicit transport loss remains a separate recovery test. A normal
            // short pause now keeps the connection instead of closing it.
            Invoke("OnApplicationPause",true);Invoke("SuspendNetworkConnection");Require(Field<RoomConnection>("roomConnection")==null,"transport_not_closed");
            double start=Now;
            while(Now-start<32)
            {
                Require(Field<RoomConnection>("roomConnection")==null&&!Field<bool>("reconnecting"),"transport_gap_interrupted_by_automatic_reconnect");
                await Task.Delay(100,lifetime.Token);
            }
            Require(Field<RoomConnection>("roomConnection")==null&&!Field<bool>("reconnecting"),"transport_gap_ended_after_automatic_reconnect");
            report.actualTransportDisconnectedSeconds=Now-start;
            Require(report.actualTransportDisconnectedSeconds>31,"transport_gap_too_short");await AssertMembership(client,room);
            Invoke("OnApplicationPause",false);
            await Wait(()=>Field<RoomConnection>("roomConnection")?.Scene.Ready==true&&!Field<bool>("reconnecting"),"long_reconnect",35);
            var restored=Field<RoomConnection>("roomConnection").Scene;
            Require(restored.RoomId==room.id&&restored.RoomGeneration==room.generation&&restored.ControlledSlot==oldSlot&&restored.SessionGeneration>oldSession,"reconnect_did_not_restore_same_membership_new_session");
            await Capture("after-32s-transport-reconnect.png");checks.Add("actual_32s_transport_close_new_session_same_room_generation_seat");
            report.stage="cold_session_restore";
            app.ShowHome();Invoke("DisposeCommunityNotifications");client.Dispose();
            var replacement=NewClient(store);Require(await replacement.RestoreSavedSession(lifetime.Token),"cold_memory_restore_failed");
            Set("business",replacement);app.ShowHome();await AssertMembership(replacement,room);await ResumeOffer(replacement);
            checks.Add("disposed_business_client_fresh_client_memory_refresh_resume_offer");
            report.stage="failure_dismiss_preserves_seat";
            Invoke("SuspendNetworkConnection");Invoke("ShowNetworkRecoveryFailure","验证：连接未恢复");
            await Capture("recovery-failure-dialog.png");await Click("RoomRecoveryDialogClose");
            Require(app.Route==AppRoute.Home&&UI.HomeVisible,"failure_x_did_not_return_home");await AssertMembership(replacement,room);
            await ResumeOffer(replacement);
            Invoke("SuspendNetworkConnection");Invoke("ShowNetworkRecoveryFailure","验证：关闭弹窗");
            Require(UI.CloseTopModal(),"recovery_escape_hook_not_handled");
            Require(app.Route==AppRoute.Home&&UI.HomeVisible,"failure_escape_hook_did_not_return_home");await AssertMembership(replacement,room);
            checks.Add("failure_x_and_close_top_modal_hook_home_without_leave");
            // An unavailable login must route to authentication instead of
            // closing recovery and leaving an inert gameplay HUD.
            var unsigned=NewClient(new MemoryBusinessSessionStore());Set("business",unsigned);
            Invoke("RetryRetainedNetworkRoom",room,false);
            await Wait(()=>Named<Button>("AuthClose")!=null,"unauthenticated_recovery_retry_auth_ui");
            Require(app.Route==AppRoute.Home,"unauthenticated_recovery_retry_left_gameplay_route");
            Set("business",replacement);app.ShowHome();await AssertMembership(replacement,room);
            checks.Add("unauthenticated_retry_routes_to_auth_without_leaving_seat");
        }
        private async void Start()
        {
            report.platform=Application.platform.ToString();report.unityVersion=Application.unityVersion;deadline=Now+240;
            try
            {
                Require(config!=null&&!string.IsNullOrWhiteSpace(config.endpoint)&&!string.IsNullOrWhiteSpace(config.reportPath)&&!string.IsNullOrWhiteSpace(config.outputDirectory),"invalid_community_smoke_configuration");
                config.reportPath=Path.GetFullPath(config.reportPath);config.outputDirectory=Path.GetFullPath(config.outputDirectory);
                Require(!File.Exists(config.reportPath)&&(!Directory.Exists(config.outputDirectory)||Directory.GetFileSystemEntries(config.outputDirectory).Length==0),"refuse_existing_community_smoke_evidence");
                Directory.CreateDirectory(config.outputDirectory);Directory.CreateDirectory(Path.GetDirectoryName(config.reportPath));outputReady=true;
                await Task.Delay(1700,lifetime.Token);app=FindObjectOfType<BallApplication>();
                Require(app!=null&&!Field<bool>("networkPersistenceEnabled"),"isolated_application_flag_required");
                originalRoundName=PlayerIdentity.PlayerName;
                hadStoredRoundName=PlayerPrefs.HasKey("player.displayName");
                originalStoredRoundName=PlayerPrefs.GetString("player.displayName","");
                var store=new MemoryBusinessSessionStore();var primary=NewClient(store);var peer=NewClient(new MemoryBusinessSessionStore());
                string suffix=Guid.NewGuid().ToString("N").Substring(0,14);
                await primary.Register("crb_"+suffix,"登录名B",Guid.NewGuid().ToString("N"),lifetime.Token);
                await peer.Register("cra_"+suffix,"登录名A",Guid.NewGuid().ToString("N"),lifetime.Token);
                await Attach(primary);
                await StartFixturePeerPresence(peer);
                if(config.spectatingOnly)
                {
                    await Spectating(primary,peer);
                }
                else if(config.voiceOnly||config.voicePlaybackOnly)
                {
                    var room=await StartRoom(primary,peer);await ConnectCompanion(peer,room);
                    if(!config.voicePlaybackOnly)await ActualArrivalRecipient(primary,room);
                    await Voice(peer,room);
                }
                else if(config.polishOnly)
                {
                    await Avatars(primary,peer);var room=await Participation(primary,peer);await RejoinAndNotices(primary,peer,room);
                }
                else if(config.participationOnly)
                {
                    var room=await Participation(primary,peer);await SplitAudio();await FeedAudio();await Recovery(primary,store,room);
                }
                else
                {
                    if(!config.audioOnly)await Invitations(peer,primary);
                    var room=await StartRoom(primary,peer);await SplitAudio();await FeedAudio();if(!config.audioOnly)await Recovery(primary,store,room);
                }
                report.passed=true;report.stage="complete";
            }
            catch(Exception error){report.failure=error.GetType().Name+": "+error.Message;}
            finally
            {
                companionRoom?.Dispose();companionRoom=null;
                report.cleanupPassed=true;
                peerPresenceCancellation?.Cancel();
                if(peerPresenceTask!=null)try{await peerPresenceTask;}
                catch(OperationCanceledException) when(peerPresenceCancellation?.IsCancellationRequested==true) { }
                catch(Exception error)
                {
                    report.cleanupPassed=false;
                    report.failure=(report.failure??"")+" fixture peer presence: "+error.GetType().Name+": "+error.Message;
                }
                peerPresenceCancellation?.Dispose();peerPresenceCancellation=null;peerPresenceTask=null;
                if(app!=null){Invoke("DisposeCommunityNotifications");app.ShowHome();}
                foreach(var client in clients)
                {
                    if(client.LoggedIn)try
                    {
                        var me=await client.Me(CancellationToken.None);
                        if(me.match!=null&&(me.match.state=="queued"||me.match.state=="assigning"))await client.CancelMatch(me.match.id,CancellationToken.None);
                        if(me.room!=null)await client.Leave(me.room.id,CancellationToken.None);
                        me=await client.Me(CancellationToken.None);if(me.party!=null)await client.LeaveParty(CancellationToken.None);
                        await client.Logout(CancellationToken.None);
                    }
                    catch(Exception error){report.cleanupPassed=false;report.failure=(report.failure??"")+" cleanup: "+error.GetType().Name+": "+error.Message;}
                    client.Dispose();
                }
                if(originalRoundName!=null)
                {
                    SetRoundNameInMemory(originalRoundName);
                    if(hadStoredRoundName)PlayerPrefs.SetString("player.displayName",originalStoredRoundName);
                    else PlayerPrefs.DeleteKey("player.displayName");
                    PlayerPrefs.Save();
                }
                report.passed=report.passed&&report.cleanupPassed;report.checks=checks.ToArray();report.screenshots=screenshots.ToArray();complete=true;
                if(outputReady)File.WriteAllText(config.reportPath,JsonUtility.ToJson(report,true));
                Debug.Log("BALL_COMMUNITY_RECONNECT_SMOKE "+(report.passed?"PASS":"FAIL")+" stage="+report.stage+" checks="+checks.Count);
                Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
