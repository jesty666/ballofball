using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private RectTransform partyInvitationCard;
        private Button partyInvitationAccept,partyInvitationReject;
        private Text partyInvitationMessage;
        public bool PartyInvitationNotificationVisible {get{return partyInvitationCard!=null&&partyInvitationCard.gameObject.activeInHierarchy;}}

        public void PartyInvitationNotification(PartyInviteDto invite,UnityAction accept,UnityAction reject,int pending=1)
        {
            HidePartyInvitationNotification();
            // No fullscreen image or modal shade: only this small card takes
            // pointer input, so the underlying page remains interactive.
            var card=Box(safeArea,"PartyInvitationNotification",Vector2.zero,new Vector2(500,214),new Color(.96f,1f,.91f,.99f));
            // Anchor to the safe area, not the centred page's reference width,
            // so wide screens keep the same bottom/right inset.
            partyInvitationCard=card;card.pivot=new Vector2(1,0);Anchor(card,new Vector2(1,0),new Vector2(-20,20));
            SettingsPanel.Round(card.GetComponent<Image>());
            var shadow=card.gameObject.AddComponent<Shadow>();shadow.effectColor=new Color(.13f,.29f,.18f,.22f);shadow.effectDistance=new Vector2(0,-5);
            var header=Box(card,"InvitationModeBar",new Vector2(48,82),new Vector2(404,50),new Color(.24f,.48f,.93f));
            SettingsPanel.Round(header.GetComponent<Image>());header.GetComponent<Image>().raycastTarget=false;
            var mode=NetworkText(header,"团战模式",new Vector2(43,0),new Vector2(274,44),29,Color.white);mode.fontStyle=FontStyle.Bold;
            var frame=Box(card,"InvitationAvatarFrame",new Vector2(-182,19),new Vector2(128,128),Color.white);
            frame.GetComponent<Image>().sprite=CircleSprite();frame.GetComponent<Image>().raycastTarget=false;
            HomeBall(frame,"InvitationAvatar",0,0,110).raycastTarget=false;
            string username=string.IsNullOrWhiteSpace(invite.inviterUsername)?invite.inviterNickname:invite.inviterUsername;
            var name=NetworkText(card,username??"玩家",new Vector2(54,38),new Vector2(326,34),25,new Color(.68f,.30f,.25f));
            name.name="InvitationInviterName";name.alignment=TextAnchor.MiddleLeft;name.resizeTextForBestFit=true;name.resizeTextMinSize=16;name.resizeTextMaxSize=25;
            var rank=NetworkText(card,string.IsNullOrWhiteSpace(invite.inviterRankLabel)?"段位暂无":invite.inviterRankLabel,
                new Vector2(54,6),new Vector2(326,28),19,NetworkInk);rank.name="InvitationInviterRank";rank.alignment=TextAnchor.MiddleLeft;
            RankBadge.Attach(rank);
            partyInvitationMessage=NetworkText(card,"邀请你加入队伍"+(pending>1?"  ·  另有 "+(pending-1)+" 条":""),
                new Vector2(54,-27),new Vector2(326,34),21,NetworkInk);
            partyInvitationMessage.name="InvitationMessage";partyInvitationMessage.alignment=TextAnchor.MiddleLeft;
            partyInvitationMessage.resizeTextForBestFit=true;partyInvitationMessage.resizeTextMinSize=14;partyInvitationMessage.resizeTextMaxSize=21;
            partyInvitationAccept=NetworkButton(card,"✓ 接受",new Vector2(31,-77),new Vector2(137,45),accept,true);
            partyInvitationAccept.name="AcceptPartyInvitationNotification";partyInvitationAccept.GetComponent<Image>().color=new Color(1f,.88f,.24f);
            partyInvitationAccept.GetComponentInChildren<Text>().color=NetworkInk;
            partyInvitationReject=NetworkButton(card,"× 拒绝",new Vector2(181,-77),new Vector2(125,45),reject,true);
            partyInvitationReject.name="RejectPartyInvitationNotification";partyInvitationReject.GetComponent<Image>().color=new Color(.18f,.88f,.55f);
            partyInvitationReject.GetComponentInChildren<Text>().color=NetworkInk;
        }
        public void PartyInvitationNotificationBusy(bool busy)
        {if(partyInvitationAccept!=null)partyInvitationAccept.interactable=!busy;if(partyInvitationReject!=null)partyInvitationReject.interactable=!busy;}
        public void PartyInvitationNotificationMessage(string text)
        {if(partyInvitationMessage!=null)partyInvitationMessage.text=text;}
        public void RaisePartyInvitationNotification()
        {if(partyInvitationCard!=null)partyInvitationCard.SetAsLastSibling();}
        public void HidePartyInvitationNotification()
        {
            if(partyInvitationCard!=null) {partyInvitationCard.gameObject.SetActive(false);UnityEngine.Object.Destroy(partyInvitationCard.gameObject);}
            partyInvitationCard=null;partyInvitationAccept=partyInvitationReject=null;partyInvitationMessage=null;
        }
    }
}
