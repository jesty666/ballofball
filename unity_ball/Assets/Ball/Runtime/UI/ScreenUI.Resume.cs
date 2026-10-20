using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private UnityAction recoveryDismiss;
        private bool DismissRecoveryDialog()
        {
            if(recoveryDismiss==null||homeOverlay==null) return false;
            var dismiss=recoveryDismiss; recoveryDismiss=null; dismiss(); return true;
        }

        public void NetworkResumeMatch(RoomDto room, UnityAction resume)
        {
            string mode = room.mode == "teams" ? "团战模式" : "自由模式";
            RecoveryDialog("上局尚未结束", "检测到尚未结束的" + mode + "，是否返回继续对局？",
                "返回对局", resume, "稍后再连", null, "ResumeMatchDialog");
        }

        public void NetworkRoomRecovery(string message, UnityAction retry, UnityAction home)
        {
            RecoveryDialog("连接未恢复", message, "重试连接", retry, "返回主页", home, "RoomRecoveryDialog");
        }

        private void RecoveryDialog(string title, string message, string primaryLabel, UnityAction primary,
            string secondaryLabel, UnityAction secondary, string identity)
        {
            var panel = HomeModal(title, 370, 780);
            panel.name = identity;
            var text = Label(panel, message, new Vector2(0, 15), new Vector2(670, 120), 25, HomeInk);
            text.name = identity + "Message";
            bool handled = false;
            UnityAction choosePrimary = () =>
            {
                if (handled) return; handled = true; recoveryDismiss=null; CloseHomeModal(); primary?.Invoke();
            };
            UnityAction chooseSecondary = () =>
            {
                if (handled) return; handled = true; recoveryDismiss=null; CloseHomeModal(); secondary?.Invoke();
            };
            recoveryDismiss=chooseSecondary;
            var close=panel.GetComponentInChildren<Button>();
            close.name=identity+"Close"; close.onClick.RemoveAllListeners(); close.onClick.AddListener(chooseSecondary);
            var yes = NetworkButton(panel, primaryLabel, new Vector2(175, -105), new Vector2(290, 60), choosePrimary, true);
            yes.name = identity + "Primary";
            var later = NetworkButton(panel, secondaryLabel, new Vector2(-175, -105), new Vector2(290, 60), chooseSecondary);
            later.name = identity + "Secondary";
        }

        public void ConfirmExitGame(UnityAction exit)
        {
            var panel=HomeModal("退出游戏",330,720); panel.name="ExitGameDialog";
            var message=Label(panel,"确定要退出当前对局吗？",new UnityEngine.Vector2(0,35),new UnityEngine.Vector2(620,70),27,HomeInk);
            message.name="ExitGameMessage";
            bool handled=false;
            UnityAction cancel=()=>{if(handled)return;handled=true;exitConfirmDismiss=null;CloseHomeModal();};
            UnityAction confirm=()=>{if(handled)return;handled=true;exitConfirmDismiss=null;CloseHomeModal();exit?.Invoke();};
            var close=panel.GetComponentInChildren<Button>();close.name="ExitGameClose";close.onClick.RemoveAllListeners();close.onClick.AddListener(cancel);
            var yes=NetworkButton(panel,"退出",new UnityEngine.Vector2(175,-92),new UnityEngine.Vector2(260,58),confirm,true);yes.name="ExitGameConfirm";
            var no=NetworkButton(panel,"继续游戏",new UnityEngine.Vector2(-175,-92),new UnityEngine.Vector2(260,58),cancel);no.name="ExitGameCancel";
            exitConfirmDismiss=cancel;
        }
    }
}
