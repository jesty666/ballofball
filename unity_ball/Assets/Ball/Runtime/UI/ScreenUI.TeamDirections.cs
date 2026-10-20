using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private sealed class TeamDirection
        {
            public RectTransform Root,Arrow,NamePlate;
            public Text Name;
            public int Owner=-1;
        }
        private TeamDirection[] teamDirections;
        private object compassModel;
        private int compassSelf=-1,compassTeam;
        private readonly bool[] directionVisible=new bool[64];
        private void ClearTeammateDirections() {teamDirections=null;compassModel=null;compassSelf=-1;}

        public void UpdateTeammateDirections(IMatchReadModel model,WorldRenderer world,int self)
        {
            var scene=model as ReplicatedScene;
            bool freeFriends=model!=null&&model.Config.Mode==GameMode.Free&&
                (scene==null||scene.ControlledSlot==self&&scene.ControlledSlot>=0);
            if(model==null||world==null||page==null||self<0||self>=model.Config.Players||
                !freeFriends&&(model.Config.Mode!=GameMode.Teams||model.Config.ExternalTeamId(self)<=0))
            {HideTeammateDirections();return;}
            int team=freeFriends?0:model.Config.ExternalTeamId(self);
            int capacity=4;
            if(freeFriends)
            {
                capacity=0;
                for(int owner=0;owner<model.Config.Players;owner++)if(CompassMember(model,owner,self,team,true))capacity++;
            }
            EnsureTeammateDirections(Mathf.Max(1,capacity));
            if(!ReferenceEquals(compassModel,model)||compassSelf!=self||compassTeam!=team)
            {
                compassModel=model;compassSelf=self;compassTeam=team;
                foreach(var direction in teamDirections){direction.Owner=-1;direction.Root.gameObject.SetActive(false);}
            }
            for(int owner=0;owner<model.Config.Players;owner++)directionVisible[owner]=false;
            Camera camera=world.Camera;
            float height=2*camera.orthographicSize,width=height*camera.aspect;
            for(int id=0;id<model.Bodies.Length;id++)
            {
                Body body=model.Bodies[id];int owner=body.Owner;
                if(!body.Active||owner==self||!CompassMember(model,owner,self,team,freeFriends))continue;
                V2 position;float radius;
                if(!world.TryGetCompassBody(id,out position,out radius))continue;
                Vector3 view=camera.WorldToViewportPoint(new Vector3(position.X,position.Y,0));
                // A tiny visibility margin suppresses edge chatter. All rendered
                // fragments count, rather than only the selected largest cell.
                if(view.z>0&&view.x>=-radius/width-3f/camera.pixelWidth&&view.x<=1+radius/width+3f/camera.pixelWidth&&
                    view.y>=-radius/height-3f/camera.pixelHeight&&view.y<=1+radius/height+3f/camera.pixelHeight)
                    directionVisible[owner]=true;
            }
            Vector2 half=page.rect.size*.5f;
            Rect edges=Rect.MinMaxRect(page.rect.xMin+23,page.rect.yMin+23,page.rect.xMax-23,page.rect.yMax-23);
            Vector2 origin;
            // Camera center and safe-area center differ on notched phones.
            RectTransformUtility.ScreenPointToLocalPointInRectangle(page,camera.pixelRect.center,null,out origin);
            int member=0;
            for(int owner=0;owner<model.Config.Players&&member<teamDirections.Length;owner++)
            {
                if(owner==self||!CompassMember(model,owner,self,team,freeFriends))continue;
                int index=member++;TeamDirection indicator=teamDirections[index];
                indicator.Owner=owner;
                V2 position=default;
                bool active=!directionVisible[owner]&&world.TryGetCompassPlayer(model,owner,out position);
                if(!active){indicator.Root.gameObject.SetActive(false);continue;}
                // Split cells may surround the camera. An in-view center has
                // no meaningful offscreen bearing even if every cell is outside.
                Vector3 view=camera.WorldToViewportPoint(new Vector3(position.X,position.Y,0));
                if(view.z<=0||view.x>=0&&view.x<=1&&view.y>=0&&view.y<=1)
                {indicator.Root.gameObject.SetActive(false);continue;}
                string nickname=PlayerIdentity.Name(owner);
                if(indicator.Name.text!=nickname)indicator.Name.text=nickname;
                float nameWidth=Mathf.Clamp(indicator.Name.preferredWidth+20,64,176);
                Vector3 screen=camera.WorldToScreenPoint(new Vector3(position.X,position.Y,0));Vector2 target;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(page,new Vector2(screen.x,screen.y),null,out target);
                Vector2 bearing=target-origin;
                Vector2 point=CompassRayPoint(origin,bearing,edges);
                // Never move arrows around the perimeter to make room for names.
                // Doing so changed the indicated side and flipped each frame.
                indicator.Root.anchoredPosition=point;
                indicator.Arrow.localRotation=Quaternion.Euler(0,0,Mathf.Atan2(bearing.y,bearing.x)*Mathf.Rad2Deg);
                indicator.Root.gameObject.SetActive(true);
                indicator.NamePlate.sizeDelta=new Vector2(nameWidth,28);
                ((RectTransform)indicator.Name.transform).sizeDelta=new Vector2(nameWidth-14,25);
                // Each label follows only its own arrow. Overlap with other
                // teammates or HUD is intentional; never stack or rearrange it.
                indicator.NamePlate.anchoredPosition=CompassNamePoint(point,half,nameWidth)-point;
            }
            for(int index=member;index<teamDirections.Length;index++)teamDirections[index].Root.gameObject.SetActive(false);
        }
        private static bool CompassMember(IMatchReadModel model,int owner,int self,int team,bool freeFriends)
        { return owner!=self&&(freeFriends?PlayerIdentity.IsMutual(owner):model.Config.ExternalTeamId(owner)==team); }
        internal static Vector2 CompassEdge(Vector2 target,Vector2 extent)
        {return CompassRayPoint(Vector2.zero,target,Rect.MinMaxRect(-extent.x,-extent.y,extent.x,extent.y));}
        internal static Vector2 CompassRayPoint(Vector2 origin,Vector2 bearing,Rect edges)
        {
            float x=Mathf.Abs(bearing.x)<.00001f?float.PositiveInfinity:((bearing.x>0?edges.xMax:edges.xMin)-origin.x)/bearing.x;
            float y=Mathf.Abs(bearing.y)<.00001f?float.PositiveInfinity:((bearing.y>0?edges.yMax:edges.yMin)-origin.y)/bearing.y;
            return origin+bearing*Mathf.Min(x,y);
        }
        private static Vector2 ClampCompassName(Vector2 point,Vector2 half,float width)
        {return new Vector2(Mathf.Clamp(point.x,-half.x+width*.5f+7,half.x-width*.5f-7),Mathf.Clamp(point.y,-half.y+21,half.y-21));}
        private static Vector2 CompassNamePoint(Vector2 point,Vector2 half,float width)
        {return ClampCompassName(point+new Vector2(0,point.y< -half.y+80?32:-32),half,width);}
        private void HideTeammateDirections()
        {if(teamDirections!=null)foreach(var direction in teamDirections)direction.Root.gameObject.SetActive(false);}
        private void EnsureTeammateDirections(int capacity)
        {
            int previous=teamDirections==null?0:teamDirections.Length;
            if(previous>=capacity)return;
            System.Array.Resize(ref teamDirections,Mathf.Min(64,capacity));
            for(int index=previous;index<teamDirections.Length;index++)
            {
                var root=new GameObject("TeammateDirection"+index,typeof(RectTransform)).GetComponent<RectTransform>();
                root.SetParent(page,false);root.sizeDelta=new Vector2(32,32);
                var arrow=new GameObject("Arrow",typeof(RectTransform),typeof(TeamDirectionGraphic)).GetComponent<RectTransform>();
                arrow.SetParent(root,false);arrow.sizeDelta=new Vector2(32,32);
                var graphic=arrow.GetComponent<TeamDirectionGraphic>();graphic.color=new Color(.4f,1,.38f);graphic.raycastTarget=false;
                var shadow=arrow.gameObject.AddComponent<Shadow>();shadow.effectColor=new Color(0,0,0,.75f);shadow.effectDistance=new Vector2(1,-1);
                var plate=Box(root,"Name",new Vector2(0,-32),new Vector2(160,28),new Color(.025f,.09f,.07f,.78f));
                plate.GetComponent<Image>().raycastTarget=false;SettingsPanel.Round(plate.GetComponent<Image>());
                Text label=Label(plate,"",Vector2.zero,new Vector2(194,25),16,new Color(.82f,1,.8f));
                label.horizontalOverflow=HorizontalWrapMode.Wrap;label.supportRichText=false;
                label.resizeTextForBestFit=true;label.resizeTextMinSize=11;label.resizeTextMaxSize=16;
                teamDirections[index]=new TeamDirection {Root=root,Arrow=arrow,NamePlate=plate,Name=label};
                root.gameObject.SetActive(false);
            }
        }
    }
}
