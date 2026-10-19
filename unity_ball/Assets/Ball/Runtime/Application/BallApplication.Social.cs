using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private PartyDto currentParty;
        private bool networkPartyVisible, networkPartyInvitesVisible;
        private float nextPartyPoll;
        private bool partyNicknameNeedsSync,partyRefreshRunning;
        private string partyMembershipNotice;
        private ProfileDto currentProfile;
        private UnityAction profileBack;

        private async void OpenNetworkParty()
        {
            if(business==null||!business.LoggedIn) { pendingHomeNetworkMode="teams"; ShowNetworkAuth(false); return; }
            int generation=NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; networkTeamFlow=true; networkOperation=true;
            partyNicknameNeedsSync=false;
            ui.NetworkParty(null,business.Session.account.id,ShowPartyInviteFriends,StartPartyMatch,LeaveParty,ShowHome,ShowPartyInvites,PlayerIdentity.PlayerName,ChangePartyRoundNickname,KickPartyMember);
            try
            {
                var state=await business.Party(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                currentParty=state.party??await business.CreateParty(PlayerIdentity.PlayerName,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                var self=Array.Find(currentParty.members,member=>member.accountId==business.Session.account.id);
                if(currentParty.state=="idle"&&self!=null&&self.roundNickname!=PlayerIdentity.PlayerName)
                    currentParty=await business.UpdatePartyNickname(PlayerIdentity.PlayerName,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                networkOperation=false; networkPartyVisible=true;
                await ApplyNetworkParty();
                if(NetworkCurrent(generation)&&partyMembershipNotice!=null){ui.NetworkMessage(partyMembershipNotice);partyMembershipNotice=null;}
            }
            catch(Exception error)
            { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkStateRetry("读取队伍失败："+error.Message,OpenNetworkParty,ShowHome); } }
        }
        private async Task ApplyNetworkParty()
        {
            if(currentParty==null) { OpenNetworkParty(); return; }
            var attempt=currentParty.match;
            if(attempt!=null&&(attempt.state=="queued"||attempt.state=="assigning"))
            { await FollowNetworkMatch(attempt); return; }
            if(attempt!=null&&attempt.state=="assigned")
            {
                int generation=networkPageGeneration;
                var me=await business.Me(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                // The party may still be playing after this member has left.
                if(me.room!=null&&me.match!=null&&me.match.id==attempt.id)
                { await FollowNetworkMatch(me.match); return; }
            }
            ui.NetworkParty(currentParty,business.Session.account.id,ShowPartyInviteFriends,StartPartyMatch,LeaveParty,ShowHome,ShowPartyInvites,PlayerIdentity.PlayerName,ChangePartyRoundNickname,KickPartyMember);
            nextPartyPoll=Time.realtimeSinceStartup+1;
        }
        private void ChangePartyRoundNickname(string value)
        {
            PlayerIdentity.SetPlayerName(value);
            if(!networkPartyVisible||currentParty==null||currentParty.state!="idle") return;
            var self=Array.Find(currentParty.members,member=>member.accountId==business.Session.account.id);
            partyNicknameNeedsSync=self!=null&&self.roundNickname!=PlayerIdentity.PlayerName;
            if(partyNicknameNeedsSync) nextPartyPoll=0;
        }
        private async void RefreshNetworkParty()
        {
            int generation=networkPageGeneration; networkOperation=true; partyRefreshRunning=true;
            try
            {
                bool saved=false;
                if(partyNicknameNeedsSync&&currentParty!=null&&currentParty.state=="idle")
                {
                    string nickname=PlayerIdentity.PlayerName;
                    await business.UpdatePartyNickname(nickname,networkLifetime.Token);
                    if(!NetworkCurrent(generation)) return;
                    // An edit made while the request was in flight remains pending.
                    partyNicknameNeedsSync=nickname!=PlayerIdentity.PlayerName;
                    saved=true;
                }
                var value=await business.Party(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                bool changed=saved||currentParty==null||value.party==null||currentParty.version!=value.party.version||currentParty.state!=value.party.state;
                if(currentParty!=null&&value.party==null)partyMembershipNotice="你已不在原队伍，已返回自己的队伍";
                currentParty=value.party; networkOperation=false;
                if(changed) await ApplyNetworkParty();
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; nextPartyPoll=Time.realtimeSinceStartup+2; ui.NetworkMessage("队伍同步失败："+error.Message); } }
            finally {partyRefreshRunning=false;}
        }
        private async void StartPartyMatch()
        {
            if(networkOperation&&!partyRefreshRunning) return; int generation=networkPageGeneration;
            ChangePartyRoundNickname(ui.PartyRoundNickname);
            try {
                // A routine roster read must not consume the start-button click.
                while(partyRefreshRunning&&NetworkCurrent(generation)) await Task.Delay(20,networkLifetime.Token);
                if(!NetworkCurrent(generation)||networkOperation||!networkPartyVisible) return;
                networkOperation=true;
                var attempt=await business.MatchParty(PlayerIdentity.PlayerName,networkLifetime.Token); if(NetworkCurrent(generation)) { partyNicknameNeedsSync=false; await FollowNetworkMatch(attempt); }
            }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("匹配失败："+error.Message); } }
        }
        private async void LeaveParty()
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { await business.LeaveParty(networkLifetime.Token); if(NetworkCurrent(generation)) { currentParty=null; ShowHome(); } }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("离开队伍失败："+error.Message); } }
        }
        private async void KickPartyMember(PartyMemberDto member)
        {
            if(member==null||currentParty==null||business==null||!business.LoggedIn)return;
            int generation=networkPageGeneration;string partyId=currentParty.id;
            try
            {
                while(partyRefreshRunning&&NetworkCurrent(generation))await Task.Delay(20,networkLifetime.Token);
                if(!NetworkCurrent(generation)||networkOperation||!networkPartyVisible||currentParty==null||currentParty.id!=partyId||
                    currentParty.state!="idle"||currentParty.leaderId!=business.Session.account.id||member.accountId==business.Session.account.id)return;
                networkOperation=true;ui.NetworkBusy(true,"正在移出队友…");
                var updated=await business.KickPartyMember(member.accountId,networkLifetime.Token);
                if(!NetworkCurrent(generation))return;
                currentParty=updated;networkOperation=false;await ApplyNetworkParty();ui.NetworkMessage("已移出队友");
            }
            catch(Exception error)
            {
                if(await RecoverNetworkMutation(error,generation))return;
                if(NetworkCurrent(generation)){networkOperation=false;ui.NetworkBusy(false,"");ui.NetworkMessage("移出队友失败："+error.Message);}
            }
        }
        private void ShowPartyInviteFriends() { OpenPartyCandidateDrawer(false); }
        private void ShowPartyInvites()
        {
            NewNetworkPage(); networkPartyInvitesVisible=true;
            ui.NetworkPartyInvites(null,business.Session.account.id,AcceptPartyInvite,RejectPartyInvite,RefreshPartyInvites,OpenNetworkParty);
            RefreshPartyInvites();
        }
        private async void RefreshPartyInvites()
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { var data=await business.PartyInvites(networkLifetime.Token); if(!NetworkCurrent(generation)) return;
                networkOperation=false; nextSocialPoll=Time.realtimeSinceStartup+5;
                ui.NetworkPartyInvites(data,business.Session.account.id,AcceptPartyInvite,RejectPartyInvite,RefreshPartyInvites,OpenNetworkParty); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("读取邀请失败："+error.Message); } }
        }
        private async void AcceptPartyInvite(PartyInviteDto invite)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { var result=await business.AcceptPartyInvite(invite.id,PlayerIdentity.PlayerName,networkLifetime.Token); if(!NetworkCurrent(generation)) return;
                currentParty=result.party; networkOperation=false; OpenNetworkParty(); }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("加入队伍失败："+error.Message); } }
        }
        private async void RejectPartyInvite(PartyInviteDto invite)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { await business.RejectPartyInvite(invite.id,networkLifetime.Token); if(NetworkCurrent(generation)) { networkOperation=false; RefreshPartyInvites(); } }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("拒绝失败："+error.Message); } }
        }
        private void ShowOwnNetworkProfile() { OpenNetworkProfile(business.Session.account.id,ShowHome); }
        private async void OpenNetworkProfile(string accountId,UnityAction back)
        {
            int generation=NewNetworkPage(); profileBack=back; currentProfile=null;
            ui.NetworkProfile(null,LoadProfileHistory,back,ChangeProfileFollow,ChangeProfileLike,JoinProfileGame,WatchProfileGame);
            ui.BindProfileAvatar(SaveProfileAvatar);
            ui.BindProfileMessages(LoadProfileMessages,PostProfileMessage,LikeProfileMessage,DeleteProfileMessage);
            try
            {
                var value=await business.SocialProfile(accountId,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                var history=value.isSummaryOnly?null:await business.History(accountId,0,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                value.history=history; currentProfile=value;
                ui.UpdateNetworkProfile(value);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("资料读取失败："+error.Message); }
        }
        private void JoinProfileGame()
        { if(currentProfile!=null)JoinSelectedGame(currentProfile.accountId); }
        private void WatchProfileGame()
        { if(currentProfile!=null)WatchSelectedGame(currentProfile.accountId); }
        private void JoinSpectatedGame()
        { if(networkSpectator&&!string.IsNullOrEmpty(networkWatchAccountId))JoinSelectedGame(networkWatchAccountId); }
        private async void JoinSelectedGame(string accountId)
        {
            if(networkOperation||business==null||!business.LoggedIn)return;
            int generation=networkPageGeneration;networkOperation=true;
            try
            {
                var joined=await business.JoinGame(accountId,PlayerIdentity.PlayerName,networkLifetime.Token);
                if(!NetworkCurrent(generation))return;
                activeRoom=joined;networkOperation=false;await EnterNetworkRoom(false);
            }
            catch(Exception error)
            {
                if(!NetworkCurrent(generation))return;
                if(BusinessMutationGuard.NeedsReconciliationFor(error))
                {
                    try
                    {
                        var me=await business.Me(networkLifetime.Token);
                        if(!NetworkCurrent(generation))return;
                        if(me.room!=null&&me.room.state=="running")
                        {activeRoom=me.room;networkOperation=false;await EnterNetworkRoom(false);return;}
                    }
                    catch(Exception) { if(!NetworkCurrent(generation))return; }
                }
                networkOperation=false;string message=JoinGameMessage(error);
                if(networkSpectator&&Route==AppRoute.Gameplay)ui.NetworkHudMessage(message);else ui.NetworkMessage(message);
            }
        }
        private async void WatchSelectedGame(string accountId)
        {
            if(networkOperation||business==null||!business.LoggedIn)return;
            int generation=networkPageGeneration;networkOperation=true;
            try
            {
                var profile=await business.SocialProfile(accountId,networkLifetime.Token);
                if(!NetworkCurrent(generation))return;
                if(profile.game==null||!profile.game.canWatch)throw new BusinessException("match_target_unavailable");
                var room=await business.Room(profile.game.roomId,networkLifetime.Token);
                if(!NetworkCurrent(generation))return;
                networkOperation=false;activeRoom=room;await EnterNetworkRoomForTarget(true,accountId);
            }
            catch(Exception error)
            { if(NetworkCurrent(generation)){networkOperation=false;ui.NetworkMessage(JoinGameMessage(error));} }
        }
        private static string JoinGameMessage(Exception error)
        {
            switch(error.Message)
            {
                case "room_full":case "room_participant_limit":return "房间已满，暂时无法加入比赛。";
                case "team_match_join_not_allowed":return "团战开始后不能中途加入，可以观战好友。";
                case "match_target_unavailable":case "room_not_running":case "room_not_found":return "该玩家已离开对局或本局已结束。";
                case "already_in_room":return "你还有未结束的对局，请先返回或退出上局。";
                case "room_membership_retired":return "你已退出本局，可以开始新的匹配。";
                case "join_in_progress":return "正在确认上一次加入，请稍后重试。";
                default:return "暂时无法加入，请检查网络后重试。";
            }
        }
        private async void LoadProfileHistory(int offset)
        {
            if(currentProfile==null||currentProfile.isSummaryOnly||networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { var data=await business.History(currentProfile.accountId,offset,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; currentProfile.history=data; networkOperation=false; ui.UpdateNetworkProfile(currentProfile); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("战绩读取失败："+error.Message); } }
        }
        private async void ChangeProfileFollow(bool enabled) { await ChangeProfileSocial(enabled,false); }
        private async void ChangeProfileLike(bool enabled) { await ChangeProfileSocial(enabled,true); }
        private async Task ChangeProfileSocial(bool enabled,bool like)
        {
            if(currentProfile==null||networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { var data=like?await business.Like(currentProfile.accountId,enabled,networkLifetime.Token):await business.Follow(currentProfile.accountId,enabled,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; if(!data.isSummaryOnly) data.history=currentProfile.isSummaryOnly?await business.History(data.accountId,0,networkLifetime.Token):currentProfile.history;
                if(!NetworkCurrent(generation)) return; currentProfile=data; networkOperation=false; ui.UpdateNetworkProfile(data); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkMessage("操作失败："+error.Message); } }
        }
    }
}
