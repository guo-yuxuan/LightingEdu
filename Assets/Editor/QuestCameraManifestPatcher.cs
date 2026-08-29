#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor.Android;

/// <summary>
/// Keeps the generated Android manifest aligned with the Quest Passthrough Camera API.
/// The headset camera permission exposes only the Quest passthrough cameras and avoids
/// the extra Android/Avatar camera permission prompt that can route WebCamTexture to a
/// black virtual feed.
/// </summary>
public class QuestCameraManifestPatcher : IPostGenerateGradleAndroidProject
{
    private const string AndroidNamespace = "http://schemas.android.com/apk/res/android";

    public int callbackOrder => 100;

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        string manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
        if (!File.Exists(manifestPath))
        {
            UnityEngine.Debug.LogWarning($"[QuestCameraManifestPatcher] Manifest not found: {manifestPath}");
            return;
        }

        var doc = new XmlDocument();
        doc.Load(manifestPath);

        bool changed = false;
        changed |= RemovePermission(doc, "android.permission.CAMERA");
        changed |= RemovePermission(doc, "com.oculus.permission.USE_PASSTHROUGH_CAMERA");
        changed |= AddPermission(doc, "horizonos.permission.HEADSET_CAMERA");

        if (changed)
        {
            doc.Save(manifestPath);
            UnityEngine.Debug.Log("[QuestCameraManifestPatcher] Normalized passthrough camera permissions in the Android manifest.");
        }
    }

    private static bool AddPermission(XmlDocument doc, string permission)
    {
        XmlElement manifest = doc.DocumentElement;
        if (manifest == null) return false;

        foreach (XmlElement existing in manifest.GetElementsByTagName("uses-permission"))
        {
            if (existing.GetAttribute("name", AndroidNamespace) == permission)
                return false;
        }

        XmlElement element = doc.CreateElement("uses-permission");
        XmlAttribute attribute = doc.CreateAttribute("android", "name", AndroidNamespace);
        attribute.Value = permission;
        element.Attributes.Append(attribute);

        XmlNode application = manifest.SelectSingleNode("application");
        if (application != null)
            manifest.InsertBefore(element, application);
        else
            manifest.AppendChild(element);
        return true;
    }

    private static bool RemovePermission(XmlDocument doc, string permission)
    {
        XmlElement manifest = doc.DocumentElement;
        if (manifest == null) return false;

        bool removed = false;
        XmlNodeList permissions = manifest.GetElementsByTagName("uses-permission");
        for (int i = permissions.Count - 1; i >= 0; i--)
        {
            if (permissions[i] is XmlElement existing &&
                existing.GetAttribute("name", AndroidNamespace) == permission)
            {
                manifest.RemoveChild(existing);
                removed = true;
            }
        }

        return removed;
    }
}
#endif
