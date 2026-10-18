using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace Ball.Editor
{
    public sealed class AndroidNetworkManifest : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder { get { return 0; } }
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifestPath = Path.Combine(path, "src/main/AndroidManifest.xml");
            var manifest = new XmlDocument();
            manifest.Load(manifestPath);
            var root = manifest.DocumentElement;
            const string android = "http://schemas.android.com/apk/res/android";
            foreach (string permission in new[] { "android.permission.WAKE_LOCK", "android.permission.ACCESS_WIFI_STATE", "android.permission.FOREGROUND_SERVICE", "android.permission.RECORD_AUDIO", "android.permission.REQUEST_INSTALL_PACKAGES" })
            {
                bool present = false;
                foreach (XmlNode node in root.ChildNodes)
                    if (node is XmlElement element && element.Name == "uses-permission" && element.GetAttribute("name", android) == permission)
                        present = true;
                if (present) continue;
                var entry = manifest.CreateElement("uses-permission");
                var name = manifest.CreateAttribute("android", "name", android);
                name.Value = permission;
                entry.Attributes.Append(name);
                root.PrependChild(entry);
            }
            XmlElement application = root.SelectSingleNode("application") as XmlElement;
            if (application == null)
            {
                application = manifest.CreateElement("application");
                root.AppendChild(application);
            }
            // Ask only after tapping the microphone; suppress Unity's automatic
            // dangerous-permission prompts at launch.
            var permissionDialog=application.SelectSingleNode("meta-data[@android:name='unityplayer.SkipPermissionsDialog']", NamespaceManager(manifest)) as XmlElement;
            if(permissionDialog==null){permissionDialog=manifest.CreateElement("meta-data");application.AppendChild(permissionDialog);}
            SetAndroidAttribute(manifest,permissionDialog,"name","unityplayer.SkipPermissionsDialog");SetAndroidAttribute(manifest,permissionDialog,"value","true");
            var microphone=root.SelectSingleNode("uses-feature[@android:name='android.hardware.microphone']", NamespaceManager(manifest)) as XmlElement;
            if(microphone==null){microphone=manifest.CreateElement("uses-feature");root.AppendChild(microphone);}
            SetAndroidAttribute(manifest,microphone,"name","android.hardware.microphone");SetAndroidAttribute(manifest,microphone,"required","false");
            const string serviceName = "org.cellgarden.offline.background.MatchBackgroundService";
            XmlElement service = null;
            foreach (XmlNode node in application.ChildNodes)
                if (node is XmlElement element && element.Name == "service" && element.GetAttribute("name", android) == serviceName)
                    service = element;
            if (service == null) { service = manifest.CreateElement("service"); application.AppendChild(service); }
            SetAndroidAttribute(manifest, service, "name", serviceName);
            SetAndroidAttribute(manifest, service, "exported", "false");
            SetAndroidAttribute(manifest, service, "stopWithTask", "true");
            SetAndroidAttribute(manifest, service, "foregroundServiceType", "shortService");
            const string providerName="org.cellgarden.offline.update.UpdateApkProvider";
            var provider=application.SelectSingleNode("provider[@android:name='"+providerName+"']",NamespaceManager(manifest)) as XmlElement;
            if(provider==null){provider=manifest.CreateElement("provider");application.AppendChild(provider);}
            SetAndroidAttribute(manifest,provider,"name",providerName);
            SetAndroidAttribute(manifest,provider,"authorities","${applicationId}.updates");
            SetAndroidAttribute(manifest,provider,"exported","false");
            SetAndroidAttribute(manifest,provider,"grantUriPermissions","true");
            manifest.Save(manifestPath);
        }

        private static XmlNamespaceManager NamespaceManager(XmlDocument document)
        {var manager=new XmlNamespaceManager(document.NameTable);manager.AddNamespace("android","http://schemas.android.com/apk/res/android");return manager;}
        private static void SetAndroidAttribute(XmlDocument manifest, XmlElement element, string key, string value)
        {
            var attribute = manifest.CreateAttribute("android", key, "http://schemas.android.com/apk/res/android");
            attribute.Value = value;
            element.Attributes.SetNamedItem(attribute);
        }
    }
}
