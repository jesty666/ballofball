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
        private Button previousWatch, nextWatch;
        private readonly Dictionary<Button,bool> networkButtonStates=new Dictionary<Button,bool>();
        private static readonly Color NetworkInk = new Color(.13f,.15f,.15f);
        private static readonly Color NetworkRed = new Color(.68f,.20f,.20f);

        private void NetworkPage(string title, string subtitle, UnityAction back)
        {
            networkButtonStates.Clear(); networkList=null; networkHudStatus=null;
            Clear(); SettingsPanel.PaperBackground(page.GetComponent<Image>());
            Label(page,title,new Vector2(-360,278),new Vector2(400,50),30,NetworkInk).alignment=TextAnchor.MiddleLeft;
            Label(page,subtitle,new Vector2(160,278),new Vector2(550,44),18,Accent).alignment=TextAnchor.MiddleRight;
            RectTransform rule=Box(page,"InkRule",new Vector2(0,234),new Vector2(1120,5),NetworkInk);
            SettingsPanel.Stroke(rule.GetComponent<Image>()); rule.GetComponent<Image>().raycastTarget=false;
            Button close=Button(page,"返回",new Vector2(540,278),new Vector2(48,48),back);
            TextureButton(close,"settings_close"); close.GetComponent<Image>().color=NetworkInk;
            networkStatus=Label(page,"",new Vector2(0,-295),new Vector2(1020,42),18,NetworkRed);
        }
        private InputField NetworkField(string name,string placeholder,Vector2 position,Vector2 size,string value="",bool password=false,int limit=128)
        { return NetworkField(page,name,placeholder,position,size,value,password,limit); }
        private InputField NetworkField(Transform parent,string name,string placeholder,Vector2 position,Vector2 size,string value="",bool password=false,int limit=128)
        {
            var rect=Box(parent,name,position,size,new Color(.98f,.995f,.94f,.98f)); SettingsPanel.Round(rect.GetComponent<Image>());
            var shadow=rect.gameObject.AddComponent<Shadow>(); shadow.effectColor=new Color(.08f,.16f,.12f,.12f); shadow.effectDistance=new Vector2(0,2);
            var field=rect.gameObject.AddComponent<InputField>(); field.targetGraphic=rect.GetComponent<Image>();
            var text=Label(rect,"",Vector2.zero,size-new Vector2(24,6),21,NetworkInk); text.alignment=TextAnchor.MiddleLeft;
            var hint=Label(rect,placeholder,Vector2.zero,size-new Vector2(24,6),19,new Color(.43f,.46f,.46f)); hint.alignment=TextAnchor.MiddleLeft;
            field.textComponent=text; field.placeholder=hint; field.characterLimit=limit;
            field.contentType=password?InputField.ContentType.Password:InputField.ContentType.Standard;
            field.text=value; return field;
        }
        public void NetworkAuth(string endpoint,bool register,Action<bool> switchMode,
            Action<string,string,string,string> submit,UnityAction back)
        {
            networkButtonStates.Clear(); networkList=null; networkHudStatus=null;
            if(page==null) Clear();
            // Keep the home page visible. This transparent layer only captures taps outside the dialog.
            var authLayer=Box(page,"AuthLayer",Vector2.zero,Vector2.zero,Color.clear);
            authLayer.anchorMin=Vector2.zero; authLayer.anchorMax=Vector2.one; authLayer.offsetMin=authLayer.offsetMax=Vector2.zero;
            var card=Box(authLayer,"AuthCard",new Vector2(0,0),new Vector2(760,520),new Color(.985f,1f,.97f,.99f));
            SettingsPanel.Round(card.GetComponent<Image>());
            var cardShadow=card.gameObject.AddComponent<Shadow>(); cardShadow.effectColor=new Color(.04f,.15f,.10f,.12f); cardShadow.effectDistance=new Vector2(0,2);
            var top=Box(card,"AuthTopLine",new Vector2(0,256),new Vector2(760,7),new Color(.02f,.72f,.57f)); SettingsPanel.Round(top.GetComponent<Image>());
            var username=NetworkField(card,"Username","请输入账号",new Vector2(0,175),new Vector2(640,62),PlayerPrefs.GetString("network.username",""),false,32);
            var password=NetworkField(card,"Password","请输入密码",new Vector2(0,103),new Vector2(640,62),"",true);
            foreach(var field in new[]{username,password})
            {
                field.GetComponent<Image>().color=new Color(.70f,.80f,.78f,.98f);
                foreach(var text in field.GetComponentsInChildren<Text>()) text.color=Color.white;
            }
            InputField server=NetworkField(card,"ServerEndpoint","服务器地址",new Vector2(0,29),new Vector2(640,46),endpoint,false,256);
            server.GetComponent<Image>().color=new Color(.91f,.96f,.91f,.98f);
            foreach(var text in server.GetComponentsInChildren<Text>()) text.color=new Color(.22f,.35f,.30f);
            float actionY=-52;
            var login=Button(card,register?"注册并登录":"登录游戏",new Vector2(0,actionY),new Vector2(640,66),
                ()=>submit(server.text,username.text,"",password.text),true);
            login.GetComponent<Image>().color=new Color(.05f,.80f,.69f); login.GetComponentInChildren<Text>().color=NetworkInk;
            var passwordLogin=Button(card,register?"已有账号，返回登录":"注册账号",new Vector2(-190,-176),new Vector2(240,50),()=>switchMode(!register));
            passwordLogin.GetComponent<Image>().color=new Color(.52f,.92f,.16f); passwordLogin.GetComponentInChildren<Text>().color=NetworkInk;
            var forgot=Button(card,"忘记密码",new Vector2(190,-176),new Vector2(240,50),()=>NetworkMessage("请联系服务器管理员重置密码"));
            forgot.GetComponent<Image>().color=Color.clear; forgot.GetComponentInChildren<Text>().color=NetworkInk;
            networkStatus=Label(card,"",new Vector2(0,-232),new Vector2(700,30),18,NetworkRed);
        }
        public void NetworkBusy(bool busy,string message="")
        {
            if(networkStatus!=null) networkStatus.text=message;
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
        public void NetworkMessage(string message) { if(networkStatus!=null) networkStatus.text=message; }

        public void NetworkLobby(AccountDto account,bool onlineTab,Action<bool> tab,Action<string> match,
            UnityAction create,UnityAction refresh,UnityAction friends,UnityAction invites,UnityAction logout,UnityAction back)
        {
            NetworkPage("联机大厅",account.nickname,back);
            Button(page,"房间",new Vector2(-420,191),new Vector2(160,48),()=>tab(false),!onlineTab);
            Button(page,"在线玩家",new Vector2(-245,191),new Vector2(160,48),()=>tab(true),onlineTab);
            Button(page,"好友",new Vector2(-70,191),new Vector2(140,48),friends);
            Button(page,"组队邀请",new Vector2(90,191),new Vector2(150,48),invites);
            Button(page,"刷新",new Vector2(255,191),new Vector2(100,48),refresh);
            Button(page,"退出账号",new Vector2(440,191),new Vector2(145,48),logout);
            networkList=NetworkScroll(new Vector2(-30,-20),new Vector2(1080,330));
            Button(page,"自由匹配",new Vector2(-360,-235),new Vector2(240,56),()=>match("free"),true);
            Button(page,"团战匹配",new Vector2(-95,-235),new Vector2(240,56),()=>match("teams"),true);
            Button(page,"创建房间",new Vector2(265,-235),new Vector2(340,56),create);
        }
        private RectTransform NetworkScroll(Vector2 position,Vector2 dimensions)
        {
            var rect=Box(page,"NetworkScroll",position,dimensions,Color.clear);
            var scroll=rect.gameObject.AddComponent<ScrollRect>(); scroll.horizontal=false; scroll.movementType=ScrollRect.MovementType.Clamped;
            rect.gameObject.AddComponent<RectMask2D>(); scroll.viewport=rect;
            var content=new GameObject("Rows",typeof(RectTransform)).GetComponent<RectTransform>(); content.SetParent(rect,false);
            content.anchorMin=new Vector2(0,1); content.anchorMax=Vector2.one; content.pivot=new Vector2(.5f,1);
            content.sizeDelta=Vector2.zero; scroll.content=content; return content;
        }
        private void ClearNetworkRows(int rows)
        {
            for(int i=networkList.childCount-1;i>=0;i--) { var child=networkList.GetChild(i).gameObject; child.SetActive(false); UnityEngine.Object.Destroy(child); }
            networkList.sizeDelta=new Vector2(0,Mathf.Max(330,rows*62));
        }
        private RectTransform NetworkRow(int index)
        {
            var row=Box(networkList,"NetworkRow"+index,Vector2.zero,new Vector2(1050,56),index%2==0?new Color(.89f,.92f,.90f,.75f):new Color(1,1,1,.7f));
            Anchor(row,new Vector2(.5f,1),new Vector2(0,-28-index*62)); return row;
        }
        public void NetworkRooms(RoomsDto data,Action<RoomDto> join,Action<RoomDto> watch)
        {
            var rooms=data.rooms??new RoomDto[0]; ClearNetworkRows(Mathf.Max(1,rooms.Length));
            if(rooms.Length==0) { Label(NetworkRow(0),"暂无房间",Vector2.zero,new Vector2(600,48),22); return; }
            for(int i=0;i<rooms.Length;i++)
            {
                var room=rooms[i]; var row=NetworkRow(i);
                Label(row,room.name,new Vector2(-320,0),new Vector2(360,48),21).alignment=TextAnchor.MiddleLeft;
                Label(row,(room.mode=="teams"?"团战":"自由")+"  "+(room.members==null?0:room.members.Length)+"/"+room.capacity,new Vector2(-35,0),new Vector2(200,48),19,Accent);
                Label(row,room.state=="running"?"对局中":"等待中",new Vector2(160,0),new Vector2(160,48),19);
                if(room.state=="waiting") Button(row,"加入",new Vector2(385,0),new Vector2(140,42),()=>join(room),true).interactable=(room.members==null?0:room.members.Length)<room.capacity;
                else if(room.state=="running"&&room.allowSpectators) Button(row,"观战",new Vector2(385,0),new Vector2(140,42),()=>watch(room));
            }
        }
        public void NetworkOnline(OnlineDto data,int offset,Action<int> pageChanged,Action<OnlinePlayerDto> watch)
        {
            var players=data.players??new OnlinePlayerDto[0]; ClearNetworkRows(Mathf.Max(1,players.Length)+1);
            for(int i=0;i<players.Length;i++)
            {
                var player=players[i]; var row=NetworkRow(i);
                Label(row,player.nickname,new Vector2(-300,0),new Vector2(390,46),22).alignment=TextAnchor.MiddleLeft;
                Label(row,player.status=="playing"?"对局中":player.status=="room"?"房间中":player.status=="matching"?"匹配中":"大厅",new Vector2(50,0),new Vector2(230,46),19,Accent);
                if(player.status=="playing"&&!string.IsNullOrEmpty(player.roomId)) Button(row,"观战",new Vector2(385,0),new Vector2(140,42),()=>watch(player));
            }
            if(players.Length==0) Label(NetworkRow(0),"暂无在线玩家",Vector2.zero,new Vector2(700,48),22);
            var footer=NetworkRow(Mathf.Max(1,players.Length));
            Label(footer,"在线 "+data.total+" 人",Vector2.zero,new Vector2(260,46),19);
            Button(footer,"上一页",new Vector2(-270,0),new Vector2(150,42),()=>pageChanged(Mathf.Max(0,offset-20))).interactable=offset>0;
            Button(footer,"下一页",new Vector2(270,0),new Vector2(150,42),()=>pageChanged(offset+20)).interactable=offset+players.Length<data.total;
        }
        public void NetworkFriends(FriendsDto data,Action<string> add,Action<FriendDto> detail,Action<FriendDto> watch,Action<FriendDto> join,
            Action<FriendRequestDto> accept,Action<FriendRequestDto> reject,Action<FriendDto> remove,UnityAction refresh,UnityAction back)
        {
            NetworkPage("好友关系","在线状态与观战",back);
            var search=NetworkField("FriendSearch","输入账号添加好友",new Vector2(-255,191),new Vector2(420,48));
            Button(page,"添加",new Vector2(20,191),new Vector2(120,48),()=>add(search.text),true);
            Button(page,"刷新",new Vector2(420,191),new Vector2(120,48),refresh);
            var friendsList=data?.friends??new FriendDto[0];
            var incoming=data?.incoming??new FriendRequestDto[0];
            var outgoing=data?.outgoing??new FriendRequestDto[0];
            networkList=NetworkScroll(new Vector2(0,-24),new Vector2(1080,400));
            int rows=friendsList.Length+incoming.Length+outgoing.Length+3; ClearNetworkRows(Mathf.Max(1,rows));
            int index=0;
            Label(NetworkRow(index++),"我的好友  ·  "+friendsList.Length,new Vector2(-405,0),new Vector2(320,46),20,Accent).alignment=TextAnchor.MiddleLeft;
            for(int i=0;i<friendsList.Length;i++)
            {
                var friend=friendsList[i]; var row=NetworkRow(index++);
                Label(row,friend.nickname+"  @"+friend.username,new Vector2(-330,0),new Vector2(440,46),20,NetworkInk).alignment=TextAnchor.MiddleLeft;
                string state=string.IsNullOrEmpty(friend.status)||friend.status=="offline"?"离线":friend.status=="playing"?"对局中":friend.status=="room"?"房间中":friend.status=="matching"?"匹配中":"大厅";
                Label(row,state,new Vector2(100,0),new Vector2(150,46),18,friend.status=="offline"?new Color(.45f,.48f,.48f):Accent);
                Button(row,"详情",new Vector2(280,0),new Vector2(105,40),()=>detail(friend));
                if(friend.status=="playing"&&!string.IsNullOrEmpty(friend.roomId)) Button(row,"观战",new Vector2(405,0),new Vector2(105,40),()=>watch(friend),true);
                else if(friend.status=="room"&&!string.IsNullOrEmpty(friend.roomId)) Button(row,"加入",new Vector2(405,0),new Vector2(105,40),()=>join(friend),true);
                else Button(row,"删除",new Vector2(405,0),new Vector2(105,40),()=>remove(friend));
            }
            Label(NetworkRow(index++),"收到的请求  ·  "+incoming.Length,new Vector2(-405,0),new Vector2(320,46),20,Accent).alignment=TextAnchor.MiddleLeft;
            for(int i=0;i<incoming.Length;i++)
            {
                var request=incoming[i]; var row=NetworkRow(index++);
                Label(row,request.nickname+"  @"+request.username,new Vector2(-330,0),new Vector2(510,46),20,NetworkInk).alignment=TextAnchor.MiddleLeft;
                Button(row,"接受",new Vector2(280,0),new Vector2(105,40),()=>accept(request),true);
                Button(row,"拒绝",new Vector2(405,0),new Vector2(105,40),()=>reject(request));
            }
            Label(NetworkRow(index++),"已发送请求  ·  "+outgoing.Length,new Vector2(-405,0),new Vector2(320,46),20,Accent).alignment=TextAnchor.MiddleLeft;
            for(int i=0;i<outgoing.Length;i++)
            {
                var request=outgoing[i]; var row=NetworkRow(index++);
                Label(row,request.nickname+"  @"+request.username,new Vector2(-330,0),new Vector2(700,46),20,NetworkInk).alignment=TextAnchor.MiddleLeft;
                Label(row,"等待回应",new Vector2(350,0),new Vector2(180,46),18,new Color(.45f,.48f,.48f));
            }
            if(index==3) Label(NetworkRow(index++),"还没有好友或待处理请求",Vector2.zero,new Vector2(700,46),21,NetworkInk);
        }
        public void NetworkFriendDetail(FriendDto friend,Action<FriendDto> watch,Action<FriendDto> join,Action<FriendDto> remove,UnityAction back)
        {
            NetworkPage("好友详情","关系资料",back);
            Label(page,friend.nickname,new Vector2(0,108),new Vector2(700,64),34,NetworkInk);
            Label(page,"@"+friend.username,new Vector2(0,55),new Vector2(700,42),20,Accent);
            string state=string.IsNullOrEmpty(friend.status)||friend.status=="offline"?"离线":friend.status=="playing"?"对局中":friend.status=="room"?"房间中":friend.status=="matching"?"匹配中":"大厅";
            Label(page,"当前状态："+state,new Vector2(0,-8),new Vector2(700,48),22,NetworkInk);
            if(friend.status=="playing"&&!string.IsNullOrEmpty(friend.roomId)) Button(page,"进入观战",new Vector2(-145,-110),new Vector2(260,56),()=>watch(friend),true);
            else if(friend.status=="room"&&!string.IsNullOrEmpty(friend.roomId)) Button(page,"加入房间",new Vector2(-145,-110),new Vector2(260,56),()=>join(friend),true);
            Button(page,"删除好友",new Vector2(145,-110),new Vector2(260,56),()=>remove(friend));
        }
        public void NetworkCreate(Action<string,string,bool> create,UnityAction back)
        {
            NetworkPage("创建房间","",back);
            var name=NetworkField("RoomName","房间名称",new Vector2(0,90),new Vector2(500,56),PlayerIdentity.PlayerName+"的房间",false,32);
            string mode="teams"; bool spectators=true;
            Button free=null,teams=null;
            Action colors=()=> { free.GetComponent<Image>().color=mode=="free"?Accent:Color.white; teams.GetComponent<Image>().color=mode=="teams"?Accent:Color.white; };
            free=Button(page,"自由模式",new Vector2(-135,5),new Vector2(230,54),()=> {mode="free";colors();});
            teams=Button(page,"团战模式",new Vector2(135,5),new Vector2(230,54),()=> {mode="teams";colors();}); colors();
            var toggle=Box(page,"AllowSpectators",new Vector2(-215,-75),new Vector2(32,32),Color.white).gameObject.AddComponent<Toggle>();
            toggle.targetGraphic=toggle.GetComponent<Image>();
            var check=Box(toggle.transform,"Check",Vector2.zero,new Vector2(22,22),Accent).GetComponent<Image>();
            toggle.graphic=check; toggle.isOn=true; toggle.onValueChanged.AddListener(value=>spectators=value);
            Label(page,"允许观战",new Vector2(-80,-75),new Vector2(210,40),22).alignment=TextAnchor.MiddleLeft;
            Button(page,"创建",new Vector2(0,-175),new Vector2(500,60),()=>create(mode,name.text,spectators),true);
        }
        public void NetworkRoom(RoomDto room,string accountId,Action<bool,int> ready,UnityAction start,UnityAction invite,UnityAction leave)
        {
            NetworkPage(room.name,"房间 "+room.id,leave);
            room.members=room.members??new RoomMemberDto[0];
            RoomMemberDto self=Array.Find(room.members,member=>member.accountId==accountId);
            int team=self==null?0:self.team;
            if(room.mode=="teams") for(int i=0;i<10;i++)
            {
                int chosen=i+1;
                Button(page,"队伍"+chosen,new Vector2(-475+i*105,184),new Vector2(100,42),()=>ready(false,chosen),chosen==team).interactable=
                    room.state=="waiting"&&(chosen==team||Array.FindAll(room.members,member=>member.team==chosen).Length<5);
            }
            networkList=NetworkScroll(new Vector2(0,-5),new Vector2(1080,310)); ClearNetworkRows(room.members.Length);
            for(int i=0;i<room.members.Length;i++)
            {
                var member=room.members[i]; var row=NetworkRow(i);
                Label(row,member.nickname+(member.accountId==room.hostId?" · 房主":""),new Vector2(-290,0),new Vector2(410,46),21).alignment=TextAnchor.MiddleLeft;
                Label(row,room.mode=="teams"?"队伍 "+member.team:"自由",new Vector2(70,0),new Vector2(180,46),19);
                Label(row,member.ready?"已准备":"未准备",new Vector2(370,0),new Vector2(160,46),20,member.ready?Accent:NetworkRed);
            }
            Button(page,self!=null&&self.ready?"取消准备":"准备",new Vector2(-160,-231),new Vector2(260,56),()=>ready(self==null||!self.ready,team),true).interactable=room.state=="waiting";
            if(room.hostId==accountId) Button(page,"开始对局",new Vector2(160,-231),new Vector2(260,56),start,true).interactable=
                room.state=="waiting"&&room.members.Length>0&&Array.TrueForAll(room.members,member=>member.ready);
            if(room.mode=="teams"&&room.state=="waiting") Button(page,"邀请好友",new Vector2(455,-231),new Vector2(180,56),invite);
            if(room.state=="starting") NetworkMessage("正在创建对局…");
        }
        public void NetworkInviteFriends(FriendsDto data,Action<FriendDto> invite,UnityAction refresh,UnityAction back)
        {
            NetworkPage("邀请好友","团战队伍",back);
            Button(page,"刷新",new Vector2(470,191),new Vector2(120,48),refresh);
            var friends=data?.friends??new FriendDto[0]; networkList=NetworkScroll(new Vector2(0,-20),new Vector2(1080,400));
            ClearNetworkRows(Mathf.Max(1,friends.Length));
            if(friends.Length==0) { Label(NetworkRow(0),"暂无好友",Vector2.zero,new Vector2(700,48),22); return; }
            for(int i=0;i<friends.Length;i++)
            {
                var friend=friends[i]; var row=NetworkRow(i);
                Label(row,friend.nickname+"  @"+friend.username,new Vector2(-330,0),new Vector2(470,46),20,NetworkInk).alignment=TextAnchor.MiddleLeft;
                string state=string.IsNullOrEmpty(friend.status)||friend.status=="offline"?"离线":friend.status=="playing"?"对局中":friend.status=="room"?"房间中":"在线";
                Label(row,state,new Vector2(135,0),new Vector2(130,46),18,friend.status=="offline"?new Color(.45f,.48f,.48f):Accent);
                Button(row,"邀请",new Vector2(405,0),new Vector2(105,40),()=>invite(friend),true).interactable=friend.status!="playing";
            }
        }
        public void NetworkInvites(RoomInvitesDto data,string accountId,Action<RoomInviteDto> accept,Action<RoomInviteDto> reject,UnityAction refresh,UnityAction back)
        {
            NetworkPage("组队邀请","有效期 2 分钟",back);
            Button(page,"刷新",new Vector2(470,191),new Vector2(120,48),refresh);
            var invites=data?.invites??new RoomInviteDto[0]; networkList=NetworkScroll(new Vector2(0,-20),new Vector2(1080,400));
            var incoming=Array.FindAll(invites,value=>value.status=="pending"&&value.inviteeId==accountId);
            ClearNetworkRows(Mathf.Max(1,incoming.Length));
            if(incoming.Length==0) { Label(NetworkRow(0),"暂无待处理邀请",Vector2.zero,new Vector2(700,48),22); return; }
            for(int i=0;i<incoming.Length;i++)
            {
                var item=incoming[i]; var row=NetworkRow(i);
                Label(row,item.inviterNickname+" 邀请你加入队伍 "+item.team,new Vector2(-330,0),new Vector2(610,46),20,NetworkInk).alignment=TextAnchor.MiddleLeft;
                Button(row,"接受",new Vector2(280,0),new Vector2(105,40),()=>accept(item),true);
                Button(row,"拒绝",new Vector2(405,0),new Vector2(105,40),()=>reject(item));
            }
        }
        public void NetworkNotice(string title,string message,UnityAction back)
        { NetworkPage(title,"",back); Label(page,message,Vector2.zero,new Vector2(900,120),26); }
        public void OpenNetworkSettings(UnityAction clearInput) { clearInput(); ShowSettings(); }
        public void NetworkGameplay(GameInput input,UnityAction settings,UnityAction leave,bool spectator,Action<int> switchTarget)
        {
            Gameplay(input,settings);
            networkHudStatus=Label(page,"",Vector2.zero,new Vector2(680,36),18,Color.white);
            Anchor((RectTransform)networkHudStatus.transform,new Vector2(.5f,1),new Vector2(0,-68));
            Button exit=Button(page,"返回大厅",Vector2.zero,new Vector2(160,42),leave);
            Anchor((RectTransform)exit.transform,new Vector2(1,0),new Vector2(-100,35));
            if(spectator)
            {
                stickRect.parent.gameObject.SetActive(false); splitRect.gameObject.SetActive(false); feedRect.gameObject.SetActive(false);
                previousWatch=Button(page,"‹",new Vector2(-135,-260),new Vector2(64,50),()=>switchTarget(-1));
                nextWatch=Button(page,"›",new Vector2(135,-260),new Vector2(64,50),()=>switchTarget(1));
            }
        }
        public void NetworkHudMessage(string message) { if(networkHudStatus!=null) networkHudStatus.text=message; }
    }
}
