#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class CommunityReconnectSmoke
    {
        private RoomConnection companionRoom;
        private readonly List<MatchSocialNotice> companionNotices=new List<MatchSocialNotice>();
        private void Update()
        {
            companionRoom?.Pump();
            if(companionRoom==null)return;
            while(companionRoom.Scene.Feedback.TryDequeueSocial(out var notice))companionNotices.Add(notice);
        }
        private async Task Avatars(BusinessClient primary,BusinessClient peer)
        {
            report.stage="avatar_picker";
            Invoke("OpenNetworkProfile",primary.Session.account.id,(UnityEngine.Events.UnityAction)app.ShowHome);
            await Wait(()=>Field<ProfileDto>("currentProfile")?.isSelf==true&&Named<Button>("ProfileHomeAvatarEdit")!=null,"own_profile_avatar");
            await Click("ProfileHomeAvatarEdit");
            await Wait(()=>Named<Button>("AvatarConfirm")!=null,"avatar_dialog");
            var grid=Named<RectTransform>("AvatarChoices");Require(grid!=null&&grid.childCount==20,"avatar_5_by_4_page");
            await Capture("avatar-picker-page1.png");
            await Click("AvatarNext");await Capture("avatar-picker-page2.png");
            int selected=OfficialSkinCatalog.Skins[19].id+1;
            await Click("AvatarChoice"+selected);await Click("AvatarConfirm");
            await Wait(()=>Named<RectTransform>("AvatarPicker")==null&&Field<ProfileDto>("currentProfile").avatarSkinId==selected,"avatar_save_response");
            Require(primary.Session.account.avatarSkinId==selected,"avatar_session_not_updated");
            var seen=await peer.SocialProfile(primary.Session.account.id,lifetime.Token);
            Require(seen.avatarSkinId==selected,"friend_cannot_see_saved_avatar");
            string sprite=Named<Image>("ProfileHomeAvatar")?.sprite?.name;
            await Capture("avatar-saved-profile.png");
            Invoke("OpenNetworkProfile",peer.Session.account.id,(UnityEngine.Events.UnityAction)app.ShowHome);
            await Wait(()=>Field<ProfileDto>("currentProfile")?.accountId==peer.Session.account.id,"friend_profile");
            Require(Named<Button>("ProfileHomeAvatarEdit")?.IsInteractable()==false,"friend_avatar_editable");
            checks.Add("real_avatar_dialog_5_columns_pagination_confirm_persist_friend_visible_self_only");
            app.ShowHome();
        }
        private async Task ConnectCompanion(BusinessClient peer,RoomDto room)
        {
            var ticket=await peer.Ticket(room.id,"player",lifetime.Token);
            companionRoom=new RoomConnection {CompactDeltas=true};
            await companionRoom.ConnectAsync(string.IsNullOrEmpty(ticket.udpEndpoint)?ticket.endpoint:ticket.udpEndpoint,
                ticket.ticket,ticket.roomId,ticket.roomGeneration,lifetime.Token);
            await Wait(()=>companionRoom.Scene.Ready,"companion_baseline");
        }
        private async Task ActualArrivalRecipient(BusinessClient primary,RoomDto room)
        {
            report.stage="actual_social_recipient";
            var visitor=NewClient(new MemoryBusinessSessionStore());
            await visitor.Register("arrival_"+Guid.NewGuid().ToString("N").Substring(0,12),"观战访客",Guid.NewGuid().ToString("N"),lifetime.Token);
            RoomConnection visiting=null;
            try
            {
                var ticket=await visitor.Ticket(room.id,"watch",primary.Session.account.id,lifetime.Token);
                visiting=new RoomConnection();
                await visiting.ConnectAsync(string.IsNullOrEmpty(ticket.udpEndpoint)?ticket.endpoint:ticket.udpEndpoint,
                    ticket.ticket,ticket.roomId,ticket.roomGeneration,lifetime.Token);
                string watch=visitor.Session.account.username+" 正在偷窥你";
                await Wait(()=>{visiting.Pump();return visiting.Scene.Ready&&Named<RectTransform>("IngestionBroadcast0").GetComponentInChildren<Text>().text==watch;},"actual_target_watch_banner");
                var row=Named<RectTransform>("IngestionBroadcast0");var watchColor=row.GetComponent<Image>().color;
                Require(row.GetComponent<CanvasGroup>().alpha==1,"watch_banner_hidden");
                var primaryConnection=Field<RoomConnection>("roomConnection");
                await Wait(()=>{visiting.Pump();return primaryConnection.Scene.Feedback.SpectatorCount==1&&
                    Named<Text>("MatchPopulation")?.text=="真人 2\n观战人数: 1";},"actual_spectator_count_line");
                var leaderboard=Named<RectTransform>("Leaderboard");float watchedHeight=leaderboard.sizeDelta.y;
                await Capture("actual-target-watching.png");
                double until=Now+3.5;
                await Wait(()=>{visiting.Pump();return Now>=until;},"watch_notice_hold",5);
                bool held=false;
                for(int i=0;i<3;i++){var banner=Named<RectTransform>("IngestionBroadcast"+i);held|=banner.GetComponentInChildren<Text>().text==watch&&banner.GetComponent<CanvasGroup>().alpha==1;}
                Require(held,"watch_notice_disappeared_before_six_seconds");
                visiting.Dispose();visiting=null;
                await visitor.JoinGame(primary.Session.account.id,"加入的访客",lifetime.Token);
                ticket=await visitor.Ticket(room.id,"player",lifetime.Token);visiting=new RoomConnection();
                await visiting.ConnectAsync(string.IsNullOrEmpty(ticket.udpEndpoint)?ticket.endpoint:ticket.udpEndpoint,
                    ticket.ticket,ticket.roomId,ticket.roomGeneration,lifetime.Token);
                await Wait(()=>{visiting.Pump();return visiting.Scene.Ready&&row.GetComponentInChildren<Text>().text=="加入的访客 因你而加入比赛";},"actual_target_join_banner");
                await Wait(()=>{visiting.Pump();return primaryConnection.Scene.Feedback.SpectatorCount==0&&
                    Named<Text>("MatchPopulation")?.text=="真人 3";},"spectator_leave_hides_count_row");
                Require(leaderboard.sizeDelta.y==watchedHeight-22,"empty_spectator_row_kept_layout_gap");
                Require(row.GetComponent<Image>().color!=watchColor,"watch_join_colors_not_distinct");
                await Capture("actual-target-joined.png");
                until=Now+7.2;
                await Wait(()=>{visiting.Pump();return Now>=until;},"social_notice_fade",9);
                for(int i=0;i<3;i++)
                {
                    var banner=Named<RectTransform>("IngestionBroadcast"+i);
                    Require(banner.GetComponentInChildren<Text>().text!="加入的访客 因你而加入比赛"||banner.GetComponent<CanvasGroup>().alpha==0,"social_notice_never_expired");
                }
                UI.ShowSocialNotice("清理验证",SocialNoticeKind.Watching);UI.DiscardIngestionBanners();UI.TickIngestionBanners(.02f);
                Require(row.GetComponent<CanvasGroup>().alpha==0,"discarded_social_notice_reappeared");
                checks.Add("actual_BallApplication_target_receives_watch_then_join_over_IPv6_UDP_distinct_colors_hold6s_fade1s_no_stale_replay");
                checks.Add("actual_IPv6_UDP_committed_spectator_count_second_HUD_line_departure_hides_and_shrinks_no_AI_count");
            }
            finally{visiting?.Dispose();}
        }
        private async Task RejoinAndNotices(BusinessClient primary,BusinessClient peer,RoomDto room)
        {
            report.stage="social_arrival_and_rejoin";
            await Wait(()=>companionNotices.Count>=2,"target_did_not_receive_watch_and_join");
            Require(companionNotices[0].Kind==SocialNoticeKind.Watching&&companionNotices[0].ActorName==primary.Session.account.username&&
                companionNotices[1].Kind==SocialNoticeKind.Joined&&companionNotices[1].ActorName=="草莓","wrong_targeted_social_notice");
            // Visual preview uses the actual notice captured on the target's
            // companion connection; primary is not falsely treated as its recipient.
            UI.ShowSocialNotice(companionNotices[0].ActorName,companionNotices[0].Kind);
            UI.ShowSocialNotice(companionNotices[1].ActorName,companionNotices[1].Kind);
            await Capture("social-target-notices-preview.png");
            Invoke("LeaveNetworkGameplay");
            await Wait(()=>app.Route!=AppRoute.Gameplay&&!Field<bool>("networkOperation")&&Field<RoomDto>("activeRoom")==null,"explicit_free_leave");
            Require((await primary.Me(lifetime.Token)).room==null,"left_membership_remained");
            SetRoundNameInMemory("青蛙");
            Invoke("OpenNetworkProfile",peer.Session.account.id,(UnityEngine.Events.UnityAction)app.ShowHome);
            await Wait(()=>Field<ProfileDto>("currentProfile")?.game?.canWatch==true,"left_can_watch");
            await Click("ProfileWatchGame");
            await Wait(()=>app.Route==AppRoute.Gameplay&&Field<bool>("networkSpectator")&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"return_watch_ready");
            await Click("SpectatorJoinGame");
            await Wait(()=>app.Route==AppRoute.Gameplay&&!Field<bool>("networkSpectator")&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"return_join_ready");
            var scene=Field<RoomConnection>("roomConnection").Scene;
            Require(scene.RoomId==room.id&&scene.Names[scene.ControlledSlot]=="青蛙","rejoin_changed_room_or_lost_name");
            await Wait(()=>companionNotices.Count==3,"second_join_notice_missing");
            Require(companionNotices[2].Kind==SocialNoticeKind.Joined,"watch_reconnect_not_cooled_down");
            await AssertMembership(primary,room);await Capture("explicit-leave-watch-rejoin.png");
            checks.Add("actual_ipv6_udp_target_only_watch_join_notices_and_explicit_free_leave_watch_rejoin");
        }
    }
}
#endif
