using System;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgenLink.Setup
{
    /// <summary>
    /// A section on Agen-Link's page in Package Manager that says when a newer Agen-Link is out. Unity's Update
    /// button does the update; where there is no such button (a folder install, or a Unity without it), the page
    /// gives the link to paste instead. An extension that throws can break the whole Package Manager window, so
    /// nothing escapes from here.
    /// </summary>
    [InitializeOnLoad]
    internal sealed class PackagePage : IPackageManagerExtension
    {
        internal const string PackageName = "com.hardikbasera.agenlink";
        internal const string Link = "https://github.com/HardikBasera/Agen-Link.git";
        private const string Steps =
            "To update, click + at the top left, choose to add a package from a git URL, paste this link and confirm.";

        // Unity's Update button for packages added by link is there from 2022.3 on (Unity's own source), not in 2021.3.
#if UNITY_2022_3_OR_NEWER
        private static readonly bool HasUpdateButton = true;
#else
        private static readonly bool HasUpdateButton = false;
#endif

        // A tag such as "v0.5.0" or a commit: a link that ends in one stays on that version.
        private static readonly Regex FixedVersion = new Regex(@"^(v?\d+(\.\d+)*([-+][0-9A-Za-z.+-]*)?|[0-9a-fA-F]{7,40})$");

        static PackagePage()
        {
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;
            try { PackageManagerExtensions.RegisterExtension(new PackagePage()); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("Agen-Link couldn't add its section to Package Manager: " + Clean(e.Message)); }
        }

        /// <summary>What the section shows.</summary>
        internal sealed class Content
        {
            public string Heading;   // "Version 0.6.0 is available"
            public string[] News;    // up to three "what's new" lines
            public string[] Notes;   // what to do
            public string Link;      // shown with a Copy link button; null when the Update button does it
        }

        /// <summary>
        /// The section for a package, or null when there is nothing to show: another package, or no newer Agen-Link.
        /// <paramref name="newVersion"/> is the newer version, or null when there is none.
        /// </summary>
        internal static Content Build(string packageName, PackageSource source, string packageId, bool updateButton,
            string newVersion, string[] news)
        {
            if (packageName != PackageName || string.IsNullOrEmpty(newVersion)) return null;
            var page = new Content
            {
                Heading = "Version " + newVersion + " is available",
                News = (news ?? new string[0]).Where(n => !string.IsNullOrWhiteSpace(n)).Take(3).ToArray(),
            };

            string pin = PinOf(packageId);
            bool byLink = source == PackageSource.Git;
            if (byLink && pin != null)
            {
                page.Notes = new[] { "Your link is pinned to " + pin + ", so it stays on that version. To get the newest, use the link without it.", Steps };
                page.Link = Link;
            }
            else if ((byLink && updateButton) || source == PackageSource.Registry)
            {
                page.Notes = new[] { "Click Update above to get it." };
            }
            else
            {
                // A folder, a tarball, or a Unity without the Update button. A copy inside the project's own Packages
                // folder wins over the link, so it has to go first.
                page.Notes = source == PackageSource.Embedded
                    ? new[] { "This copy of Agen-Link is inside this project's Packages folder. Remove that copy first, or the link has no effect.", Steps }
                    : new[] { Steps };
                page.Link = Link;
            }
            return page;
        }

        /// <summary>The tag or commit after "#" in a link, or null when there is none or it names a branch.</summary>
        private static string PinOf(string packageId)
        {
            int hash = packageId == null ? -1 : packageId.LastIndexOf('#');
            if (hash < 0) return null;
            string revision = packageId.Substring(hash + 1);
            return FixedVersion.IsMatch(revision) ? revision : null;
        }

        // ---- the section itself ----

        private VisualElement _root;
        private UnityEditor.PackageManager.PackageInfo _selected;

        private PackagePage()
        {
            VersionCheck.Changed += () => Guard(Draw);   // a check that finishes while the page is open
        }

        public VisualElement CreateExtensionUI()
        {
            try
            {
                _root = new VisualElement();
                _root.style.display = DisplayStyle.None;
                _root.style.marginTop = 6;
                _root.style.marginBottom = 6;
                return _root;
            }
            catch
            {
                return new VisualElement();
            }
        }

        public void OnPackageSelectionChange(UnityEditor.PackageManager.PackageInfo packageInfo)
        {
            _selected = packageInfo;
            Guard(Draw);
        }

        public void OnPackageAddedOrUpdated(UnityEditor.PackageManager.PackageInfo packageInfo) { }

        public void OnPackageRemoved(UnityEditor.PackageManager.PackageInfo packageInfo) { }

        private void Draw()
        {
            if (_root == null) return;
            _root.Clear();
            _root.style.display = DisplayStyle.None;
            UnityEditor.PackageManager.PackageInfo info = _selected;
            if (info == null || info.name != PackageName) return;

            string version = null;
            string[] news = null;
            if (!VersionCheck.AgenLinkUpdate(out version, out news)) version = null;
            Content page = Build(info.name, info.source, info.packageId, HasUpdateButton, version, news);
            if (page == null) return;

            var heading = new Label(page.Heading);
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            _root.Add(heading);
            foreach (string line in page.News) _root.Add(Wrapped("\u2022 " + line));
            foreach (string line in page.Notes) _root.Add(Wrapped(line));
            if (page.Link != null)
            {
                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                var link = new TextField { value = page.Link, isReadOnly = true };
                link.style.flexGrow = 1;
                row.Add(link);
                string copied = page.Link;
                row.Add(new Button(() => Guard(() => EditorGUIUtility.systemCopyBuffer = copied)) { text = "Copy link" });
                _root.Add(row);
            }
            _root.style.display = DisplayStyle.Flex;
        }

        private static Label Wrapped(string text)
        {
            var label = new Label(text);
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        /// <summary>Runs a piece of the section; a failure hides it instead of reaching Package Manager.</summary>
        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                try { if (_root != null) _root.style.display = DisplayStyle.None; } catch { /* nothing more to do */ }
                UnityEngine.Debug.LogWarning("Agen-Link's Package Manager section failed: " + Clean(e.Message));
            }
        }

        // A NUL in a message cuts off everything after it in Unity's log.
        private static string Clean(string text) => Regex.Replace(text ?? "", @"[\p{Cc}]", " ").Trim();
    }
}
