using System;
using UnityEngine;

namespace Ball.Runtime
{
    public static class PlayerIdentity
    {
        public const int MaxNameLength=14;
        public const int MaxStoredNameLength=23;
        private static readonly string[] Names={"番茄","青蛙","塔坦","咯洛洛","希哩哩","咕噜","菲露露","指南针","足球","西瓜","南瓜","狗"};
        private static readonly string[] Cached=CreateNames();
        private static readonly int[] CachedSkins=CreateSkinIds();
        private const string PlayerNameKey="player.displayName";
        private const string PlayerSkinKey="player.skinId";
        private static string playerName;
        private static string[] networkNames;
        private static int[] networkSkins;
        private static int playerSkinId,selectedSkinId;
        private static readonly bool[] MutualSlots=new bool[64];
        public static bool IsMutual(int owner) { return owner>=0&&owner<MutualSlots.Length&&MutualSlots[owner]; }
        public static void SetMutualSlots(int[] slots)
        {
            Array.Clear(MutualSlots,0,MutualSlots.Length);
            if(slots!=null) foreach(int slot in slots) if(slot>=0&&slot<MutualSlots.Length) MutualSlots[slot]=true;
        }
        static PlayerIdentity()
        {
            string savedName=PlayerPrefs.GetString(PlayerNameKey,"你");
            playerName=NormalizePlayerName(savedName);
            if(playerName!=savedName){PlayerPrefs.SetString(PlayerNameKey,playerName);PlayerPrefs.Save();}
            selectedSkinId=PlayerPrefs.GetInt(PlayerSkinKey,-1);
            OfficialSkinCatalog.Skin skin;
            if(!OfficialSkinCatalog.TryGet(selectedSkinId,out skin)) selectedSkinId=-1;
            UpdateSkin();
        }
        private static string[] CreateNames()
        {
            var names=new string[64]; names[0]="你";
            for(int i=1;i<names.Length;i++) names[i]=Names[(i-1)%Names.Length]+" "+i;
            return names;
        }
        public static string Name(int owner)
        {
            if(networkNames!=null&&owner>=0&&owner<networkNames.Length) return networkNames[owner];
            return owner==0?playerName:Cached[Mathf.Clamp(owner,1,Cached.Length-1)];
        }
        public static void SetNetworkNames(string[] names)
        {
            // A room roster belongs to that match. It never changes the
            // independently editable next-round nickname or its PlayerPrefs.
            if(names==null) { networkNames=null; networkSkins=null; SetMutualSlots(null); SporeAppearance.ResetRoom(); return; }
            if(networkNames!=null&&networkNames.Length==names.Length)
            {
                bool equal=true; for(int i=0;i<names.Length;i++) if(networkNames[i]!=names[i]) { equal=false; break; }
                if(equal) return;
            }
            networkNames=(string[])names.Clone(); networkSkins=new int[names.Length];
            for(int i=0;i<names.Length;i++) networkSkins[i]=OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(names[i]));
        }
        private static int[] CreateSkinIds()
        {
            var ids=new int[64];
            for(int owner=1;owner<ids.Length;owner++) ids[owner]=OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(Cached[owner]));
            return ids;
        }
        // Home's 本轮昵称 is independent of the login/account display name.
        public static string PlayerName { get { return playerName; } }
        public static int SelectedSkinId { get { return selectedSkinId; } }
        public static int SkinId(int owner)
        {
            if(networkSkins!=null&&owner>=0&&owner<networkSkins.Length) return networkSkins[owner];
            return owner==0?playerSkinId:CachedSkins[Mathf.Clamp(owner,1,CachedSkins.Length-1)];
        }
        public static void SelectSkin(int id)
        {
            OfficialSkinCatalog.Skin skin;
            selectedSkinId=OfficialSkinCatalog.TryGet(id,out skin)?id:-1;
            UpdateSkin(); PlayerPrefs.SetInt(PlayerSkinKey,selectedSkinId); PlayerPrefs.Save();
        }
        private static void UpdateSkin()
        { playerSkinId=selectedSkinId>=0?selectedSkinId:OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(VisibleName(playerName))); }
        public static void SetPlayerName(string value)
        {
            playerName=NormalizePlayerName(value); UpdateSkin();
            PlayerPrefs.SetString(PlayerNameKey,playerName); PlayerPrefs.Save();
        }
        public static string NormalizePlayerName(string value)
        {
            value=(value??string.Empty).Trim();
            Color ignored; int marker=ColorMarkerLength(value,out ignored);
            if(marker>0)
            {
                string visible=value.Substring(marker); visible=TrimVisible(visible); value=value.Substring(0,marker)+visible;
                if(visible.Length==0)value=value.Substring(0,marker)+"你";
            }
            else if(value.Length>MaxNameLength)
            {
                value=TrimVisible(value);
            }
            return string.IsNullOrEmpty(value)?"你":value;
        }
        public static string VisibleName(string value)
        { Color ignored; int marker=ColorMarkerLength(value,out ignored); return marker>0?value.Substring(marker):value??string.Empty; }
        public static Color NameColor(string value)
        { Color color; return ColorMarkerLength(value,out color)>0?color:Color.white; }
        private static string TrimVisible(string value)
        {
            int end=Math.Min(MaxNameLength,value.Length);
            if(end>0&&end<value.Length&&char.IsHighSurrogate(value[end-1])&&char.IsLowSurrogate(value[end]))end--;
            return value.Substring(0,end);
        }
        private static int ColorMarkerLength(string value,out Color color)
        {
            color=Color.white;
            if(string.IsNullOrEmpty(value)||value.Length<9||value[0]!='['||value[1]!='#'||value[8]!=']')return 0;
            string hex=value.Substring(1,7);
            if(!ColorUtility.TryParseHtmlString(hex,out color))return 0;
            color.a=1;return 9;
        }
    }
}
