using System;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private Image profileAvatar;
        private Button profileAvatarButton,avatarConfirm;
        private Action<int> profileAvatarSave;
        private RectTransform avatarChoices;
        private Text avatarPageText,avatarSaveMessage;
        private int avatarPage,avatarSelection;
        private bool avatarSaving;
        private const int AvatarsPerPage=20;

        private void SetAccountAvatar(Image image,int skinId)
        {
            if(image==null)return;
            Sprite sprite=Art("ball_huihui_1");
            OfficialSkinCatalog.Skin skin;
            if(skinId>0&&OfficialSkinCatalog.TryGet(skinId-1,out skin))
            {
                string key="account_avatar_"+skin.id;
                if(!art.TryGetValue(key,out sprite))
                {
                    var atlas=OfficialSkinCatalog.Atlas(skin.page);var uv=skin.UV;
                    sprite=Sprite.Create(atlas,new Rect(uv.x*atlas.width,uv.y*atlas.height,uv.width*atlas.width,uv.height*atlas.height),new Vector2(.5f,.5f),100);
                    art.Add(key,sprite);
                }
            }
            image.sprite=sprite;image.color=Color.white;image.preserveAspect=true;
        }
        public void BindProfileAvatar(Action<int> save)
        { profileAvatarSave=save;UpdateProfileAvatar(); }
        private void UpdateProfileAvatar()
        {
            SetAccountAvatar(profileAvatar,profileData?.avatarSkinId??0);
            if(profileAvatarButton!=null)profileAvatarButton.interactable=profileData!=null&&profileData.isSelf&&profileAvatarSave!=null;
        }
        private Button ProfileAvatarButton(Image image)
        {
            image.raycastTarget=true;
            var button=image.transform.parent.gameObject.AddComponent<Button>();button.targetGraphic=image;
            button.name=image.name+"Edit";button.onClick.AddListener(ShowAvatarPicker);
            button.interactable=profileData!=null&&profileData.isSelf&&profileAvatarSave!=null;
            return button;
        }
        private void ShowAvatarPicker()
        {
            if(profileData==null||!profileData.isSelf||profileAvatarSave==null)return;
            avatarSelection=profileData.avatarSkinId;avatarPage=0;avatarSaving=false;
            for(int i=0;i<OfficialSkinCatalog.Skins.Length;i++)
                if(OfficialSkinCatalog.Skins[i].id+1==avatarSelection){avatarPage=(i+1)/AvatarsPerPage;break;}
            var panel=HomeModal("选择头像",690,970);panel.name="AvatarPicker";
            Label(panel,"选择内置皮肤作为头像 · 确认后好友也能看到",new Vector2(0,256),new Vector2(850,34),21,HomeInk);
            avatarChoices=Box(panel,"AvatarChoices",new Vector2(0,8),new Vector2(850,454),Color.clear);
            avatarChoices.GetComponent<Image>().raycastTarget=false;
            var previous=Button(panel,"上一页",new Vector2(-320,-260),new Vector2(150,44),()=>AvatarPage(-1));previous.name="AvatarPrevious";
            var next=Button(panel,"下一页",new Vector2(320,-260),new Vector2(150,44),()=>AvatarPage(1));next.name="AvatarNext";
            avatarPageText=Label(panel,"",new Vector2(0,-260),new Vector2(280,36),21,HomeInk);
            avatarConfirm=Button(panel,"确认保存",new Vector2(0,-311),new Vector2(280,48),()=>profileAvatarSave?.Invoke(avatarSelection),true);
            avatarConfirm.name="AvatarConfirm";
            avatarSaveMessage=Label(panel,"",new Vector2(0,222),new Vector2(850,30),19,HomeInk);
            DrawAvatarChoices();
        }
        private void AvatarPage(int delta)
        {
            if(avatarSaving)return;
            int pages=(OfficialSkinCatalog.Skins.Length+1+AvatarsPerPage-1)/AvatarsPerPage;
            avatarPage=Mathf.Clamp(avatarPage+delta,0,pages-1);DrawAvatarChoices();
        }
        private void DrawAvatarChoices()
        {
            for(int i=avatarChoices.childCount-1;i>=0;i--)
            {var child=avatarChoices.GetChild(i);child.gameObject.SetActive(false);UnityEngine.Object.Destroy(child.gameObject);}
            int total=OfficialSkinCatalog.Skins.Length+1;
            for(int n=0;n<AvatarsPerPage;n++)
            {
                int index=avatarPage*AvatarsPerPage+n;if(index>=total)break;
                int id=index==0?0:OfficialSkinCatalog.Skins[index-1].id+1;
                var choice=Button(avatarChoices,"",new Vector2(-330+(n%5)*165,165-(n/5)*112),new Vector2(150,104),()=>
                {if(avatarSaving)return;avatarSelection=id;avatarSaveMessage.text="";DrawAvatarChoices();});
                choice.name="AvatarChoice"+id;choice.GetComponentInChildren<Text>().gameObject.SetActive(false);
                choice.GetComponent<Image>().color=id==avatarSelection?new Color(.59f,.83f,.43f):new Color(.85f,.94f,.73f);
                var icon=HomeBall(choice.transform,"AvatarIcon",0,10,70);icon.raycastTarget=false;SetAccountAvatar(icon,id);
                string caption=id==0?"默认头像":OfficialSkinCatalog.Title(id-1);if(caption.StartsWith("#"))caption="经典球球";
                var title=Label(choice.transform,caption,new Vector2(0,-35),new Vector2(140,26),16,HomeInk);
                title.raycastTarget=false;title.resizeTextForBestFit=true;title.resizeTextMinSize=12;title.resizeTextMaxSize=16;
                choice.interactable=!avatarSaving;
            }
            avatarPageText.text=(avatarPage+1)+" / "+((total+AvatarsPerPage-1)/AvatarsPerPage);
            avatarConfirm.interactable=!avatarSaving;
        }
        public void AvatarSaveState(bool busy,string error=null)
        {
            avatarSaving=busy;if(avatarConfirm==null)return;
            avatarConfirm.interactable=!busy;avatarConfirm.GetComponentInChildren<Text>().text=busy?"正在保存…":"确认保存";
            if(avatarSaveMessage!=null)avatarSaveMessage.text=error??"";
        }
        public void AvatarSaved(ProfileDto profile)
        {CloseHomeModal();UpdateNetworkProfile(profile);HomeAccountAvatar(profile.avatarSkinId);}
    }
}
