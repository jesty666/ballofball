using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Ball.Editor
{
    public sealed class LaunchBuildConfiguration:IPreprocessBuildWithReport
    {
        public int callbackOrder=>-20;
        public void OnPreprocessBuild(BuildReport report){Apply();}
        public static void Apply()
        {
            const string folder="Assets/Ball/Runtime/Resources/Art/Launch/";
            foreach(string name in new[]{"launch_background.png","app_icon.png"})
            {
                var importer=AssetImporter.GetAtPath(folder+name) as TextureImporter;
                if(importer==null)throw new BuildFailedException("Launch artwork is missing: "+name);
                bool changed=importer.textureType!=TextureImporterType.Default||importer.textureCompression!=TextureImporterCompression.Uncompressed||
                    importer.mipmapEnabled||importer.wrapMode!=TextureWrapMode.Clamp||importer.maxTextureSize!=2048||importer.npotScale!=TextureImporterNPOTScale.None;
                if(changed){importer.textureType=TextureImporterType.Default;importer.textureCompression=TextureImporterCompression.Uncompressed;
                    importer.mipmapEnabled=false;importer.wrapMode=TextureWrapMode.Clamp;importer.maxTextureSize=2048;importer.npotScale=TextureImporterNPOTScale.None;importer.SaveAndReimport();}
            }
            PlayerSettings.SplashScreen.showUnityLogo=false;PlayerSettings.SplashScreen.show=false;
            PlayerSettings.SplashScreen.backgroundColor=new Color(.66f,.9f,.74f);
            var icon=AssetDatabase.LoadAssetAtPath<Texture2D>(folder+"app_icon.png");
            PlayerSettings.SetIconsForTargetGroup(BuildTargetGroup.Unknown,new[]{icon});
            int count=PlayerSettings.GetIconSizesForTargetGroup(BuildTargetGroup.Android).Length;
            if(count>0){var icons=new Texture2D[count];for(int i=0;i<count;i++)icons[i]=icon;PlayerSettings.SetIconsForTargetGroup(BuildTargetGroup.Android,icons);}
            if(PlayerSettings.SplashScreen.show||PlayerSettings.SplashScreen.showUnityLogo)throw new BuildFailedException("Unity splash setting was not applied.");
            Debug.Log("BALL_CUSTOM_LAUNCH PASSED unity_splash=false unity_logo=false custom_icon=true");
        }
    }
}
