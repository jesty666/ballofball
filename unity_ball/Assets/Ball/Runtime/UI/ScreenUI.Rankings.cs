using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private UnityAction homeRankings;
        private Action<GlobalRankingPlayerDto> rankingProfile;
        private Action<int> rankingPage;
        private string rankingSelf;
        private Text rankingPagination;
        private Button rankingPrevious,rankingNext;
        private RectTransform globalRankingRows;
        public void BindHomeRankings(UnityAction action) {homeRankings=action;}
        private bool TryOpenHomeRankings()
        {if(homeRankings==null)return false;SaveHomeName();homeRankings();return true;}
        public void NetworkRankings(GlobalRankingsDto data,Action<GlobalRankingPlayerDto> profile,Action<int> pageChanged,
            UnityAction refresh,UnityAction back,string selfId=null)
        {
            NetworkPage("全服排行榜","按累计星数排序 · 点击玩家查看资料",back);
            rankingProfile=profile;rankingPage=pageChanged;rankingSelf=selfId;
            NetworkButton(networkLayout,"刷新",new Vector2(478,202),new Vector2(164,46),refresh).name="RefreshGlobalRankings";
            NetworkText(networkLayout,"全服段位榜",new Vector2(-360,202),new Vector2(400,42),27).alignment=TextAnchor.MiddleLeft;
            var header=Box(networkLayout,"GlobalRankingColumns",new Vector2(0,143),new Vector2(1120,34),new Color(.73f,.88f,.56f,.64f));
            header.GetComponent<Image>().raycastTarget=false;
            NetworkText(header,"名次",new Vector2(-495,0),new Vector2(95,32),20);
            NetworkText(header,"玩家",new Vector2(-190,0),new Vector2(420,32),20).alignment=TextAnchor.MiddleLeft;
            NetworkText(header,"段位",new Vector2(170,0),new Vector2(250,32),20);
            NetworkText(header,"累计星数",new Vector2(425,0),new Vector2(190,32),20);
            globalRankingRows=NetworkScroll(new Vector2(0,-68),new Vector2(1120,382));
            rankingPrevious=NetworkButton(networkLayout,"上一页",new Vector2(-290,-287),new Vector2(180,44),()=>ChangeRankingPage(-1));
            rankingPrevious.name="GlobalRankingsPrevious";
            rankingNext=NetworkButton(networkLayout,"下一页",new Vector2(290,-287),new Vector2(180,44),()=>ChangeRankingPage(1));
            rankingNext.name="GlobalRankingsNext";
            rankingPagination=NetworkText(networkLayout,"",new Vector2(0,-287),new Vector2(380,40),20);
            rankingPagination.name="GlobalRankingsPage";UpdateNetworkRankings(data);
        }
        private int rankingOffset,rankingLimit=10,rankingTotal;
        private void ChangeRankingPage(int direction)
        {rankingPage?.Invoke(Mathf.Max(0,rankingOffset+direction*rankingLimit));}
        public void UpdateNetworkRankings(GlobalRankingsDto data)
        {
            if(globalRankingRows==null||!globalRankingRows.gameObject.activeInHierarchy)return;
            networkList=globalRankingRows;var players=data?.players??Array.Empty<GlobalRankingPlayerDto>();ClearNetworkRows(Mathf.Max(1,players.Length));
            rankingOffset=data?.offset??0;rankingLimit=data!=null&&data.limit>0?data.limit:10;rankingTotal=data?.total??0;
            for(int n=0;n<players.Length;n++)
            {
                var player=players[n];if(player==null)continue;var row=NetworkRow(n);row.name="GlobalRankingRow"+n;
                if(player.accountId==rankingSelf)row.GetComponent<Image>().color=new Color(.45f,.70f,.37f,.95f);
                var button=row.gameObject.AddComponent<Button>();button.targetGraphic=row.GetComponent<Image>();button.interactable=rankingProfile!=null;
                button.onClick.AddListener(()=>rankingProfile?.Invoke(player));
                NetworkText(row,player.position>0?player.position.ToString():"—",new Vector2(-495,0),new Vector2(95,48),23,NetworkRowInk);
                var avatar=HomeBall(row,"RankingAvatar",-395,0,44);avatar.raycastTarget=false;SetAccountAvatar(avatar,player.avatarSkinId);
                string name=string.IsNullOrWhiteSpace(player.username)?player.nickname:player.username;
                var label=NetworkText(row,name+(player.accountId==rankingSelf?"  · 我":""),new Vector2(-175,0),new Vector2(355,46),22,NetworkRowInk);
                label.alignment=TextAnchor.MiddleLeft;label.resizeTextForBestFit=true;label.resizeTextMinSize=15;label.resizeTextMaxSize=22;
                var rank=NetworkText(row,player.rank?.label??player.rankLabel??"—",new Vector2(170,0),new Vector2(250,46),21,NetworkRowInk);
                rank.name="GlobalRankingRank";RankBadge.Attach(rank,player.rank);
                NetworkText(row,player.rankPoints.ToString(),new Vector2(425,0),new Vector2(190,46),22,NetworkRowInk);
            }
            if(players.Length==0)NetworkText(NetworkRow(0),data==null?"正在读取全服排行…":"暂无排行记录",Vector2.zero,new Vector2(900,48),23,NetworkRowInk);
            rankingPagination.text=data==null?"…":(rankingOffset/rankingLimit+1)+" / "+Mathf.Max(1,(rankingTotal+rankingLimit-1)/rankingLimit)+"  · 共 "+rankingTotal+" 人";
            rankingPrevious.interactable=data!=null&&rankingPage!=null&&rankingOffset>0;
            rankingNext.interactable=data!=null&&rankingPage!=null&&rankingOffset+players.Length<rankingTotal;
        }
    }
}
