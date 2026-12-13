using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace AgenLink.Chat
{
    /// <summary>Splits a reply into blocks and turns inline Markdown into Unity rich text.</summary>
    internal static class ChatMarkdown
    {
        internal enum Kind { Paragraph, Heading, Bullet, Number, Code, Table, Rule }

        internal sealed class Block
        {
            public Kind Kind;
            /// <summary>Rich text, except for Code where it is the raw code.</summary>
            public string Text = "";
            /// <summary>Number: "1." Code: the language.</summary>
            public string Tag = "";
            public int Indent;
            public List<string[]> Rows;
        }

        private static readonly Regex Item = new Regex(@"^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$");
        private static readonly Regex Divider = new Regex(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$");
        // Code spans first, so that stars inside code are left alone.
        private static readonly Regex Inline = new Regex(@"`([^`\n]+)`|\*\*(.+?)\*\*|__(.+?)__|(?<![\w*])\*([^*\s](?:[^*\n]*[^*\s])?)\*(?![\w*])|\[([^\]\n]+)\]\((\S+?)\)");

        public static List<Block> Parse(string source)
        {
            var blocks = new List<Block>();
            var para = new StringBuilder();
            string[] lines = (source ?? "").Replace("\r", "").Split('\n');

            void EndParagraph()
            {
                if (para.Length > 0) blocks.Add(new Block { Kind = Kind.Paragraph, Text = Rich(para.ToString()) });
                para.Length = 0;
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i], trimmed = line.Trim();
                if (trimmed.StartsWith("```"))
                {
                    EndParagraph();
                    var code = new List<string>();
                    string lang = trimmed.Trim('`').Trim();
                    for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```"); i++) code.Add(lines[i]); // may still be streaming in
                    blocks.Add(new Block { Kind = Kind.Code, Tag = lang, Text = string.Join("\n", code) });
                    continue;
                }
                if (trimmed.Length == 0) { EndParagraph(); continue; }
                if (trimmed == "---" || trimmed == "***") { EndParagraph(); blocks.Add(new Block { Kind = Kind.Rule }); continue; }

                int hashes = 0;
                while (hashes < trimmed.Length && trimmed[hashes] == '#') hashes++;
                if (hashes > 0 && hashes <= 6 && hashes < trimmed.Length && trimmed[hashes] == ' ')
                {
                    EndParagraph();
                    blocks.Add(new Block { Kind = Kind.Heading, Indent = hashes, Text = Rich(trimmed.Substring(hashes + 1)) });
                    continue;
                }
                if (trimmed.IndexOf('|') >= 0 && i + 1 < lines.Length && lines[i + 1].IndexOf('|') >= 0 && Divider.IsMatch(lines[i + 1]))
                {
                    EndParagraph();
                    var rows = new List<string[]> { Cells(trimmed) };
                    for (i += 2; i < lines.Length && lines[i].IndexOf('|') >= 0; i++) rows.Add(Cells(lines[i].Trim()));
                    i--;
                    blocks.Add(new Block { Kind = Kind.Table, Rows = rows });
                    continue;
                }
                Match m = Item.Match(line);
                if (m.Success)
                {
                    EndParagraph();
                    string mark = m.Groups[2].Value;
                    bool number = char.IsDigit(mark[0]);
                    blocks.Add(new Block { Kind = number ? Kind.Number : Kind.Bullet, Tag = number ? mark : "", Indent = m.Groups[1].Length / 2, Text = Rich(m.Groups[3].Value) });
                    continue;
                }
                if (para.Length > 0) para.Append('\n');
                para.Append(trimmed);
            }
            EndParagraph();
            return blocks;
        }

        private static string[] Cells(string row)
        {
            string[] cells = Regex.Split(row.Trim('|'), @"(?<!\\)\|");
            for (int i = 0; i < cells.Length; i++) cells[i] = Rich(cells[i].Trim().Replace("\\|", "|"));
            return cells;
        }

        /// <summary>Text from the AI must never be read as Unity rich-text tags.</summary>
        /// <summary>Rich text can't use the style sheet's colours, so the chat sets this along with its theme.</summary>
        public static string CodeColor = "#D9A441";

        public static string Escape(string s) => (s ?? "").Replace("<", "<noparse><</noparse>");

        public static string Rich(string s)
        {
            var sb = new StringBuilder();
            int at = 0;
            foreach (Match m in Inline.Matches(s ?? ""))
            {
                sb.Append(Escape(s.Substring(at, m.Index - at)));
                at = m.Index + m.Length;
                if (m.Groups[1].Success) sb.Append("<color=").Append(CodeColor).Append('>').Append(Escape(m.Groups[1].Value)).Append("</color>");
                else if (m.Groups[2].Success) sb.Append("<b>").Append(Rich(m.Groups[2].Value)).Append("</b>");
                else if (m.Groups[3].Success) sb.Append("<b>").Append(Rich(m.Groups[3].Value)).Append("</b>");
                else if (m.Groups[4].Success) sb.Append("<i>").Append(Rich(m.Groups[4].Value)).Append("</i>");
                else if (!m.Groups[6].Value.StartsWith("http", System.StringComparison.OrdinalIgnoreCase)) sb.Append("<b>").Append(Escape(m.Groups[5].Value)).Append("</b>"); // a file on this PC: its address is only noise
                else sb.Append("<u>").Append(Escape(m.Groups[5].Value)).Append("</u> (").Append(Escape(m.Groups[6].Value)).Append(')');
            }
            return sb.Append(Escape((s ?? "").Substring(at))).ToString();
        }
    }
}
