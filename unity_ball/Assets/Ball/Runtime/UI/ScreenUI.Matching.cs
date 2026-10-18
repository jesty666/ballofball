using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private Text matchingElapsed,matchingPopulation,matchingSlots,matchingMode,matchingState;
        private Image matchingFill;
        private Button matchingCancel;
        private double? matchingElapsedAtSample;
        private float matchingSampleTime;
        private int matchingDisplayedSecond=-1;
        private bool matchingClockRunning;
        private string matchingIdentity;

        public void NetworkMatching(MatchProgressDto progress,UnityAction cancel)
        {
            BuildNetworkMatching(progress==null?null:progress.mode,cancel);
            matchingIdentity=progress==null?null:progress.id;
            if(cancel==null&&progress!=null) matchingCancel.GetComponentInChildren<Text>().text="等待队长取消";
            UpdateNetworkMatching(progress);
        }

        public void UpdateNetworkMatching(MatchProgressDto progress)
        {
            if(progress==null)
            {
                ApplyNetworkMatching(null,null,null,null,null,null);
                return;
            }
            if(!string.IsNullOrEmpty(matchingIdentity)&&!string.IsNullOrEmpty(progress.id)&&progress.id!=matchingIdentity) return;
            if(!string.IsNullOrEmpty(progress.id)) matchingIdentity=progress.id;
            int humans=progress.state=="assigned"?progress.matchedPlayers:progress.queuedPlayers;
            bool known=progress.hasPopulation&&humans>=0;
            ApplyNetworkMatching(progress.mode,progress.state,string.IsNullOrEmpty(progress.id)?(double?)null:progress.elapsedSeconds,
                known?(int?)humans:null,progress.targetPlayers>0?(int?)progress.targetPlayers:null,null);
            if(matchingCancel!=null&&!matchingCancel.interactable) matchingCancel.GetComponentInChildren<Text>().text="等待队长取消";
        }

        private void BuildNetworkMatching(string mode,UnityAction cancel)
        {
            NetworkPage("正在匹配","匹配成功后自动进入对局",cancel);
            var card=Box(networkLayout,"MatchingCard",new Vector2(0,4),new Vector2(1000,410),new Color(.91f,.99f,.78f,.88f));
            SettingsPanel.Round(card.GetComponent<Image>()); card.GetComponent<Image>().raycastTarget=false;
            var emblem=Box(card,"MatchingEmblem",new Vector2(0,132),new Vector2(72,72),new Color(.70f,.87f,.52f,.7f));
            emblem.GetComponent<Image>().sprite=CircleSprite(); emblem.GetComponent<Image>().raycastTarget=false;
            NetworkIcon(emblem,"Home/classic_team",Vector2.zero,new Vector2(46,46),NetworkInk);
            matchingMode=NetworkText(card,MatchingMode(mode),new Vector2(0,67),new Vector2(820,42),28);
            matchingMode.name="MatchingMode";
            matchingElapsed=NetworkText(card,"等待时间 --",new Vector2(0,2),new Vector2(850,70),50);
            matchingElapsed.name="MatchingElapsed";
            matchingPopulation=NetworkText(card,"当前排队 -- 人",new Vector2(0,-65),new Vector2(860,42),28);
            matchingPopulation.name="MatchingPopulation";
            matchingSlots=NetworkText(card,"正在读取匹配模式…",new Vector2(0,-108),new Vector2(860,32),20,NetworkMuted);
            matchingSlots.name="MatchingSlots";
            var bar=Box(card,"MatchingProgressTrack",new Vector2(0,-153),new Vector2(780,14),new Color(.73f,.85f,.56f,.8f));
            SettingsPanel.Round(bar.GetComponent<Image>()); bar.GetComponent<Image>().raycastTarget=false;
            var fill=Box(bar,"MatchingProgressFill",Vector2.zero,Vector2.zero,NetworkGreen);
            fill.anchorMin=Vector2.zero; fill.anchorMax=Vector2.one; fill.offsetMin=fill.offsetMax=Vector2.zero;
            matchingFill=fill.GetComponent<Image>(); SettingsPanel.Round(matchingFill); matchingFill.raycastTarget=false;
            matchingFill.gameObject.SetActive(false);
            matchingState=NetworkText(networkLayout,"正在读取匹配队列…",new Vector2(0,-226),new Vector2(1080,32),19,NetworkMuted);
            matchingState.name="MatchingState";
            var button=NetworkButton(networkLayout,"取消匹配",new Vector2(0,-276),new Vector2(360,58),cancel);
            button.interactable=cancel!=null;
            matchingCancel=button;
            foreach(var close in networkLayout.GetComponentsInChildren<Button>())
                if(close.name=="返回") close.interactable=cancel!=null;
            matchingElapsedAtSample=null; matchingClockRunning=false; matchingDisplayedSecond=-1;
            var clock=networkLayout.gameObject.AddComponent<NetworkMatchingClock>();
            clock.Tick=RefreshNetworkMatchingTime;
        }

        private void ApplyNetworkMatching(string mode,string state,double? elapsedSeconds,int? humans,int? target,int? emptySlots)
        {
            if(matchingElapsed==null||!matchingElapsed.gameObject.activeInHierarchy) return;
            bool running=state=="queued"||state=="assigning"||string.IsNullOrEmpty(state);
            matchingMode.text=MatchingMode(mode);
            double? previous=matchingElapsedAtSample.HasValue?(double?)(matchingElapsedAtSample.Value+
                (matchingClockRunning?Math.Max(0,Time.realtimeSinceStartup-matchingSampleTime):0)):null;
            matchingElapsedAtSample=elapsedSeconds.HasValue&&!double.IsNaN(elapsedSeconds.Value)&&
                !double.IsInfinity(elapsedSeconds.Value)&&elapsedSeconds.Value>=0?elapsedSeconds:null;
            if(running&&matchingElapsedAtSample.HasValue&&previous.HasValue)
                matchingElapsedAtSample=Math.Max(matchingElapsedAtSample.Value,previous.Value);
            matchingSampleTime=Time.realtimeSinceStartup; matchingClockRunning=running; matchingDisplayedSecond=-1;
            matchingPopulation.text=(state=="assigned"?"已匹配 ":"当前排队 ")+MatchingCount(humans)+" 人";
            matchingSlots.text=mode=="teams"?"团战最多8队 · 每队5人":
                mode=="free"?"自由模式每局最多 "+MatchingCount(target)+" 人":"正在读取匹配模式…";
            // Queue population is global, and may exceed one game's capacity.
            // Never turn it into a per-room occupancy/progress claim.
            bool hasProgress=state=="assigned"&&humans.HasValue&&humans.Value>=0&&target.HasValue&&target.Value>0;
            matchingFill.gameObject.SetActive(hasProgress);
            if(hasProgress)
            {
                var rect=matchingFill.rectTransform;
                rect.anchorMax=new Vector2(Mathf.Clamp01(humans.Value/(float)target.Value),1);
                rect.offsetMin=rect.offsetMax=Vector2.zero;
            }
            matchingState.text=state=="assigned"?"已找到对局，正在进入…":state=="cancelled"?"匹配已取消":
                state=="expired"?"本次匹配已结束":state=="assigning"?"正在分配对局…":"先搜索10秒；仍无真人对手时，20秒由人机补齐。";
            RefreshNetworkMatchingTime();
        }

        private static string MatchingCount(int? value)
        { return value.HasValue&&value.Value>=0?value.Value.ToString():"--"; }

        private static string MatchingMode(string mode)
        { return mode=="teams"?"团战匹配":mode=="free"?"自由模式匹配":"正在匹配"; }

        private void RefreshNetworkMatchingTime()
        {
            if(matchingElapsed==null||!matchingElapsed.gameObject.activeInHierarchy) return;
            if(!matchingElapsedAtSample.HasValue)
            { matchingElapsed.text="等待时间 --"; return; }
            double seconds=matchingElapsedAtSample.Value+(matchingClockRunning?Math.Max(0,Time.realtimeSinceStartup-matchingSampleTime):0);
            int whole=(int)Math.Min(int.MaxValue,Math.Floor(seconds));
            if(whole==matchingDisplayedSecond) return;
            matchingDisplayedSecond=whole;
            matchingElapsed.text="等待时间 "+(whole/60).ToString("00")+":"+(whole%60).ToString("00");
        }
    }

    internal sealed class NetworkMatchingClock : MonoBehaviour
    {
        public Action Tick;
        private void Update() { Tick?.Invoke(); }
    }
}
