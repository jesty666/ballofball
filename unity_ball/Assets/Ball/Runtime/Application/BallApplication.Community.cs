using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private CommunityOverviewDto communityOverview;
        private string communityAccountId,communitySearchQuery="",candidateFilter="all";
        private bool communityRefreshRunning,roomSocialRunning,followerAckRunning,candidateCustom;
        private float nextCommunityPoll,nextRoomSocialPoll;
        private int networkSocialTab,followingOffset,followersOffset,searchOffset,candidateOffset;
        private SocialRelationsDto currentRelations;
        private PartyCandidatesDto currentCandidates;
        private readonly Dictionary<string,long> partyInviteCooldowns=new Dictionary<string,long>();
        private readonly HashSet<string> finalFollowOperations=new HashSet<string>();
        private void ApplyHomeCommunity()
        {
            string id=business!=null&&business.LoggedIn?business.Session.account.id:null;
            if(communityAccountId!=id) { communityAccountId=id; communityOverview=null; currentRelations=null; followingOffset=followersOffset=0; partyInviteCooldowns.Clear(); }
            ui.HomeCommunity(communityOverview?.rank,communityOverview?.unreadFollowers??0);ui.HomeWallet(communityOverview?.wallet);
            ui.HomeAccountAvatar(business!=null&&business.LoggedIn?business.Session.account.avatarSkinId:0);nextCommunityPoll=0;
        }
        private async void RefreshCommunity()
        {
            if(business==null||!business.LoggedIn) return;
            var client=business;string id=client.Session.account.id;communityRefreshRunning=true;
            try { var data=await client.Overview(networkLifetime.Token);
                if(client==business&&client.LoggedIn&&client.Session.account.id==id)
                { communityAccountId=id;communityOverview=data;client.Session.account.avatarSkinId=data.avatarSkinId;ui.HomeAccountAvatar(data.avatarSkinId);ui.HomeCommunity(data.rank,data.unreadFollowers);ui.HomeWallet(data.wallet); } }
            catch(Exception) { /* A social refresh never interrupts a running match. */ }
            finally { communityRefreshRunning=false; }
        }
        private void ShowNetworkFans() { networkFriendsReturnHome=true; OpenSocialRelations(1); }
        private void OpenSocialRelations(int tab)
        {
            int generation=NewNetworkPage();ReleaseMatch();Route=AppRoute.Home;networkFriendsVisible=true;networkSocialTab=tab;
            ui.NetworkSocialRelations(null,ShowSocialProfile,ChangeSocialFollow,SearchSocialPlayers,RefreshSocialRelations,BackFromNetworkFriends,
                tab,ViewFans,PageSocialRelations);
            if(business!=null&&business.LoggedIn) RefreshSocialRelations();else ui.NetworkMessage("登录后查看关注与粉丝");
            nextSocialPoll=Time.realtimeSinceStartup+5;
        }
        private void PageSocialRelations(int tab,int offset)
        { networkSocialTab=tab;if(tab==0) followingOffset=offset;else followersOffset=offset;RefreshSocialRelations(); }
        private async void RefreshSocialRelations()
        {
            if(business==null||!business.LoggedIn) { BeginRelationsAuth();return; }
            if(networkOperation) return;int generation=networkPageGeneration;networkOperation=true;
            try { var data=await business.SocialRelations(followingOffset,followersOffset,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;currentRelations=data;networkOperation=false;ui.UpdateNetworkSocialRelations(data);if(networkSocialTab==1) ViewFans();
                if(communityOverview!=null) {communityOverview.unreadFollowers=data.unreadFollowers;ui.HomeCommunity(communityOverview.rank,data.unreadFollowers);} }
            catch(Exception error) { if(NetworkCurrent(generation)) {networkOperation=false;ui.NetworkMessage("关系读取失败："+error.Message);} }
        }
        private void ShowSocialProfile(SocialPlayerDto player)
        { if(player!=null) OpenNetworkProfile(player.accountId,OpenNetworkFriends); }
        private void ViewFans()
        {
            networkSocialTab=1;
            if(followerAckRunning||currentRelations==null) return;
            var ids=new List<string>();foreach(var player in currentRelations.followers??new SocialPlayerDto[0])
                if(player.isNew&&!string.IsNullOrEmpty(player.eventId)) ids.Add(player.eventId);
            if(ids.Count>0) AcknowledgeVisibleFans(ids.ToArray());
        }
        private async void AcknowledgeVisibleFans(string[] ids)
        {
            followerAckRunning=true;var client=business;
            try { var data=await client.AcknowledgeFollowers(ids,networkLifetime.Token);
                if(client==business) {if(communityOverview!=null) communityOverview.unreadFollowers=data.unreadFollowers;nextCommunityPoll=0;} }
            catch(Exception) { /* The same event ids remain unread and can be retried on the next page refresh. */ }
            finally {followerAckRunning=false;}
        }
        private void SearchSocialPlayers(string query) { communitySearchQuery=query;searchOffset=0;LoadSocialSearch(); }
        private void PageSocialSearch(int offset) {searchOffset=offset;LoadSocialSearch();}
        private async void LoadSocialSearch()
        {
            if(string.IsNullOrWhiteSpace(communitySearchQuery)) return;
            if(business==null||!business.LoggedIn) {BeginRelationsAuth();return;}
            int generation=networkPageGeneration;string query=communitySearchQuery;int offset=searchOffset;
            try { var data=await business.SocialSearch(query,offset,networkLifetime.Token);
                if(NetworkCurrent(generation)&&query==communitySearchQuery&&offset==searchOffset) ui.UpdateNetworkSocialSearch(data,PageSocialSearch); }
            catch(Exception error) {if(NetworkCurrent(generation)) ui.NetworkMessage("查找失败："+error.Message);}
        }
        private async void ChangeSocialFollow(SocialPlayerDto player,bool enabled)
        {
            if(networkOperation||player==null) return;int generation=networkPageGeneration;networkOperation=true;
            try {await business.Follow(player.accountId,enabled,networkLifetime.Token);if(!NetworkCurrent(generation)) return;
                networkOperation=false;RefreshSocialRelations();if(!string.IsNullOrEmpty(communitySearchQuery)) LoadSocialSearch();nextCommunityPoll=0;}
            catch(Exception error) {if(NetworkCurrent(generation)) {networkOperation=false;ui.NetworkMessage("关注操作失败："+error.Message);}}
        }
        private void OpenPartyCandidateDrawer(bool custom)
        {
            candidateCustom=custom;candidateFilter=custom?"friends":"all";candidateOffset=0;currentCandidates=null;
            ui.NetworkPartyCandidates(null,InviteCandidate,FilterCandidates,PageCandidates,candidateFilter,candidateCustom);RefreshCandidates();
        }
        private void FilterCandidates(string filter)
        {candidateFilter=candidateCustom?"friends":filter;candidateOffset=0;RefreshCandidates();}
        private void PageCandidates(int offset) {candidateOffset=offset;RefreshCandidates();}
        private async void RefreshCandidates()
        {
            if(business==null||!business.LoggedIn) return;
            int generation=networkPageGeneration;string filter=candidateFilter;int offset=candidateOffset;
            bool custom=candidateCustom;string target=custom?activeRoom?.id:currentParty?.id;var client=business;
            try { var candidates=client.InviteCandidates(filter,offset,networkLifetime.Token);
                Task<PartyInvitesDto> outgoing=custom?null:client.OutgoingPartyInvites(networkLifetime.Token);
                if(outgoing!=null) await Task.WhenAll(candidates,outgoing);
                var data=await candidates;var sent=outgoing==null?null:await outgoing;
                if(!NetworkCurrent(generation)||client!=business||filter!=candidateFilter||offset!=candidateOffset||
                    custom!=candidateCustom||target!=(custom?activeRoom?.id:currentParty?.id)) return;
                foreach(var invite in sent?.invites??new PartyInviteDto[0])
                    if(invite!=null&&invite.partyId==target&&invite.status=="pending")
                    {
                        string key=target+":"+invite.inviteeId;long existing;
                        // A slower pre-send GET must not roll back the newer
                        // deadline returned by a completed invitation POST.
                        if(!partyInviteCooldowns.TryGetValue(key,out existing)||invite.resendAvailableAt>existing)
                            partyInviteCooldowns[key]=invite.resendAvailableAt;
                    }
                ApplyCandidateCooldowns(data,target,custom);
                currentCandidates=data;ui.UpdateNetworkPartyCandidates(data); }
            catch(Exception error) {if(NetworkCurrent(generation)) ui.NetworkMessage("邀请列表读取失败："+error.Message);}
        }
        private void ApplyCandidateCooldowns(PartyCandidatesDto data,string target,bool custom)
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach(var player in data?.players??new SocialPlayerDto[0])
            {
                if(player==null) continue;long deadline;
                player.inviteRetryAt=partyInviteCooldowns.TryGetValue(target+":"+player.accountId,out deadline)?deadline:0;
                player.invited=player.inviteRetryAt>now;
                if(player.status=="offline") player.canInvite=false;
                if(custom&&!player.mutual) player.canInvite=false;
            }
        }
        private async void InviteCandidate(SocialPlayerDto player)
        {
            if(networkOperation||player==null||!player.canInvite||player.status=="offline"||player.inviteRetryAt>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return;
            int generation=networkPageGeneration;networkOperation=true;
            bool custom=candidateCustom;string target=custom?activeRoom?.id:currentParty?.id;
            try {
                long deadline=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+5000;
                if(custom) {var self=Array.Find(activeRoom.members,member=>member.accountId==business.Session.account.id);await business.InviteFriend(activeRoom.id,player.accountId,self?.team??0,networkLifetime.Token);}
                else {var result=await business.InvitePartyFriend(player.accountId,networkLifetime.Token);if(result.resendAvailableAt>0) deadline=result.resendAvailableAt;}
                if(!NetworkCurrent(generation)) return;partyInviteCooldowns[target+":"+player.accountId]=deadline;
                ApplyCandidateCooldowns(currentCandidates,target,custom);
                networkOperation=false;ui.UpdateNetworkPartyCandidates(currentCandidates);ui.NetworkMessage("已邀请 "+player.nickname);
            }catch(Exception error) {if(NetworkCurrent(generation)) {
                networkOperation=false;
                string message=error.Message=="party_invitee_offline"?"好友已离线，暂时无法邀请":
                    error.Message=="party_invitee_not_in_lobby"?"好友当前不在大厅，暂时无法邀请":"邀请失败："+error.Message;
                ui.NetworkMessage(message);RefreshCandidates();
            }}
        }
        private async void RefreshRoomSocial()
        {
            if(activeRoom==null||roomConnection==null) return;var room=activeRoom;int generation=networkPageGeneration;roomSocialRunning=true;
            try {var data=await business.RoomSocial(room.id,networkLifetime.Token);
                if(NetworkCurrent(generation)&&activeRoom==room&&data.roomGeneration==room.generation) {
                    PlayerIdentity.SetMutualSlots(data.mutualSlots);SporeAppearance.SetRoom(data.sporeSlots);
                    roomConnection.SetFriendLocationGrant(data.friendLocationGrant);}}
            catch(Exception) { if(NetworkCurrent(generation)) PlayerIdentity.SetMutualSlots(null); }
            finally {roomSocialRunning=false;}
        }
        private async void ShowNetworkFinalResult(string reason)
        {
            var room=activeRoom;int generation=NewNetworkPage();ReleaseMatch();Route=AppRoute.Result;
            ui.NetworkFinalResult(new FinalResultDto {state="pending"},business!=null&&business.LoggedIn?business.Session.account.id:null,LeaveNetworkGameplay,FollowFinalPlayer);
            if(room==null||string.IsNullOrEmpty(room.requestId)||business==null||!business.LoggedIn) {ui.UpdateNetworkFinalResult(new FinalResultDto {state="unavailable"});return;}
            int delayMillis=500;float started=Time.realtimeSinceStartup;
            while(NetworkCurrent(generation)&&!networkLifetime.IsCancellationRequested)
            {
                try
                {
                    var data=await business.FinalResult(room,networkLifetime.Token);if(!NetworkCurrent(generation)) return;
                    ui.UpdateNetworkFinalResult(data);
                    if(data.state=="ready")
                    {
                        string key="Ball.LastRankNotice."+business.Session.account.id;
                        string identity=room.id+":"+room.generation+":"+room.requestId;
                        if(PlayerPrefs.GetString(key,"")!=identity&&ui.ShowFinalRankChange(data.rankChange,data.currencyReward))
                        {PlayerPrefs.SetString(key,identity);PlayerPrefs.Save();}
                    }
                    if(data.state=="ready"||data.state=="unavailable") return;
                    delayMillis=Time.realtimeSinceStartup-started<25?500:5000;
                }
                catch(OperationCanceledException) { return; }
                catch(Exception)
                {
                    if(!NetworkCurrent(generation)) return;
                    ui.UpdateNetworkFinalResult(new FinalResultDto {state="delayed"});
                    delayMillis=Math.Min(5000,Math.Max(1000,delayMillis*2));
                }
                try {await Task.Delay(delayMillis,networkLifetime.Token);}catch(OperationCanceledException) {return;}
            }
        }
        private async void FollowFinalPlayer(FinalLeaderboardRowDto row)
        {
            if(row==null||row.isAi||row.isFollowing||string.IsNullOrEmpty(row.accountId)||business==null||!business.LoggedIn||
                row.accountId==business.Session.account.id||!finalFollowOperations.Add(row.accountId))return;
            int generation=networkPageGeneration;var client=business;
            ui.UpdateFinalFollowing(row.accountId,false,true);
            try
            {
                var profile=await client.Follow(row.accountId,true,networkLifetime.Token);
                if(NetworkCurrent(generation)&&client==business)ui.UpdateFinalFollowing(row.accountId,profile.isFollowing,false);
                nextCommunityPoll=0;
            }
            catch(Exception error)
            {if(NetworkCurrent(generation)){ui.UpdateFinalFollowing(row.accountId,false,false);ui.NetworkMessage("关注失败："+error.Message);}}
            finally{finalFollowOperations.Remove(row.accountId);}
        }
        private async Task<bool> TryRestoreNetworkFinalResult(int generation)
        {
            var room=activeRoom;
            if(room==null||string.IsNullOrEmpty(room.requestId)) return false;
            try
            {
                var result=await business.FinalResult(room,networkLifetime.Token);
                if(!NetworkCurrent(generation)||activeRoom!=room) return false;
                if(result.state!="ready"||result.board==null||result.board.phase!="finished") return false;
                ShowNetworkFinalResult("duration");return true;
            }
            catch(Exception) {return false;}
        }
    }
}
