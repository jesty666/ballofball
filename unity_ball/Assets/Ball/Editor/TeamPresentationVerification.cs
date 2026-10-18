using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Network;
using Ball.Runtime;
using UnityEngine;

namespace Ball.Editor
{
    // Explicit Editor verification; never runs on startup or changes assets.
    public static class TeamPresentationVerification
    {
        private static readonly string[] Names={"希哩哩","塔坦","哈塔","指南针","伞","剪纸","咯洛洛","草莓","地球","月亮","猫猫","熊猫","狗","西瓜","桔子","笑脸","熊老","鼠","苹果","牛","火星","虎","鸟","糖果","巧克力","青蛙","篮球","足球","冥王星","菲露露","咕噜咕噜"};
        private static readonly int[] ExpectedSkins={142,140,141,28,22,23,144,92,2,3,1,5,7,8,9,10,12,13,15,16,18,19,20,24,26,293,37,38,65,143,145};
        // Independently calculated offline from the explicit UTF16LE/FNV and
        // xorshift Fisher-Yates contract, not from the Runtime method output.
        private static readonly int[] NetworkGolden={22,9,7,18,143,15,16,92,20,10};
        [Serializable] private sealed class Report
        {
            public bool passed;
            public int checks,candidates,atlasPages;
            public string error,unityVersion;
            public string scope="Actual catalog/atlas resources and TeamPresentation on Unity runtime; network fixtures set identity-only ReplicatedScene properties, not transport/hash-validated scene envelopes. Local assignment preserves Domain state. Not live network/Android validation.";
            public int[] networkGolden,networkGenerationChanged,networkRoomChanged,localA,localB;
        }
        private static Report report;
        private sealed class LocalModel : IMatchReadModel
        {
            public MatchConfig Config {get;private set;}
            public LocalModel(MatchConfig config){Config=config;}
            public Body[] Bodies {get{return Array.Empty<Body>();}}
            public Pellet[] Pellets {get{return Array.Empty<Pellet>();}}
            public V2[] Viruses {get{return Array.Empty<V2>();}}
            public V2[] VirusPrevious {get{return Array.Empty<V2>();}}
            public V2[] VirusVelocity {get{return Array.Empty<V2>();}}
            public float[] VirusMass {get{return Array.Empty<float>();}}
            public bool[] VirusActive {get{return Array.Empty<bool>();}}
            public int[] SpawnVersions {get{return Array.Empty<int>();}}
            public int StaticFoodVersion {get{return 0;}}
            public int Team(int owner){return Config.TeamId(owner);}
            public int TeamCount {get{return Config.TeamCount;}}
            public float[] TeamMass {get{return Array.Empty<float>();}}
            public V2[] TeamCenters {get{return Array.Empty<V2>();}}
            public int TeamRank(int owner){return 1;}
        }
        private static void Check(bool value,string message)
        {report.checks++;if(!value)throw new InvalidOperationException(message);}
        private static bool Same(int[] first,int[] second)
        {
            if(first==null||second==null||first.Length!=second.Length)return false;
            for(int i=0;i<first.Length;i++)if(first[i]!=second[i])return false;
            return true;
        }
        private static void SetScene(ReplicatedScene scene,string property,object value)
        {
            var info=typeof(ReplicatedScene).GetProperty(property,BindingFlags.Instance|BindingFlags.Public);
            Check(info!=null&&info.GetSetMethod(true)!=null,"Missing scene identity setter "+property);
            info.SetValue(scene,value,null);
        }
        private static ReplicatedScene Replica(MatchConfig config,string room,uint generation)
        {
            var scene=new ReplicatedScene();
            SetScene(scene,"Config",config);SetScene(scene,"RoomId",room);SetScene(scene,"RoomGeneration",generation);
            return scene;
        }
        private static int[] Snapshot(int count=8)
        {
            var ids=new int[count];var skins=new HashSet<int>();var names=new HashSet<string>();
            for(int team=0;team<count;team++)
            {
                string name=TeamPresentation.Name(team);int id=TeamPresentation.SkinId(team);
                int expected=Array.IndexOf(Names,name);
                Check(expected>=0&&ExpectedSkins[expected]==id,"Theme name does not resolve to its real texture");
                Check(skins.Add(id)&&names.Add(name),"Teams repeat a theme or texture");
                Check(TeamPresentation.Prefix(team)=="["+name+"]","Team prefix changed or added a team suffix");
                ids[team]=id;
            }
            return ids;
        }
        private static void VerifyResources()
        {
            var seen=new HashSet<int>();var pages=new HashSet<int>();
            for(int i=0;i<Names.Length;i++)
            {
                string key=Names[i]=="哈塔"?"哈嗒":Names[i];
                int id=OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(key));
                OfficialSkinCatalog.Skin skin;
                Check(id==ExpectedSkins[i]&&seen.Add(id)&&OfficialSkinCatalog.TryGet(id,out skin),"Missing or changed catalog mapping: "+Names[i]);
                OfficialSkinCatalog.TryGet(id,out skin);
                Check(skin.page>=0&&skin.page<OfficialSkinCatalog.PageCount&&skin.u>=0&&skin.v>=0&&skin.width>0&&skin.height>0&&
                    skin.u+skin.width<=1.00001f&&skin.v+skin.height<=1.00001f,"Invalid real atlas coordinates: "+Names[i]);
                if(pages.Add(skin.page))
                {
                    var atlas=OfficialSkinCatalog.Atlas(skin.page);
                    Check(atlas!=null&&atlas.width>0&&atlas.height>0,"Missing imported team atlas page");
                }
            }
            report.candidates=seen.Count;report.atlasPages=pages.Count;
            Check(report.candidates==31,"Not all requested themes have unique real resources");
        }
        private static void VerifyNetwork()
        {
            const string room="team-presentation-fixture-甲";
            var config=new MatchConfig(GameMode.Teams,players:40,foodCount:0);
            var a=Replica(config,room,7);TeamPresentation.Bind(a);
            report.networkGolden=Snapshot(10);
            Check(Same(report.networkGolden,NetworkGolden),"Stable network assignment differs from independent offline golden");
            var copy=Replica(new MatchConfig(GameMode.Teams,players:40,foodCount:0),room,7);
            SetScene(copy,"SessionGeneration",91u);SetScene(copy,"BaselineId",8u);SetScene(copy,"SubscriptionGeneration",6u);
            TeamPresentation.Bind(copy);Check(Same(report.networkGolden,Snapshot(10)),"New replica/session/baseline changed the same room themes");
            for(int i=0;i<120;i++)TeamPresentation.Bind(copy);
            Check(Same(report.networkGolden,Snapshot(10)),"Repeated Bind reshuffled themes");
            SetScene(copy,"RoomGeneration",8u);TeamPresentation.Bind(copy);report.networkGenerationChanged=Snapshot(10);
            Check(!Same(report.networkGolden,report.networkGenerationChanged),"Chosen new generation did not change assignment");
            SetScene(copy,"RoomGeneration",7u);SetScene(copy,"RoomId","team-presentation-fixture-乙");
            TeamPresentation.Bind(copy);report.networkRoomChanged=Snapshot(10);
            Check(!Same(report.networkGolden,report.networkRoomChanged),"Chosen new room did not change assignment");
            TeamPresentation.Bind(a);Check(Same(report.networkGolden,Snapshot(10)),"Network A→B→A did not recover assignment");
            // Fixed identity corpus proves every catalog candidate can actually
            // reach the Runtime pool, including rule aliases and later entries.
            var union=new HashSet<int>();
            for(int i=0;i<64;i++)
            {
                SetScene(copy,"RoomId","team-pool-fixture-"+i);SetScene(copy,"RoomGeneration",1u);TeamPresentation.Bind(copy);
                foreach(int skin in Snapshot(10))union.Add(skin);
            }
            Check(union.Count==ExpectedSkins.Length,"Runtime pool silently excluded a valid requested theme");
            var legacy=Replica(new MatchConfig(GameMode.Teams,players:50,foodCount:0,allowLegacyTeamCapacity:true),room,7);
            TeamPresentation.Bind(legacy);Check(Same(report.networkGolden,Snapshot(10)),"Legacy ten-team roster changed identity or repeats/overflows");
            Check(TeamPresentation.SkinId(-1)==-1&&TeamPresentation.SkinId(10)==-1&&TeamPresentation.SkinId(int.MaxValue)==-1&&
                TeamPresentation.Prefix(-1)==string.Empty&&TeamPresentation.Prefix(10)==string.Empty,"Invalid team index overrides a player skin/name");
        }
        private static void VerifyLocalAndFree()
        {
            string playerName=PlayerIdentity.PlayerName;int skinId=PlayerIdentity.SkinId(0);
            var configA=new MatchConfig(GameMode.Teams,players:40,foodCount:0);
            var actual=new MatchSimulation(configA);
            using(var hasher=new ReplayStateHasher())
            {
                string before=Convert.ToBase64String(hasher.Hash(actual));
                TeamPresentation.Bind(actual);report.localA=Snapshot(10);
                TeamPresentation.Bind(new LocalModel(configA));Check(Same(report.localA,Snapshot(10)),"Same config through another model changed local themes");
                var configB=new MatchConfig(GameMode.Teams,players:40,foodCount:0,seed:configA.Seed);
                TeamPresentation.Bind(new LocalModel(configB));report.localB=Snapshot(10);
                Check(!Same(report.localA,report.localB),"New local match reused deterministic Domain seed for themes");
                TeamPresentation.Bind(actual);Check(Same(report.localA,Snapshot(10)),"Local A→B→A reassigned themes");
                Check(before==Convert.ToBase64String(hasher.Hash(actual)),"Team binding changed actual Domain/RNG state");
                TeamPresentation.Bind(new LocalModel(new MatchConfig(GameMode.Free,players:60,foodCount:0)));
                for(int i=-1;i<=10;i++)Check(TeamPresentation.SkinId(i)==-1&&TeamPresentation.Prefix(i)==string.Empty,"Free play overrides name/skin");
                Check(PlayerIdentity.PlayerName==playerName&&PlayerIdentity.SkinId(0)==skinId,"Team themes changed editable player identity");
                TeamPresentation.Bind(actual);Check(Same(report.localA,Snapshot(10)),"Free render invalidated previous local match theme");
                TeamPresentation.Bind(null);Check(TeamPresentation.SkinId(0)==-1&&TeamPresentation.Prefix(0)==string.Empty,"Null model retained active skin override");
            }
        }
        // -executeMethod Ball.Editor.TeamPresentationVerification.Verify
        // Optional: -teamPresentationReport /absolute/new-report.json
        public static void Verify()
        {
            report=new Report {unityVersion=Application.unityVersion};string path=null;
            string[] args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,"-teamPresentationReport");
            if(index>=0&&index+1<args.Length)path=Path.GetFullPath(args[index+1]);
            try
            {
                RandomNicknameVerification.Verify();
                VerifyResources();VerifyNetwork();VerifyLocalAndFree();report.passed=true;
                Debug.Log("TEAM_PRESENTATION_VERIFY PASS candidates="+report.candidates+" checks="+report.checks);
            }
            catch(Exception error){report.error=error.ToString();Debug.LogError("TEAM_PRESENTATION_VERIFY FAIL "+error);throw;}
            finally
            {
                TeamPresentation.Bind(null);
                if(!string.IsNullOrEmpty(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                    using(var writer=new StreamWriter(stream))writer.Write(JsonUtility.ToJson(report,true));
                }
            }
        }
    }
}
