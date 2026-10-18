using System;
using UnityEngine;

namespace Ball.Runtime
{
    public static class PlayerIdentity
    {
        public const int MaxNameLength=14;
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
        { playerSkinId=selectedSkinId>=0?selectedSkinId:OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(playerName)); }
        public static void SetPlayerName(string value)
        {
            playerName=NormalizePlayerName(value); UpdateSkin();
            PlayerPrefs.SetString(PlayerNameKey,playerName); PlayerPrefs.Save();
        }
        public static string NormalizePlayerName(string value)
        {
            value=(value??string.Empty).Trim();
            if(value.Length>MaxNameLength)
            {
                int end=MaxNameLength;
                if(char.IsHighSurrogate(value[end-1])&&char.IsLowSurrogate(value[end]))end--;
                value=value.Substring(0,end);
            }
            return string.IsNullOrEmpty(value)?"你":value;
        }
    }
}
