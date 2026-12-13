using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AgenLink.Chat
{
    /// <summary>
    /// Turns files, pictures and Unity objects into message attachments. Anything from outside the project is
    /// copied to AgenLink~/attachments first, so the AI only ever works on a copy.
    /// </summary>
    internal static class ChatAttachments
    {
        public const int MaxCount = 10;
        public const long MaxBytes = 20L * 1024 * 1024;
        private const int MaxDocText = 2 * 1024 * 1024;
        private static readonly string[] Pictures = { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

        private static string Root => ConfigBuilder.ProjectRoot().Replace('\\', '/').TrimEnd('/');
        private static string Folder => Directory.CreateDirectory(Path.Combine(Root, "AgenLink~", "attachments")).FullName;

        /// <summary>Throws with a message meant for the user.</summary>
        public static JObject FromFile(string path)
        {
            string name = Path.GetFileName(path.TrimEnd('/', '\\'));
            if (Directory.Exists(path)) throw new IOException(name + " is a folder. Add the files inside it instead.");
            var info = new FileInfo(path);
            if (!info.Exists) throw new IOException(name + " couldn't be found.");
            if (info.Length > MaxBytes) throw new IOException(name + " is too big. Each attachment can be up to 20 MB.");

            string ext = info.Extension.ToLowerInvariant(), full = info.FullName.Replace('\\', '/');
            if (ext == ".docx") return Item(name, "file", Save(name + ".txt", Encoding.UTF8.GetBytes(DocxText(full))));
            string kind = Pictures.Contains(ext) ? "image" : ext == ".pdf" ? "pdf" : "file";
            if (full.StartsWith(Root + "/", StringComparison.OrdinalIgnoreCase)) return Item(name, kind, full.Substring(Root.Length + 1));
            string copy = NewPath(name);
            File.Copy(full, copy);
            return Item(name, kind, Relative(copy));
        }

        public static JObject FromPicture(byte[] png, string name) => Item(name, "image", Save(name, png));

        public static JObject FromObject(UnityEngine.Object o)
        {
            string asset = AssetDatabase.GetAssetPath(o);
            if (!string.IsNullOrEmpty(asset))
            {
                // Pictures and scripts are worth reading themselves; a prefab or material is better looked up through Unity.
                string ext = Path.GetExtension(asset).ToLowerInvariant();
                if (asset.StartsWith("Assets/") && File.Exists(Path.Combine(Root, asset)) && (Pictures.Contains(ext) || o is TextAsset || ext == ".pdf")) return FromFile(Path.Combine(Root, asset));
                return Unity(o.name, o.GetType().Name + " asset at " + asset);
            }
            GameObject go = o as GameObject ?? (o as Component)?.gameObject;
            if (go == null) return Unity(o.name, o.GetType().Name + " \"" + o.name + "\"");
            string path = go.name;
            for (Transform t = go.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
            return Unity(go.name, "GameObject \"" + path + "\" (instanceID " + go.GetInstanceID() + ") in scene " + go.scene.name);
        }

        public static JObject FromSceneView()
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view == null || view.camera == null) throw new IOException("Open the Scene view first.");
            int w = Mathf.Clamp(view.camera.pixelWidth, 64, 1600), h = Mathf.Max(64, Mathf.RoundToInt(w / view.camera.aspect));
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 24), before = view.camera.targetTexture, active = RenderTexture.active;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            try
            {
                view.camera.targetTexture = rt;
                view.camera.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                return FromPicture(tex.EncodeToPNG(), "Scene view.png");
            }
            finally
            {
                view.camera.targetTexture = before;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        /// <summary>Copies from old chats would otherwise pile up unseen.</summary>
        public static void DeleteOld()
        {
            try
            {
                string folder = Path.Combine(Root, "AgenLink~", "attachments");
                if (!Directory.Exists(folder)) return;
                foreach (string f in Directory.GetFiles(folder)) if (File.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f);
            }
            catch { /* tidying is never worth an error */ }
        }

        internal static string DocxText(string path)
        {
            var sb = new StringBuilder();
            try
            {
                using (FileStream file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) // it may be open in Word
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                using (Stream doc = zip.GetEntry("word/document.xml").Open())
                using (XmlReader x = XmlReader.Create(doc, new XmlReaderSettings { MaxCharactersInDocument = 50 * 1024 * 1024 }))
                {
                    bool text = false;
                    while (x.Read() && sb.Length < MaxDocText)
                    {
                        if (x.NodeType == XmlNodeType.Element)
                        {
                            text = x.LocalName == "t" && !x.IsEmptyElement;
                            if (x.LocalName == "tab") sb.Append('\t');
                            else if (x.LocalName == "br") sb.Append('\n');
                        }
                        else if (x.NodeType == XmlNodeType.EndElement) { text = false; if (x.LocalName == "p") sb.Append('\n'); }
                        else if (text && (x.NodeType == XmlNodeType.Text || x.NodeType == XmlNodeType.SignificantWhitespace || x.NodeType == XmlNodeType.Whitespace)) sb.Append(x.Value);
                    }
                }
            }
            catch (Exception e) when (!(e is IOException)) { throw new IOException(Path.GetFileName(path) + " couldn't be read as a Word document."); }
            return sb.ToString().Trim();
        }

        private static JObject Item(string name, string kind, string path) => new JObject { ["name"] = name, ["kind"] = kind, ["path"] = path };
        private static JObject Unity(string name, string text) => new JObject { ["name"] = name, ["kind"] = "unity", ["text"] = text };
        private static string Relative(string full) => full.Replace('\\', '/').Substring(Root.Length + 1);
        private static string Save(string name, byte[] data) { string p = NewPath(name); File.WriteAllBytes(p, data); return Relative(p); }

        private static string NewPath(string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name), stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string p = Path.Combine(Folder, stamp + " " + name);
            for (int n = 2; File.Exists(p); n++) p = Path.Combine(Folder, stamp + " " + stem + " " + n + ext);
            return p;
        }
    }
}
