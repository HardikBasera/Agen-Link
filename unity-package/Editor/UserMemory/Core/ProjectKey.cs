using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// The short name a project gets in the memory: 16 hex characters made from its folder path. The path itself is
    /// never stored. The Node helper works out the same name, so every step here must stay byte for byte the same.
    /// </summary>
    internal static class ProjectKey
    {
        /// <summary>
        /// The full path with '/' between folders, no '/' at the end, and A to Z in lower case. Other letters are left
        /// as they are, so C# and JavaScript always agree. Null or empty gives "".
        /// </summary>
        public static string Normalize(string path)
        {
            if (path == null || path.Trim().Length == 0) return "";
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception)
            {
                // A path Windows does not accept. Unity never hands one over; the text as given still makes a stable name.
                full = path;
            }

            var sb = new StringBuilder(full.Length);
            foreach (char c in full)
            {
                if (c == '\\') sb.Append('/');
                else if (c >= 'A' && c <= 'Z') sb.Append((char)(c + 32));
                else sb.Append(c);
            }
            while (sb.Length > 0 && sb[sb.Length - 1] == '/') sb.Length--;
            return sb.ToString();
        }

        /// <summary>The first 16 hex characters (lower case) of SHA-256 over the UTF-8 bytes of the normalised path. Null or empty gives "".</summary>
        public static string Of(string projectFolder)
        {
            string normal = Normalize(projectFolder);
            if (normal.Length == 0) return "";
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
                hash = sha.ComputeHash(new UTF8Encoding(false).GetBytes(normal));

            const string hex = "0123456789abcdef";
            var key = new char[16];
            for (int i = 0; i < 8; i++)
            {
                key[i * 2] = hex[hash[i] >> 4];
                key[i * 2 + 1] = hex[hash[i] & 15];
            }
            return new string(key);
        }
    }
}
