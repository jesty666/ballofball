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
            foreach (string permission in new[] { "android.permission.WAKE_LOCK", "android.permission.ACCESS_WIFI_STATE" })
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
            manifest.Save(manifestPath);
        }
    }
}
