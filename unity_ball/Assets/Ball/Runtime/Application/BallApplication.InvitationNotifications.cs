using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private BusinessClient invitationClient;
        private string invitationAccountId,visibleInvitationVersion;
        private PartyInviteDto[] pendingInvitationNotifications;
        private readonly HashSet<string> handledInvitationVersions=new HashSet<string>();
        private CancellationTokenSource invitationPollLifetime,invitationActionLifetime;
        private bool invitationPollRunning,invitationActionRunning,invitationNotificationsPaused;
        private int invitationPollVersion,invitationActionVersion;
        private float nextInvitationPoll;

        // Called independently of page-specific refreshes. It never changes
        // the current route merely because an invitation has arrived.
        private void TickCommunityNotifications(float now)
        {
            ui.TickNetworkPartyCandidateCooldowns(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            string account=business!=null&&business.LoggedIn?business.Session.account.id:null;
            if(invitationClient!=business||invitationAccountId!=account)
            {
                CancelInvitationPoll();CancelInvitationAction();invitationClient=business;invitationAccountId=account;
                pendingInvitationNotifications=null;handledInvitationVersions.Clear();visibleInvitationVersion=null;nextInvitationPoll=0;
                ui.HidePartyInvitationNotification();
            }
            bool hidden=applicationPaused||!applicationFocused||invitationNotificationsPaused||
                Route==AppRoute.Gameplay||Route==AppRoute.Splash||account==null;
            if(hidden) {CancelInvitationPoll();if(applicationPaused||!applicationFocused||invitationNotificationsPaused)CancelInvitationAction();ui.HidePartyInvitationNotification();visibleInvitationVersion=null;return;}
            ShowPendingInvitationNotification();
            if(!invitationPollRunning&&!invitationActionRunning&&now>=nextInvitationPoll)
            {nextInvitationPoll=now+2;PollInvitationNotifications();}
        }

        private void SetCommunityNotificationsPaused(bool paused)
        {
            invitationNotificationsPaused=paused;
            if(paused) {CancelInvitationPoll();CancelInvitationAction();ui.HidePartyInvitationNotification();visibleInvitationVersion=null;}
            else nextInvitationPoll=0;
        }
        private void DisposeCommunityNotifications()
        {CancelInvitationPoll();CancelInvitationAction();pendingInvitationNotifications=null;handledInvitationVersions.Clear();ui?.HidePartyInvitationNotification();}
        private void CancelInvitationPoll()
        {
            if(invitationPollLifetime==null) return;
            invitationPollVersion++;invitationPollRunning=false;
            invitationPollLifetime.Cancel();invitationPollLifetime.Dispose();invitationPollLifetime=null;
        }
        private void CancelInvitationAction()
        {
            if(invitationActionLifetime==null)return;
            invitationActionVersion++;invitationActionRunning=false;
            invitationActionLifetime.Cancel();invitationActionLifetime.Dispose();invitationActionLifetime=null;
        }
        private bool InvitationContextCurrent(BusinessClient client,string account)
        {return this!=null&&client==business&&client.LoggedIn&&client.Session.account.id==account;}
        private static string InvitationVersion(PartyInviteDto invite)
        {return invite.id+":"+(invite.updatedAt>0?invite.updatedAt:invite.createdAt);}

        private async void PollInvitationNotifications()
        {
            var client=business;string account=invitationAccountId;
            if(client==null||account==null||networkLifetime==null) return;
            invitationPollRunning=true;int version=++invitationPollVersion;
            var lifetime=CancellationTokenSource.CreateLinkedTokenSource(networkLifetime.Token);
            invitationPollLifetime=lifetime;
            try
            {
                if(client.NeedsMutationReconciliation) await client.Me(lifetime.Token);
                var data=await client.PartyInvites(lifetime.Token);
                if(version!=invitationPollVersion||!InvitationContextCurrent(client,account)||applicationPaused||
                    !applicationFocused||invitationNotificationsPaused||Route==AppRoute.Gameplay) return;
                pendingInvitationNotifications=data.invites??new PartyInviteDto[0];
                ShowPendingInvitationNotification();
            }
            catch(OperationCanceledException) { }
            catch(Exception) { /* Keep the current page usable; the next poll retries. */ }
            finally
            {
                if(version==invitationPollVersion)
                {invitationPollRunning=false;invitationPollLifetime=null;}
                lifetime.Dispose();
            }
        }

        private void ShowPendingInvitationNotification()
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();PartyInviteDto chosen=null;int count=0;
            foreach(var invite in pendingInvitationNotifications??Array.Empty<PartyInviteDto>())
            {
                if(invite==null||invite.inviteeId!=invitationAccountId||invite.status!="pending"||
                    invite.expiresAt<=now||handledInvitationVersions.Contains(InvitationVersion(invite))) continue;
                count++;
                if(chosen==null||(invite.updatedAt>0?invite.updatedAt:invite.createdAt)<(chosen.updatedAt>0?chosen.updatedAt:chosen.createdAt)) chosen=invite;
            }
            if(chosen==null) {ui.HidePartyInvitationNotification();visibleInvitationVersion=null;return;}
            string key=InvitationVersion(chosen);
            if(visibleInvitationVersion!=key||!ui.PartyInvitationNotificationVisible)
            {
                visibleInvitationVersion=key;
                ui.PartyInvitationNotification(chosen,()=>RespondInvitationNotification(chosen,true),
                    ()=>RespondInvitationNotification(chosen,false),count);
            }
            ui.PartyInvitationNotificationBusy(invitationActionRunning||networkOperation);
            ui.RaisePartyInvitationNotification();
        }

        private async void RespondInvitationNotification(PartyInviteDto invite,bool accept)
        {
            if(invitationActionRunning||networkOperation||business==null||!business.LoggedIn||
                applicationPaused||!applicationFocused||Route==AppRoute.Gameplay) return;
            var client=business;string account=client.Session.account.id;int generation=networkPageGeneration;
            int actionVersion=++invitationActionVersion;
            var lifetime=CancellationTokenSource.CreateLinkedTokenSource(networkLifetime.Token);invitationActionLifetime=lifetime;
            invitationActionRunning=true;ui.PartyInvitationNotificationBusy(true);
            if(accept)networkOperation=true;
            try
            {
                if(accept)
                {
                    var result=await client.AcceptPartyInvite(invite.id,PlayerIdentity.PlayerName,lifetime.Token);
                    if(actionVersion!=invitationActionVersion||!InvitationContextCurrent(client,account)) return;
                    handledInvitationVersions.Add(InvitationVersion(invite));currentParty=result.party;
                    ui.HidePartyInvitationNotification();visibleInvitationVersion=null;
                    if(NetworkCurrent(generation)&&!applicationPaused&&Route!=AppRoute.Gameplay) OpenNetworkParty();
                }
                else
                {
                    await client.RejectPartyInvite(invite.id,lifetime.Token);
                    if(actionVersion!=invitationActionVersion||!InvitationContextCurrent(client,account)) return;
                    handledInvitationVersions.Add(InvitationVersion(invite));visibleInvitationVersion=null;
                    if(!applicationPaused&&Route!=AppRoute.Gameplay) ShowPendingInvitationNotification();
                }
                nextInvitationPoll=0;
            }
            catch(OperationCanceledException) { }
            catch(Exception error)
            {
                if(actionVersion==invitationActionVersion&&InvitationContextCurrent(client,account)&&!applicationPaused&&Route!=AppRoute.Gameplay)
                    ui.PartyInvitationNotificationMessage((accept?"加入队伍失败：":"处理邀请失败：")+error.Message);
                // A timed-out mutation is reconciled before another protected
                // membership mutation, without changing the visible page.
                if(actionVersion==invitationActionVersion&&client==business&&!applicationPaused&&client.NeedsMutationReconciliation)
                    try {await client.Me(lifetime.Token);} catch(Exception) { }
                nextInvitationPoll=0;
            }
            finally
            {
                if(actionVersion==invitationActionVersion)
                {invitationActionRunning=false;invitationActionLifetime=null;if(this!=null)ui.PartyInvitationNotificationBusy(false);}
                if(this!=null&&accept&&NetworkCurrent(generation))networkOperation=false;
                lifetime.Dispose();
            }
        }
    }
}
