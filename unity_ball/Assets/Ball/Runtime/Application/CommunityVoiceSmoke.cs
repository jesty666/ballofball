#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class CommunityReconnectSmoke
    {
        private T VoiceUi<T>(string name) where T:Component
        {
            var screen=Field<ScreenUI>("ui");
            var page=(RectTransform)typeof(ScreenUI).GetField("page",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(screen);
            foreach(var item in page.GetComponentsInChildren<T>(true))if(item.name==name)return item;
            throw new InvalidOperationException("missing_voice_ui_"+name);
        }
        // Synthetic tones only: this fixture never opens the microphone or
        // grants OS permission. The regular receive/decode/AudioSource runs.
        private async Task Voice(BusinessClient peer,RoomDto room)
        {
            report.stage="voice";var voice=Field<MatchVoice>("matchVoice");
            var connection=Field<RoomConnection>("roomConnection");
            await Wait(()=>connection.Voice.Ready&&companionRoom.Voice.Ready,"voice_negotiation");
            Require(connection.UsesUdp&&companionRoom.UsesUdp&&connection.Voice.CanSpeak&&companionRoom.Voice.CanSpeak,"voice_ipv6_udp_player_session");
            await Wait(()=>Named<Button>("MatchMicrophone")?.IsInteractable()==true,"microphone_ready");
            Require(Named<Text>("MatchVoiceCaption")?.text=="","idle_microphone_instruction_still_visible");
            Require(!voice.Recording,"fixture_must_not_record");
            var ticket=await peer.Ticket(room.id,"player",lifetime.Token);
            var origin=new UriBuilder(ticket.endpoint);origin.Scheme=origin.Scheme=="wss"?"https":"http";origin.Path=origin.Path.TrimEnd('/')+"/voice";
            string endpoint=origin.Uri.AbsoluteUri;
            var tone=new float[VoiceClipFormat.MaxSamples];for(int n=0;n<tone.Length;n++)tone[n]=.06f*Mathf.Sin(2*Mathf.PI*500*n/16000);
            var encoded=await Task.Run(()=>VoiceCodec.Encode(tone,1,16000));
            bool hadPreference=PlayerPrefs.HasKey("audio.voice");int savedPreference=PlayerPrefs.GetInt("audio.voice",1);
            var input=Field<GameInput>("input");
            try
            {
                MatchVoiceSettings.ReceiveEnabled=true;await Capture("voice-button-ready.png");
                int played=voice.PlayedClips;uint before=connection.Scene.ServerTick;
                input.SetProfileCommand(new PlayerCommand{Direction=new V2(1,0)});
                await VoiceUpload(endpoint,companionRoom.Voice.AccessToken,encoded);
                await Wait(()=>voice.PlayedClips==played+1,"actual_voice_download_decode_playback");
                await Capture("voice-receiving.png");
                Require(connection.Scene.ServerTick>before&&connection.Failure==null,"voice_blocked_scene_sync");
                var source=GameObject.Find("MatchVoicePlayback").GetComponent<AudioSource>();
                Require(source.isPlaying&&source.clip!=null&&source.clip.samples==80000&&source.clip.frequency==16000,"voice_not_playing_exact5s");
                var receivedName=Named<Text>("MatchVoiceBroadcastText");
                Require(receivedName!=null&&receivedName.text==companionRoom.Scene.Names[companionRoom.Scene.ControlledSlot]&&
                    Named<RectTransform>("MatchVoiceNotice").sizeDelta.y==52&&Named<RectTransform>("MatchVoiceBroadcastIcon").gameObject.activeInHierarchy,
                    "playback_banner_must_show_only_speaker_name_with_mic");
                checks.Add("real_public_ipv6_udp_two_clients_HTTP_10554byte_opus_exact5s_main_AudioSource_playback_while_moving");
                await Wait(()=>!source.isPlaying,"received_voice_finished",10);
                await Wait(()=>!VoiceUi<RectTransform>("MatchVoiceNotice").gameObject.activeInHierarchy,"playback_banner_not_cleared_after_audio");
                // Normal upload path including off-main-thread managed encoder.
                await Wait(()=>!connection.Voice.FloorBusy,"playback_floor_release",15);
                string ownLease=Guid.NewGuid().ToString("N");await FixtureFloor(endpoint,connection.Voice.AccessToken,ownLease);
                typeof(MatchVoice).GetField("leaseId",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(voice,ownLease);
                int sent=voice.SentClips;
                typeof(MatchVoice).GetMethod("Send",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(voice,new object[]{tone,1,16000});
                await Wait(()=>voice.SentClips==sent+1&&companionRoom.Voice.PendingCount>0,"normal_unity_voice_upload");
                Require(Named<Text>("MatchVoiceBroadcastText")==null||!Named<Text>("MatchVoiceBroadcastText").text.Contains("已发送"),"voice_upload_success_notice_still_visible");
                Require(companionRoom.Voice.TryDequeue(out var notice)&&notice.Value.SpeakerName==PlayerIdentity.PlayerName&&notice.Value.Samples==80000,"voice_sender_identity");
                checks.Add("real_UnityWebRequest_upload_background_Opus_encode_tiny_notice_other_client_no_self_echo");
                checks.Add("idle_mic_caption_empty_success_upload_silent_errors_and_speaking_preserved");
                MatchVoiceSettings.ReceiveEnabled=false;played=voice.PlayedClips;
                await Wait(()=>!connection.Voice.FloorBusy,"sender_playback_floor_release",15);await VoiceUpload(endpoint,companionRoom.Voice.AccessToken,encoded);
                await Task.Delay(1000,lifetime.Token);Require(voice.PlayedClips==played&&!source.isPlaying,"muted_voice_played");
                MatchVoiceSettings.ReceiveEnabled=true;await Task.Delay(600,lifetime.Token);Require(voice.PlayedClips==played,"muted_voice_replayed_after_enable");
                checks.Add("live_setting_mute_stops_playback_drops_arrivals_no_reenable_replay");
                // Exercise cancellation of a completed notice/download without
                // invoking simulated OS microphone permission or recording.
                voice.Suspend();Require(!source.isPlaying&&!voice.Recording,"suspend_did_not_stop_audio");
                await Task.Delay(250,lifetime.Token);Require(!voice.Recording,"suspend_started_recording");
                await Wait(()=>Named<Button>("MatchMicrophone")?.IsInteractable()==true,"voice_resumed_ui");
                UI.MatchVoiceNotice("你正在说话（4）",true);UI.UpdateMatchVoice(MatchVoiceButtonState.Recording,3.7f,false);
                await Capture("voice-countdown-visual-preview.png");
                checks.Add("explicit_suspend_cancels_media_no_mic_access_recording_countdown_UI_preview_not_OS_permission_test");
            }
            finally
            {
                input.ReleaseProfileControl();
                if(hadPreference)PlayerPrefs.SetInt("audio.voice",savedPreference);else PlayerPrefs.DeleteKey("audio.voice");PlayerPrefs.Save();
            }
        }
        private async Task VoiceUpload(string endpoint,string token,byte[] encoded)
        {
            await Wait(()=>!GameObject.Find("MatchVoicePlayback").GetComponent<AudioSource>().isPlaying,"prior_voice_playback_finished",10);
            string lease=Guid.NewGuid().ToString("N");await FixtureFloor(endpoint,token,lease);
            var connection=Field<RoomConnection>("roomConnection");
            await Wait(()=>connection.Voice.FloorBusy&&Named<Button>("MatchMicrophone")?.IsInteractable()==false,"peer_recording_did_not_disable_mic");
            var mic=Named<RectTransform>("MatchMicrophone");var weight=Named<RectTransform>("Weight");
            Require(mic.sizeDelta.x==76&&mic.anchorMin==new Vector2(0,1)&&weight!=null&&
                mic.anchoredPosition.y+mic.sizeDelta.y*.5f<weight.anchoredPosition.y-weight.sizeDelta.y*.5f,"mic_not_larger_top_left_below_mass");
            var broadcast=VoiceUi<RectTransform>("MatchVoiceNotice");var speaking=VoiceUi<RectTransform>("MatchVoiceBroadcastIcon");
            await Task.Delay(300,lifetime.Token);
            Require(broadcast!=null&&broadcast.anchorMin.x==.5f&&broadcast.anchoredPosition.y< -80&&broadcast.anchoredPosition.y> -140&&
                speaking!=null&&!broadcast.gameObject.activeInHierarchy&&Named<Text>("MatchVoiceCaption").text=="",
                "remote_floor_lease_must_stay_silent_before_playback");
            var fps=Named<RectTransform>("MatchFps");var latency=Named<RectTransform>("NetworkLatency");var wifi=Named<RectTransform>("NetworkWifi");
            Require(fps.anchorMin==Vector2.one&&Mathf.Abs(fps.anchoredPosition.y-latency.anchoredPosition.y)<1&&
                Mathf.Abs(fps.anchoredPosition.y-wifi.anchoredPosition.y)<1&&fps.anchoredPosition.x<wifi.anchoredPosition.x&&
                wifi.anchoredPosition.x<latency.anchoredPosition.x&&Named<RectTransform>("Leaderboard").anchoredPosition.y== -12,"telemetry_not_inline_top_right");
            await Capture("voice-floor-busy-"+screenshots.Count+".png");
            checks.Add("server_floor_disables_other_mic_without_remote_recording_banner_or_caption_playback_only_name_and_icon");
            using(var request=new UnityWebRequest(endpoint,"POST"))
            {
                request.uploadHandler=new UploadHandlerRaw(encoded);request.downloadHandler=new DownloadHandlerBuffer();request.timeout=8;
                request.SetRequestHeader("Content-Type","application/octet-stream");request.SetRequestHeader("Authorization","Bearer "+token);
                request.SetRequestHeader("X-Ball-Voice-Id",Guid.NewGuid().ToString("N"));
                request.SetRequestHeader("X-Ball-Voice-Lease",lease);
                var done=new TaskCompletionSource<bool>();request.SendWebRequest().completed+=_=>done.TrySetResult(true);await done.Task;
                Require(request.result==UnityWebRequest.Result.Success,"voice_fixture_upload_"+request.responseCode);
            }
        }
        private async Task FixtureFloor(string endpoint,string token,string lease)
        {
            using(var request=new UnityWebRequest(endpoint+"/floor","POST"))
            {
                request.uploadHandler=new UploadHandlerRaw(Array.Empty<byte>());request.downloadHandler=new DownloadHandlerBuffer();request.timeout=5;
                request.SetRequestHeader("Authorization","Bearer "+token);request.SetRequestHeader("X-Ball-Voice-Id",lease);
                var done=new TaskCompletionSource<bool>();request.SendWebRequest().completed+=_=>done.TrySetResult(true);await done.Task;
                Require(request.result==UnityWebRequest.Result.Success,"fixture_floor_"+request.responseCode);
            }
        }
    }
}
#endif
