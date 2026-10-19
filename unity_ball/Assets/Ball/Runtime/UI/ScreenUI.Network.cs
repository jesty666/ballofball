using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private Text networkStatus;
        private RectTransform networkList;
        private Text networkHudStatus;
        public enum NetworkHudSource { Notice, Presence, Synchronization, Recovery }
        private readonly Dictionary<NetworkHudSource,string> networkHudMessages=new Dictionary<NetworkHudSource,string>();
        private NetworkHudSource networkHudSource;
        private float networkHudRemaining;
        private bool networkHudPersistent;
        private Text networkHudLatency;
        private WifiSignalGraphic networkWifi;
        private UnityAction networkAuthBack;
        private readonly Dictionary<Button,bool> networkButtonStates=new Dictionary<Button,bool>();
        private RectTransform networkLayout;
        private readonly List<RectTransform> networkRows=new List<RectTransform>();
        private static readonly Color NetworkInk = new Color(.37f,.48f,.29f);
        private static readonly Color NetworkMuted = new Color(.50f,.62f,.39f);
        private static readonly Color NetworkGreen = new Color(.49f,.79f,.42f);
        private static readonly Color NetworkPale = new Color(.94f,1f,.82f,.78f);
        private static readonly Color NetworkRowInk = new Color(.96f,1f,.86f);
        private static readonly Color NetworkRowMuted = new Color(.82f,.91f,.71f);
        private static readonly Color NetworkRed = new Color(.65f,.36f,.23f);

        private void NetworkPage(string title, string subtitle, UnityAction back)
        {
            networkButtonStates.Clear(); networkList=null; networkHudStatus=null;
            networkRows.Clear(); Clear();
            var backdrop=Box(root.transform,"NetworkBackdrop",Vector2.zero,Vector2.zero,Color.white);
            backdrop.anchorMin=Vector2.zero; backdrop.anchorMax=Vector2.one;
            backdrop.offsetMin=backdrop.offsetMax=Vector2.zero;
            backdrop.GetComponent<Image>().sprite=RelationsBackground(); backdrop.GetComponent<Image>().raycastTarget=false;
            backdrop.SetAsFirstSibling(); homeBackdrop=backdrop.gameObject;
            page.GetComponent<Image>().sprite=RelationsBackground(); page.GetComponent<Image>().color=Color.white;
            networkLayout=new GameObject("NetworkLayout",typeof(RectTransform),typeof(HomeLayoutFit)).GetComponent<RectTransform>();
            networkLayout.SetParent(page,false); networkLayout.sizeDelta=new Vector2(1280,720);
            networkLayout.GetComponent<HomeLayoutFit>().ReferenceSize=new Vector2(1280,720);
            networkLayout.GetComponent<HomeLayoutFit>().Fit();
            var emblem=Box(networkLayout,"NetworkEmblem",new Vector2(-530,289),new Vector2(58,58),new Color(.53f,.76f,.42f,.48f));
            emblem.GetComponent<Image>().sprite=CircleSprite(); emblem.GetComponent<Image>().raycastTarget=false;
            NetworkIcon(emblem,"Home/classic_team",Vector2.zero,new Vector2(37,37),NetworkInk);
            var heading=NetworkText(networkLayout,title,new Vector2(-264,289),new Vector2(450,48),31);
            heading.gameObject.name="NetworkTitle"; heading.alignment=TextAnchor.MiddleLeft;
            heading.resizeTextForBestFit=true; heading.resizeTextMinSize=22; heading.resizeTextMaxSize=31;
            var detail=NetworkText(networkLayout,subtitle,new Vector2(260,289),new Vector2(440,44),20,NetworkMuted);
            detail.alignment=TextAnchor.MiddleRight; detail.resizeTextForBestFit=true; detail.resizeTextMinSize=16; detail.resizeTextMaxSize=20;
            Box(networkLayout,"NetworkHeaderRule",new Vector2(0,246),new Vector2(1120,2),new Color(.52f,.68f,.39f,.28f)).GetComponent<Image>().raycastTarget=false;
            Button close=NetworkButton(networkLayout,"返回",new Vector2(536,289),new Vector2(50,50),back);
            close.GetComponent<Image>().color=Color.clear; close.GetComponentInChildren<Text>().gameObject.SetActive(false);
            NetworkIcon(close.transform,"settings_close",Vector2.zero,new Vector2(29,29),NetworkInk);
            networkStatus=NetworkText(networkLayout,"",new Vector2(0,-318),new Vector2(1100,34),18,NetworkRed);
            networkStatus.gameObject.name="NetworkStatus";
        }
        private Text NetworkText(Transform parent,string value,Vector2 position,Vector2 size,int fontSize=22,Color? color=null)
        { return Label(parent,value,position,size,fontSize,color??NetworkInk); }
        private Button NetworkButton(Transform parent,string value,Vector2 position,Vector2 size,UnityAction action,bool primary=false)
        {
            var button=Button(parent,value,position,size,action,primary);
            button.GetComponent<Image>().color=primary?NetworkGreen:NetworkPale;
            var text=button.GetComponentInChildren<Text>(); text.color=primary?Color.white:NetworkInk; text.fontSize=23;
            var colors=button.colors; colors.normalColor=Color.white; colors.highlightedColor=new Color(.95f,1f,.88f);
            colors.pressedColor=new Color(.78f,.91f,.65f); colors.disabledColor=new Color(1,1,1,.45f); button.colors=colors;
            return button;
        }
        private Image NetworkIcon(Transform parent,string resource,Vector2 position,Vector2 size,Color color)
        {
            var rect=Box(parent,"NetworkIcon",position,size,color);
            var image=rect.GetComponent<Image>(); image.sprite=Art(resource); image.preserveAspect=true; image.raycastTarget=false; return image;
        }
        private void NetworkColumns(string first,string second,string third,float y=143)
        {
            var bar=Box(networkLayout,"NetworkColumns",new Vector2(0,y),new Vector2(1120,34),new Color(.73f,.88f,.56f,.64f));
            bar.GetComponent<Image>().raycastTarget=false;
            NetworkText(bar,first,new Vector2(-330,0),new Vector2(410,32),20);
            NetworkText(bar,second,new Vector2(28,0),new Vector2(230,32),20);
            NetworkText(bar,third,new Vector2(292,0),new Vector2(220,32),20);
        }
        private InputField NetworkField(string name,string placeholder,Vector2 position,Vector2 size,string value="",bool password=false,int limit=128)
        { return NetworkField(networkLayout,name,placeholder,position,size,value,password,limit); }
        private InputField NetworkField(Transform parent,string name,string placeholder,Vector2 position,Vector2 size,string value="",bool password=false,int limit=128)
        {
            var rect=Box(parent,name,position,size,new Color(.55f,.66f,.42f,.82f)); SettingsPanel.Round(rect.GetComponent<Image>());
            var field=rect.gameObject.AddComponent<InputField>(); field.targetGraphic=rect.GetComponent<Image>();
            var text=Label(rect,"",Vector2.zero,size-new Vector2(32,6),23,NetworkRowInk); text.alignment=TextAnchor.MiddleLeft;
            var hint=Label(rect,placeholder,Vector2.zero,size-new Vector2(32,6),21,new Color(.89f,.97f,.78f)); hint.alignment=TextAnchor.MiddleLeft;
            field.textComponent=text; field.placeholder=hint; field.characterLimit=limit;
            field.contentType=password?InputField.ContentType.Password:InputField.ContentType.Standard;
            field.text=value; return field;
        }
        public void NetworkAuth(string endpoint,bool register,Action<bool> switchMode,
            Action<string,string,string,string> submit,UnityAction back)
        {
            networkButtonStates.Clear(); networkList=null; networkHudStatus=null;
            if(page==null) Clear();
            CloseHomeModal();
            // Keep the home visible behind the same soft green used by relations.
            var authLayer=Box(page,"AuthLayer",Vector2.zero,Vector2.zero,new Color(.25f,.38f,.18f,.22f));
            authLayer.anchorMin=Vector2.zero; authLayer.anchorMax=Vector2.one; authLayer.offsetMin=authLayer.offsetMax=Vector2.zero;
            homeOverlay=authLayer.gameObject; networkAuthBack=back;
            var card=Box(authLayer,"AuthCard",Vector2.zero,new Vector2(700,600),new Color(.88f,.98f,.76f,.99f));
            SettingsPanel.Round(card.GetComponent<Image>());
            NetworkText(card,register?"注册账号":"登录账号",new Vector2(0,242),new Vector2(560,48),32);
            NetworkText(card,"和朋友一起，开始一局",new Vector2(0,197),new Vector2(560,32),19,NetworkMuted);
            var close=NetworkButton(card,"×",new Vector2(311,261),new Vector2(42,42),()=>CloseTopModal());
            close.name="AuthClose"; close.GetComponent<Image>().color=Color.clear;
            close.GetComponentInChildren<Text>().gameObject.SetActive(false);
            NetworkIcon(close.transform,"settings_close",Vector2.zero,new Vector2(24,24),NetworkInk);
            NetworkText(card,"账号",new Vector2(-259,155),new Vector2(70,28),18).alignment=TextAnchor.MiddleLeft;
            string savedUsername;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            savedUsername = NormalGameplaySmoke.Requested ? "" : PlayerPrefs.GetString("network.username","");
#else
            savedUsername = PlayerPrefs.GetString("network.username","");
#endif
            var username=NetworkField(card,"Username","请输入账号",new Vector2(0,110),new Vector2(588,58),savedUsername,false,32);
            NetworkText(card,"密码",new Vector2(-259,58),new Vector2(70,28),18).alignment=TextAnchor.MiddleLeft;
            var password=NetworkField(card,"Password","请输入密码",new Vector2(0,13),new Vector2(588,58),"",true);
            NetworkText(card,"服务器地址",new Vector2(-214,-38),new Vector2(160,27),17,NetworkMuted).alignment=TextAnchor.MiddleLeft;
            InputField server=NetworkField(card,"ServerEndpoint","服务器地址",new Vector2(0,-78),new Vector2(588,44),endpoint,false,256);
            server.GetComponent<Image>().color=new Color(.73f,.84f,.58f,.75f);
            server.textComponent.fontSize=18; server.textComponent.color=NetworkInk;
            ((Text)server.placeholder).color=NetworkMuted;
            NetworkButton(card,register?"注册并登录":"登录游戏",new Vector2(0,-151),new Vector2(588,60),
                ()=>submit(server.text,username.text,"",password.text),true);
            NetworkButton(card,register?"已有账号，返回登录":"注册账号",new Vector2(-155,-222),new Vector2(278,44),()=>switchMode(!register));
            NetworkButton(card,"忘记密码",new Vector2(155,-222),new Vector2(278,44),()=>NetworkMessage("请联系服务器管理员重置密码"));
            networkStatus=NetworkText(card,"",new Vector2(0,-273),new Vector2(620,32),17,NetworkRed);
        }
        public void NetworkBusy(bool busy,string message="")
        {
            NetworkMessage(message);
            if(page==null) return;
            if(busy)
            {
                foreach(var button in page.GetComponentsInChildren<Button>())
                { if(!networkButtonStates.ContainsKey(button)) networkButtonStates.Add(button,button.interactable); button.interactable=false; }
            }
            else
            {
                foreach(var entry in networkButtonStates) if(entry.Key!=null) entry.Key.interactable=entry.Value;
                networkButtonStates.Clear();
            }
        }
        public void NetworkMessage(string message)
        {
            if(networkStatus!=null) networkStatus.text=message;
            if(relationsModalStatus!=null&&relationsModalStatus.gameObject.activeInHierarchy) relationsModalStatus.text=message;
        }

        public void NetworkLobby(AccountDto account,bool onlineTab,Action<bool> tab,
            UnityAction create,UnityAction refresh,UnityAction logout,UnityAction back)
        {
            NetworkPage("联机大厅",account.nickname,back);
            NetworkButton(networkLayout,"房间",new Vector2(-473,202),new Vector2(174,48),()=>tab(false),!onlineTab);
            NetworkButton(networkLayout,"在线玩家",new Vector2(-287,202),new Vector2(174,48),()=>tab(true),onlineTab);
            NetworkButton(networkLayout,"刷新",new Vector2(271,202),new Vector2(174,48),refresh);
            NetworkButton(networkLayout,"退出账号",new Vector2(473,202),new Vector2(174,48),logout);
            NetworkColumns(onlineTab?"用户名":"房间名称",onlineTab?"当前状态":"模式 / 人数",onlineTab?"":"房间状态");
            networkList=NetworkScroll(new Vector2(0,-42),new Vector2(1120,336));
            NetworkButton(networkLayout,"创建房间",new Vector2(0,-260),new Vector2(352,62),create);
        }
        private RectTransform NetworkScroll(Vector2 position,Vector2 dimensions)
        {
            var rect=Box(networkLayout,"NetworkScroll",position,dimensions,Color.clear);
            var scroll=rect.gameObject.AddComponent<ScrollRect>(); scroll.horizontal=false; scroll.movementType=ScrollRect.MovementType.Clamped;
            rect.gameObject.AddComponent<RectMask2D>(); scroll.viewport=rect;
            var content=new GameObject("Rows",typeof(RectTransform)).GetComponent<RectTransform>(); content.SetParent(rect,false);
            content.anchorMin=new Vector2(0,1); content.anchorMax=Vector2.one; content.pivot=new Vector2(.5f,1);
            content.sizeDelta=Vector2.zero; scroll.content=content; return content;
        }
        private void ClearNetworkRows(int rows)
        {
            for(int i=networkList.childCount-1;i>=0;i--) { var child=networkList.GetChild(i).gameObject; child.SetActive(false); UnityEngine.Object.Destroy(child); }
            networkRows.Clear();
            float viewport=((RectTransform)networkList.parent).sizeDelta.y;
            int rowCount=Mathf.Max(rows,Mathf.CeilToInt(viewport/56));
            networkList.sizeDelta=new Vector2(0,Mathf.Max(viewport,rows*56));
            for(int i=0;i<rowCount;i++)
            {
                var row=Box(networkList,"NetworkRow"+i,Vector2.zero,new Vector2(1120,54),
                    i%2==0?new Color(.50f,.59f,.40f,.88f):new Color(.57f,.66f,.46f,.84f));
                SettingsPanel.Round(row.GetComponent<Image>());
                Anchor(row,new Vector2(.5f,1),new Vector2(0,-27-i*56)); networkRows.Add(row);
            }
        }
        private RectTransform NetworkRow(int index)
        {
            return networkRows[index];
        }
        public void NetworkRooms(RoomsDto data,Action<RoomDto> join,Action<RoomDto> watch)
        {
            var rooms=data.rooms??new RoomDto[0]; ClearNetworkRows(Mathf.Max(1,rooms.Length));
            if(rooms.Length==0) { NetworkText(NetworkRow(0),"暂无房间",Vector2.zero,new Vector2(600,48),22,NetworkRowInk); return; }
            for(int i=0;i<rooms.Length;i++)
            {
                var room=rooms[i]; var row=NetworkRow(i);
                var name=NetworkText(row,room.name,new Vector2(-330,0),new Vector2(410,48),23,NetworkRowInk); name.alignment=TextAnchor.MiddleLeft;
                name.resizeTextForBestFit=true; name.resizeTextMinSize=17; name.resizeTextMaxSize=23;
                NetworkText(row,(room.mode=="teams"?"团战":"自由")+"  "+(room.members==null?0:room.members.Length)+"/"+room.capacity,new Vector2(28,0),new Vector2(230,46),20,NetworkRowMuted);
                NetworkText(row,room.state=="running"?"对局中":"等待中",new Vector2(292,0),new Vector2(150,46),21,NetworkRowInk);
                if(room.state=="waiting") NetworkButton(row,"加入",new Vector2(470,0),new Vector2(132,42),()=>join(room),true).interactable=(room.members==null?0:room.members.Length)<room.capacity;
                else if(room.state=="running"&&room.allowSpectators) NetworkButton(row,"观战",new Vector2(470,0),new Vector2(132,42),()=>watch(room));
            }
        }
        public void NetworkOnline(OnlineDto data,int offset,Action<int> pageChanged,Action<OnlinePlayerDto> watch,Action<OnlinePlayerDto> detail=null)
        {
            var players=data.players??new OnlinePlayerDto[0]; ClearNetworkRows(Mathf.Max(1,players.Length)+1);
            for(int i=0;i<players.Length;i++)
            {
                var player=players[i]; var row=NetworkRow(i);
                var identity=NetworkButton(row,player.nickname,new Vector2(-330,0),new Vector2(410,46),()=>detail?.Invoke(player));
                identity.name="OnlinePlayerProfile";identity.GetComponent<Image>().color=Color.clear;
                var name=identity.GetComponentInChildren<Text>();name.alignment=TextAnchor.MiddleLeft;name.color=NetworkRowInk;
                name.resizeTextForBestFit=true;name.resizeTextMinSize=16;name.resizeTextMaxSize=23;
                identity.interactable=detail!=null;
                NetworkText(row,player.status=="playing"?"对局中":player.status=="room"?"房间中":player.status=="matching"?"匹配中":"大厅",new Vector2(28,0),new Vector2(230,46),21,NetworkRowMuted);
                if(player.status=="playing"&&!string.IsNullOrEmpty(player.roomId)) NetworkButton(row,"观战",new Vector2(470,0),new Vector2(132,42),()=>watch(player));
            }
            if(players.Length==0) NetworkText(NetworkRow(0),"暂无在线玩家",Vector2.zero,new Vector2(700,48),22,NetworkRowInk);
            var footer=NetworkRow(Mathf.Max(1,players.Length));
            NetworkText(footer,"在线 "+data.total+" 人",Vector2.zero,new Vector2(260,46),20,NetworkRowInk);
            NetworkButton(footer,"上一页",new Vector2(-270,0),new Vector2(150,42),()=>pageChanged(Mathf.Max(0,offset-20))).interactable=offset>0;
            NetworkButton(footer,"下一页",new Vector2(270,0),new Vector2(150,42),()=>pageChanged(offset+20)).interactable=offset+players.Length<data.total;
        }
        public void NetworkFriendDetail(FriendDto friend,Action<FriendDto> watch,Action<FriendDto> join,Action<FriendDto> remove,UnityAction back)
        {
            NetworkPage("好友详情","关系资料",back);
            var avatar=HomeBall(networkLayout,"NetworkFriendAvatar",-300,50,146);SetAccountAvatar(avatar,friend.avatarSkinId);
            NetworkIcon(avatar.transform,"Home/classic_ring",Vector2.zero,new Vector2(152,152),new Color(.96f,1f,.83f));
            NetworkText(networkLayout,friend.nickname,new Vector2(85,106),new Vector2(500,62),34).alignment=TextAnchor.MiddleLeft;
            NetworkText(networkLayout,"@"+friend.username,new Vector2(85,49),new Vector2(500,40),21,NetworkMuted).alignment=TextAnchor.MiddleLeft;
            string state=string.IsNullOrEmpty(friend.status)||friend.status=="offline"?"离线":friend.status=="playing"?"对局中":friend.status=="room"?"房间中":friend.status=="matching"?"匹配中":"大厅";
            NetworkText(networkLayout,"当前状态："+state,new Vector2(85,-9),new Vector2(500,44),23).alignment=TextAnchor.MiddleLeft;
            if(friend.status=="playing"&&!string.IsNullOrEmpty(friend.roomId)) NetworkButton(networkLayout,"进入观战",new Vector2(-155,-145),new Vector2(280,58),()=>watch(friend),true);
            else if(friend.status=="room"&&!string.IsNullOrEmpty(friend.roomId)) NetworkButton(networkLayout,"加入房间",new Vector2(-155,-145),new Vector2(280,58),()=>join(friend),true);
            NetworkButton(networkLayout,"删除好友",new Vector2(155,-145),new Vector2(280,58),()=>remove(friend));
        }
        public void NetworkCreate(Action<string,string,bool> create,UnityAction back)
        {
            NetworkPage("创建房间","",back);
            NetworkText(networkLayout,"房间名称",new Vector2(-250,169),new Vector2(180,34),22).alignment=TextAnchor.MiddleLeft;
            var name=NetworkField("RoomName","房间名称",new Vector2(0,112),new Vector2(680,60),PlayerIdentity.PlayerName+"的房间",false,32);
            NetworkText(networkLayout,"游戏模式",new Vector2(-250,32),new Vector2(180,34),22).alignment=TextAnchor.MiddleLeft;
            string mode="teams"; bool spectators=true;
            Button free=null,teams=null;
            Action colors=()=> {
                free.GetComponent<Image>().color=mode=="free"?NetworkGreen:NetworkPale;
                teams.GetComponent<Image>().color=mode=="teams"?NetworkGreen:NetworkPale;
                free.GetComponentInChildren<Text>().color=mode=="free"?Color.white:NetworkInk;
                teams.GetComponentInChildren<Text>().color=mode=="teams"?Color.white:NetworkInk;
            };
            free=NetworkButton(networkLayout,"自由模式",new Vector2(-177,-24),new Vector2(326,58),()=> {mode="free";colors();});
            teams=NetworkButton(networkLayout,"团战模式",new Vector2(177,-24),new Vector2(326,58),()=> {mode="teams";colors();}); colors();
            var toggle=Box(networkLayout,"AllowSpectators",new Vector2(-322,-112),new Vector2(36,36),new Color(.55f,.66f,.42f,.82f)).gameObject.AddComponent<Toggle>();
            SettingsPanel.Round(toggle.GetComponent<Image>());
            toggle.targetGraphic=toggle.GetComponent<Image>();
            var check=Label(toggle.transform,"✓",Vector2.zero,new Vector2(32,32),28,NetworkRowInk);
            toggle.graphic=check; toggle.isOn=true; toggle.onValueChanged.AddListener(value=>spectators=value);
            NetworkText(networkLayout,"允许观战",new Vector2(-183,-112),new Vector2(210,40),22).alignment=TextAnchor.MiddleLeft;
            NetworkButton(networkLayout,"创建",new Vector2(0,-221),new Vector2(680,64),()=>create(mode,name.text,spectators),true);
        }
        public void NetworkRoom(RoomDto room,string accountId,Action<bool,int> ready,UnityAction start,UnityAction invite,UnityAction leave)
        {
            if(room.mode=="teams") { NetworkTeamRoom(room,accountId,ready,start,invite,leave); return; }
            NetworkPage(room.name,"房间 "+room.id,leave);
            room.members=room.members??new RoomMemberDto[0];
            RoomMemberDto self=Array.Find(room.members,member=>member.accountId==accountId);
            int team=self==null?0:self.team;
            NetworkText(networkLayout,"自由模式 · 最多50人 · 12分钟",new Vector2(-360,202),new Vector2(500,46),23).alignment=TextAnchor.MiddleLeft;
            NetworkColumns("用户名","队伍","准备状态");
            networkList=NetworkScroll(new Vector2(0,-42),new Vector2(1120,336)); ClearNetworkRows(room.members.Length);
            for(int i=0;i<room.members.Length;i++)
            {
                var member=room.members[i]; var row=NetworkRow(i);
                var nickname=NetworkText(row,member.nickname+(member.accountId==room.hostId?" · 房主":""),new Vector2(-330,0),new Vector2(410,46),22,NetworkRowInk);
                nickname.alignment=TextAnchor.MiddleLeft; nickname.resizeTextForBestFit=true; nickname.resizeTextMinSize=16; nickname.resizeTextMaxSize=22;
                NetworkText(row,room.mode=="teams"?"队伍 "+member.team:"自由",new Vector2(28,0),new Vector2(230,46),21,NetworkRowMuted);
                NetworkText(row,member.ready?"已准备":"未准备",new Vector2(292,0),new Vector2(220,46),22,member.ready?new Color(.84f,1f,.58f):NetworkRowMuted);
            }
            bool isHost=room.hostId==accountId, canInvite=room.mode=="teams"&&room.state=="waiting";
            float readyX=isHost?(canInvite?-384:-192):(canInvite?-192:0);
            NetworkButton(networkLayout,self!=null&&self.ready?"取消准备":"准备",new Vector2(readyX,-260),new Vector2(352,62),()=>ready(self==null||!self.ready,team),true).interactable=room.state=="waiting";
            if(isHost) NetworkButton(networkLayout,"开始对局",new Vector2(canInvite?0:192,-260),new Vector2(352,62),start,true).interactable=
                room.state=="waiting"&&room.members.Length>0&&Array.TrueForAll(room.members,member=>member.ready);
            if(canInvite) NetworkButton(networkLayout,"邀请好友",new Vector2(isHost?384:192,-260),new Vector2(352,62),invite);
            if(room.state=="starting") NetworkMessage("正在创建对局…");
        }
        public void NetworkInviteFriends(FriendsDto data,Action<FriendDto> invite,UnityAction refresh,UnityAction back)
        {
            NetworkPage("邀请好友","邀请加入当前队伍 · 每队最多5人",back);
            NetworkButton(networkLayout,"刷新",new Vector2(478,202),new Vector2(164,46),refresh);
            NetworkColumns("用户名","当前状态","");
            var friends=data?.friends??new FriendDto[0]; networkList=NetworkScroll(new Vector2(0,-70),new Vector2(1120,392));
            ClearNetworkRows(Mathf.Max(1,friends.Length));
            if(friends.Length==0) { NetworkText(NetworkRow(0),data==null?"正在读取好友…":"暂无互关好友，可先到关系页添加",Vector2.zero,new Vector2(940,48),22,NetworkRowInk); return; }
            for(int i=0;i<friends.Length;i++)
            {
                var friend=friends[i]; var row=NetworkRow(i);
                var name=NetworkText(row,friend.nickname+"  @"+friend.username,new Vector2(-330,0),new Vector2(410,46),21,NetworkRowInk);
                name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=16; name.resizeTextMaxSize=21;
                string state=string.IsNullOrEmpty(friend.status)||friend.status=="offline"?"离线":friend.status=="playing"?"对局中":friend.status=="room"?"房间中":"在线";
                NetworkText(row,state,new Vector2(28,0),new Vector2(230,46),21,NetworkRowMuted);
                NetworkButton(row,"邀请",new Vector2(470,0),new Vector2(132,42),()=>invite(friend),true).interactable=friend.status!="playing";
            }
        }
        public void NetworkInvites(RoomInvitesDto data,string accountId,Action<RoomInviteDto> accept,Action<RoomInviteDto> reject,UnityAction refresh,UnityAction back)
        {
            NetworkPage("组队邀请","有效期 2 分钟",back);
            NetworkButton(networkLayout,"刷新",new Vector2(478,202),new Vector2(164,46),refresh);
            NetworkColumns("邀请人 / 队伍","","");
            var invites=data?.invites??new RoomInviteDto[0]; networkList=NetworkScroll(new Vector2(0,-70),new Vector2(1120,392));
            var incoming=Array.FindAll(invites,value=>value.status=="pending"&&value.inviteeId==accountId);
            ClearNetworkRows(Mathf.Max(1,incoming.Length));
            if(incoming.Length==0) { NetworkText(NetworkRow(0),"暂无待处理邀请",Vector2.zero,new Vector2(700,48),22,NetworkRowInk); return; }
            for(int i=0;i<incoming.Length;i++)
            {
                var item=incoming[i]; var row=NetworkRow(i);
                var description=NetworkText(row,item.inviterNickname+" 邀请你加入队伍 "+item.team,new Vector2(-170,0),new Vector2(730,46),21,NetworkRowInk);
                description.alignment=TextAnchor.MiddleLeft; description.resizeTextForBestFit=true; description.resizeTextMinSize=16; description.resizeTextMaxSize=21;
                NetworkButton(row,"接受",new Vector2(340,0),new Vector2(120,42),()=>accept(item),true);
                NetworkButton(row,"拒绝",new Vector2(480,0),new Vector2(120,42),()=>reject(item));
            }
        }
        public void NetworkNotice(string title,string message,UnityAction back)
        {
            NetworkPage(title,"",back);
            NetworkIcon(networkLayout,"Home/classic_team",new Vector2(0,108),new Vector2(86,86),new Color(.52f,.71f,.40f,.7f));
            NetworkText(networkLayout,message,new Vector2(0,-18),new Vector2(900,150),26);
        }
        public void NetworkStateRetry(string message,UnityAction retry,UnityAction back)
        {
            NetworkPage("操作结果待确认","",back);
            NetworkIcon(networkLayout,"Home/classic_team",new Vector2(0,122),new Vector2(76,76),new Color(.52f,.71f,.40f,.7f));
            NetworkText(networkLayout,message,new Vector2(0,7),new Vector2(900,130),24);
            NetworkButton(networkLayout,"重新确认",new Vector2(0,-126),new Vector2(320,62),retry,true);
        }
        public void OpenNetworkSettings(UnityAction prepare) { prepare(); ShowSettings(); }
        public void NetworkGameplay(GameInput input,UnityAction settings,UnityAction leave,bool spectator,Action<int> switchTarget,
            UnityAction joinGame=null,bool canJoin=false)
        {
            Gameplay(input,settings);
            BuildMatchVoice();
            settingsExitGame=leave;
            networkHudStatus=Label(page,"",Vector2.zero,new Vector2(680,36),18,Color.white);
            networkHudStatus.name="NetworkHudStatus";
            Anchor((RectTransform)networkHudStatus.transform,new Vector2(.5f,1),new Vector2(0,-68));
            var wifi=new GameObject("NetworkWifi",typeof(RectTransform),typeof(WifiSignalGraphic));
            wifi.transform.SetParent(page,false); networkWifi=wifi.GetComponent<WifiSignalGraphic>(); networkWifi.raycastTarget=false;
            var wifiRect=(RectTransform)wifi.transform; wifiRect.sizeDelta=new Vector2(26,22);
            wifiRect.localScale=Vector3.one*.5f;
            Anchor(wifiRect,new Vector2(1,1),new Vector2(-367,-28));
            networkWifi.color=new Color(.46f,.90f,.43f);
            networkHudLatency=Label(page,"-- ms",Vector2.zero,new Vector2(72,28),16,networkWifi.color);
            networkHudLatency.alignment=TextAnchor.MiddleLeft;
            networkHudLatency.name="NetworkLatency";
            Anchor(networkHudLatency.rectTransform,new Vector2(1,1),new Vector2(-313,-28));
            if(spectator)
            {
                stickRect.parent.gameObject.SetActive(false); splitRect.gameObject.SetActive(false); feedRect.gameObject.SetActive(false);
                var watching=Label(page,"正在观战所选玩家",Vector2.zero,new Vector2(380,32),20,Color.white);
                watching.name="PinnedWatchLabel";Anchor(watching.rectTransform,new Vector2(.5f,0),new Vector2(0,110));
                var exit=Button(page,"退出观战",Vector2.zero,new Vector2(220,56),leave);
                exit.name="SpectatorExit";Anchor((RectTransform)exit.transform,new Vector2(.5f,0),new Vector2(canJoin?-244:-124,60));
                spectatorChatButton=Button(page,"发送信息",Vector2.zero,new Vector2(220,56),()=>OpenMessageComposer("给被观战玩家发消息",80,spectatorChatSend));
                spectatorChatButton.name="SpectatorChat";Anchor((RectTransform)spectatorChatButton.transform,new Vector2(.5f,0),new Vector2(canJoin?244:124,60));
                spectatorChatButton.interactable=false;
                exit.GetComponent<Image>().color=new Color(.05f,.10f,.12f,.9f);exit.GetComponentInChildren<Text>().color=Color.white;
                if(canJoin)
                {
                    var join=Button(page,"加入比赛",Vector2.zero,new Vector2(220,56),joinGame);
                    join.name="SpectatorJoinGame";Anchor((RectTransform)join.transform,new Vector2(.5f,0),new Vector2(0,60));
                }
            }
        }
        public void NetworkHudMessage(string message,NetworkHudSource source=NetworkHudSource.Notice,bool persistent=false)
        {
            if(networkHudStatus==null)return;
            if(string.IsNullOrEmpty(message)){ClearNetworkHudMessage(source);return;}
            // Background lobby polling must never replace the actual match's
            // recovery state. The same failure is shown once per outage, not
            // kept alive by every heartbeat/rejected packet.
            if(networkHudPersistent&&source!=NetworkHudSource.Recovery)return;
            string previous;
            if(source!=NetworkHudSource.Notice&&networkHudMessages.TryGetValue(source,out previous)&&previous==message)return;
            networkHudMessages[source]=message;networkHudSource=source;
            networkHudPersistent=persistent;networkHudRemaining=4;
            networkHudStatus.text=message;
        }
        public void ClearNetworkHudMessage(NetworkHudSource source)
        {
            networkHudMessages.Remove(source);
            if(networkHudSource!=source)return;
            if(networkHudStatus!=null)networkHudStatus.text="";
            networkHudRemaining=0;networkHudPersistent=false;
        }
        public void TickNetworkHudMessage(float delta)
        {
            if(networkHudStatus==null||networkHudPersistent||networkHudRemaining<=0)return;
            networkHudRemaining=Mathf.Max(0,networkHudRemaining-Mathf.Max(0,delta));
            if(networkHudRemaining==0)networkHudStatus.text="";
        }
        private void ResetNetworkHudMessage()
        {
            networkHudMessages.Clear();networkHudRemaining=0;networkHudPersistent=false;
            networkHudStatus=null;networkHudLatency=null;networkWifi=null;
        }
        public void NetworkLatency(double millis,bool fresh,bool connected,bool hadSample=false)
        {
            if(networkHudLatency==null) return;
            networkHudLatency.text=connected&&fresh?Math.Round(millis)+" ms":"-- ms";
            networkHudLatency.color=!connected?new Color(1,.55f,.4f):!fresh?Color.white:
                millis<100?new Color(.65f,1,.65f):millis<200?new Color(1,.88f,.45f):new Color(1,.55f,.4f);
            if(networkWifi!=null) networkWifi.color=networkHudLatency.color;
        }
    }
}
