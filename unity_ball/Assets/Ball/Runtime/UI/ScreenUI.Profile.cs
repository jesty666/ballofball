using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private RectTransform profileBody;
        private Text profileNickname,profileUsername;
        private Button profileHomeNav,profileGameNav,profileDataTab,profileHistoryTab;
        private int profileSection,profileGameSection,profileOffset,profileLimit=4;
        private int? profileTotal;
        private bool profileLoaded;
        private bool profileHistoryLoaded;
        private string profileNameValue,profileUsernameValue;
        private ProfileDto profileData;
        private string profileTargetId;
        private RectTransform profileIdentity;
        private Action<bool> profileFollow,profileLike;
        private UnityAction profileJoinGame,profileWatchGame;
        private readonly string[] profileStatValues=new string[8];
        private string[][] profileRecordValues=new string[0][];
        private Action<int> profileLoadHistory;
        private static readonly string[] ProfileStatTitles={"总场次","完赛场次","冠军次数","最高结算积分","吞噬球体","淘汰玩家","累计存活","最佳完赛名次"};

        public void NetworkProfile(ProfileDto profile,Action<int> historyOffset,UnityAction back,
            Action<bool> follow=null,Action<bool> like=null,UnityAction joinGame=null,UnityAction watchGame=null)
        {
            profileMessages=null; profileData=null; profileTargetId=profile==null?null:profile.accountId;
            profileFollow=follow; profileLike=like;
            profileJoinGame=joinGame;profileWatchGame=watchGame;
            BuildNetworkProfile(profile==null?null:profile.nickname,profile==null?null:profile.username,historyOffset,back);
            UpdateNetworkProfile(profile);
        }

        public void UpdateNetworkProfile(ProfileDto profile)
        {
            if(profileBody==null||!profileBody.gameObject.activeInHierarchy) return;
            if(profile!=null&&profileTargetId!=null&&profile.accountId!=profileTargetId) return;
            if(profile!=null) profileTargetId=profile.accountId;
            profileData=profile; profileLoaded=profile!=null; profileHistoryLoaded=profile!=null&&!profile.isSummaryOnly&&profile.history!=null;
            if(profile!=null&&profile.isSummaryOnly&&profileSection==1) profileSection=0;
            profileNameValue=profile==null?null:profile.nickname; profileUsernameValue=profile==null?null:profile.username;
            profileNickname.text=ProfileText(profileNameValue);
            profileUsername.text=string.IsNullOrWhiteSpace(profileUsernameValue)?"--":"@"+profileUsernameValue;
            if(profile!=null&&profile.rank!=null) profileUsername.text+=" · "+profile.rank.label;
            RankBadge.AttachComposite(profileUsername,profile?.rank?.label,
                (string.IsNullOrWhiteSpace(profileUsernameValue)?"--":"@"+profileUsernameValue)+" · ",rank:profile?.rank);
            Array.Clear(profileStatValues,0,profileStatValues.Length);
            var stats=profile!=null&&!profile.isSummaryOnly?profile.statistics:null;
            if(stats!=null)
            {
                profileStatValues[0]=stats.recordedMatches.ToString(); profileStatValues[1]=stats.completedMatches.ToString();
                profileStatValues[2]=stats.wins.ToString();
                profileStatValues[3]=stats.hasLargestFinalMass?ProfileNumber(stats.largestFinalMass):null;
                profileStatValues[4]=stats.hasBodyIngestions?stats.bodyIngestions.ToString():null;
                profileStatValues[5]=stats.hasPlayerEliminations?stats.playerEliminations.ToString():null;
                profileStatValues[6]=stats.hasAliveSeconds?ProfileDuration(stats.aliveSeconds):null;
                profileStatValues[7]=stats.hasBestCompletedRank&&stats.bestCompletedRank>0?stats.bestCompletedRank.ToString():null;
            }
            var history=profile!=null&&!profile.isSummaryOnly?profile.history:null;
            profileOffset=history==null?0:history.offset; profileLimit=history==null?4:Mathf.Max(1,history.limit);
            profileTotal=history==null?(int?)null:history.total;
            var records=history?.records??new HistoryEntryDto[0];
            profileRecordValues=new string[records.Length][];
            for(int index=0;index<records.Length;index++)
            {
                var entry=records[index];
                if(entry==null) { profileRecordValues[index]=new string[7]; continue; }
                string nickname=ProfileText(entry.nickname)+(entry.outcome=="left"?"\n提前离场":"");
                string mode=(entry.source=="matchmaking"?"匹配":entry.source=="custom"?"自建":"--")+" · "+
                    (entry.mode=="teams"?"团战":entry.mode=="free"?"自由":"--");
                string rank=entry.hasRank&&entry.rank>0?entry.rank+(entry.rankScope=="team"?"队":"名"):null;
                profileRecordValues[index]=new[] {nickname,mode,rank,entry.hasFinalMass?ProfileNumber(entry.finalMass):null,
                    entry.hasBodyIngestions?entry.bodyIngestions.ToString():null,
                    entry.hasAliveSeconds?ProfileDuration(entry.aliveSeconds):null,entry.hasEndedAt?ProfileDate(entry.endedAtUnixMs):null};
            }
            UpdateProfileAvatar();
            DrawProfileContent();
            if(profileGameNav!=null) profileGameNav.interactable=profile!=null&&!profile.isSummaryOnly;
            if(profileSection==2&&profileMessages==null&&profile!=null)profileMessagesLoad?.Invoke(0);
        }

        private void BuildNetworkProfile(string nickname,string username,Action<int> loadHistory,UnityAction back)
        {
            NetworkPage("个人资料",string.IsNullOrWhiteSpace(username)?"":"@"+username,back);
            profileSection=profileGameSection=0; profileOffset=0; profileTotal=null; profileLoaded=false;
            profileLoadHistory=loadHistory; profileNameValue=nickname; profileUsernameValue=username;
            Array.Clear(profileStatValues,0,profileStatValues.Length); profileRecordValues=new string[0][];
            var sidebar=Box(networkLayout,"ProfileSidebar",new Vector2(-492,-30),new Vector2(136,510),new Color(.70f,.83f,.55f,.62f));
            SettingsPanel.Round(sidebar.GetComponent<Image>()); sidebar.GetComponent<Image>().raycastTarget=false;
            profileHomeNav=NetworkButton(networkLayout,"首页",new Vector2(-492,168),new Vector2(120,60),()=> {
                profileSection=0; DrawProfileContent();
            },true);
            profileHomeNav.name="ProfileHomeNav";
            profileGameNav=NetworkButton(networkLayout,"游戏",new Vector2(-492,90),new Vector2(120,60),()=> {
                profileSection=1; DrawProfileContent();
            });
            profileGameNav.name="ProfileGameNav";
            profileMessageNav=NetworkButton(networkLayout,"留言",new Vector2(-492,12),new Vector2(120,60),()=>{
                profileSection=2;DrawProfileContent();profileMessagesLoad?.Invoke(0);
            });
            profileMessageNav.name="ProfileMessageNav";
            var identity=Box(networkLayout,"ProfileIdentity",new Vector2(80,160),new Vector2(960,130),new Color(.91f,.99f,.78f,.86f));
            profileIdentity=identity;
            SettingsPanel.Round(identity.GetComponent<Image>()); identity.GetComponent<Image>().raycastTarget=false;
            var frame=Box(identity,"ProfileAvatarFrame",new Vector2(-394,0),new Vector2(98,98),new Color(.98f,1f,.87f));
            frame.GetComponent<Image>().sprite=CircleSprite(); frame.GetComponent<Image>().raycastTarget=false;
            profileAvatar=HomeBall(identity,"ProfileAvatar",-394,0,86);
            profileAvatarButton=ProfileAvatarButton(profileAvatar);
            profileNickname=NetworkText(identity,ProfileText(nickname),new Vector2(-64,23),new Vector2(520,44),32);
            profileNickname.name="ProfileNickname"; profileNickname.alignment=TextAnchor.MiddleLeft;
            profileNickname.resizeTextForBestFit=true; profileNickname.resizeTextMinSize=20; profileNickname.resizeTextMaxSize=32;
            profileUsername=NetworkText(identity,string.IsNullOrWhiteSpace(username)?"--":"@"+username,
                new Vector2(-64,-23),new Vector2(520,34),21,NetworkMuted);
            profileUsername.name="ProfileUsername"; profileUsername.alignment=TextAnchor.MiddleLeft;
            NetworkText(identity,"个人资料",new Vector2(350,0),new Vector2(190,40),21,NetworkMuted);
            profileDataTab=NetworkButton(networkLayout,"详细数据",new Vector2(-164,65),new Vector2(472,44),()=> {
                profileGameSection=0; DrawProfileContent();
            },true);
            profileDataTab.name="ProfileDataTab";
            profileHistoryTab=NetworkButton(networkLayout,"比赛记录",new Vector2(324,65),new Vector2(472,44),()=> {
                profileGameSection=1; DrawProfileContent();
                if(!profileHistoryLoaded) profileLoadHistory?.Invoke(0);
            });
            profileHistoryTab.name="ProfileHistoryTab";
            profileBody=Box(networkLayout,"ProfileContent",new Vector2(80,-130),new Vector2(960,350),Color.clear);
            profileBody.GetComponent<Image>().raycastTarget=false;
            DrawProfileContent();
        }

        private void DrawProfileContent()
        {
            if(profileBody==null||!profileBody.gameObject.activeInHierarchy) return;
            for(int i=profileBody.childCount-1;i>=0;i--)
            { var child=profileBody.GetChild(i).gameObject; child.SetActive(false); UnityEngine.Object.Destroy(child); }
            SetProfileTab(profileHomeNav,profileSection==0); SetProfileTab(profileGameNav,profileSection==1);
            profileIdentity.gameObject.SetActive(profileSection==1);
            SetProfileTab(profileMessageNav,profileSection==2);
            profileBody.anchoredPosition=new Vector2(80,profileSection!=1?-15:-130);
            profileBody.sizeDelta=new Vector2(960,profileSection!=1?550:350);
            profileDataTab.gameObject.SetActive(profileSection==1); profileHistoryTab.gameObject.SetActive(profileSection==1);
            SetProfileTab(profileDataTab,profileGameSection==0); SetProfileTab(profileHistoryTab,profileGameSection==1);
            if(profileSection==2) DrawProfileMessages();
            else if(profileSection==0) DrawProfileHome();
            else if(profileGameSection==0) DrawProfileStatistics();
            else DrawProfileHistory();
        }

        private void SetProfileTab(Button button,bool selected)
        {
            button.GetComponent<Image>().color=selected?NetworkGreen:NetworkPale;
            button.GetComponentInChildren<Text>().color=selected?Color.white:NetworkInk;
        }

        private void DrawProfileHome()
        {
            var card=Box(profileBody,"ProfileHome",Vector2.zero,new Vector2(960,500),new Color(.91f,.99f,.78f,.80f));
            SettingsPanel.Round(card.GetComponent<Image>()); card.GetComponent<Image>().raycastTarget=false;
            var frame=Box(card,"ProfileHomeAvatarFrame",new Vector2(0,128),new Vector2(150,150),new Color(.98f,1f,.87f));
            frame.GetComponent<Image>().sprite=CircleSprite(); frame.GetComponent<Image>().raycastTarget=false;
            var portrait=HomeBall(card,"ProfileHomeAvatar",0,128,136);
            SetAccountAvatar(portrait,profileData?.avatarSkinId??0);
            ProfileAvatarButton(portrait).interactable=profileData!=null&&profileData.isSelf&&profileAvatarSave!=null;
            if(profileLoaded&&!profileData.isSelf&&profileData.game!=null&&profileData.game.status=="playing")
            {
                NetworkText(card,profileData.game.mode=="teams"?"正在团战中":"正在自由对局中",new Vector2(320,190),new Vector2(260,36),20,NetworkMuted);
                if(profileData.game.canWatch)
                {
                    var watch=NetworkButton(card,"观战",new Vector2(320,126),new Vector2(210,50),profileWatchGame);
                    watch.name="ProfileWatchGame";watch.interactable=profileWatchGame!=null;
                }
                if(profileData.game.canJoin)
                {
                    var join=NetworkButton(card,"加入比赛",new Vector2(320,62),new Vector2(210,50),profileJoinGame,true);
                    join.name="ProfileJoinGame";join.interactable=profileJoinGame!=null;
                }
            }
            var name=NetworkText(card,ProfileText(profileNameValue),new Vector2(0,20),new Vector2(850,50),35);
            name.name="ProfileHomeNickname"; name.resizeTextForBestFit=true; name.resizeTextMinSize=22; name.resizeTextMaxSize=35;
            var rankLine=NetworkText(card,(string.IsNullOrWhiteSpace(profileUsernameValue)?"--":"@"+profileUsernameValue)+(profileData?.rank==null?"":" · "+profileData.rank.label),
                new Vector2(0,-24),new Vector2(850,32),20,NetworkMuted);
            RankBadge.AttachComposite(rankLine,profileData?.rank?.label,
                (string.IsNullOrWhiteSpace(profileUsernameValue)?"--":"@"+profileUsernameValue)+" · ",rank:profileData?.rank);
            var signature=NetworkText(card,profileLoaded?(string.IsNullOrWhiteSpace(profileData.signature)?"还没有填写个性签名":profileData.signature):"--",
                new Vector2(0,-73),new Vector2(850,44),23);
            signature.name="ProfileSignature"; signature.resizeTextForBestFit=true; signature.resizeTextMinSize=16; signature.resizeTextMaxSize=23;
            string[] labels={"关注","粉丝","喜欢"};
            string[] values={profileLoaded?profileData.following.ToString():"--",profileLoaded?profileData.followers.ToString():"--",
                profileLoaded?profileData.likes.ToString():"--"};
            for(int index=0;index<3;index++)
            {
                float x=-286+index*286;
                var count=NetworkText(card,values[index],new Vector2(x,-147),new Vector2(220,48),38);
                count.name="ProfileSocialCount"+index;
                NetworkText(card,labels[index],new Vector2(x,-185),new Vector2(220,32),21,NetworkMuted);
                if(index<2) Box(card,"ProfileSocialDivider",new Vector2(x+143,-168),new Vector2(1,76),
                    new Color(.57f,.72f,.41f,.3f)).GetComponent<Image>().raycastTarget=false;
            }
            if(profileLoaded&&!profileData.isSelf)
            {
                var follow=NetworkButton(profileBody,profileData.isMutual?"已互关":profileData.isFollowing?"已关注":profileData.isFollowedBy?"回关":"关注",new Vector2(-164,-252),new Vector2(260,42),
                    ()=>profileFollow?.Invoke(!profileData.isFollowing),true);
                follow.name="ProfileFollow"; follow.interactable=profileFollow!=null;
                var like=NetworkButton(profileBody,profileData.isLiked?"取消喜欢":"喜欢",new Vector2(164,-252),new Vector2(260,42),
                    ()=>profileLike?.Invoke(!profileData.isLiked));
                like.name="ProfileLike"; like.interactable=profileLike!=null;
            }
        }

        private void DrawProfileStatistics()
        {
            for(int i=0;i<ProfileStatTitles.Length;i++)
                ProfileStatCard(i,new Vector2(-360+(i%4)*240,91-(i/4)*178),new Vector2(224,152));
        }

        private void ProfileStatCard(int index,Vector2 position,Vector2 size)
        {
            var card=Box(profileBody,"ProfileStatistic"+index,position,size,new Color(.91f,.99f,.78f,.86f));
            SettingsPanel.Round(card.GetComponent<Image>()); card.GetComponent<Image>().raycastTarget=false;
            NetworkText(card,ProfileStatTitles[index],new Vector2(0,36),new Vector2(size.x-24,38),22,NetworkMuted);
            var value=NetworkText(card,ProfileText(profileStatValues[index]),new Vector2(0,-23),new Vector2(size.x-28,58),34);
            value.name="ProfileStatisticValue"+index; value.resizeTextForBestFit=true; value.resizeTextMinSize=19; value.resizeTextMaxSize=34;
        }

        private void DrawProfileHistory()
        {
            string[] titles={"昵称","模式","名次","积分","吞噬","存活时间","日期"};
            float[] centers={-384,-206,-57,57,169,292,410};
            float[] widths={178,174,80,112,94,136,128};
            var header=Box(profileBody,"ProfileHistoryColumns",new Vector2(0,156),new Vector2(960,34),new Color(.73f,.88f,.56f,.75f));
            header.GetComponent<Image>().raycastTarget=false;
            for(int i=0;i<titles.Length;i++) NetworkText(header,titles[i],new Vector2(centers[i],0),new Vector2(widths[i],32),19);
            var viewport=Box(profileBody,"ProfileHistoryViewport",new Vector2(0,5),new Vector2(960,240),Color.clear);
            viewport.GetComponent<Image>().raycastTarget=false; viewport.gameObject.AddComponent<RectMask2D>();
            var scroll=viewport.gameObject.AddComponent<ScrollRect>(); scroll.horizontal=false;
            scroll.movementType=ScrollRect.MovementType.Clamped; scroll.viewport=viewport;
            var rows=new GameObject("ProfileHistoryRows",typeof(RectTransform)).GetComponent<RectTransform>(); rows.SetParent(viewport,false);
            rows.anchorMin=new Vector2(0,1); rows.anchorMax=Vector2.one; rows.pivot=new Vector2(.5f,1);
            rows.sizeDelta=new Vector2(0,Mathf.Max(240,profileRecordValues.Length*58)); scroll.content=rows;
            for(int rowIndex=0;rowIndex<profileRecordValues.Length;rowIndex++)
            {
                var row=Box(rows,"ProfileHistoryRow"+rowIndex,Vector2.zero,new Vector2(960,56),
                    rowIndex%2==0?RelationsRowDark:RelationsRowLight);
                SettingsPanel.Round(row.GetComponent<Image>()); Anchor(row,new Vector2(.5f,1),new Vector2(0,-28-rowIndex*58));
                for(int column=0;column<titles.Length;column++)
                {
                    string value=column<profileRecordValues[rowIndex].Length?profileRecordValues[rowIndex][column]:null;
                    var text=NetworkText(row,ProfileText(value),new Vector2(centers[column],0),new Vector2(widths[column]-8,52),column==0?20:18,NetworkRowInk);
                    text.resizeTextForBestFit=true; text.resizeTextMinSize=13; text.resizeTextMaxSize=column==0?20:18;
                }
            }
            if(profileRecordValues.Length==0)
                NetworkText(rows,profileHistoryLoaded?"暂无比赛记录":"正在读取比赛记录…",new Vector2(0,-80),new Vector2(860,52),23,NetworkMuted);
            int limit=Mathf.Max(1,profileLimit);
            var previous=NetworkButton(profileBody,"上一页",new Vector2(-284,-149),new Vector2(168,42),
                ()=>profileLoadHistory?.Invoke(Mathf.Max(0,profileOffset-limit)));
            previous.name="ProfileHistoryPrevious"; previous.interactable=profileHistoryLoaded&&profileLoadHistory!=null&&profileOffset>0;
            var next=NetworkButton(profileBody,"下一页",new Vector2(284,-149),new Vector2(168,42),
                ()=>profileLoadHistory?.Invoke(profileOffset+limit));
            next.name="ProfileHistoryNext"; next.interactable=profileHistoryLoaded&&profileLoadHistory!=null&&profileTotal.HasValue&&
                profileOffset+profileRecordValues.Length<profileTotal.Value;
            string count=profileTotal.HasValue?profileTotal.Value.ToString():"--";
            string page=profileHistoryLoaded?(profileRecordValues.Length==0?"0":(profileOffset+1)+"–"+(profileOffset+profileRecordValues.Length)):"--";
            var pageText=NetworkText(profileBody,page+" / "+count,new Vector2(0,-149),new Vector2(300,40),19);
            pageText.name="ProfileHistoryPage";
        }

        private static string ProfileText(string value)
        { return string.IsNullOrWhiteSpace(value)?"--":value; }

        private static string ProfileNumber(double value)
        { return double.IsNaN(value)||double.IsInfinity(value)||value<0?"--":value.ToString("0.##",CultureInfo.InvariantCulture); }

        private static string ProfileDate(long unixMs)
        {
            try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("yyyy-MM-dd\nHH:mm",CultureInfo.InvariantCulture); }
            catch(ArgumentOutOfRangeException) { return "--"; }
        }

        private static string ProfileDuration(double? seconds)
        {
            if(!seconds.HasValue||double.IsNaN(seconds.Value)||double.IsInfinity(seconds.Value)||seconds.Value<0) return "--";
            long total=(long)Math.Min(long.MaxValue,Math.Floor(seconds.Value));
            return total>=3600?(total/3600)+":"+((total/60)%60).ToString("00")+":"+(total%60).ToString("00"):
                (total/60).ToString("00")+":"+(total%60).ToString("00");
        }
    }
}
