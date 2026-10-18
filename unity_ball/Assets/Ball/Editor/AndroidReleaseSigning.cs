using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Ball.Editor
{
    public static class AndroidReleaseSigning
    {
        [Serializable] private sealed class Credentials
        {public string keystore,alias,storePassword,keyPassword;}
        public static void Apply()
        {
            string file=Environment.GetEnvironmentVariable("BALL_ANDROID_SIGNING_CONFIG");
            if(string.IsNullOrEmpty(file))file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".local/share/ballofball/android-signing/release-signing.json");
            if(!File.Exists(file))throw new BuildFailedException("Release signing is missing. Run tools/prepare-android-release-signing.py once, or restore its private backup.");
            var value=JsonUtility.FromJson<Credentials>(File.ReadAllText(file));
            if(value==null||!File.Exists(value.keystore)||string.IsNullOrEmpty(value.alias)||string.IsNullOrEmpty(value.storePassword)||string.IsNullOrEmpty(value.keyPassword))
                throw new BuildFailedException("Release signing configuration is incomplete; restore the original key and credentials.");
            PlayerSettings.Android.useCustomKeystore=true;PlayerSettings.Android.keystoreName=value.keystore;
            PlayerSettings.Android.keyaliasName=value.alias;PlayerSettings.Android.keystorePass=value.storePassword;PlayerSettings.Android.keyaliasPass=value.keyPassword;
        }
        public static void ClearPasswords()
        {PlayerSettings.Android.keystorePass="";PlayerSettings.Android.keyaliasPass="";}
    }
}
