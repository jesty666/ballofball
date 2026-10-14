using System;
using UnityEngine;

namespace Ball.Runtime
{
    public static class PlayerIdentity
    {
        private static readonly string[] Names={"番茄","青蛙","塔坦","咯洛洛","希哩哩","咕噜","菲露露","指南针","足球","西瓜","南瓜","狗"};
        private static readonly string[] Cached=CreateNames();
        private static readonly int[] CachedSkins=CreateSkinIds();
        private const string PlayerNameKey="player.displayName";
        private const string PlayerSkinKey="player.skinId";
        private static string playerName;
        private static string[] networkNames;
        private static int[] networkSkins;
        private static int playerSkinId,selectedSkinId;
        static PlayerIdentity()
        {
            playerName=PlayerPrefs.GetString(PlayerNameKey,"你").Trim();
            if(string.IsNullOrEmpty(playerName)) playerName="你";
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
            if(names==null) { networkNames=null; networkSkins=null; return; }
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
        { playerSkinId=selectedSkinId>=0?selectedSkinId:OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(playerName)); }
        public static void SetPlayerName(string value)
        {
            value=(value??string.Empty).Trim();
            if(value.Length>12) value=value.Substring(0,12);
            if(string.IsNullOrEmpty(value)) value="你";
            playerName=value; UpdateSkin();
            PlayerPrefs.SetString(PlayerNameKey,playerName); PlayerPrefs.Save();
        }
    }
}
