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
        private static readonly string[] randomNames;
        private static readonly int[] randomNameSkins;
        private static readonly IReadOnlyList<string> randomNamesView;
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
            BuildRandomNames(out randomNames,out randomNameSkins);
            randomNamesView=Array.AsReadOnly(randomNames);
        }
        public static int PageCount { get { return data.pages; } }
        public static Skin[] Skins { get { return data.skins; } }
        public static Rule[] Rules { get { return data.rules; } }
        // One usable canonical nickname per reachable ordinary texture. The
        // read-only view cannot mutate the catalog's cached selection pool.
        public static IReadOnlyList<string> RandomNicknames { get { return randomNamesView; } }
        public static string RandomNickname(string currentName=null)
        {
            if(randomNames.Length==0)throw new InvalidOperationException("No usable nickname skins in official catalog");
            int previous=Array.IndexOf(randomNameSkins,TextureId(MatchName(currentName)));
            if(previous<0||randomNames.Length==1)return randomNames[UnityEngine.Random.Range(0,randomNames.Length)];
            int index=UnityEngine.Random.Range(0,randomNames.Length-1);
            return randomNames[index>=previous?index+1:index];
        }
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
        private static void BuildRandomNames(out string[] names,out int[] skins)
        {
            var chosen=new List<string>();var textureIds=new List<int>();var byTexture=new Dictionary<int,int>();
            foreach(Rule rule in data.rules)
            {
                if(rule.type!=0)continue;
                int texture=TextureId(rule.id);if(texture<0)continue;
                string canonical=null;
                foreach(string key in rule.keys)
                {
                    if(!UsableNickname(key)||TextureId(MatchName(key))!=texture)continue;
                    if(canonical==null||!HasChinese(canonical)&&HasChinese(key))canonical=key;
                    if(HasChinese(canonical))break;
                }
                if(canonical==null)continue;
                int existing;
                if(byTexture.TryGetValue(texture,out existing))
                {
                    if(!HasChinese(chosen[existing])&&HasChinese(canonical))chosen[existing]=canonical;
                    continue;
                }
                byTexture.Add(texture,chosen.Count);chosen.Add(canonical);textureIds.Add(texture);
            }
            names=chosen.ToArray();skins=textureIds.ToArray();
        }
        private static bool UsableNickname(string name)
        {
            // Match the actual home field's UTF-16 character limit. Never
            // truncate an alias into a different matcher result.
            if(string.IsNullOrWhiteSpace(name)||name.Length>12||name.Trim()!=name)return false;
            foreach(char value in name)if(char.IsControl(value))return false;
            return true;
        }
        private static bool HasChinese(string name)
        {
            foreach(char value in name)
                if(value>='\u3400'&&value<='\u9fff'||value>='\uf900'&&value<='\ufaff')return true;
            return false;
        }
    }
}
