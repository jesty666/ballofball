using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private RectTransform socialSearchPanel,socialSearchRows;
        private InputField socialSearchField;
        private SocialSearchDto socialSearchData;
        private Action<string> socialSearchAction;
        private Action<int> socialSearchPage;
        private Action<SocialPlayerDto,bool> socialSearchFollow;
        private Action<SocialPlayerDto> socialSearchDetail;
        private Text socialSearchPagination;
        private Button socialSearchPrevious,socialSearchNext;
        private RectTransform partyCandidateRows,partyCandidateDrawer,partyCandidateShade;
        private PartyCandidatesDto partyCandidateData;
        private Action<SocialPlayerDto> partyCandidateInvite;
        private Action<string> partyCandidateFilter;
        private Action<int> partyCandidatePage;
        private string partyCandidateTab="all";
        private readonly Button[] partyCandidateTabs=new Button[3];
        private Text partyCandidatePagination;
        private Button partyCandidatePrevious,partyCandidateNext;
        private float partyCandidateScroll=1;
        private bool partyCandidateFriendsOnly;
        private sealed class InviteCooldownView { public Button Button; public Text Label; public SocialPlayerDto Player; public int Seconds=int.MinValue; }
        private readonly List<InviteCooldownView> partyInviteViews=new List<InviteCooldownView>();

        public void NetworkSocialSearch(string query,Action<string> search,Action<SocialPlayerDto,bool> follow,
            string selfName,Action<int> pageChanged=null,Action<SocialPlayerDto> detail=null)
        {
            socialSearchAction=search; socialSearchFollow=follow; socialSearchPage=pageChanged; socialSearchDetail=detail;
            socialSearchData=null; relationsAddQuery=query??"";
            socialSearchPanel=RelationsModal("找朋友",594);
            socialSearchPanel.sizeDelta=new Vector2(960,594); socialSearchPanel.name="SocialSearchDialog";
            var close=socialSearchPanel.Find("RelationsModalClose") as RectTransform;
            if(close!=null) close.anchoredPosition=new Vector2(441,262);
            relationsModalStatus.rectTransform.sizeDelta=new Vector2(890,32);
            socialSearchField=NetworkField(socialSearchPanel,"SocialSearchQuery","输入用户名查找朋友",new Vector2(-71,187),new Vector2(700,56),relationsAddQuery,false,64);
            socialSearchField.textComponent.rectTransform.sizeDelta=new Vector2(620,50); socialSearchField.textComponent.rectTransform.anchoredPosition=new Vector2(-24,0);
            ((Text)socialSearchField.placeholder).rectTransform.sizeDelta=new Vector2(620,50); ((Text)socialSearchField.placeholder).rectTransform.anchoredPosition=new Vector2(-24,0);
            socialSearchField.onValueChanged.AddListener(value=>relationsAddQuery=value);
            socialSearchField.onEndEdit.AddListener(value=> { if(Input.GetKeyDown(KeyCode.Return)) SubmitSocialSearch(); });
            var clear=NetworkButton(socialSearchPanel,"×",new Vector2(253,187),new Vector2(40,42),()=>socialSearchField.text="");
            clear.name="SocialSearchClear"; clear.GetComponent<Image>().color=Color.clear; clear.GetComponentInChildren<Text>().color=Color.white;
            var submit=NetworkButton(socialSearchPanel,"查找",new Vector2(365,187),new Vector2(126,56),SubmitSocialSearch,true);
            submit.name="SocialSearchSubmit";
            var scope=NetworkText(socialSearchPanel,string.IsNullOrWhiteSpace(selfName)?"搜索用户名后，可直接关注对方":"我的账号："+selfName,
                new Vector2(0,133),new Vector2(854,31),18,RelationsMuted); scope.alignment=TextAnchor.MiddleLeft;
            socialSearchRows=CommunityScroll(socialSearchPanel,"SocialSearchResults",new Vector2(0,-44),new Vector2(856,308));
            socialSearchPrevious=NetworkButton(socialSearchPanel,"上一页",new Vector2(-193,-233),new Vector2(128,40),()=>SocialSearchChangePage(-1));
            socialSearchPagination=NetworkText(socialSearchPanel,"",new Vector2(0,-233),new Vector2(180,36),20);
            socialSearchNext=NetworkButton(socialSearchPanel,"下一页",new Vector2(193,-233),new Vector2(128,40),()=>SocialSearchChangePage(1));
            DrawSocialSearchRows();
        }

        private void SubmitSocialSearch()
        {
            string query=(socialSearchField?.text??"").Trim();
            if(query.Length==0) { NetworkMessage("请输入要查找的用户名"); return; }
            socialSearchData=null; DrawSocialSearchRows(); NetworkMessage("正在查找…"); socialSearchAction?.Invoke(query);
        }

        public void UpdateNetworkSocialSearch(SocialSearchDto data,Action<int> pageChanged=null)
        {
            if(pageChanged!=null) socialSearchPage=pageChanged;
            if(socialSearchPanel==null||!socialSearchPanel.gameObject.activeInHierarchy) return;
            socialSearchData=data; NetworkMessage(""); DrawSocialSearchRows();
        }

        private void SocialSearchChangePage(int direction)
        {
            if(socialSearchData==null||socialSearchPage==null) return;
            int limit=socialSearchData.limit>0?socialSearchData.limit:7;
            socialSearchPage(Mathf.Max(0,socialSearchData.offset+direction*limit));
        }

        private void DrawSocialSearchRows()
        {
            if(socialSearchRows==null) return;
            CommunityClear(socialSearchRows);
            var players=socialSearchData?.players??new SocialPlayerDto[0];
            socialSearchRows.sizeDelta=new Vector2(0,Mathf.Max(308,players.Length*102));
            for(int i=0;i<players.Length;i++)
            {
                var player=players[i]; if(player==null) continue;
                var card=Box(socialSearchRows,"SocialSearchPlayer"+i,Vector2.zero,new Vector2(846,94),new Color(.95f,1f,.83f));
                Anchor(card,new Vector2(.5f,1),new Vector2(0,-48-i*102)); SettingsPanel.Round(card.GetComponent<Image>());
                var identity=Box(card,"SearchProfile",new Vector2(-82,0),new Vector2(624,90),Color.clear);
                var detail=identity.gameObject.AddComponent<Button>(); detail.targetGraphic=identity.GetComponent<Image>();
                detail.interactable=socialSearchDetail!=null; if(socialSearchDetail!=null) detail.onClick.AddListener(()=>socialSearchDetail(player));
                var avatar=HomeBall(identity,"SearchAvatar",-262,0,70);avatar.raycastTarget=false;SetAccountAvatar(avatar,player.avatarSkinId);
                var name=NetworkText(identity,player.nickname??player.username,new Vector2(3,20),new Vector2(448,34),27);
                name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=18; name.resizeTextMaxSize=27;
                var rankLine=NetworkText(identity,"@"+player.username+"  ·  "+(string.IsNullOrWhiteSpace(player.rankLabel)?"—":player.rankLabel),
                    new Vector2(3,-18),new Vector2(448,30),19,RelationsMuted);rankLine.alignment=TextAnchor.MiddleLeft;
                RankBadge.AttachComposite(rankLine,player.rankLabel,"@"+player.username+"  ·  ");
                var follow=NetworkButton(card,SocialFollowLabel(player),new Vector2(316,0),new Vector2(148,50),()=>socialSearchFollow?.Invoke(player,!player.isFollowing),!player.isFollowing);
                follow.name="SearchFollow"; follow.interactable=socialSearchFollow!=null;
            }
            if(players.Length==0) {
                var text=NetworkText(socialSearchRows,socialSearchData==null?"输入用户名，找到想一起玩的朋友":"没有找到匹配的用户",
                    Vector2.zero,new Vector2(760,70),25,RelationsMuted); Anchor(text.rectTransform,new Vector2(.5f,1),new Vector2(0,-141));
            }
            int limit=socialSearchData!=null&&socialSearchData.limit>0?socialSearchData.limit:7;
            int offset=socialSearchData?.offset??0,total=socialSearchData?.total??0;
            socialSearchPagination.text=socialSearchData==null?"":(offset/limit+1)+"/"+Mathf.Max(1,(total+limit-1)/limit);
            socialSearchPrevious.interactable=socialSearchData!=null&&socialSearchPage!=null&&offset>0;
            socialSearchNext.interactable=socialSearchData!=null&&socialSearchPage!=null&&offset+limit<total;
        }

        public void NetworkPartyCandidates(PartyCandidatesDto data,Action<SocialPlayerDto> invite,
            Action<string> filter=null,Action<int> pageChanged=null,string initialFilter="all",bool friendsOnly=false)
        {
            partyCandidateFriendsOnly=friendsOnly;
            bool newDrawer=!partyCandidatesOpen||homeOverlay==null;
            partyCandidateData=data; partyCandidateInvite=invite; partyCandidateFilter=filter; partyCandidatePage=pageChanged;
            if(newDrawer) { partyCandidateTab=initialFilter=="friends"||initialFilter=="recent"?initialFilter:"all"; partyCandidateScroll=1; }
            partyCandidatesOpen=true; BuildPartyCandidates();
        }

        public void UpdateNetworkPartyCandidates(PartyCandidatesDto data)
        {
            partyCandidateData=data;
            if(partyCandidatesOpen&&homeOverlay!=null) DrawPartyCandidateRows();
        }

        public void CloseNetworkPartyCandidates()
        {
            partyCandidatesOpen=false; partyCandidateDrawer=null; partyCandidateRows=null; CloseHomeModal();
        }

        private void ReopenPartyCandidates()
        { partyCandidatesOpen=true; BuildPartyCandidates(); }

        private void BuildPartyCandidates()
        {
            if(partyStage==null||!partyStage.gameObject.activeInHierarchy) partyStage=networkLayout;
            if(partyStage==null||!partyStage.gameObject.activeInHierarchy) { partyCandidatesOpen=false; return; }
            var fit=partyStage.GetComponent<HomeLayoutFit>(); if(fit!=null) fit.LayoutChanged=FitPartyCandidateBounds;
            if(partyCandidateRows!=null) { var current=partyCandidateRows.GetComponentInParent<ScrollRect>(); if(current!=null) partyCandidateScroll=current.verticalNormalizedPosition; }
            CloseHomeModal();
            var shade=Box(partyStage,"PartyInviteOverlay",Vector2.zero,new Vector2(1280,720),new Color(.10f,.25f,.17f,.50f)); homeOverlay=shade.gameObject; partyCandidateShade=shade;
            var dismiss=shade.gameObject.AddComponent<Button>(); dismiss.targetGraphic=shade.GetComponent<Image>(); dismiss.onClick.AddListener(CloseNetworkPartyCandidates);
            partyCandidateDrawer=Box(shade,"PartyInviteDrawer",new Vector2(386,0),new Vector2(508,720),new Color(.91f,1f,.84f,.99f));
            var blocker=partyCandidateDrawer.gameObject.AddComponent<Button>(); blocker.targetGraphic=partyCandidateDrawer.GetComponent<Image>(); blocker.transition=Selectable.Transition.None;
            FitPartyCandidateBounds();
            string[] labels={"全部","好友","近期"},filters={"all","friends","recent"};
            for(int index=0;index<3;index++) {
                string chosen=filters[index];
                partyCandidateTabs[index]=NetworkButton(partyCandidateDrawer,labels[index],new Vector2(-164+index*138,301),new Vector2(124,54),()=> {
                    if(partyCandidateTab==chosen) return;
                    partyCandidateTab=chosen; partyCandidateScroll=1; partyCandidateData=null; DrawPartyCandidateRows(); partyCandidateFilter?.Invoke(chosen);
                },partyCandidateTab==chosen);
                partyCandidateTabs[index].name="PartyCandidates"+labels[index];
                if(partyCandidateFriendsOnly) {
                    partyCandidateTabs[index].gameObject.SetActive(index==1);
                    if(index==1) partyCandidateTabs[index].GetComponent<RectTransform>().anchoredPosition=new Vector2(-20,301);
                }
            }
            var close=NetworkButton(partyCandidateDrawer,"×",new Vector2(222,301),new Vector2(44,54),CloseNetworkPartyCandidates);
            close.name="PartyCandidatesClose"; close.GetComponent<Image>().color=Color.clear;
            partyCandidateRows=CommunityScroll(partyCandidateDrawer,"PartyCandidateRows",new Vector2(0,-7),new Vector2(478,538));
            partyCandidatePrevious=NetworkButton(partyCandidateDrawer,"上一页",new Vector2(-151,-307),new Vector2(126,44),()=>PartyCandidateChangePage(-1));
            partyCandidatePagination=NetworkText(partyCandidateDrawer,"",new Vector2(0,-307),new Vector2(150,40),20);
            partyCandidateNext=NetworkButton(partyCandidateDrawer,"下一页",new Vector2(151,-307),new Vector2(126,44),()=>PartyCandidateChangePage(1));
            relationsModalStatus=NetworkText(partyCandidateDrawer,"",new Vector2(0,-349),new Vector2(470,26),16,NetworkRed);
            relationsModalStatus.name="PartyCandidateStatus";
            DrawPartyCandidateRows();
        }

        private void FitPartyCandidateBounds()
        {
            if(partyStage==null||partyCandidateDrawer==null||partyCandidateShade==null) return;
            var parent=partyStage.parent as RectTransform; float scale=partyStage.localScale.x;
            if(parent==null||scale<=0) return;
            float width=Mathf.Max(1280,parent.rect.width/scale);
            partyCandidateShade.sizeDelta=new Vector2(width,Mathf.Max(720,parent.rect.height/scale));
            partyCandidateDrawer.anchoredPosition=new Vector2(width*.5f-254,0);
        }

        private void PartyCandidateChangePage(int direction)
        {
            if(partyCandidateData==null||partyCandidatePage==null) return;
            int limit=partyCandidateData.limit>0?partyCandidateData.limit:7; partyCandidateScroll=1;
            partyCandidatePage(Mathf.Max(0,partyCandidateData.offset+direction*limit));
        }

        private void DrawPartyCandidateRows()
        {
            if(partyCandidateRows==null) return;
            var scroll=partyCandidateRows.GetComponentInParent<ScrollRect>();
            if(scroll!=null&&partyCandidateRows.childCount>0) partyCandidateScroll=scroll.verticalNormalizedPosition;
            CommunityClear(partyCandidateRows);
            partyInviteViews.Clear();
            var players=partyCandidateData?.players??new SocialPlayerDto[0];
            partyCandidateRows.sizeDelta=new Vector2(0,Mathf.Max(538,players.Length*102));
            string[] filters={"all","friends","recent"};
            for(int i=0;i<3;i++) if(partyCandidateTabs[i]!=null) {
                partyCandidateTabs[i].GetComponent<Image>().color=partyCandidateTab==filters[i]?new Color(.24f,.89f,.48f):NetworkPale;
                partyCandidateTabs[i].GetComponentInChildren<Text>().color=NetworkInk;
            }
            for(int i=0;i<players.Length;i++)
            {
                var player=players[i]; if(player==null) continue;
                var row=Box(partyCandidateRows,"PartyCandidate"+i,Vector2.zero,new Vector2(472,96),new Color(.98f,1f,.91f));
                Anchor(row,new Vector2(.5f,1),new Vector2(0,-49-i*102)); SettingsPanel.Round(row.GetComponent<Image>());
                var avatar=HomeBall(row,"CandidateAvatar",-190,0,62);avatar.raycastTarget=false;SetAccountAvatar(avatar,player.avatarSkinId);
                var name=NetworkText(row,player.nickname??player.username,new Vector2(-18,24),new Vector2(254,30),23);
                name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=16; name.resizeTextMaxSize=23;
                string rank=string.IsNullOrWhiteSpace(player.rankLabel)?"—":player.rankLabel;
                var rankLine=NetworkText(row,rank+"  ·  "+RelationsState(player.status),new Vector2(-18,-5),new Vector2(254,28),17,RelationsMuted);rankLine.alignment=TextAnchor.MiddleLeft;
                RankBadge.AttachComposite(rankLine,player.rankLabel,"","  ·  "+RelationsState(player.status));
                string source=player.isFriend?"互关好友":player.isRecent?"最近对局":"关注的玩家";
                NetworkText(row,source,new Vector2(-18,-31),new Vector2(254,24),16,RelationsMuted).alignment=TextAnchor.MiddleLeft;
                var invite=NetworkButton(row,"邀请",new Vector2(172,0),new Vector2(110,46),()=>partyCandidateInvite?.Invoke(player),player.canInvite&&!player.invited);
                invite.name="InvitePartyCandidate"; invite.GetComponentInChildren<Text>().fontSize=19;
                partyInviteViews.Add(new InviteCooldownView {Button=invite,Label=invite.GetComponentInChildren<Text>(),Player=player});
            }
            if(players.Length==0) {
                var empty=NetworkText(partyCandidateRows,partyCandidateData==null?"正在读取可邀请的玩家…":partyCandidateTab=="recent"?"暂无最近对局的玩家":partyCandidateTab=="friends"?"暂无可邀请的互关好友":"暂无可邀请的玩家",
                    Vector2.zero,new Vector2(430,100),23,RelationsMuted); Anchor(empty.rectTransform,new Vector2(.5f,1),new Vector2(0,-225));
            }
            int limit=partyCandidateData!=null&&partyCandidateData.limit>0?partyCandidateData.limit:7;
            int offset=partyCandidateData?.offset??0,total=partyCandidateData?.total??0;
            partyCandidatePagination.text=partyCandidateData==null?"…":(offset/limit+1)+"/"+Mathf.Max(1,(total+limit-1)/limit);
            partyCandidatePrevious.interactable=partyCandidateData!=null&&partyCandidatePage!=null&&offset>0;
            partyCandidateNext.interactable=partyCandidateData!=null&&partyCandidatePage!=null&&offset+limit<total;
            if(scroll!=null) { Canvas.ForceUpdateCanvases(); scroll.verticalNormalizedPosition=partyCandidateScroll; }
            TickNetworkPartyCandidateCooldowns(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        public void TickNetworkPartyCandidateCooldowns(long nowUnixMillis)
        {
            if(!partyCandidatesOpen||homeOverlay==null) return;
            foreach(var view in partyInviteViews)
            {
                if(view.Button==null) continue;
                int seconds=(int)Math.Max(0,Math.Min(3600,Math.Ceiling((view.Player.inviteRetryAt-nowUnixMillis)/1000.0)));
                view.Player.invited=seconds>0;
                bool offline=string.IsNullOrEmpty(view.Player.status)||view.Player.status=="offline";
                view.Button.interactable=!offline&&seconds==0&&view.Player.canInvite&&partyCandidateInvite!=null;
                int displayState=offline?-1:!view.Player.canInvite?-2:seconds;
                if(view.Seconds==displayState) continue;view.Seconds=displayState;
                view.Label.text=offline?"离线":!view.Player.canInvite?"暂不可邀":seconds>0?seconds+"秒后重邀":"邀请";
            }
        }

        private RectTransform CommunityScroll(Transform parent,string name,Vector2 position,Vector2 dimensions)
        {
            var viewport=Box(parent,name,position,dimensions,Color.clear); viewport.gameObject.AddComponent<RectMask2D>();
            var scroll=viewport.gameObject.AddComponent<ScrollRect>(); scroll.horizontal=false; scroll.movementType=ScrollRect.MovementType.Clamped; scroll.viewport=viewport;
            var content=new GameObject("Rows",typeof(RectTransform)).GetComponent<RectTransform>(); content.SetParent(viewport,false);
            content.anchorMin=new Vector2(0,1); content.anchorMax=new Vector2(1,1); content.pivot=new Vector2(.5f,1); content.sizeDelta=new Vector2(0,dimensions.y);
            scroll.content=content; return content;
        }
        private static void CommunityClear(RectTransform content)
        {
            for(int i=content.childCount-1;i>=0;i--) { var child=content.GetChild(i).gameObject; child.SetActive(false); UnityEngine.Object.Destroy(child); }
        }
        private static string SocialFollowLabel(SocialPlayerDto player)
        { return player.mutual?"已互关":player.isFollowing?"已关注":player.followsYou?"回关":"关注"; }
    }
}
