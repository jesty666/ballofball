using System;
using System.Collections.Generic;
using System.IO;
using Ball.Runtime;
using UnityEngine;

namespace Ball.Editor
{
    public static class RandomNicknameVerification
    {
        [Serializable] private sealed class Report
        {
            public bool passed;
            public int checks,nicknames,chineseNames,ordinaryRules,availableRules,unreachableRules,unavailableRules,atlasPages,randomDraws;
            public string error,unityVersion;
            public string scope="Actual built-in catalog and imported atlas validation. Every reachable ordinary skin has one usable canonical nickname. Random draws preserve Unity Random state; no PlayerPrefs or player identity writes. Not live networking/gameplay acceptance.";
        }
        private static Report report;
        private static void Check(bool value,string message)
        {report.checks++;if(!value)throw new InvalidOperationException(message);}
        private static bool Usable(string name)
        {
            if(string.IsNullOrWhiteSpace(name)||name.Length>12||name.Trim()!=name)return false;
            foreach(char c in name)if(char.IsControl(c))return false;
            return true;
        }
        private static bool Chinese(string name)
        {
            foreach(char c in name)if(c>='\u3400'&&c<='\u9fff'||c>='\uf900'&&c<='\ufaff')return true;
            return false;
        }
        private static int Texture(string name)
        {return OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(name));}
        private static void VerifyPool()
        {
            var pool=OfficialSkinCatalog.RandomNicknames;
            Check(pool!=null&&pool.Count==205,"Current supplied catalog must expose all 205 reachable ordinary skins");
            Check(ReferenceEquals(pool,OfficialSkinCatalog.RandomNicknames),"Random pool is rebuilt on each access");
            var byTexture=new Dictionary<int,string>();var names=new HashSet<string>(StringComparer.Ordinal);var pages=new HashSet<int>();
            foreach(string name in pool)
            {
                Check(Usable(name)&&names.Add(name),"Invalid, over-limit or duplicate canonical nickname");
                int texture=Texture(name);OfficialSkinCatalog.Skin skin;
                Check(texture>=0&&OfficialSkinCatalog.TryGet(texture,out skin)&&!byTexture.ContainsKey(texture),"Canonical nickname has no actual texture or duplicates a skin");
                byTexture.Add(texture,name);if(Chinese(name))report.chineseNames++;
                bool fromOrdinaryAlias=false;
                foreach(var rule in OfficialSkinCatalog.Rules)
                    if(rule.type==0&&OfficialSkinCatalog.TextureId(rule.id)==texture&&Array.IndexOf(rule.keys,name)>=0)
                    {fromOrdinaryAlias=true;break;}
                Check(fromOrdinaryAlias,"Nickname was invented instead of selected from an ordinary catalog alias");
                OfficialSkinCatalog.TryGet(texture,out skin);
                Check(skin.page>=0&&skin.page<OfficialSkinCatalog.PageCount&&skin.width>0&&skin.height>0,"Invalid nickname skin atlas record");
                if(pages.Add(skin.page))Check(OfficialSkinCatalog.Atlas(skin.page)!=null,"Nickname atlas resource missing");
            }
            var expected=new HashSet<int>();
            foreach(var rule in OfficialSkinCatalog.Rules)
            {
                if(rule.type!=0)continue;report.ordinaryRules++;
                int texture=OfficialSkinCatalog.TextureId(rule.id);
                if(texture<0){report.unavailableRules++;continue;}
                report.availableRules++;bool reachable=false,chinese=false;
                foreach(string alias in rule.keys)
                    if(Usable(alias)&&Texture(alias)==texture){reachable=true;chinese|=Chinese(alias);}
                if(!reachable){report.unreachableRules++;continue;}
                expected.Add(texture);
                Check(byTexture.ContainsKey(texture),"A reachable ordinary texture was omitted from random nicknames: "+rule.id);
                Check(!chinese||Chinese(byTexture[texture]),"A usable Chinese alias lost to a non-Chinese canonical");
            }
            Check(expected.SetEquals(byTexture.Keys),"Random pool includes unavailable/type1/type2/unreachable resources");
            Check(report.ordinaryRules==210&&report.availableRules==209&&report.unavailableRules==1&&report.unreachableRules==4,
                "Expected missing/shadowed rule coverage changed; review the supplied catalog rather than weakening its matcher");
            var writable=pool as IList<string>;
            Check(writable!=null&&writable.IsReadOnly,"Pool does not expose a read-only view");
            string original=pool[0];bool blocked=false;
            try{writable[0]="invalid-mutated-fixture";}catch(NotSupportedException){blocked=true;}
            Check(blocked&&pool[0]==original,"A caller can mutate cached canonical nicknames");
            report.nicknames=pool.Count;report.atlasPages=pages.Count;

            // Concrete source-order counterexamples. Having a texture record
            // alone does not make its displayed alias select that texture.
            Check(OfficialSkinCatalog.TextureId(146)==-1&&!names.Contains("竹鼠大作战"),"Unavailable rule146 entered random pool");
            foreach(int id in new[]{2007,205,206,220})Check(!byTexture.ContainsKey(id),"Shadowed own texture entered random pool: "+id);
            Check(Texture("躺赢狗")==7&&Texture("小丑男")==50&&Texture("小丑女")==50&&Texture("彩虹屁")==214,
                "Existing matcher source-order semantics changed");
            Check(Texture("青蛙")==293&&byTexture.ContainsKey(31)&&Texture(byTexture[31])==31&&!Chinese(byTexture[31]),
                "Legacy frog texture needs its usable non-Chinese alias, while Chinese 青蛙 matches earlier rule293");
        }
        private static void VerifyRandomDraws()
        {
            var pool=OfficialSkinCatalog.RandomNicknames;var names=new HashSet<string>(pool,StringComparer.Ordinal);
            foreach(string current in pool)
            {
                string next=OfficialSkinCatalog.RandomNickname(current);report.randomDraws++;
                Check(names.Contains(next)&&Texture(next)>=0&&Texture(next)!=Texture(current),"Random draw repeats current skin or returns a non-pool nickname");
            }
            foreach(string current in new[]{null,"unmatched_fixture_name_zzzz","青蛙","●—●"})
                for(int i=0;i<32;i++)
                {
                    string next=OfficialSkinCatalog.RandomNickname(current);report.randomDraws++;
                    Check(names.Contains(next)&&Usable(next)&&Texture(next)>=0,"Unknown/current-alias random draw has no usable skin");
                    if(Texture(current)>=0)Check(Texture(next)!=Texture(current),"Alternate current alias did not exclude its skin");
                }
        }
        // -executeMethod Ball.Editor.RandomNicknameVerification.Verify
        // Optional: -randomNicknameReport /absolute/new-report.json
        public static void Verify()
        {
            report=new Report {unityVersion=Application.unityVersion};string path=null;
            string[] args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,"-randomNicknameReport");
            if(index>=0&&index+1<args.Length)path=Path.GetFullPath(args[index+1]);
            var state=UnityEngine.Random.state;
            try
            {
                UnityEngine.Random.InitState(1973);VerifyPool();VerifyRandomDraws();report.passed=true;
                Debug.Log("RANDOM_NICKNAME_VERIFY PASS names="+report.nicknames+" checks="+report.checks+" draws="+report.randomDraws);
            }
            catch(Exception error){report.error=error.ToString();Debug.LogError("RANDOM_NICKNAME_VERIFY FAIL "+error);throw;}
            finally
            {
                UnityEngine.Random.state=state;
                if(!string.IsNullOrEmpty(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                    using(var writer=new StreamWriter(file))writer.Write(JsonUtility.ToJson(report,true));
                }
            }
        }
    }
}
