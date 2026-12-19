using System.IO;

namespace AgenLink.Setup
{
    /// <summary>
    /// Where Agen-Link's own files are. Added from a folder, the package is the unity-package folder itself. Added from
    /// the git link, the package is the whole repository and everything sits one folder deeper, in unity-package.
    /// </summary>
    internal static class PackageFiles
    {
        internal const string Name = "com.hardikbasera.agenlink";

        /// <summary>"unity-package" when the package at <paramref name="resolvedPath"/> is the whole repository, else "".</summary>
        internal static string SubFolder(string resolvedPath) =>
            !string.IsNullOrEmpty(resolvedPath) && Directory.Exists(Path.Combine(resolvedPath, "unity-package", "Editor")) ? "unity-package" : "";

        private static string Resolved
        {
            get
            {
                UnityEditor.PackageManager.PackageInfo info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackageFiles).Assembly);
                return info == null || string.IsNullOrEmpty(info.resolvedPath) ? null : info.resolvedPath;
            }
        }

        /// <summary>The folder on disk that holds Editor, Helpers~ and templates. Null when the package can't be found.</summary>
        internal static string Folder
        {
            get
            {
                string resolved = Resolved;
                return resolved == null ? null : Path.Combine(resolved, SubFolder(resolved));
            }
        }

        /// <summary>The asset path of a file given from the folder that holds Editor, e.g. "Editor/Chat/ChatView.uss".</summary>
        internal static string Asset(string relative)
        {
            string sub = SubFolder(Resolved);
            return "Packages/" + Name + "/" + (sub.Length > 0 ? sub + "/" : "") + relative;
        }
    }
}
