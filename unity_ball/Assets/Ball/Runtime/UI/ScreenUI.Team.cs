using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private const int TeamCount = 8;
        private const int TeamSeatCount = 5;

        // Kept for callers that are still waiting for the party API response.
        // No room creation or matchmaking operation is bound on this loading page.
        public void NetworkTeamEntry(AccountDto account,UnityAction create,UnityAction invites,UnityAction back)
        { NetworkParty(null,account==null?null:account.id,null,null,null,back); }

        private RectTransform partyStage;
        private bool partyCandidatesOpen;
        private InputField partyRoundNickname;
        private Image partySelfAvatar;
        private string partyPageId,partyPageSelf;
        private bool partyNicknameRebuilding,partyNicknameCommitting;
        private Action partyDeferredRefresh;
        public bool PartyNicknameEditing {get{return !partyNicknameCommitting&&partyRoundNickname!=null&&partyRoundNickname.gameObject.activeInHierarchy&&partyRoundNickname.interactable&&partyRoundNickname.isFocused;}}
        public string PartyRoundNickname {get{return NormalizePartyNickname(partyRoundNickname!=null&&partyRoundNickname.gameObject.activeInHierarchy?partyRoundNickname.text:PlayerIdentity.PlayerName);}}

        public void NetworkParty(PartyDto party,string selfId,UnityAction invite,UnityAction beginMatch,UnityAction leave,UnityAction back,
            UnityAction invitations=null,string roundNickname=null,Action<string> nicknameChanged=null,Action<PartyMemberDto> kick=null)
        {
            if(party!=null&&party.state=="idle"&&party.id==partyPageId&&selfId==partyPageSelf&&PartyNicknameEditing)
            {
                // Keep the actual focused InputField and keyboard. Apply only
                // the newest roster when editing ends; the callback commits
                // the local name before this deferred refresh reads it.
                partyDeferredRefresh=()=>NetworkParty(party,selfId,invite,beginMatch,leave,back,invitations,PlayerIdentity.PlayerName,nicknameChanged,kick);
                return;
            }
            partyDeferredRefresh=null;partyNicknameRebuilding=true;
            try
            {
                partyPageId=party?.id;partyPageSelf=selfId;
                BuildNetworkParty(party,selfId,invite,beginMatch,leave,back,invitations,roundNickname,nicknameChanged,kick);
            }
            finally {partyNicknameRebuilding=false;}
        }

        private void BuildNetworkParty(PartyDto party,string selfId,UnityAction invite,UnityAction beginMatch,UnityAction leave,UnityAction back,
            UnityAction invitations,string roundNickname,Action<string> nicknameChanged,Action<PartyMemberDto> kick)
        {
            bool reopenCandidates=partyCandidatesOpen&&homeOverlay!=null;
            NetworkPage("团战模式","",back);
            partyStage=networkLayout;
            networkLayout.GetComponent<HomeLayoutFit>().LayoutChanged=FitPartyCandidateBounds;
            networkStatus.rectTransform.anchoredPosition=new Vector2(0,-345); networkStatus.rectTransform.sizeDelta=new Vector2(1100,26); networkStatus.fontSize=16;
            var emblem=networkLayout.Find("NetworkEmblem"); if(emblem!=null) emblem.gameObject.SetActive(false);
            var rule=networkLayout.Find("NetworkHeaderRule"); if(rule!=null) rule.gameObject.SetActive(false);
            var heading=networkLayout.Find("NetworkTitle");
            if(heading!=null) { var rect=(RectTransform)heading; rect.anchoredPosition=new Vector2(-453,289); rect.sizeDelta=new Vector2(240,48); }
            var members=party?.members??new PartyMemberDto[0];
            var self=Array.Find(members,member=>member!=null&&member.accountId==selfId);
            string ownNickname=NormalizePartyNickname(string.IsNullOrWhiteSpace(roundNickname)?
                (string.IsNullOrWhiteSpace(self?.roundNickname)?PlayerIdentity.PlayerName:self.roundNickname):roundNickname);
            var captain=Array.Find(members,member=>member!=null&&member.accountId==party?.leaderId);
            bool loaded=party!=null&&!string.IsNullOrEmpty(party.id),isLeader=loaded&&party.leaderId==selfId;
            bool matching=party!=null&&party.state=="matching",playing=party!=null&&party.state=="playing";
            bool available=loaded&&self!=null&&party.state=="idle";
            bool canInvite=available&&isLeader&&members.Length<TeamSeatCount&&invite!=null;
            string captainName=captain==null?"我的":string.IsNullOrWhiteSpace(captain.username)?captain.nickname:captain.username;
            var summary=Box(networkLayout,"TeamParty",new Vector2(0,215),new Vector2(668,48),new Color(.89f,1f,.81f,.78f));
            SettingsPanel.Round(summary.GetComponent<Image>()); summary.GetComponent<Image>().raycastTarget=false;
            var title=NetworkText(summary,loaded?captainName+"的队伍  ("+members.Length+"/5)":"正在读取队伍…",Vector2.zero,new Vector2(628,42),27);
            title.resizeTextForBestFit=true; title.resizeTextMinSize=18; title.resizeTextMaxSize=27;
            var ordered=new PartyMemberDto[TeamSeatCount]; ordered[2]=self;
            int[] positions={0,1,3,4}; int other=0;
            foreach(var member in members) if(member!=null&&member.accountId!=selfId&&other<positions.Length) ordered[positions[other++]]=member;
            var roster=Box(networkLayout,"TeamRoster",Vector2.zero,new Vector2(1120,310),Color.clear);
            roster.GetComponent<Image>().raycastTarget=false;
            float[] xs={-458,-239,0,239,458};
            partySelfAvatar=null;
            for(int index=0;index<TeamSeatCount;index++)
                PartyCircle(roster,index,ordered[index],party?.leaderId,selfId,xs[index],index==2?258:186,canInvite?invite:null,index==2?ownNickname:null,available&&isLeader?kick:null);
            string username=self==null?"":string.IsNullOrWhiteSpace(self.username)?self.nickname:self.username;
            var info=Box(networkLayout,"PartySelfInfo",new Vector2(0,-152),new Vector2(352,40),new Color(.93f,1f,.84f,.92f));
            SettingsPanel.Round(info.GetComponent<Image>()); info.GetComponent<Image>().raycastTarget=false;
            NetworkText(info,username,Vector2.zero,new Vector2(328,36),23).name="PartySelfUsername";
            var nickname=NetworkField("PartyRoundNickname","本轮昵称（最多14字，可带颜色）",new Vector2(0,-193),new Vector2(352,40),ownNickname,false,PlayerIdentity.MaxStoredNameLength);
            nickname.GetComponent<Image>().color=new Color(.43f,.57f,.44f,.86f);
            nickname.textComponent.color=Color.white;nickname.textComponent.fontSize=22;
            nickname.lineType=InputField.LineType.SingleLine;nickname.interactable=available;
            partyRoundNickname=nickname;
            nickname.onValueChanged.AddListener(value=>SetPartyNameSkin(partySelfAvatar,value));
            nickname.onEndEdit.AddListener(value=>
            {
                if(partyNicknameRebuilding||partyNicknameCommitting||partyRoundNickname!=nickname||!nickname.gameObject.activeInHierarchy)return;
                value=NormalizePartyNickname(value);nickname.SetTextWithoutNotify(value);SetPartyNameSkin(partySelfAvatar,value);
                partyNicknameCommitting=true;
                try
                {
                    nicknameChanged?.Invoke(value);
                    var redraw=partyDeferredRefresh;partyDeferredRefresh=null;redraw?.Invoke();
                }
                finally {partyNicknameCommitting=false;}
            });
            string state=!loaded?"正在读取队伍…":playing?"队友仍在对局中，结束后可继续匹配":matching?"正在团战匹配":
                !available?"等待队友返回后继续匹配":isLeader?"点击 + 邀请队友，整队一起匹配":"等待队长开始匹配";
            NetworkText(networkLayout,state,new Vector2(0,-239),new Vector2(800,30),18,NetworkMuted).name="PartyState";
            var matchButton=NetworkButton(networkLayout,"开始团战匹配",new Vector2(0,-290),new Vector2(352,66),beginMatch,true);
            matchButton.GetComponentInChildren<Text>().text=isLeader||!loaded?"开始比赛":"等待队长";
            matchButton.GetComponentInChildren<Text>().fontSize=30;
            matchButton.GetComponent<Image>().color=new Color(.99f,.88f,.23f);
            matchButton.GetComponentInChildren<Text>().color=new Color(.22f,.30f,.20f);
            matchButton.interactable=available&&isLeader&&beginMatch!=null&&members.Length>0&&members.Length<=TeamSeatCount;
            var leaveButton=NetworkButton(networkLayout,"离开队伍",new Vector2(-495,-291),new Vector2(148,44),leave);
            leaveButton.interactable=available&&leave!=null;
            if(members.Length>TeamSeatCount) NetworkMessage("队伍人数异常，请重新读取队伍。");
            if(reopenCandidates) ReopenPartyCandidates(); else partyCandidatesOpen=false;
        }

        private void PartyCircle(RectTransform parent,int index,PartyMemberDto member,string leaderId,string selfId,float x,float diameter,UnityAction invite,string selfNickname=null,Action<PartyMemberDto> kick=null)
        {
            bool isSelf=index==2,occupied=member!=null;
            var circle=Box(parent,"TeamSeat"+(index+1),new Vector2(x,35),new Vector2(diameter,diameter),
                occupied?new Color(.27f,.39f,.32f):new Color(.27f,.47f,.38f,.85f));
            circle.GetComponent<Image>().sprite=CircleSprite();
            var outline=circle.gameObject.AddComponent<Outline>(); outline.effectDistance=new Vector2(2,-2); outline.effectColor=new Color(.91f,1f,.80f,.45f);
            if(occupied)
            {
                var inner=Box(circle,"PartyAvatarDisc",Vector2.zero,new Vector2(diameter-16,diameter-16),new Color(.83f,.96f,.71f));
                inner.GetComponent<Image>().sprite=CircleSprite(); inner.GetComponent<Image>().raycastTarget=false;
                var avatar=HomeBall(circle,"TeamAvatar",0,0,diameter-35);avatar.raycastTarget=false;
                SetPartyNameSkin(avatar,isSelf?selfNickname:member.roundNickname);
                if(isSelf)partySelfAvatar=avatar;
                if(member.accountId==leaderId)
                {
                    var badge=Box(circle,"PartyCaptain",new Vector2(diameter*.32f,diameter*.33f),new Vector2(62,29),new Color(1f,.85f,.32f));
                    SettingsPanel.Round(badge.GetComponent<Image>()); badge.GetComponent<Image>().raycastTarget=false;
                    NetworkText(badge,"队长",Vector2.zero,new Vector2(58,27),17,new Color(.34f,.37f,.21f));
                }
                if(!isSelf)
                {
                    var name=NetworkText(circle,string.IsNullOrWhiteSpace(member.roundNickname)?(string.IsNullOrWhiteSpace(member.nickname)?member.username:member.nickname):member.roundNickname,
                        new Vector2(0,-diameter*.5f-34),new Vector2(210,38),23);
                    name.resizeTextForBestFit=true; name.resizeTextMinSize=15; name.resizeTextMaxSize=23;
                    if(kick!=null)
                    {
                        var remove=NetworkButton(circle,"×",new Vector2(diameter*.36f,diameter*.36f),new Vector2(40,40),()=>kick(member));
                        remove.name="PartyKick_"+member.accountId;
                        remove.GetComponent<Image>().sprite=CircleSprite();remove.GetComponent<Image>().color=new Color(.77f,.34f,.26f);
                        remove.GetComponentInChildren<Text>().gameObject.SetActive(false);
                        NetworkIcon(remove.transform,"settings_close",Vector2.zero,new Vector2(18,18),Color.white).name="PartyKickIcon";
                    }
                }
            }
            else
            {
                NetworkText(circle,"+",Vector2.zero,new Vector2(diameter-18,diameter-18),80,new Color(.94f,1f,.88f));
                var button=circle.gameObject.AddComponent<Button>(); button.targetGraphic=circle.GetComponent<Image>(); button.interactable=invite!=null;
                if(invite!=null) button.onClick.AddListener(invite);
            }
        }

        private static string NormalizePartyNickname(string value)
        {return PlayerIdentity.NormalizePlayerName(value);}

        private void SetPartyNameSkin(Image avatar,string nickname)
        {
            if(avatar==null)return;Sprite sprite=Art("ball_huihui_1");OfficialSkinCatalog.Skin skin;
            int id=OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(PlayerIdentity.VisibleName(nickname)));
            if(OfficialSkinCatalog.TryGet(id,out skin))
            {
                string key="home_skin_"+skin.id;
                if(!art.TryGetValue(key,out sprite))
                {
                    var texture=OfficialSkinCatalog.Atlas(skin.page);var uv=skin.UV;
                    sprite=Sprite.Create(texture,new Rect(uv.x*texture.width,uv.y*texture.height,uv.width*texture.width,uv.height*texture.height),new Vector2(.5f,.5f),100);
                    art.Add(key,sprite);
                }
            }
            avatar.sprite=sprite;
        }

        public void NetworkPartyInvites(PartyInvitesDto data,string accountId,Action<PartyInviteDto> accept,
            Action<PartyInviteDto> reject,UnityAction refresh,UnityAction back)
        {
            NetworkPage("组队邀请","接受邀请后，加入对方的团战队伍",back);
            NetworkButton(networkLayout,"刷新",new Vector2(478,202),new Vector2(164,46),refresh);
            NetworkColumns("邀请人","队伍","");
            var incoming=Array.FindAll(data?.invites??new PartyInviteDto[0],
                value=>value!=null&&value.status=="pending"&&value.inviteeId==accountId);
            networkList=NetworkScroll(new Vector2(0,-70),new Vector2(1120,392));
            ClearNetworkRows(Mathf.Max(1,incoming.Length));
            if(incoming.Length==0)
            {
                NetworkText(NetworkRow(0),data==null?"正在读取组队邀请…":"暂无待处理的组队邀请",Vector2.zero,new Vector2(900,48),22,NetworkRowInk);
                return;
            }
            for(int index=0;index<incoming.Length;index++)
            {
                var item=incoming[index]; var row=NetworkRow(index);
                var name=NetworkText(row,string.IsNullOrWhiteSpace(item.inviterNickname)?item.inviterUsername:item.inviterNickname,
                    new Vector2(-330,0),new Vector2(410,46),23,NetworkRowInk);
                name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=16; name.resizeTextMaxSize=23;
                NetworkText(row,"团战小队",new Vector2(28,0),new Vector2(230,46),21,NetworkRowMuted);
                NetworkButton(row,"接受",new Vector2(340,0),new Vector2(120,42),()=>accept?.Invoke(item),true).interactable=accept!=null;
                NetworkButton(row,"拒绝",new Vector2(480,0),new Vector2(120,42),()=>reject?.Invoke(item)).interactable=reject!=null;
            }
        }

        private void NetworkTeamRoom(RoomDto room,string accountId,Action<bool,int> ready,UnityAction start,UnityAction invite,UnityAction leave)
        {
            NetworkPage("自建团战房间","8支队伍 · 每队5人",leave);
            var members=room.members??new RoomMemberDto[0];
            var self=Array.Find(members,member=>member!=null&&member.accountId==accountId);
            bool validTeam=self!=null&&self.team>=1&&self.team<=TeamCount;
            int team=validTeam?self.team:1;
            bool waiting=room.state=="waiting";
            bool invalidMembers=Array.Exists(members,member=>member==null||member.team<1||member.team>TeamCount);
            var teammates=Array.FindAll(members,member=>member!=null&&member.team==team);
            Array.Sort(teammates,(a,b)=>a.playerSlot.CompareTo(b.playerSlot));
            bool overcrowded=teammates.Length>TeamSeatCount;
            bool canInvite=waiting&&validTeam&&!overcrowded&&teammates.Length<TeamSeatCount&&invite!=null;
            TeamSummary(string.IsNullOrWhiteSpace(room.name)?"团战房间":room.name,
                "房间玩家 "+members.Length+"/"+(TeamCount*TeamSeatCount)+"  ·  "+room.id);
            var heading=NetworkText(networkLayout,(validTeam?"我的队伍":"队伍成员")+" · 第"+team+"队",
                new Vector2(-320,153),new Vector2(480,32),24);
            heading.name="TeamRosterTitle"; heading.alignment=TextAnchor.MiddleLeft;
            NetworkText(networkLayout,"本队 "+teammates.Length+"/"+TeamSeatCount+" 人 · 切换队伍将取消准备",
                new Vector2(260,153),new Vector2(600,32),18,NetworkMuted)
                .alignment=TextAnchor.MiddleRight;
            var roster=TeamRoster();
            for(int index=0;index<TeamSeatCount;index++)
            {
                if(index<teammates.Length)
                {
                    var member=teammates[index];
                    bool captain=member.accountId==room.hostId,isSelf=member.accountId==accountId;
                    TeamSeat(roster,index,member.nickname,(captain?"队长":"队员")+(isSelf?" · 我":""),member.ready,true,null,null);
                }
                else TeamSeat(roster,index,null,null,null,false,canInvite?"邀请队友":"等待队友",canInvite?invite:null);
            }
            for(int index=0;index<TeamCount;index++)
            {
                int chosen=index+1;
                int count=Array.FindAll(members,member=>member!=null&&member.team==chosen).Length;
                var choice=NetworkButton(networkLayout,chosen+"队  "+count+"/"+TeamSeatCount,
                    new Vector2(-497+index*142,-163),new Vector2(126,46),
                    ready==null?null:(UnityAction)(()=>ready(false,chosen)),chosen==team&&validTeam);
                choice.name="TeamChoice"+chosen;
                choice.GetComponentInChildren<Text>().fontSize=20;
                choice.interactable=waiting&&self!=null&&ready!=null&&(chosen==team||count<TeamSeatCount);
            }
            int readyCount=Array.FindAll(members,member=>member!=null&&member.ready).Length;
            bool isHost=room.hostId==accountId;
            var summary=NetworkText(networkLayout,"已就绪 "+readyCount+"/"+members.Length+"  ·  "+
                (isHost?"全部成员就绪后，可开始游戏":"准备完成后，等待队长开始"),new Vector2(0,-215),new Vector2(1080,32),18,NetworkMuted);
            summary.name="TeamReadySummary";
            float readyX=isHost?-360:-190,inviteX=isHost?360:190;
            var readyButton=NetworkButton(networkLayout,self!=null&&self.ready?"取消准备":"准备",
                new Vector2(readyX,-267),new Vector2(isHost?320:360,62),
                ready==null?null:(UnityAction)(()=>ready(self==null||!self.ready,team)),true);
            readyButton.interactable=waiting&&validTeam&&ready!=null&&!invalidMembers&&!overcrowded;
            if(isHost)
            {
                var startButton=NetworkButton(networkLayout,"开始对局",new Vector2(0,-267),new Vector2(320,62),start,true);
                startButton.GetComponentInChildren<Text>().text="开始游戏";
                startButton.interactable=waiting&&start!=null&&members.Length>0&&!invalidMembers&&!overcrowded&&
                    Array.TrueForAll(members,member=>member!=null&&member.ready);
            }
            var inviteButton=NetworkButton(networkLayout,"邀请好友",new Vector2(inviteX,-267),new Vector2(isHost?320:360,62),invite);
            inviteButton.interactable=canInvite;
            if(invalidMembers||overcrowded) NetworkMessage("队伍人数或分组信息异常，请返回后重新读取。");
            else if(room.state=="starting") NetworkMessage("正在创建对局…");
        }

        private void TeamSummary(string title,string detail)
        {
            var bar=Box(networkLayout,"TeamRoomSummary",new Vector2(0,206),new Vector2(1120,50),new Color(.72f,.85f,.56f,.64f));
            SettingsPanel.Round(bar.GetComponent<Image>()); bar.GetComponent<Image>().raycastTarget=false;
            var name=NetworkText(bar,title,new Vector2(-296,0),new Vector2(486,42),24);
            name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=18; name.resizeTextMaxSize=24;
            var info=NetworkText(bar,detail,new Vector2(254,0),new Vector2(568,42),18,NetworkInk);
            info.alignment=TextAnchor.MiddleRight; info.resizeTextForBestFit=true; info.resizeTextMinSize=14; info.resizeTextMaxSize=18;
        }

        private RectTransform TeamRoster()
        {
            var roster=Box(networkLayout,"TeamRoster",new Vector2(0,10),new Vector2(1120,240),Color.clear);
            roster.GetComponent<Image>().raycastTarget=false;
            return roster;
        }

        private void TeamSeat(RectTransform roster,int index,string nickname,string role,bool? ready,
            bool occupied,string emptyTitle,UnityAction invite,string memberState=null)
        {
            var card=Box(roster,"TeamSeat"+(index+1),new Vector2(-456+index*228,0),new Vector2(208,240),
                occupied?new Color(.93f,1f,.81f,.96f):new Color(.69f,.80f,.55f,.66f));
            SettingsPanel.Round(card.GetComponent<Image>());
            if(!occupied)
            {
                var button=card.gameObject.AddComponent<Button>(); button.targetGraphic=card.GetComponent<Image>();
                var colors=button.colors; colors.highlightedColor=new Color(.94f,1f,.85f);
                colors.pressedColor=new Color(.79f,.91f,.63f); colors.disabledColor=Color.white; button.colors=colors;
                button.interactable=invite!=null; if(invite!=null) button.onClick.AddListener(invite);
                var disc=Box(card,"TeamEmptyDisc",new Vector2(0,29),new Vector2(78,78),new Color(.91f,.99f,.77f,.86f));
                disc.GetComponent<Image>().sprite=CircleSprite(); disc.GetComponent<Image>().raycastTarget=false;
                var plus=NetworkText(disc,"+",Vector2.zero,new Vector2(70,70),54,NetworkMuted);
                plus.raycastTarget=false;
                NetworkText(card,emptyTitle??"等待队友",new Vector2(0,-39),new Vector2(182,36),23);
                NetworkText(card,invite!=null?"点击此席位":"空位",new Vector2(0,-80),new Vector2(180,28),17,NetworkMuted);
                return;
            }
            bool captain=role!=null&&role.StartsWith("队长",StringComparison.Ordinal);
            var badge=Box(card,captain?"TeamCaptainBadge":"TeamMemberBadge",new Vector2(0,94),new Vector2(148,28),
                captain?new Color(.99f,.89f,.48f,.93f):new Color(.74f,.87f,.57f,.9f));
            SettingsPanel.Round(badge.GetComponent<Image>()); badge.GetComponent<Image>().raycastTarget=false;
            NetworkText(badge,role??"队员",Vector2.zero,new Vector2(140,26),17);
            var frame=Box(card,"TeamAvatarFrame",new Vector2(0,30),new Vector2(80,80),new Color(.99f,1f,.89f));
            frame.GetComponent<Image>().sprite=CircleSprite(); frame.GetComponent<Image>().raycastTarget=false;
            HomeBall(card,"TeamAvatar",0,30,70);
            var name=NetworkText(card,string.IsNullOrWhiteSpace(nickname)?"未设置昵称":nickname,new Vector2(0,-37),new Vector2(184,39),24);
            name.name="TeamMemberName"; name.resizeTextForBestFit=true; name.resizeTextMinSize=15; name.resizeTextMaxSize=24;
            var state=Box(card,"TeamMemberState",new Vector2(0,-86),new Vector2(166,32),
                ready==true?new Color(.49f,.75f,.36f):new Color(.81f,.90f,.66f));
            SettingsPanel.Round(state.GetComponent<Image>()); state.GetComponent<Image>().raycastTarget=false;
            NetworkText(state,memberState??(!ready.HasValue?"队伍成员":ready.Value?"已就绪":"等待就绪"),
                Vector2.zero,new Vector2(158,30),18,ready==true?Color.white:NetworkInk);
        }
    }
}
