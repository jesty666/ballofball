using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Ball.Domain;
using Ball.Network;
using UnityEngine;

namespace Ball.Runtime
{
    /// <summary>
    /// Per-match themes for normalized team slots. This never changes a
    /// player's account/round name, team membership, or simulation RNG.
    /// </summary>
    public static class TeamPresentation
    {
        private static readonly string[] FallbackNames={"翡翠队","珊瑚队","紫晶队","琥珀队","青竹队","赤焰队","星河队","月影队","霜雪队","流光队"};
        private static readonly string[] RequestedThemes={"希哩哩","塔坦","哈塔","指南针","伞","剪纸","咯洛洛","草莓","地球","月亮","猫猫","熊猫","狗","西瓜","桔子","笑脸","熊老","鼠","苹果","牛","火星","虎","鸟","糖果","巧克力","青蛙","篮球","足球","冥王星","菲露露","咕噜咕噜"};
        private static readonly Color[] Colors={
            new Color(.25f,.87f,.65f),new Color(1,.56f,.32f),new Color(.63f,.51f,.98f),
            new Color(.98f,.78f,.25f),new Color(.28f,.78f,.86f),new Color(.95f,.32f,.35f),
            new Color(.38f,.55f,1f),new Color(.82f,.46f,.9f),new Color(.72f,.88f,.96f),new Color(.92f,.92f,.38f)
        };
        private readonly struct Theme
        {
            public readonly string Name,Prefix;
            public readonly int Skin;
            public Theme(string name,int skin) { Name=name; Prefix="["+name+"]"; Skin=skin; }
        }
        private sealed class Assignment
        {
            public readonly Theme[] Themes;
            public Assignment(uint seed)
            {
                Theme[] shuffled=(Theme[])Candidates.Clone();
                for(int i=shuffled.Length-1;i>0;i--)
                {int j=NextBounded(ref seed,i+1);Theme swap=shuffled[i];shuffled[i]=shuffled[j];shuffled[j]=swap;}
                Themes=new Theme[TeamRules.LegacyTeamCount];
                Array.Copy(shuffled,Themes,Themes.Length);
            }
        }
        private static Theme[] candidates;
        private static Theme[] Candidates
        {
            get
            {
                if(candidates!=null)return candidates;
                var resolved=new List<Theme>();var used=new HashSet<int>();
                foreach(string name in RequestedThemes)
                {
                    // The supplied 哈塔 spelling has no catalog entry. The
                    // real rule141 includes 哈嗒 and hata/hada, resource141.
                    // 熊老 already matches the catalog's 熊 rule12; 青蛙
                    // matches 蛙 rule293. Preserve the requested theme labels.
                    string key=name=="哈塔"?"哈嗒":name;
                    int skinId=OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(key));
                    OfficialSkinCatalog.Skin skin;
                    if(OfficialSkinCatalog.TryGet(skinId,out skin)&&used.Add(skinId))resolved.Add(new Theme(name,skinId));
                }
                if(resolved.Count<TeamRules.LegacyTeamCount)throw new InvalidOperationException("Insufficient real team-theme textures");
                candidates=resolved.ToArray();return candidates;
            }
        }
        private static readonly ConditionalWeakTable<MatchConfig,Assignment> LocalAssignments=new ConditionalWeakTable<MatchConfig,Assignment>();
        private static Assignment assignment;
        private static MatchConfig localConfig;
        private static string networkRoom;
        private static uint networkGeneration;
        private static bool active,networkIdentity;
        private static Assignment finalAssignment;
        private static string finalRoom;
        private static uint finalGeneration;
        public static string MatchName(string room,uint generation,int externalTeam)
        {
            if(string.IsNullOrEmpty(room)||generation==0||externalTeam<1||externalTeam>TeamRules.LegacyTeamCount)return "未分队";
            if(finalAssignment==null||finalRoom!=room||finalGeneration!=generation)
            {finalAssignment=new Assignment(NetworkSeed(room,generation));finalRoom=room;finalGeneration=generation;}
            return finalAssignment.Themes[externalTeam-1].Name;
        }

        // Call once at Render entry. The normal per-frame path compares only
        // scalar identity and returns; it does not load/shuffle/allocate.
        public static void Bind(IMatchReadModel model)
        {
            if(model==null||model.Config==null||model.Config.Mode!=GameMode.Teams)
            {active=false;return;}
            var scene=model as ReplicatedScene;
            if(scene!=null)
            {
                if(!scene.Ready||string.IsNullOrEmpty(scene.RoomId)||scene.RoomGeneration==0)
                {active=false;return;}
                if(!networkIdentity||assignment==null||networkRoom!=scene.RoomId||networkGeneration!=scene.RoomGeneration)
                {
                    assignment=new Assignment(NetworkSeed(scene.RoomId,scene.RoomGeneration));
                    networkRoom=scene.RoomId;networkGeneration=scene.RoomGeneration;networkIdentity=true;localConfig=null;
                }
            }
            else if(networkIdentity||assignment==null||!ReferenceEquals(localConfig,model.Config))
            {
                assignment=LocalAssignments.GetValue(model.Config,CreateLocalAssignment);
                localConfig=model.Config;networkIdentity=false;networkRoom=null;networkGeneration=0;
            }
            active=true;
        }
        private static Assignment CreateLocalAssignment(MatchConfig config)
        {
            // A new local match is random even when its Domain seed is reused.
            // CWT retains its assignment while that config is alive, including
            // switching A→B→A, without keeping every old local match alive.
            uint seed=2166136261u;
            foreach(byte value in Guid.NewGuid().ToByteArray())seed=HashByte(seed,value);
            return new Assignment(seed==0?0x9e3779b9u:seed);
        }
        private static uint NetworkSeed(string room,uint generation)
        {
            // Explicit FNV-1a over UTF-16 little-endian code units followed by
            // generation LE. Do not use randomized/culture-specific GetHashCode
            // or System.Random implementation details across client runtimes.
            uint seed=2166136261u;
            foreach(char value in room)
            {seed=HashByte(seed,(byte)value);seed=HashByte(seed,(byte)(value>>8));}
            for(int shift=0;shift<32;shift+=8)seed=HashByte(seed,(byte)(generation>>shift));
            return seed==0?0x9e3779b9u:seed;
        }
        private static uint HashByte(uint seed,byte value) {return unchecked((seed^value)*16777619u);}
        private static int NextBounded(ref uint state,int count)
        {
            uint bound=(uint)count,threshold=unchecked(0u-bound)%bound,value;
            do
            {
                state^=state<<13;state^=state>>17;state^=state<<5;value=state;
            }while(value<threshold);
            return (int)(value%bound);
        }
        public static string Name(int team)
        {return active&&team>=0&&team<TeamRules.LegacyTeamCount?assignment.Themes[team].Name:FallbackNames[((team%FallbackNames.Length)+FallbackNames.Length)%FallbackNames.Length];}
        public static string Prefix(int team)
        {return active&&team>=0&&team<TeamRules.LegacyTeamCount?assignment.Themes[team].Prefix:string.Empty;}
        public static int SkinId(int team)
        {return active&&team>=0&&team<TeamRules.LegacyTeamCount?assignment.Themes[team].Skin:-1;}
        public static Color Color(int team) { return Colors[((team%Colors.Length)+Colors.Length)%Colors.Length]; }
    }
}
