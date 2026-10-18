using System;

namespace Ball.Runtime
{
    [Serializable]
    public sealed class AppUpdateManifest
    {
        public const string Repository="qq_40677486/balls";
        public const string PublicUrl="https://api.gitcode.com/api/v5/repos/"+Repository+"/raw/updates/android.json?ref=main";
        public const string ReleasesUrl="https://gitcode.com/"+Repository+"/releases";
        public int schemaVersion,versionCode,minSupportedVersionCode;
        public bool enabled,forceUpdate;
        public string packageId,platform,version,title,apkUrl,sha256,publishedAt;
        public long apkSize;
        public string[] notes;

        public bool Required(int installedCode) {return forceUpdate||installedCode<minSupportedVersionCode;}
        public bool IsNewer(int installedCode) {return enabled&&versionCode>installedCode;}
        public void Validate(bool allowLoopback=false)
        {
            if(schemaVersion!=1||platform!="android"||packageId!="org.cellgarden.offline")throw new FormatException("update_identity");
            if(versionCode<=0||minSupportedVersionCode<0||minSupportedVersionCode>versionCode||
                string.IsNullOrWhiteSpace(version)||version.Length>40||string.IsNullOrWhiteSpace(title)||title.Length>120)
                throw new FormatException("update_version");
            if(apkSize<1024||apkSize>512L*1024*1024||sha256==null||sha256.Length!=64)throw new FormatException("update_file");
            foreach(char c in sha256)if(!Uri.IsHexDigit(c))throw new FormatException("update_hash");
            if(!Uri.TryCreate(apkUrl,UriKind.Absolute,out var uri)||uri.UserInfo!=""||uri.Fragment!="")throw new FormatException("update_url");
            bool local=allowLoopback&&uri.Scheme=="http"&&uri.Host=="127.0.0.1";
            if(!local&&(uri.Scheme!="https"||uri.Host!="gitcode.com"||!uri.IsDefaultPort||
                !uri.AbsolutePath.StartsWith("/"+Repository+"/releases/download/",StringComparison.Ordinal)))
                throw new FormatException("update_source");
            if(notes==null||notes.Length<1||notes.Length>40)throw new FormatException("update_notes");
            int length=0;foreach(string note in notes){if(string.IsNullOrWhiteSpace(note))throw new FormatException("update_notes");length+=note.Length;}
            if(length>12000)throw new FormatException("update_notes_length");
        }
    }
}
