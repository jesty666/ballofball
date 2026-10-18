using System;
using System.Globalization;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private const int FinalRowsPerPage=10;
        private RectTransform finalResultContent;
        private Text finalModeSummary,finalCurrentRank,finalResultPage,finalCurrencyReward;
        private Button finalResultPrevious,finalResultNext;
        private FinalResultDto finalResultData;
        private string finalResultSelf,finalResultIdentity;
        private int finalResultOffset,finalSelectedTeam;
        private Action<FinalLeaderboardRowDto> finalFollow;
        private readonly HashSet<string> finalFollowPending=new HashSet<string>();

        public void NetworkFinalResult(FinalResultDto data,string selfId,UnityAction exit,Action<FinalLeaderboardRowDto> follow=null)
        {
            NetworkPage("本局排行榜","比赛结束",exit);
            var close=networkLayout.Find("返回");if(close!=null)close.name="FinalResultClose";
            finalFollow=follow;finalFollowPending.Clear();
            finalResultSelf=selfId; finalResultIdentity=null; finalResultOffset=0; finalSelectedTeam=0;
            var summary=Box(networkLayout,"FinalResultSummary",new Vector2(0,205),new Vector2(1120,58),
                new Color(.87f,.97f,.72f,.94f));
            SettingsPanel.Round(summary.GetComponent<Image>()); summary.GetComponent<Image>().raycastTarget=false;
            finalModeSummary=FinalLabel(summary,"",new Vector2(-360,0),new Vector2(370,48),24);
            finalModeSummary.name="FinalModeSummary"; finalModeSummary.alignment=TextAnchor.MiddleLeft;
            finalCurrentRank=FinalLabel(summary,"",new Vector2(190,0),new Vector2(700,48),21);
            finalCurrentRank.name="FinalCurrentRank"; finalCurrentRank.alignment=TextAnchor.MiddleRight;
            finalResultContent=Box(networkLayout,"FinalResultContent",new Vector2(0,-10),new Vector2(1120,412),Color.clear);
            finalResultContent.GetComponent<Image>().raycastTarget=false;
            finalResultPrevious=NetworkButton(networkLayout,"上一页",new Vector2(-255,-263),new Vector2(170,40),()=> {
                finalResultOffset=Mathf.Max(0,finalResultOffset-FinalRowsPerPage); DrawFinalResult();
            });
            finalResultPrevious.name="FinalResultPrevious";
            finalResultNext=NetworkButton(networkLayout,"下一页",new Vector2(255,-263),new Vector2(170,40),()=> {
                finalResultOffset+=FinalRowsPerPage; DrawFinalResult();
            });
            finalResultNext.name="FinalResultNext";
            finalResultPage=FinalLabel(networkLayout,"",new Vector2(0,-263),new Vector2(300,38),19,NetworkMuted);
            finalResultPage.name="FinalResultPage";
            var leave=NetworkButton(networkLayout,"返回大厅",new Vector2(0,-315),new Vector2(270,48),exit,true);
            var reward=Box(networkLayout,"FinalCurrencyReward",new Vector2(404,-315),new Vector2(300,44),new Color(.97f,.96f,.72f,.96f));SettingsPanel.Round(reward.GetComponent<Image>());
            BeanIcon(reward,"FinalStarBeanIcon",new Vector2(-118,0),30);
            finalCurrencyReward=FinalLabel(reward,"星豆结算中…",new Vector2(18,0),new Vector2(242,38),21);finalCurrencyReward.name="FinalStarBeans";
            leave.name="FinalResultExit"; leave.interactable=exit!=null;
            if(networkStatus!=null)
            {
                networkStatus.rectTransform.anchoredPosition=new Vector2(-360,-315);
                networkStatus.rectTransform.sizeDelta=new Vector2(380,48);
                networkStatus.fontSize=16; networkStatus.alignment=TextAnchor.MiddleLeft;
            }
            UpdateNetworkFinalResult(data);
        }

        public void UpdateNetworkFinalResult(FinalResultDto data)
        {
            if(finalResultContent==null||!finalResultContent.gameObject.activeInHierarchy) return;
            var board=data?.board;
            if(board!=null)
            {
                string identity=board.roomId+":"+board.roomGeneration+":"+board.requestId;
                if(!string.IsNullOrEmpty(finalResultIdentity)&&identity!=finalResultIdentity) return;
                finalResultIdentity=identity;
            }
            finalResultData=data; DrawFinalResult();
        }

        private void DrawFinalResult()
        {
            if(finalResultContent==null||!finalResultContent.gameObject.activeInHierarchy) return;
            for(int index=finalResultContent.childCount-1;index>=0;index--)
            {
                var child=finalResultContent.GetChild(index).gameObject;
                child.SetActive(false); UnityEngine.Object.Destroy(child);
            }
            if(finalCurrencyReward!=null)finalCurrencyReward.text=finalResultData?.currencyReward==null?"星豆 —":"本局 +"+Beans(finalResultData.currencyReward.amount)+" 星豆";
            var rank=finalResultData?.rank;
            finalCurrentRank.text=rank==null||string.IsNullOrWhiteSpace(rank.label)?"当前段位 -- · 累计星数 --":
                "当前段位："+rank.label+"  ·  累计星数 "+rank.points.ToString(CultureInfo.InvariantCulture);
            RankBadge.AttachComposite(finalCurrentRank,rank?.label,"当前段位：",
                rank==null?"":"  ·  累计星数 "+rank.points.ToString(CultureInfo.InvariantCulture),rank);
            var board=finalResultData?.board;
            bool ready=finalResultData?.state=="ready"&&board!=null&&board.phase=="finished"&&board.rows!=null&&board.rows.Length>0;
            bool teams=ready&&board.mode=="teams";
            finalResultPrevious.gameObject.SetActive(ready&&!teams);
            finalResultNext.gameObject.SetActive(ready&&!teams);
            finalResultPage.gameObject.SetActive(ready);
            if(!ready)
            {
                finalModeSummary.text="本局比赛已结束";
                bool unavailable=finalResultData?.state=="unavailable"||finalResultData?.state=="ready";
                var title=FinalLabel(finalResultContent,unavailable?"本局完整榜单暂不可用":"服务器结算中…",
                    new Vector2(0,48),new Vector2(1040,70),36);
                title.name="FinalResultState";
                FinalLabel(finalResultContent,unavailable?"这场对局没有完整的终局榜单，可前往个人比赛记录查看已保存的数据。":
                    "正在读取本场最终排名，网络恢复后将自动重试。",new Vector2(0,-32),new Vector2(1000,70),22,NetworkMuted);
                return;
            }
            finalModeSummary.text=teams?"团战模式 · "+(board.teams?.Length??0)+"队":
                "自由模式 · "+board.rows.Length+"个席位";
            if(teams) DrawFinalTeamBoard(board); else DrawFinalFreeBoard(board);
        }

        private void DrawFinalFreeBoard(FinalLeaderboardDto board)
        {
            var rows=Array.FindAll(board.rows,row=>row!=null);
            Array.Sort(rows,CompareFinalRows);
            int pages=Mathf.Max(1,(rows.Length+FinalRowsPerPage-1)/FinalRowsPerPage);
            finalResultOffset=Mathf.Clamp(finalResultOffset,0,(pages-1)*FinalRowsPerPage);
            finalResultPage.text=(finalResultOffset/FinalRowsPerPage+1)+" / "+pages;
            finalResultPrevious.interactable=finalResultOffset>0;
            finalResultNext.interactable=finalResultOffset+FinalRowsPerPage<rows.Length;
            const float headerY=175,firstRowY=139,rowStep=36,rowHeight=32;
            var header=Box(finalResultContent,"FinalResultColumns",new Vector2(0,headerY),new Vector2(1120,32),
                new Color(.32f,.52f,.31f,.97f));
            SettingsPanel.Round(header.GetComponent<Image>());
            header.GetComponent<Image>().raycastTarget=false;
            const float headerHeight=30;
            FinalFreeHeaderLabel(header,"排名",new Vector2(-495,0),new Vector2(58,headerHeight));
            FinalFreeHeaderLabel(header,"本轮昵称",new Vector2(-335,0),new Vector2(250,headerHeight),TextAnchor.MiddleLeft);
            FinalFreeHeaderLabel(header,"最终积分",new Vector2(-143,0),new Vector2(132,headerHeight));
            FinalFreeHeaderLabel(header,"吞噬",new Vector2(0,0),new Vector2(78,headerHeight));
            FinalFreeHeaderLabel(header,"淘汰",new Vector2(105,0),new Vector2(78,headerHeight));
            FinalFreeHeaderLabel(header,"存活时间",new Vector2(220,0),new Vector2(142,headerHeight));
            FinalFreeHeaderLabel(header,"关注",new Vector2(462,0),new Vector2(94,headerHeight));
            for(int visible=0;visible<FinalRowsPerPage&&finalResultOffset+visible<rows.Length;visible++)
            {
                var data=rows[finalResultOffset+visible]; bool self=FinalIsSelf(data);
                var row=FinalRow(data,new Vector2(0,firstRowY-visible*rowStep),new Vector2(1120,rowHeight),self,visible);
                SettingsPanel.Round(row.GetComponent<Image>());
                FinalLabel(row,data.rank>0?data.rank.ToString(CultureInfo.InvariantCulture):"--",new Vector2(-495,0),new Vector2(58,24),
                    data.rank>0&&data.rank<=3?19:16,FinalPlaceColor(data.rank));
                var name=FinalLabel(row,FinalName(data),new Vector2(-335,0),new Vector2(250,24),18);
                name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=14; name.resizeTextMaxSize=18;
                FinalLabel(row,FinalMass(data.finalMass),new Vector2(-143,0),new Vector2(132,24),18);
                FinalLabel(row,data.hasBodyIngestions?data.bodyIngestions.ToString(CultureInfo.InvariantCulture):"--",
                    new Vector2(0,0),new Vector2(78,24),17);
                FinalLabel(row,data.hasPlayerEliminations?data.playerEliminations.ToString(CultureInfo.InvariantCulture):"--",
                    new Vector2(105,0),new Vector2(78,24),17);
                FinalLabel(row,data.hasAliveSeconds?FinalDuration(data.aliveSeconds):"--",new Vector2(220,0),new Vector2(142,24),16);
                FinalFollowButton(row,data,new Vector2(462,0),new Vector2(94,30),16);
            }
        }

        private void FinalFreeHeaderLabel(Transform parent,string value,Vector2 position,Vector2 size,TextAnchor alignment=TextAnchor.MiddleCenter)
        {
            var label=FinalLabel(parent,value,position,size,16,new Color(.96f,1f,.91f));label.alignment=alignment;
        }

        private void FinalFollowButton(Transform parent,FinalLeaderboardRowDto data,Vector2 position,Vector2 size,int fontSize)
        {
            if(data==null||data.isAi||FinalIsSelf(data)||string.IsNullOrEmpty(data.accountId))return;
            bool pending=finalFollowPending.Contains(data.accountId);
            var follow=NetworkButton(parent,data.isFollowing?"已关注":pending?"关注中…":"关注",position,size,
                ()=>finalFollow?.Invoke(data),!data.isFollowing);
            follow.name="FinalFollow"+data.playerSlot;
            follow.interactable=finalFollow!=null&&!data.isFollowing&&!pending;
            SettingsPanel.Round(follow.GetComponent<Image>());
            var label=follow.GetComponentInChildren<Text>();label.fontSize=fontSize;label.resizeTextForBestFit=true;
            label.resizeTextMinSize=Math.Max(12,fontSize-2);label.resizeTextMaxSize=fontSize;
        }

        private void DrawFinalTeamBoard(FinalLeaderboardDto board)
        {
            var teams=Array.FindAll(board.teams??new FinalLeaderboardTeamDto[0],team=>team!=null);
            Array.Sort(teams,(a,b)=>a.rank!=b.rank?a.rank.CompareTo(b.rank):a.teamId.CompareTo(b.teamId));
            if(teams.Length==0)
            {
                FinalLabel(finalResultContent,"队伍榜单暂不可用",Vector2.zero,new Vector2(1040,70),30).name="FinalResultState";
                finalResultPage.text=""; return;
            }
            if(!Array.Exists(teams,team=>team.teamId==finalSelectedTeam))
            {
                var self=Array.Find(board.rows,FinalIsSelf);
                finalSelectedTeam=self==null?teams[0].teamId:self.teamId;
            }
            var divider=Box(finalResultContent,"FinalTeamDivider",new Vector2(-194,0),new Vector2(2,392),new Color(.49f,.66f,.36f,.25f));
            divider.GetComponent<Image>().raycastTarget=false;
            FinalLabel(finalResultContent,"队伍排名 · 最终总重",new Vector2(-380,190),new Vector2(340,30),20);
            for(int index=0;index<teams.Length;index++)
            {
                var data=teams[index]; bool selected=data.teamId==finalSelectedTeam;
                var team=NetworkButton(finalResultContent,"",new Vector2(-380,145-index*43),new Vector2(340,38),()=> {
                    finalSelectedTeam=data.teamId; DrawFinalResult();
                },selected);
                team.name="FinalTeamChoice"+data.teamId;
                team.GetComponentInChildren<Text>().gameObject.SetActive(false);
                FinalLabel(team.transform,data.rank>0?data.rank.ToString(CultureInfo.InvariantCulture):"--",new Vector2(-141,0),new Vector2(48,36),
                    data.rank>0&&data.rank<=3?27:21,FinalPlaceColor(data.rank));
                FinalLabel(team.transform,TeamPresentation.MatchName(board.roomId,board.roomGeneration,data.teamId),new Vector2(-56,0),new Vector2(112,34),21,selected?Color.white:NetworkInk);
                FinalLabel(team.transform,FinalMass(data.finalMass),new Vector2(91,0),new Vector2(142,34),19,selected?Color.white:NetworkInk);
            }
            var chosen=Array.Find(teams,team=>team.teamId==finalSelectedTeam);
            var members=Array.FindAll(board.rows,row=>row!=null&&row.teamId==finalSelectedTeam);
            Array.Sort(members,(a,b)=>b.finalMass!=a.finalMass?b.finalMass.CompareTo(a.finalMass):a.playerSlot.CompareTo(b.playerSlot));
            var title=FinalLabel(finalResultContent,TeamPresentation.MatchName(board.roomId,board.roomGeneration,finalSelectedTeam)+"队成员 · 第"+chosen.rank+"名",
                new Vector2(180,190),new Vector2(730,34),23);
            title.name="FinalTeamMembers";
            var header=Box(finalResultContent,"FinalTeamMemberColumns",new Vector2(180,142),new Vector2(740,30),new Color(.72f,.87f,.54f,.72f));
            header.GetComponent<Image>().raycastTarget=false;
            FinalTeamCells(header,"本轮昵称","最终积分","吞噬","淘汰","存活时间",18);
            FinalLabel(header,"关注",new Vector2(300,0),new Vector2(96,28),18);
            for(int index=0;index<members.Length;index++)
            {
                var data=members[index];
                var row=FinalRow(data,new Vector2(180,87-index*61),new Vector2(740,54),FinalIsSelf(data),index);
                FinalTeamCells(row,FinalName(data),FinalMass(data.finalMass),data.hasBodyIngestions?data.bodyIngestions.ToString(CultureInfo.InvariantCulture):"--",
                    data.hasPlayerEliminations?data.playerEliminations.ToString(CultureInfo.InvariantCulture):"--",
                    data.hasAliveSeconds?FinalDuration(data.aliveSeconds):"--",20);
                if(!data.isAi&&!FinalIsSelf(data)&&!string.IsNullOrEmpty(data.accountId))
                {
                    bool pending=finalFollowPending.Contains(data.accountId);
                    var follow=NetworkButton(row,data.isFollowing?"已关注":pending?"关注中…":"关注",new Vector2(300,0),new Vector2(96,36),()=>finalFollow?.Invoke(data),!data.isFollowing);
                    follow.name="FinalFollow"+data.playerSlot;follow.interactable=finalFollow!=null&&!data.isFollowing&&!pending;
                    follow.GetComponentInChildren<Text>().fontSize=17;
                }
            }
            finalResultPage.text="点击左侧队伍，查看完整成员结算";
        }

        private RectTransform FinalRow(FinalLeaderboardRowDto data,Vector2 position,Vector2 size,bool self,int index)
        {
            var row=Box(finalResultContent,"FinalResultRow"+data.playerSlot,position,size,self?new Color(.72f,.91f,.52f,.98f):
                index%2==0?new Color(.91f,.98f,.79f,.94f):new Color(.82f,.92f,.67f,.88f));
            SettingsPanel.Round(row.GetComponent<Image>()); row.GetComponent<Image>().raycastTarget=false;
            if(self)
            {
                var marker=FinalLabel(row,"我",new Vector2(-size.x*.5f+16,0),new Vector2(30,size.y-2),15,new Color(.24f,.46f,.17f));
                marker.name="FinalSelfMarker";
            }
            return row;
        }

        private void FinalTeamCells(Transform parent,string nickname,string massValue,string bodies,string eliminations,string alive,int size)
        {
            var name=FinalLabel(parent,nickname,new Vector2(-239,0),new Vector2(184,48),size);
            name.alignment=TextAnchor.MiddleLeft; name.resizeTextForBestFit=true; name.resizeTextMinSize=14; name.resizeTextMaxSize=size;
            FinalLabel(parent,massValue,new Vector2(-103,0),new Vector2(90,48),size);
            FinalLabel(parent,bodies,new Vector2(-7,0),new Vector2(66,48),size);
            FinalLabel(parent,eliminations,new Vector2(70,0),new Vector2(66,48),size);
            FinalLabel(parent,alive,new Vector2(164,0),new Vector2(112,48),size);
        }
        public void UpdateFinalFollowing(string accountId,bool following,bool pending)
        {
            if(pending)finalFollowPending.Add(accountId);else finalFollowPending.Remove(accountId);
            foreach(var row in finalResultData?.board?.rows??new FinalLeaderboardRowDto[0])
                if(row!=null&&row.accountId==accountId)row.isFollowing=following;
            DrawFinalResult();
        }
        public bool ShowFinalRankChange(RankChangeDto change,CurrencyRewardDto currency=null)
        {
            if(change==null||!change.known||string.IsNullOrEmpty(change.after?.label))return false;
            var panel=RewardDialog(change.promoted?"段位晋升":"本局段位结算",600,800);panel.name="FinalRankDialog";
            RewardCrest(panel,"FinalRankCrest",change.after,new Vector2(0,112),132);
            var rank=FinalLabel(panel,change.after.label,new Vector2(0,16),new Vector2(700,58),34,RewardForest);rank.name="FinalRankAfter";RankBadge.Attach(rank,change.after).ShowIcon=false;
            string before=change.before!=null&&!string.IsNullOrEmpty(change.before.label)?change.before.label:null;
            var transition=RewardCard(panel,"FinalRankPath",new Vector2(0,-46),new Vector2(688,46),new Color(.9f,.95f,.85f));
            FinalLabel(transition,before!=null?before+"  →  "+change.after.label:"段位已保存",Vector2.zero,new Vector2(660,40),20,NetworkMuted).name="FinalRankTransition";
            var starCard=RewardCard(panel,"FinalStarReward",new Vector2(-180,-132),new Vector2(326,100),new Color(.89f,.95f,.84f));
            FinalLabel(starCard,"本局获得",new Vector2(0,25),new Vector2(284,28),18,NetworkMuted);
            FinalLabel(starCard,"本局 +"+Math.Max(0,change.starsAwarded)+" 星",new Vector2(0,-14),new Vector2(294,48),31,RewardForest).name="FinalRankStars";
            var beanCard=RewardCard(panel,"FinalBeanReward",new Vector2(180,-132),new Vector2(326,100),new Color(1,.95f,.78f));
            FinalLabel(beanCard,"星豆奖励",new Vector2(0,25),new Vector2(284,28),18,new Color(.59f,.49f,.29f));
            BeanIcon(beanCard,"RankRewardBean",new Vector2(-82,-16),34);
            FinalLabel(beanCard,currency==null?"—":"+"+Beans(currency.amount),new Vector2(27,-16),new Vector2(208,48),31,new Color(.67f,.46f,.12f));
            var close=NetworkButton(panel,"继续查看结算",new Vector2(0,-232),new Vector2(370,52),()=>CloseHomeModal(),true);close.name="FinalRankContinue";HomeProfileRound(close.GetComponent<Image>(),24);
            return true;
        }
        private Text FinalLabel(Transform parent,string value,Vector2 position,Vector2 size,int fontSize,Color? color=null)
        {
            var text=NetworkText(parent,value,position,size,fontSize,color);
            text.supportRichText=false; return text;
        }
        private bool FinalIsSelf(FinalLeaderboardRowDto row)
        { return row!=null&&!string.IsNullOrEmpty(finalResultSelf)&&row.accountId==finalResultSelf; }
        private static int CompareFinalRows(FinalLeaderboardRowDto a,FinalLeaderboardRowDto b)
        { return a.rank!=b.rank?a.rank.CompareTo(b.rank):a.finalMass!=b.finalMass?b.finalMass.CompareTo(a.finalMass):a.playerSlot.CompareTo(b.playerSlot); }
        private static string FinalName(FinalLeaderboardRowDto row)
        { return (row.isAi?"AI · ":"")+(string.IsNullOrWhiteSpace(row.nickname)?"--":row.nickname); }
        private static string FinalMass(float value)
        { return float.IsNaN(value)||float.IsInfinity(value)||value<0?"--":value.ToString("N0",CultureInfo.InvariantCulture); }
        private static string FinalDuration(float value)
        {
            if(float.IsNaN(value)||float.IsInfinity(value)||value<0) return "--";
            int seconds=Mathf.FloorToInt(value);
            return seconds>=3600?(seconds/3600)+"时"+(seconds/60%60)+"分":seconds>=60?(seconds/60)+"分"+(seconds%60)+"秒":seconds+"秒";
        }
        private static Color FinalPlaceColor(int rank)
        { return rank==1?new Color(.62f,.43f,.12f):rank==2?new Color(.37f,.49f,.44f):rank==3?new Color(.61f,.38f,.23f):NetworkInk; }
    }
}
