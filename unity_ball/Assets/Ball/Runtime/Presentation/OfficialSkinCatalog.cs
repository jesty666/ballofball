using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ball.Runtime
{
    public static class OfficialSkinCatalog
    {
        [Serializable] public sealed class Skin
        {
            public int id,page;
            public float u,v,width,height;
            public Rect UV { get { return new Rect(u,v,width,height); } }
        }
        [Serializable] public sealed class Rule
        {
            public int id,type;
            public string[] keys;
            public string resource;
            public int[] emoji;
        }
        [Serializable] private sealed class Data
        {
            public int pages;
            public Skin[] skins;
            public Rule[] rules;
        }
        private static readonly Data data;
        private static readonly Dictionary<int,Skin> byId=new Dictionary<int,Skin>();
        private static readonly Dictionary<int,string> titles=new Dictionary<int,string>();
        private static readonly Texture2D[] atlases;
        static OfficialSkinCatalog()
        {
            TextAsset json=Resources.Load<TextAsset>("Art/NameSkins/catalog");
            if(json==null) throw new InvalidOperationException("Official skin catalog missing");
            data=JsonUtility.FromJson<Data>(json.text);
            atlases=new Texture2D[data.pages];
            foreach(Skin skin in data.skins) byId.Add(skin.id,skin);
            foreach(Rule rule in data.rules)
                foreach(string key in rule.keys)
                    if(!string.IsNullOrEmpty(key)) { titles[rule.id]=key; break; }
        }
        public static int PageCount { get { return data.pages; } }
        public static Skin[] Skins { get { return data.skins; } }
        public static Rule[] Rules { get { return data.rules; } }
        public static bool TryGet(int id,out Skin skin) { return byId.TryGetValue(id,out skin); }
        public static string Title(int id)
        {
            string title;
            return titles.TryGetValue(id,out title)?title:"#"+id;
        }
        public static Texture2D Atlas(int page)
        {
            if(atlases[page]==null)
            {
                atlases[page]=Resources.Load<Texture2D>("Art/NameSkins/atlas_"+page);
                if(atlases[page]==null) throw new InvalidOperationException("Official skin atlas missing: "+page);
            }
            return atlases[page];
        }
        // CheckIcon.Init separates type 1/2 from ordinary names and excludes
        // type 3. Keep configuration order, including an unavailable first match.
        public static int MatchName(string name,int type=0)
        {
            if(string.IsNullOrEmpty(name)||type==3) return -1;
            string lower=name.ToLower();
            foreach(Rule rule in data.rules)
            {
                if(rule.type!=type) continue;
                foreach(string key in rule.keys)
                    if(!string.IsNullOrEmpty(key)&&lower.Contains(key)) return rule.id;
            }
            return -1;
        }
        public static int TextureId(int ruleId)
        {
            foreach(Rule rule in data.rules)
                if(rule.id==ruleId)
                {
                    int id;
                    return int.TryParse(rule.resource,out id)&&byId.ContainsKey(id)?id:-1;
                }
            return byId.ContainsKey(ruleId)?ruleId:-1;
        }
    }
}
