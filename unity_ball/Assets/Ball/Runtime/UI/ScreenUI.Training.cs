using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private bool trainingCampHud;
        private Button trainingAddBall;
        private float trainingAddNoticeUntil;
        public void TrainingBallAdded(bool added)
        {
            if(trainingAddBall==null)return;
            trainingAddNoticeUntil=added?0:Time.unscaledTime+2;
            trainingAddBall.GetComponentInChildren<Text>().text=added?"添加球球":"附近放不下啦";
        }
        private void UpdateTrainingTools()
        {
            if(trainingAddBall!=null&&Time.unscaledTime>=trainingAddNoticeUntil)trainingAddBall.GetComponentInChildren<Text>().text="添加球球";
        }
        public void TrainingGameplay(GameInput input,UnityAction pause,UnityAction resetScore,UnityAction clearFragments,UnityAction addBall,UnityAction leave)
        {
            Gameplay(input,pause);trainingCampHud=true;settingsExitGame=leave;
            clock.text="训练营 · 单机";clock.rectTransform.sizeDelta=new Vector2(260,40);
            rankingPanel.gameObject.SetActive(false);
            // Keep settings accessible after hiding the online leaderboard.
            var gear=Button(page,"训练设置",Vector2.zero,new Vector2(44,44),()=>{pause();ShowSettings();});
            Anchor((RectTransform)gear.transform,new Vector2(1,1),new Vector2(-40,-32));TextureButton(gear,"settings_icon");
            var tools=Box(page,"TrainingTools",Vector2.zero,new Vector2(510,54),new Color(.13f,.20f,.14f,.72f));
            Anchor(tools,new Vector2(.5f,1),new Vector2(0,-79));SettingsPanel.Round(tools.GetComponent<Image>());
            tools.GetComponent<Image>().raycastTarget=false;
            TrainingButton(tools,"重置体重",new Vector2(-168,0),new Vector2(158,42),resetScore);
            TrainingButton(tools,"清空分身",Vector2.zero,new Vector2(158,42),clearFragments);
            trainingAddNoticeUntil=0;
            trainingAddBall=TrainingButton(tools,"添加球球",new Vector2(168,0),new Vector2(158,42),addBall);
            var exit=TrainingButton(page,"退出训练",Vector2.zero,new Vector2(178,42),leave);
            Anchor((RectTransform)exit.transform,new Vector2(.5f,0),new Vector2(0,34));
        }
        private Button TrainingButton(Transform parent,string caption,Vector2 position,Vector2 size,UnityAction action)
        {
            var button=Button(parent,caption,position,size,action);SettingsPanel.Round(button.GetComponent<Image>());
            button.GetComponent<Image>().color=new Color(.35f,.57f,.30f,.95f);
            button.GetComponentInChildren<Text>().fontSize=20;return button;
        }
    }
}
