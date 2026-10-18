#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Threading.Tasks;
using Ball.Network;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class CommunityReconnectSmoke
    {
        private async Task Spectating(BusinessClient primary,BusinessClient peer)
        {
            report.stage="spectating_live_free";
            var room=await peer.Create("free","观战推荐验证",true,"观战目标",lifetime.Token);
            await peer.Ready(room.id,true,0,lifetime.Token);room=await peer.Start(room.id,lifetime.Token);
            await ConnectCompanion(peer,room);
            app.ShowHome();await Click("观战大厅");
            await Wait(()=>Field<bool>("networkSpectatingVisible")&&Named<Text>("SpectatingEmpty")?.text==""&&Named<Button>("SpectatingWatch0")!=null,"spectating_actual_card",25);
            var data=await primary.Spectating("all",0,lifetime.Token);
            Require(data.total==1&&data.players[0].accountId==peer.Session.account.id&&data.players[0].mode=="free"&&data.players[0].spectatorCount==0,
                "spectating_card_not_actual_human");
            Require(data.players[0].username==peer.Session.account.username&&data.players[0].roundNickname=="观战目标","spectating_identity_wrong");
            await Capture("actual-spectating-free.png");
            await Click("SpectatingNext");await Wait(()=>!Field<bool>("spectatingLoading"),"spectating_next_batch");
            await Click("SpectatingFilter_teams");
            await Wait(()=>Named<Text>("SpectatingEmpty")?.text.Contains("没有可观战")==true,"spectating_empty_team");
            await Capture("actual-spectating-empty-team.png");
            await Click("SpectatingFilter_free");
            await Wait(()=>Named<Button>("SpectatingWatch0")!=null,"spectating_free_filter_card");
            await Click("SpectatingCard0");
            await Wait(()=>Field<ProfileDto>("currentProfile")?.accountId==peer.Session.account.id,"spectating_profile");
            Require(Field<ProfileDto>("currentProfile").isSummaryOnly&&Field<ProfileDto>("currentProfile").game.canWatch,"spectating_leaked_private_profile_or_lost_watch");
            await Capture("actual-spectating-profile.png");await Click("返回");
            await Wait(()=>Field<bool>("networkSpectatingVisible")&&Field<string>("spectatingMode")=="free"&&Named<Button>("SpectatingWatch0")!=null,"spectating_profile_back_filter");
            await Click("SpectatingWatch0");
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<bool>("networkSpectator")&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"spectating_card_watch");
            var connection=Field<RoomConnection>("roomConnection");
            Require(connection.UsesUdp&&connection.Scene.ControlledSlot==-1&&connection.Scene.ObservedSlot==companionRoom.Scene.ControlledSlot,"spectating_card_target_or_authority_wrong");
            await Wait(()=>companionRoom.Scene.Feedback.SpectatorCount==1,"spectating_count_not_committed");
            bool counted=false;
            for(int retry=0;retry<10&&!counted;retry++)
            {
                data=await primary.Spectating("all",0,lifetime.Token);
                counted=Array.Exists(data.players,p=>p.accountId==peer.Session.account.id&&p.spectatorCount==1);
                if(!counted)await Task.Delay(500,lifetime.Token);
            }
            Require(counted,"spectating_recommendation_target_count_missing");await Capture("actual-card-pinned-watch.png");
            checks.Add("home_TV_real_API_public_human_only_mode_filters_next_batch_profile_summary_private_history_preserved_return_filter");
            checks.Add("card_watch_real_IPv6_UDP_pinned_target_no_player_control_committed_target_count1_from_authority");
            Invoke("LeaveNetworkGameplay");await Wait(()=>Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation"),"spectating_leave");
            companionRoom.Dispose();companionRoom=null;await peer.Leave(room.id,lifetime.Token);
            report.stage="spectating_live_team";
            room=await peer.Create("teams","团战观战推荐",true,"团战目标",lifetime.Token);
            await peer.Ready(room.id,true,1,lifetime.Token);room=await peer.Start(room.id,lifetime.Token);await ConnectCompanion(peer,room);
            app.ShowHome();await Click("观战大厅");await Click("SpectatingFilter_teams");
            await Wait(()=>Named<Button>("SpectatingWatch0")!=null,"spectating_actual_team_card",25);
            data=await primary.Spectating("teams",0,lifetime.Token);
            Require(data.total==1&&data.players[0].mode=="teams"&&data.players[0].roomId==room.id,"spectating_team_mode_mixed_with_free");
            await Capture("actual-spectating-team.png");
            await Click("SpectatingFilter_free");await Wait(()=>Named<Text>("SpectatingEmpty")?.text.Contains("没有可观战")==true,"ended_free_match_stayed_recommended");
            checks.Add("actual_new_team_match_classification_and_departed_free_match_removed_no_AI_cards");
        }
    }
}
#endif
