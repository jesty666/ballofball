using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private const int RelationsPageSize = 7;
        private static readonly Color RelationsInk = new Color(.37f,.48f,.29f);
        private static readonly Color RelationsMuted = new Color(.54f,.65f,.43f);
        private static readonly Color RelationsRowDark = new Color(.50f,.59f,.40f,.92f);
        private static readonly Color RelationsRowLight = new Color(.57f,.66f,.46f,.92f);
        private static readonly Color RelationsLime = new Color(.65f,1f,.24f);
        private RectTransform relationsLayout, relationsRows;
        private FriendsDto relationsData;
        private InputField relationsSearch;
        private Text relationsFollowingCount, relationsPageLabel, relationsSortLabel, relationsModalStatus;
        private Button relationsPrevious, relationsNext;
        private readonly Text[] relationsTabLabels = new Text[3];
        private readonly Image[] relationsTabIcons = new Image[3];
        private readonly Button[] relationsTabButtons = new Button[3];
        private readonly Text[] relationsTabCounts = new Text[3];
        private Text relationsActivityColumn;
        private Toggle relationsMutualToggle;
        private bool relationsSocialMode;
        private SocialRelationsDto relationsSocialData;
        private double relationsActivityReceivedAt;
        private Action<SocialPlayerDto> relationsSocialDetail;
        private Action<SocialPlayerDto,bool> relationsSocialFollow;
        private Action<string> relationsSocialSearch;
        private Action<int,int> relationsSocialPage;
        private UnityAction relationsFansViewed;
        private string relationsFansAcknowledgedPage;
        private readonly HashSet<string> relationsVisibleNewFollowers=new HashSet<string>();
        private string relationsQuery = "";
        private string relationsAddQuery = "";
        private int relationsPageIndex, relationsTabIndex, relationsSortIndex;
        private bool relationsMutualOnly = true;
        private Action<string> relationsAdd;
        private Action<FriendDto> relationsDetail, relationsWatch, relationsJoin, relationsRemove;
        private Action<FriendRequestDto> relationsAccept, relationsReject;
        private static Sprite relationsBackground;

        public void NetworkFriends(FriendsDto data, Action<string> add, Action<FriendDto> detail,
            Action<FriendDto> watch, Action<FriendDto> join, Action<FriendRequestDto> accept,
            Action<FriendRequestDto> reject, Action<FriendDto> remove, UnityAction refresh, UnityAction back)
        {
            relationsSocialMode=false;
            networkButtonStates.Clear(); networkList=null; networkHudStatus=null;
            Clear();
            // Content respects the notch, while the page colour must cover
            // the whole display instead of exposing the previous camera.
            var backdrop=Box(root.transform,"RelationsBackdrop",Vector2.zero,Vector2.zero,Color.white);
            backdrop.anchorMin=Vector2.zero; backdrop.anchorMax=Vector2.one;
            backdrop.offsetMin=backdrop.offsetMax=Vector2.zero;
            backdrop.GetComponent<Image>().sprite=RelationsBackground(); backdrop.GetComponent<Image>().raycastTarget=false;
            backdrop.SetAsFirstSibling(); homeBackdrop=backdrop.gameObject;
            page.GetComponent<Image>().sprite=RelationsBackground();
            page.GetComponent<Image>().color=Color.white;
            relationsLayout=new GameObject("RelationsLayout",typeof(RectTransform),typeof(HomeLayoutFit)).GetComponent<RectTransform>();
            relationsLayout.SetParent(page,false); relationsLayout.sizeDelta=new Vector2(1600,720);
            relationsLayout.GetComponent<HomeLayoutFit>().Fit();
            relationsData=data;
            relationsAdd=add; relationsDetail=detail; relationsWatch=watch; relationsJoin=join;
            relationsAccept=accept; relationsReject=reject; relationsRemove=remove;

            RelationsTab(0,"RelationsFollowing","关注",512,0);
            RelationsTab(1,"RelationsFans","粉丝",800,1);
            RelationsTab(2,"RelationsOfficial","官方认证",1088,2);
            RelationsBox(relationsLayout,"Divider",656,56,2,69,RelationsMuted);
            RelationsBox(relationsLayout,"Divider",944,56,2,69,RelationsMuted);
            var requests=RelationsButton(relationsLayout,"RelationsRequests","»",1195,54,54,54,ShowRelationsRequests,
                new Color(.95f,1f,.82f,.72f),RelationsInk,37);
            requests.gameObject.AddComponent<Outline>().effectColor=new Color(.55f,.66f,.37f,.28f);
            var find=RelationsButton(relationsLayout,"RelationsFind","找朋友",1328,54,150,54,ShowRelationsFind,
                new Color(.95f,1f,.82f,.72f),RelationsInk,26);
            RelationsPerson(find.transform,-49,6,.65f,RelationsInk);
            var addCircle=Box(find.transform,"FindAdd",new Vector2(-37,-7),new Vector2(18,18),RelationsInk);
            addCircle.GetComponent<Image>().sprite=CircleSprite(); addCircle.GetComponent<Image>().raycastTarget=false;
            var addCenter=Box(addCircle,"Center",Vector2.zero,new Vector2(14,14),new Color(.94f,1f,.82f));
            addCenter.GetComponent<Image>().sprite=CircleSprite(); addCenter.GetComponent<Image>().raycastTarget=false;
            Box(addCenter,"Plus",Vector2.zero,new Vector2(9,2),RelationsInk).GetComponent<Image>().raycastTarget=false;
            Box(addCenter,"Plus",Vector2.zero,new Vector2(2,9),RelationsInk).GetComponent<Image>().raycastTarget=false;
            find.GetComponentInChildren<Text>().rectTransform.anchoredPosition=new Vector2(17,0);
            find.GetComponentInChildren<Text>().rectTransform.sizeDelta=new Vector2(110,46);
            networkStatus=RelationsText(relationsLayout,"",278,52,230,76,17,RelationsInk);
            networkStatus.gameObject.name="RelationsStatus";

            RelationsBox(relationsLayout,"SearchSortBar",800,129,1192,44,new Color(.70f,.78f,.56f,.72f));
            relationsSearch=RelationsField("RelationsSearch","搜索",438,129,468,42,relationsQuery);
            relationsSearch.textComponent.alignment=TextAnchor.MiddleCenter;
            ((Text)relationsSearch.placeholder).alignment=TextAnchor.MiddleCenter;
            RelationsText(relationsLayout,"排序:",1118,129,76,42,25,RelationsInk);
            var sort=RelationsButton(relationsLayout,"RelationsSort","",1272,129,246,42,()=> {
                relationsSortIndex=1-relationsSortIndex; relationsPageIndex=0; DrawRelationsRows();
            },new Color(.55f,.65f,.43f,.74f),Color.white,25);
            relationsSortLabel=sort.GetComponentInChildren<Text>();
            relationsSortLabel.rectTransform.anchoredPosition=new Vector2(-16,0);
            RelationsChevron(sort.transform,96,0,13,false,new Color(.95f,1f,.84f),true);
            RelationsBox(relationsLayout,"ColumnHeader",800,168,1192,36,new Color(.78f,.93f,.62f,.7f));
            RelationsText(relationsLayout,"用户名",382,168,260,34,22,RelationsInk);
            RelationsText(relationsLayout,"段位",724,168,260,34,22,RelationsInk);
            relationsActivityColumn=RelationsText(relationsLayout,"最近动态",980,168,228,34,22,RelationsInk);
            RelationsText(relationsLayout,"状态",1160,168,150,34,22,RelationsInk);
            relationsRows=RelationsBox(relationsLayout,"RelationsRows",800,423,1192,474,Color.clear);
            relationsRows.GetComponent<Image>().raycastTarget=false;

            var filter=RelationsBox(relationsLayout,"RelationsMutualOnly",230,689,49,49,RelationsRowDark);
            SettingsPanel.Round(filter.GetComponent<Image>());
            var toggle=filter.gameObject.AddComponent<Toggle>(); relationsMutualToggle=toggle; toggle.targetGraphic=filter.GetComponent<Image>();
            var check=Label(filter,"✓",Vector2.zero,new Vector2(44,44),32,new Color(.89f,1f,.72f));
            toggle.graphic=check; toggle.isOn=relationsMutualOnly;
            toggle.onValueChanged.AddListener(value=> { relationsMutualOnly=value; relationsPageIndex=0; DrawRelationsRows(); });
            RelationsText(relationsLayout,"只显示互相关注",359,690,236,46,26,RelationsInk).name="RelationsMutualLabel";
            relationsPrevious=RelationsButton(relationsLayout,"RelationsPreviousPage","",631,690,72,50,()=> {
                if(relationsSocialMode&&relationsSocialPage!=null) { RequestSocialRelationsPage(-1); return; }
                relationsPageIndex--; DrawRelationsRows();
            },Color.clear,RelationsInk);
            RelationsChevron(relationsPrevious.transform,0,0,24,true,RelationsInk);
            relationsPageLabel=RelationsText(relationsLayout,"1/1",800,690,160,46,28,RelationsInk);
            relationsNext=RelationsButton(relationsLayout,"RelationsNextPage","",969,690,72,50,()=> {
                if(relationsSocialMode&&relationsSocialPage!=null) { RequestSocialRelationsPage(1); return; }
                relationsPageIndex++; DrawRelationsRows();
            },Color.clear,RelationsInk);
            RelationsChevron(relationsNext.transform,0,0,24,false,RelationsInk);
            var backButton=RelationsButton(relationsLayout,"RelationsBack","返回",1510,690,148,52,back,Color.clear,RelationsInk,27);
            backButton.GetComponentInChildren<Text>().rectTransform.anchoredPosition=new Vector2(-18,0);
            RelationsChevron(backButton.transform,48,0,20,true,RelationsInk);
            // A data refresh redraws only rows. Search text, focus, page, and a
            // modal stay intact during the application's five-second polling.
            relationsSearch.onValueChanged.AddListener(value=> { relationsQuery=value; relationsPageIndex=0; DrawRelationsRows(); });
            DrawRelationsRows();
        }

        public void UpdateNetworkFriends(FriendsDto data)
        {
            if(relationsLayout==null||!relationsLayout.gameObject.activeInHierarchy) return;
            relationsData=data; DrawRelationsRows();
        }

        private void RelationsTab(int index,string name,string title,float x,int icon)
        {
            var button=RelationsButton(relationsLayout,name,"",x,52,228,98,()=> {
                if(index!=1) relationsVisibleNewFollowers.Clear();
                relationsTabIndex=index; relationsPageIndex=0; DrawRelationsRows();
                if(relationsSocialMode) { if(relationsSocialPage!=null) relationsSocialPage(index,0); NotifyVisibleFans(); }
            },Color.clear,RelationsInk);
            relationsTabButtons[index]=button;
            var group=Box(button.transform,"TabIcon",new Vector2(0,26),new Vector2(62,37),Color.clear);
            group.GetComponent<Image>().raycastTarget=false;
            if(icon==0) { RelationsPerson(group,-6,-1,.9f,RelationsInk); RelationsPerson(group,12,-1,.65f,RelationsInk); }
            else if(icon==1) {
                for(int i=0;i<5;i++) RelationsPerson(group,(i-2)*10,-Mathf.Abs(i-2)*2,.65f,RelationsInk);
            } else {
                RelationsPerson(group,0,-1,.95f,RelationsInk);
                var seal=Box(group,"Certification",new Vector2(12,-9),new Vector2(18,18),RelationsInk);
                seal.GetComponent<Image>().sprite=CircleSprite(); seal.GetComponent<Image>().raycastTarget=false;
                Label(seal,"V",Vector2.zero,new Vector2(16,16),12,new Color(.91f,1f,.77f));
            }
            relationsTabIcons[index]=group.GetComponent<Image>();
            relationsTabLabels[index]=Label(button.transform,title,new Vector2(0,-10),new Vector2(220,32),25,RelationsInk);
            var count=Label(button.transform,index==0?"互关 0":"—",new Vector2(0,-38),new Vector2(220,29),23,RelationsMuted);
            count.gameObject.name="RelationsCount"; relationsTabCounts[index]=count;
            if(index==0) relationsFollowingCount=count;
        }

        public void NetworkSocialRelations(SocialRelationsDto data,Action<SocialPlayerDto> detail,
            Action<SocialPlayerDto,bool> follow,Action<string> search,UnityAction refresh,UnityAction back,
            int initialTab=0,UnityAction fansViewed=null,Action<int,int> pageChanged=null)
        {
            relationsTabIndex=Mathf.Clamp(initialTab,0,1); relationsPageIndex=0; relationsMutualOnly=false;
            NetworkFriends(null,null,null,null,null,null,null,null,refresh,back);
            relationsSocialMode=true; relationsSocialData=data; relationsActivityReceivedAt=Time.realtimeSinceStartupAsDouble;
            relationsSocialDetail=detail; relationsSocialFollow=follow;
            relationsSocialSearch=search; relationsSocialPage=pageChanged; relationsFansViewed=fansViewed;
            relationsFansAcknowledgedPage=null; relationsVisibleNewFollowers.Clear();
            relationsTabButtons[2].gameObject.SetActive(false);
            relationsTabButtons[0].GetComponent<RectTransform>().anchoredPosition=new Vector2(560,-52);
            relationsTabButtons[1].GetComponent<RectTransform>().anchoredPosition=new Vector2(850,-52);
            foreach(Transform child in relationsLayout) if(child.name=="Divider") child.gameObject.SetActive(false);
            RelationsBox(relationsLayout,"SocialTabDivider",705,56,2,69,RelationsMuted).GetComponent<Image>().raycastTarget=false;
            var requests=relationsLayout.Find("RelationsRequests"); if(requests!=null) requests.gameObject.SetActive(false);
            relationsSearch.SetTextWithoutNotify(""); relationsQuery="";
            ((Text)relationsSearch.placeholder).text="筛选当前页";
            var searchIcon=relationsSearch.transform.Find("SearchIcon") as RectTransform; if(searchIcon!=null) searchIcon.anchoredPosition=new Vector2(-113,0);
            if(relationsMutualToggle!=null) relationsMutualToggle.SetIsOnWithoutNotify(false);
            var filterLabel=relationsLayout.Find("RelationsMutualLabel"); if(filterLabel!=null) filterLabel.GetComponent<Text>().text="只显示本页互关";
            DrawRelationsRows(); NotifyVisibleFans();
        }

        public void UpdateNetworkSocialRelations(SocialRelationsDto data)
        {
            if(!relationsSocialMode||relationsLayout==null||!relationsLayout.gameObject.activeInHierarchy) return;
            relationsSocialData=data; relationsActivityReceivedAt=Time.realtimeSinceStartupAsDouble; DrawRelationsRows(); NotifyVisibleFans();
        }

        private void RequestSocialRelationsPage(int direction)
        {
            int offset=relationsTabIndex==1?(relationsSocialData?.followersOffset??0):(relationsSocialData?.followingOffset??0);
            int limit=relationsSocialData!=null&&relationsSocialData.limit>0?relationsSocialData.limit:RelationsPageSize;
            relationsSocialPage?.Invoke(relationsTabIndex,Mathf.Max(0,offset+direction*limit));
        }

        private void NotifyVisibleFans()
        {
            if(!relationsSocialMode||relationsTabIndex!=1||relationsSocialData==null||relationsFansViewed==null) return;
            var ids=new List<string>();
            foreach(var player in relationsSocialData.followers??new SocialPlayerDto[0])
                if(player!=null&&player.isNew&&!string.IsNullOrEmpty(player.eventId)) ids.Add(player.eventId);
            if(ids.Count==0) return;
            string key=string.Join("|",ids);
            if(key==relationsFansAcknowledgedPage) return;
            relationsFansAcknowledgedPage=key; relationsFansViewed();
        }

        private void DrawRelationsRows()
        {
            if(relationsRows==null) return;
            if(relationsSocialMode) { DrawSocialRelationsRows(); return; }
            for(int i=relationsRows.childCount-1;i>=0;i--) {
                var child=relationsRows.GetChild(i).gameObject; child.SetActive(false); UnityEngine.Object.Destroy(child);
            }
            for(int i=0;i<3;i++) {
                var color=i==relationsTabIndex?RelationsInk:RelationsMuted;
                relationsTabLabels[i].color=color;
                foreach(var image in relationsTabIcons[i].GetComponentsInChildren<Image>())
                    if(image!=relationsTabIcons[i]) image.color=color;
            }
            var friends=new List<FriendDto>();
            if(relationsTabIndex==0) foreach(var friend in relationsData?.friends??new FriendDto[0]) {
                if(friend==null) continue;
                string query=(relationsQuery??"").Trim();
                if(query.Length>0&&(friend.nickname??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)<0&&
                    (friend.username??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)<0) continue;
                // All currently returned accepted friendships are reciprocal.
                // Pending requests never masquerade as follows or followers.
                friends.Add(friend);
            }
            friends.Sort((a,b)=> {
                int byStatus=relationsSortIndex==0?RelationsStatusOrder(a.status).CompareTo(RelationsStatusOrder(b.status)):0;
                return byStatus!=0?byStatus:string.Compare(a.nickname??a.username,b.nickname??b.username,StringComparison.OrdinalIgnoreCase);
            });
            bool loaded=relationsData!=null;
            relationsFollowingCount.text=loaded?"互关 "+(relationsData.friends?.Length??0):"—";
            relationsSortLabel.text=relationsSortIndex==0?"按在线状态":"按昵称";
            int pages=Mathf.Max(1,(friends.Count+RelationsPageSize-1)/RelationsPageSize);
            if(loaded||relationsTabIndex!=0) relationsPageIndex=Mathf.Clamp(relationsPageIndex,0,pages-1);
            relationsPageLabel.text=loaded||relationsTabIndex!=0?(relationsPageIndex+1)+"/"+pages:"…";
            relationsPrevious.interactable=loaded&&relationsPageIndex>0;
            relationsNext.interactable=loaded&&relationsPageIndex+1<pages;
            for(int i=0;i<RelationsPageSize;i++) {
                int item=relationsPageIndex*RelationsPageSize+i;
                var row=Box(relationsRows,item<friends.Count?"RelationsFriendRow"+item:"RelationsEmptyRow"+i,
                    new Vector2(0,202-i*68),new Vector2(1192,66),i%2==0?RelationsRowDark:RelationsRowLight);
                SettingsPanel.Round(row.GetComponent<Image>());
                if(item<friends.Count) RelationsFriendRow(row,friends[item]);
            }
            if(friends.Count==0) {
                string empty=relationsTabIndex==1?"粉丝功能暂未开放":relationsTabIndex==2?"官方认证名单暂未开放":
                    !loaded?"正在读取好友…":string.IsNullOrWhiteSpace(relationsQuery)?"暂无互关好友，点击右上角找朋友":"没有找到匹配的好友";
                Label(relationsRows,empty,new Vector2(0,202),new Vector2(1060,52),23,new Color(.92f,1f,.82f));
            }
        }

        private void DrawSocialRelationsRows()
        {
            for(int i=relationsRows.childCount-1;i>=0;i--) {
                var child=relationsRows.GetChild(i).gameObject; child.SetActive(false); UnityEngine.Object.Destroy(child);
            }
            for(int i=0;i<2;i++) {
                var color=i==relationsTabIndex?RelationsInk:RelationsMuted; relationsTabLabels[i].color=color;
                foreach(var image in relationsTabIcons[i].GetComponentsInChildren<Image>()) if(image!=relationsTabIcons[i]) image.color=color;
            }
            bool loaded=relationsSocialData!=null;
            relationsTabCounts[0].text=loaded?relationsSocialData.followingCount.ToString():"—";
            relationsTabCounts[1].text=loaded?relationsSocialData.followersCount.ToString():"—";
            if(loaded&&relationsSocialData.unreadFollowers>0) relationsTabCounts[1].text+="  NEW";
            relationsSortLabel.text=relationsSortIndex==0?"按在线状态":"按昵称";
            relationsActivityColumn.text="最近动态";
            var source=relationsTabIndex==1?relationsSocialData?.followers:relationsSocialData?.following;
            var players=new List<SocialPlayerDto>(); string query=(relationsQuery??"").Trim();
            foreach(var player in source??new SocialPlayerDto[0]) {
                if(relationsTabIndex==1&&player!=null&&player.isNew&&!string.IsNullOrEmpty(player.eventId)) relationsVisibleNewFollowers.Add(player.eventId);
                if(player==null||(relationsMutualOnly&&!player.mutual)) continue;
                if(query.Length>0&&(player.nickname??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)<0&&
                    (player.username??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)<0) continue;
                players.Add(player);
            }
            players.Sort((a,b)=> {
                int status=relationsSortIndex==0?RelationsStatusOrder(a.status).CompareTo(RelationsStatusOrder(b.status)):0;
                return status!=0?status:string.Compare(a.nickname??a.username,b.nickname??b.username,StringComparison.OrdinalIgnoreCase);
            });
            int total=relationsTabIndex==1?(relationsSocialData?.followersCount??0):(relationsSocialData?.followingCount??0);
            int offset=relationsTabIndex==1?(relationsSocialData?.followersOffset??0):(relationsSocialData?.followingOffset??0);
            int limit=relationsSocialData!=null&&relationsSocialData.limit>0?relationsSocialData.limit:RelationsPageSize;
            int pages=Mathf.Max(1,(total+limit-1)/limit); relationsPageIndex=offset/limit;
            relationsPageLabel.text=loaded?(relationsPageIndex+1)+"/"+pages:"…";
            relationsPrevious.interactable=loaded&&relationsSocialPage!=null&&offset>0;
            relationsNext.interactable=loaded&&relationsSocialPage!=null&&offset+limit<total;
            for(int i=0;i<RelationsPageSize;i++) {
                var row=Box(relationsRows,i<players.Count?"RelationsSocialRow"+i:"RelationsEmptyRow"+i,
                    new Vector2(0,202-i*68),new Vector2(1192,66),i%2==0?RelationsRowDark:RelationsRowLight);
                SettingsPanel.Round(row.GetComponent<Image>());
                if(i<players.Count) SocialRelationsRow(row,players[i]);
            }
            if(players.Count==0) {
                string empty=!loaded?"正在读取关系…":query.Length>0?"当前页没有匹配的用户":relationsMutualOnly?"当前页没有互关好友":
                    relationsTabIndex==1?"暂无粉丝":"暂无关注，点击右上角找朋友";
                Label(relationsRows,empty,new Vector2(0,202),new Vector2(1060,52),23,new Color(.92f,1f,.82f));
            }
        }

        private void SocialRelationsRow(RectTransform row,SocialPlayerDto player)
        {
            var profile=Box(row,"SocialProfile",new Vector2(-357,0),new Vector2(420,64),Color.clear);
            var profileButton=profile.gameObject.AddComponent<Button>(); profileButton.targetGraphic=profile.GetComponent<Image>();
            profileButton.onClick.AddListener(()=>relationsSocialDetail?.Invoke(player));
            var frame=Box(profile,"AvatarFrame",new Vector2(-163,0),new Vector2(57,57),new Color(.94f,1f,.81f));
            frame.GetComponent<Image>().sprite=CircleSprite(); frame.GetComponent<Image>().raycastTarget=false;
            var avatar=HomeBall(profile,"FriendAvatar",-163,0,50);avatar.raycastTarget=false;SetAccountAvatar(avatar,player.avatarSkinId);
            if(relationsTabIndex==1&&(player.isNew||(!string.IsNullOrEmpty(player.eventId)&&relationsVisibleNewFollowers.Contains(player.eventId)))) {
                var badge=Box(row,"FollowerNew",new Vector2(-571,24),new Vector2(44,18),new Color(1f,.88f,.28f));
                SettingsPanel.Round(badge.GetComponent<Image>()); badge.GetComponent<Image>().raycastTarget=false;
                Label(badge,"NEW",Vector2.zero,new Vector2(42,18),13,new Color(.23f,.32f,.16f)).fontStyle=FontStyle.Bold;
            }
            if(player.mutual) {
                var badge=Box(profile,"MutualBadge",new Vector2(-184,-20),new Vector2(27,18),new Color(.43f,.87f,.17f));
                SettingsPanel.Round(badge.GetComponent<Image>()); badge.GetComponent<Image>().raycastTarget=false;
                Box(badge,"MutualUpper",new Vector2(0,3),new Vector2(16,2),Color.white).GetComponent<Image>().raycastTarget=false;
                Box(badge,"MutualLower",new Vector2(0,-3),new Vector2(16,2),Color.white).GetComponent<Image>().raycastTarget=false;
                RelationsChevron(badge,7,3,5,false,Color.white); RelationsChevron(badge,-7,-3,5,true,Color.white);
            }
            var nickname=Label(profile,player.nickname??player.username,new Vector2(8,9),new Vector2(260,31),23,new Color(.96f,1f,.86f));
            nickname.alignment=TextAnchor.MiddleLeft; nickname.resizeTextForBestFit=true; nickname.resizeTextMinSize=15; nickname.resizeTextMaxSize=23;
            Label(profile,"@"+player.username,new Vector2(8,-19),new Vector2(260,23),15,new Color(.83f,.91f,.72f)).alignment=TextAnchor.MiddleLeft;
            var rank=Label(row,string.IsNullOrWhiteSpace(player.rankLabel)?"—":player.rankLabel,new Vector2(-76,0),new Vector2(260,44),22,Color.white);
            rank.name="RelationsRank";rank.alignment=TextAnchor.MiddleLeft;RankBadge.Attach(rank);
            long activityNow=relationsSocialData!=null&&relationsSocialData.asOf>0?
                relationsSocialData.asOf+(long)(Math.Max(0,Time.realtimeSinceStartupAsDouble-relationsActivityReceivedAt)*1000):
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var activity=Label(row,RelationsRecentActivity(player,activityNow),new Vector2(180,0),new Vector2(228,44),20,new Color(.89f,.95f,.78f));
            activity.name="RelationsRecentActivity";activity.supportRichText=false;
            activity.resizeTextForBestFit=true;activity.resizeTextMinSize=16;activity.resizeTextMaxSize=20;
            Label(row,RelationsState(player.status),new Vector2(352,0),new Vector2(108,44),21,new Color(.91f,1f,.77f));
            string action=player.mutual?"已互关":player.isFollowing?"已关注":relationsTabIndex==1?"回关":"关注";
            var follow=Button(row,action,new Vector2(483,0),new Vector2(150,42),()=>relationsSocialFollow?.Invoke(player,!player.isFollowing));
            follow.name="SocialFollow"; follow.GetComponent<Image>().color=player.isFollowing?new Color(.75f,.85f,.60f):RelationsLime;
            follow.GetComponentInChildren<Text>().color=RelationsInk; follow.GetComponentInChildren<Text>().fontSize=22;
            follow.interactable=relationsSocialFollow!=null;
        }

        private static int RelationsStatusOrder(string status)
        { return status=="playing"?0:status=="room"?1:status=="matching"?2:status=="lobby"?3:4; }
        private static string RelationsState(string status)
        { return status=="playing"?"游戏中":status=="room"?"房间中":status=="matching"?"匹配中":status=="lobby"?"在线":"离线"; }

        internal static string RelationsRecentActivity(SocialPlayerDto player,long now)
        {
            if(player==null)return "暂无动态";
            bool online=player.status=="playing"||player.status=="room"||player.status=="matching"||player.status=="lobby";
            if(!online)
            {
                if(player.lastActiveAt<=0||player.lastActiveAt>now)return "暂无动态";
                long age=now-player.lastActiveAt;
                if(age>=30L*86400000)return "好久没上线～";
                return ActivityAge(age)+"在线";
            }
            // A return after at least thirty days is recorded by the server,
            // never inferred from a fresh install or a missing timestamp.
            if(player.returnedAt>0&&player.returnedAt<=now&&now-player.returnedAt<86400000&&
                player.returnedAt>player.latestMatchAt)return ActivityAge(now-player.returnedAt)+"重出江湖了";
            if(player.latestMatchAt>0&&player.latestMatchAt<=now&&player.latestMatchRank>0)
                return ActivityAge(now-player.latestMatchAt)+"获得第"+player.latestMatchRank+"名";
            return player.status=="playing"?"正在比赛":player.status=="matching"?"正在匹配":player.status=="room"?"正在房间中":"暂无对局动态";
        }
        private static string ActivityAge(long milliseconds)
        {
            if(milliseconds<60000)return "刚刚";
            if(milliseconds<3600000)return milliseconds/60000+"分钟前";
            if(milliseconds<86400000)return milliseconds/3600000+"小时前";
            return milliseconds/86400000+"天前";
        }

        private void RelationsFriendRow(RectTransform row,FriendDto friend)
        {
            var frame=Box(row,"AvatarFrame",new Vector2(-520,0),new Vector2(59,59),new Color(.94f,1f,.81f));
            frame.GetComponent<Image>().sprite=CircleSprite();
            var avatar=HomeBall(row,"FriendAvatar",-520,0,51);SetAccountAvatar(avatar,friend.avatarSkinId);
            var profile=avatar.gameObject.AddComponent<Button>(); profile.gameObject.name="详情";
            profile.targetGraphic=avatar; profile.onClick.AddListener(()=>relationsDetail?.Invoke(friend)); avatar.raycastTarget=true;
            var badge=Box(row,"MutualBadge",new Vector2(-548,-21),new Vector2(27,18),new Color(.43f,.87f,.17f));
            SettingsPanel.Round(badge.GetComponent<Image>());
            var upper=Box(badge,"MutualArrow",new Vector2(0,3),new Vector2(16,2),Color.white);
            var lower=Box(badge,"MutualArrow",new Vector2(0,-3),new Vector2(16,2),Color.white);
            upper.GetComponent<Image>().raycastTarget=lower.GetComponent<Image>().raycastTarget=false;
            RelationsChevron(badge,7,3,5,false,Color.white);
            RelationsChevron(badge,-7,-3,5,true,Color.white);
            var nickname=Label(row,friend.nickname??friend.username,new Vector2(-341,8),new Vector2(274,31),24,new Color(.96f,1f,.86f));
            nickname.alignment=TextAnchor.MiddleLeft; nickname.horizontalOverflow=HorizontalWrapMode.Overflow;
            nickname.resizeTextForBestFit=true; nickname.resizeTextMinSize=17; nickname.resizeTextMaxSize=24;
            var username=Label(row,"@"+friend.username,new Vector2(-341,-19),new Vector2(274,23),15,new Color(.83f,.91f,.72f));
            username.alignment=TextAnchor.MiddleLeft;
            var profileArea=Box(row,"FriendProfile",new Vector2(-373,0),new Vector2(395,70),Color.clear);
            profileArea.gameObject.AddComponent<Button>().onClick.AddListener(()=>relationsDetail?.Invoke(friend));
            Label(row,"—",new Vector2(-108,0),new Vector2(150,44),22,new Color(.88f,.95f,.77f));
            string activity=friend.status=="playing"?"正在对局":friend.status=="room"?"等待开局":friend.status=="matching"?"寻找对局":"—";
            Label(row,activity,new Vector2(150,0),new Vector2(210,44),21,new Color(.87f,.94f,.76f));
            Label(row,RelationsState(friend.status),new Vector2(360,0),new Vector2(110,44),22,
                RelationsStatusOrder(friend.status)<4?new Color(.93f,1f,.78f):new Color(.78f,.88f,.65f));
            var chat=Button(row,"私聊",new Vector2(472,0),new Vector2(94,42),()=>NetworkMessage("私聊功能暂未开放"));
            chat.GetComponent<Image>().color=RelationsLime; chat.GetComponentInChildren<Text>().color=RelationsInk;
            var more=Button(row,"…",new Vector2(557,0),new Vector2(62,46),()=>ShowRelationsFriendMenu(friend));
            more.GetComponent<Image>().color=Color.clear; more.GetComponentInChildren<Text>().gameObject.SetActive(false);
            for(int i=0;i<3;i++) {
                var dot=Box(more.transform,"MoreDot",new Vector2((i-1)*10,0),new Vector2(6,6),new Color(.81f,.90f,.68f));
                dot.GetComponent<Image>().sprite=CircleSprite(); dot.GetComponent<Image>().raycastTarget=false;
            }
        }

        private void ShowRelationsFind()
        {
            if(relationsSocialMode)
            {
                NetworkSocialSearch(relationsAddQuery,relationsSocialSearch,relationsSocialFollow,"",null,relationsSocialDetail);
                return;
            }
            var panel=RelationsModal("找朋友",360);
            RelationsModalText(panel,"输入账号，发送好友申请",72,24);
            var field=NetworkField(panel,"RelationsAddUsername","请输入账号",new Vector2(0,0),new Vector2(520,54),relationsAddQuery,false,32);
            field.onValueChanged.AddListener(value=>relationsAddQuery=value);
            field.onEndEdit.AddListener(value=> { if(Input.GetKeyDown(KeyCode.Return)&&!string.IsNullOrWhiteSpace(value)) relationsAdd?.Invoke(value.Trim()); });
            RelationsModalButton(panel,"发送申请",-98,()=> {
                if(string.IsNullOrWhiteSpace(field.text)) { NetworkMessage("请输入要添加的账号"); return; }
                relationsAdd?.Invoke(field.text.Trim());
            });
            field.ActivateInputField();
        }

        private void ShowRelationsFriendMenu(FriendDto friend)
        {
            var panel=RelationsModal(friend.nickname??friend.username,410);
            panel.gameObject.name="NetworkRowFriendOptions";
            RelationsModalButton(panel,"详情",81,()=>relationsDetail?.Invoke(friend));
            if(friend.status=="playing"&&!string.IsNullOrEmpty(friend.roomId))
                RelationsModalButton(panel,"观战",12,()=>relationsWatch?.Invoke(friend));
            else if(friend.status=="room"&&!string.IsNullOrEmpty(friend.roomId))
                RelationsModalButton(panel,"加入房间",12,()=>relationsJoin?.Invoke(friend));
            RelationsModalButton(panel,"删除好友",-92,()=>relationsRemove?.Invoke(friend),new Color(.79f,.89f,.65f));
        }

        private void ShowRelationsRequests()
        {
            var incoming=relationsData?.incoming??new FriendRequestDto[0];
            var outgoing=relationsData?.outgoing??new FriendRequestDto[0];
            var panel=RelationsModal("好友申请",560);
            var viewport=Box(panel,"RequestViewport",new Vector2(0,-16),new Vector2(640,390),Color.clear);
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll=viewport.gameObject.AddComponent<ScrollRect>(); scroll.horizontal=false;
            scroll.movementType=ScrollRect.MovementType.Clamped; scroll.viewport=viewport;
            var content=new GameObject("RequestRows",typeof(RectTransform)).GetComponent<RectTransform>(); content.SetParent(viewport,false);
            content.anchorMin=content.anchorMax=new Vector2(.5f,1); content.pivot=new Vector2(.5f,1);
            content.sizeDelta=new Vector2(640,Mathf.Max(390,(incoming.Length+outgoing.Length+2)*65+12)); scroll.content=content;
            int line=0;
            RelationsRequestTitle(content,"收到的申请  "+incoming.Length,line++);
            foreach(var request in incoming) {
                var row=RelationsRequestRow(content,request,line++);
                var captured=request;
                var accept=Button(row,"接受",new Vector2(176,0),new Vector2(88,40),()=>relationsAccept?.Invoke(captured),true);
                accept.GetComponent<Image>().color=RelationsLime; accept.GetComponentInChildren<Text>().color=RelationsInk;
                Button(row,"拒绝",new Vector2(275,0),new Vector2(88,40),()=>relationsReject?.Invoke(captured));
            }
            RelationsRequestTitle(content,"已发送的申请  "+outgoing.Length,line++);
            foreach(var request in outgoing) {
                var row=RelationsRequestRow(content,request,line++);
                Label(row,"等待回应",new Vector2(222,0),new Vector2(180,44),19,RelationsInk);
            }
            if(incoming.Length+outgoing.Length==0) Label(content,"暂无好友申请",new Vector2(0,-155),new Vector2(540,48),24,RelationsInk);
        }

        private void RelationsRequestTitle(RectTransform content,string text,int index)
        {
            var title=Label(content,text,Vector2.zero,new Vector2(620,44),21,RelationsInk);
            Anchor(title.rectTransform,new Vector2(.5f,1),new Vector2(0,-27-index*65)); title.alignment=TextAnchor.MiddleLeft;
        }
        private RectTransform RelationsRequestRow(RectTransform content,FriendRequestDto request,int index)
        {
            var row=Box(content,"NetworkRowRequest"+index,Vector2.zero,new Vector2(632,59),new Color(.80f,.90f,.68f));
            Anchor(row,new Vector2(.5f,1),new Vector2(0,-27-index*65));
            var name=Label(row,request.nickname+"  @"+request.username,new Vector2(-98,0),new Vector2(420,48),20,RelationsInk);
            name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=15; name.resizeTextMaxSize=20;
            return row;
        }

        private RectTransform RelationsModal(string title,float height)
        {
            CloseHomeModal();
            var dim=Box(relationsLayout,"RelationsModal",Vector2.zero,new Vector2(1600,720),new Color(.23f,.34f,.17f,.43f));
            homeOverlay=dim.gameObject;
            var panel=Box(dim,title,Vector2.zero,new Vector2(720,height),new Color(.91f,1f,.79f));
            SettingsPanel.Round(panel.GetComponent<Image>());
            Label(panel,title,new Vector2(0,height/2-45),new Vector2(610,54),30,RelationsInk);
            var close=Button(panel,"×",new Vector2(316,height/2-35),new Vector2(50,50),()=>CloseHomeModal());
            close.name="RelationsModalClose"; close.GetComponent<Image>().color=Color.clear; close.GetComponentInChildren<Text>().color=RelationsInk;
            relationsModalStatus=Label(panel,"",new Vector2(0,-height/2+28),new Vector2(640,32),17,NetworkRed);
            return panel;
        }
        private void RelationsModalText(RectTransform panel,string value,float y,int size)
        { Label(panel,value,new Vector2(0,y),new Vector2(620,46),size,RelationsInk); }
        private void RelationsModalButton(RectTransform panel,string value,float y,UnityAction action,Color? color=null)
        {
            var button=Button(panel,value,new Vector2(0,y),new Vector2(520,54),action);
            button.GetComponent<Image>().color=color??RelationsLime; button.GetComponentInChildren<Text>().color=RelationsInk;
        }

        private RectTransform RelationsBox(Transform parent,string name,float x,float y,float w,float h,Color color)
        {
            var rect=Box(parent,name,Vector2.zero,new Vector2(w,h),color);
            Anchor(rect,new Vector2(0,1),new Vector2(x,-y)); return rect;
        }
        private Text RelationsText(Transform parent,string value,float x,float y,float w,float h,int size,Color color)
        {
            var text=Label(parent,value,Vector2.zero,new Vector2(w,h),size,color);
            Anchor(text.rectTransform,new Vector2(0,1),new Vector2(x,-y)); return text;
        }
        private Button RelationsButton(Transform parent,string name,string value,float x,float y,float w,float h,
            UnityAction action,Color color,Color ink,int size=24)
        {
            var rect=RelationsBox(parent,name,x,y,w,h,color); SettingsPanel.Round(rect.GetComponent<Image>());
            var button=rect.gameObject.AddComponent<Button>(); button.targetGraphic=rect.GetComponent<Image>();
            var colors=button.colors; colors.highlightedColor=Color.white; colors.pressedColor=new Color(.80f,.91f,.68f);
            colors.disabledColor=new Color(1,1,1,.35f); button.colors=colors;
            Label(rect,value,Vector2.zero,new Vector2(w-12,h-6),size,ink);
            if(action!=null) button.onClick.AddListener(action); button.interactable=action!=null; return button;
        }
        private InputField RelationsField(string name,string placeholder,float x,float y,float w,float h,string value)
        {
            var rect=RelationsBox(relationsLayout,name,x,y,w,h,new Color(.55f,.66f,.42f,.8f));
            SettingsPanel.Round(rect.GetComponent<Image>());
            var field=rect.gameObject.AddComponent<InputField>(); field.targetGraphic=rect.GetComponent<Image>(); field.characterLimit=64;
            var text=Label(rect,"",Vector2.zero,new Vector2(w-35,h-4),26,new Color(.95f,1f,.84f));
            var hint=Label(rect,placeholder,Vector2.zero,new Vector2(w-35,h-4),26,new Color(.91f,.98f,.78f));
            field.textComponent=text; field.placeholder=hint; field.text=value;
            var icon=Box(rect,"SearchIcon",new Vector2(-57,0),new Vector2(28,28),new Color(.93f,1f,.79f));
            icon.GetComponent<Image>().sprite=Art("Home/classic_ring"); icon.GetComponent<Image>().raycastTarget=false;
            var handle=Box(icon,"Handle",new Vector2(12,-12),new Vector2(13,3),new Color(.93f,1f,.79f));
            handle.localRotation=Quaternion.Euler(0,0,-45); handle.GetComponent<Image>().raycastTarget=false;
            field.onValueChanged.AddListener(query=>icon.gameObject.SetActive(string.IsNullOrEmpty(query)));
            icon.gameObject.SetActive(string.IsNullOrEmpty(value)); return field;
        }
        private void RelationsPerson(Transform parent,float x,float y,float scale,Color color)
        {
            var head=Box(parent,"Head",new Vector2(x,y+11*scale),new Vector2(15,17)*scale,color);
            head.GetComponent<Image>().sprite=CircleSprite(); head.GetComponent<Image>().raycastTarget=false;
            var body=Box(parent,"Body",new Vector2(x,y-7*scale),new Vector2(27,18)*scale,color);
            SettingsPanel.Round(body.GetComponent<Image>()); body.GetComponent<Image>().raycastTarget=false;
        }
        private void RelationsChevron(Transform parent,float x,float y,float size,bool left,Color color,bool down=false)
        {
            for(int i=0;i<2;i++) {
                var bar=Box(parent,"Chevron",new Vector2(x+(down?(i==0?-1:1)*size*.32f:0),
                    y+(down?0:(i==0?1:-1)*size*.32f)),new Vector2(size,Mathf.Max(3,size*.23f)),color);
                bar.localRotation=Quaternion.Euler(0,0,down?(i==0?-45:45):(left?(i==0?45:-45):(i==0?-45:45)));
                bar.GetComponent<Image>().raycastTarget=false;
            }
        }
        private static Sprite RelationsBackground()
        {
            if(relationsBackground!=null) return relationsBackground;
            var texture=new Texture2D(128,64,TextureFormat.RGBA32,false); var pixels=new Color[128*64];
            for(int y=0;y<64;y++) for(int x=0;x<128;x++) {
                float v=y/63f,u=x/127f;
                var color=Color.Lerp(new Color(.83f,1f,.80f),new Color(.89f,1f,.77f),v);
                float glow=Mathf.Exp(-((u-.38f)*(u-.38f)*30+(v-.87f)*(v-.87f)*24))*.18f;
                pixels[y*128+x]=Color.Lerp(color,new Color(.99f,1f,.66f),glow);
            }
            texture.SetPixels(pixels); texture.Apply(); texture.wrapMode=TextureWrapMode.Clamp;
            relationsBackground=Sprite.Create(texture,new Rect(0,0,128,64),new Vector2(.5f,.5f),100);
            return relationsBackground;
        }
    }
}
