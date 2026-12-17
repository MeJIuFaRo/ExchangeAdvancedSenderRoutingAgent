using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AdvancedSenderRouting
{
    internal static class StoreFiles
    {
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static string Digest(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }

        // All writers are serialized by the service. Keeping the temp file on the same
        // volume lets File.Replace preserve the destination's transport-service ACL.
        public static void Write(string path, string content, string backup = null)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] bytes = Utf8.GetBytes(content);
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                if (backup != null || File.Exists(path)) File.Replace(temp, path, backup);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        public static string Tail(string path)
        {
            // Readers must not block rotation. Do not copy a large log into the service heap.
            const int limit = 64 * 1024;
            if (!File.Exists(path)) return "";
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int count = (int)Math.Min(stream.Length, limit);
                byte[] buffer = new byte[count];
                long start = stream.Seek(-count, SeekOrigin.End);
                int offset = 0;
                while (offset < count)
                {
                    int read = stream.Read(buffer, offset, count - offset);
                    if (read == 0) break;
                    offset += read;
                }
                int skip = start > 0 ? Array.IndexOf(buffer, (byte)'\n', 0, offset) + 1 : 0;
                return Encoding.UTF8.GetString(buffer, skip, offset - skip).TrimStart('\ufeff');
            }
        }
    }
}
