using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgenLink.Chat
{
    /// <summary>Small building blocks shared by the chat screens, and the icons.</summary>
    internal static class ChatUi
    {
        // Strokes on a 16x16 grid: points joined by spaces, strokes split by ';', "o x,y,r" is a circle.
        // Drawn here because Unity 2021 has no vector drawing for Editor UI and the package ships no images.
        private static readonly Dictionary<string, string> Strokes = new Dictionary<string, string>
        {
            ["plus"] = "8,3 8,13;3,8 13,8", ["up"] = "8,13 8,3;4,7 8,3 12,7", ["stop"] = "5,5 11,5;5,6.5 11,6.5;5,8 11,8;5,9.5 11,9.5;5,11 11,11",
            ["check"] = "3,8.5 6.2,11.500 13,4.5", ["x"] = "4,4 12,12;12,4 4,12", ["right"] = "6,4 10,8 6,12", ["down"] = "4,6 8,10 12,6",
            ["hand"] = "5,9 5,4.500;7,8 7,3;9,8 9,3.500;11,9 11,5;5,9 3.500,8 3,9 5,13 10,13.500 11,11 11,9",
            ["shield"] = "8,2 13,4 13,8 11,12 8,14 5,12 3,8 3,4 8,2;6,8 7.500,9.500 10.500,6.500",
            ["warn"] = "8,2.500 14,13 2,13 8,2.500;8,6.500 8,9.500;8,11.200 8,11.300",
            ["cube"] = "8,2 13,5 13,11 8,14 3,11 3,5 8,2;3,5 8,8 13,5;8,8 8,14", ["file"] = "4,2 9,2 12,5 12,14 4,14 4,2;9,2 9,5 12,5",
            ["camera"] = "2,5 5,5 6,3 10,3 11,5 14,5 14,13 2,13 2,5;o 8,9,2.300", ["eye"] = "2,8 4.500,5 8,4 11.500,5 14,8 11.500,11 8,12 4.500,11 2,8;o 8,8,1.600",
            ["speed"] = "3,12 2,9 3,5.500 6,3.500 10,3.500 13,5.500 14,9 13,12;8,10 11,6", ["undo"] = "5,3 2,6 5,9;2,6 10,6 13,8 13,11 10,14 8,14",
            ["copy"] = "6,6 13,6 13,13 6,13 6,6;10,6 10,3 3,3 3,10 6,10", ["pen"] = "3,13 4,10 11,3 13,5 6,12 3,13", ["person"] = "o 8,5.500,2.700;3,14 4,11 8,10 12,11 13,14",
        };
        private static Font _mono;
        private static Font Mono => _mono != null ? _mono : _mono = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font; // Unity's own: 2022 can't draw a Windows font here
        private static readonly Dictionary<string, Texture2D> Cache = new Dictionary<string, Texture2D>();

        public static VisualElement Icon(string name)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.AddToClassList("icon");
            e.style.backgroundImage = Draw(name);
            return e;
        }

        private static Texture2D Draw(string name)
        {
            if (Cache.TryGetValue(name, out Texture2D tex) && tex != null) return tex;
            const int size = 48;
            const float scale = size / 16f, half = 0.8f;
            var lines = new List<Vector4>();
            foreach (string stroke in Strokes[name].Split(';'))
            {
                bool circle = stroke.StartsWith("o ");
                var pts = new List<Vector2>();
                foreach (string p in (circle ? stroke.Substring(2) : stroke).Split(' '))
                {
                    string[] n = p.Split(',');
                    float F(int i) => float.Parse(n[i], CultureInfo.InvariantCulture);
                    if (circle) for (int a = 0; a <= 24; a++) pts.Add(new Vector2(F(0) + F(2) * Mathf.Cos(a * Mathf.PI / 12), F(1) + F(2) * Mathf.Sin(a * Mathf.PI / 12)));
                    else pts.Add(new Vector2(F(0), F(1)));
                }
                for (int i = 1; i < pts.Count; i++) lines.Add(new Vector4(pts[i - 1].x, pts[i - 1].y, pts[i].x, pts[i].y));
            }
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var at = new Vector2((x + 0.5f) / scale, 16f - (y + 0.5f) / scale);
                    float best = 99f;
                    foreach (Vector4 l in lines)
                    {
                        Vector2 a = new Vector2(l.x, l.y), d = new Vector2(l.z, l.w) - a;
                        float t = d.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(at - a, d) / d.sqrMagnitude);
                        best = Mathf.Min(best, (at - a - d * t).magnitude);
                    }
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(255 * Mathf.Clamp01((half - best) * scale + 0.5f)));
                }
            tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Trilinear };
            tex.SetPixels32(px);
            tex.Apply(true);
            return Cache[name] = tex;
        }

        public static VisualElement Box(string classes, params VisualElement[] children)
        {
            var e = new VisualElement();
            foreach (string c in classes.Split(' ')) if (c.Length > 0) e.AddToClassList(c);
            foreach (VisualElement child in children) if (child != null) e.Add(child);
            return e;
        }

        public static Label Text(string text, string classes = "", bool rich = false)
        {
            var l = new Label(text) { enableRichText = rich };
            foreach (string c in classes.Split(' ')) if (c.Length > 0) l.AddToClassList(c);
            if (l.ClassListContains("code-text") && Mono != null) l.style.unityFontDefinition = FontDefinition.FromFont(Mono);
            return l;
        }

        /// <summary>Text people will want to copy. Unity 2021 can't select it, which is why replies also have Copy.</summary>
        public static Label Selectable(string text, string classes = "", bool rich = false)
        {
            Label l = Text(text, classes, rich);
#if UNITY_2022_2_OR_NEWER
            l.selection.isSelectable = true;
#endif
            return l;
        }

        /// <summary>A button with an optional icon. Reachable with Tab and pressed with Enter or Space, like any Unity button.</summary>
        public static Button Button(string icon, string text, string classes, Action onClick, string tooltip = null)
        {
            var b = new Button(onClick) { tooltip = tooltip };
            b.ClearClassList();
            b.AddToClassList("b");
            foreach (string c in classes.Split(' ')) if (c.Length > 0) b.AddToClassList(c);
            if (icon != null) b.Add(Icon(icon));
            if (text != null) b.Add(Text(text, "b-text"));
            return b;
        }
    }
}
