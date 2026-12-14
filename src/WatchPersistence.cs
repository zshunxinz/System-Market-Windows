using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SystemMarket
{
    // 本地偏好文件只保存用户选中的应用身份和桌面钉选，不保留 PID 或采样记录。
    internal sealed class WatchPreference
    {
        public readonly WatchKind Kind;
        public readonly string Root, Name;
        public readonly bool Pinned;
        public WatchPreference(WatchKind kind, string root, string name, bool pinned)
        { Kind = kind; Root = root; Name = name; Pinned = pinned; }
    }

    internal static class WatchPersistence
    {
        private const string Header = "SystemMarket-Watches-1";
        internal const int MaximumBytes = 65536;
        private static readonly UTF8Encoding Encoding = new UTF8Encoding(false, true);
        internal static bool IsUsable(WatchPreference p)
        {
            if (p == null || !Safe(p.Name, 256) || !Safe(p.Root, 4096)) return false;
            if (p.Kind == WatchKind.AppIdentity) return p.Root.Length <= 512;
            if (p.Kind != WatchKind.ExactExecutable) return false;
            // 接受明确的 Windows 完整镜像路径；不把相对路径或文件名扩展成其它应用。
            var path = p.Root.Replace('/', '\\');
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            bool drive = path.Length >= 4 && ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z'))
                && path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase);
            return drive || unc;
        }

        private static bool Safe(string s, int limit)
        { return !String.IsNullOrWhiteSpace(s) && s.Length <= limit && !s.Any(Char.IsControl); }

        internal static WatchPreference[] Load(string file)
        {
            try
            {
                byte[] bytes = new byte[MaximumBytes + 1];
                int received = 0, n;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    while (received < bytes.Length && (n = stream.Read(bytes, received, bytes.Length - received)) > 0)
                        received += n;
                if (received > MaximumBytes) return new WatchPreference[0];
                var list = new List<WatchPreference>();
                using (var lines = new StringReader(Encoding.GetString(bytes, 0, received)))
                {
                    if (lines.ReadLine() != Header) return new WatchPreference[0];
                    string line;
                    while (list.Count < 3 && (line = lines.ReadLine()) != null)
                    {
                        string[] p = line.Split('\t');
                        if (p.Length != 4 || (p[0] != "A" && p[0] != "E") || (p[1] != "0" && p[1] != "1")) continue;
                        try
                        {
                            var candidate = new WatchPreference(p[0] == "A" ? WatchKind.AppIdentity : WatchKind.ExactExecutable,
                                Decode(p[2]), Decode(p[3]), p[1] == "1" && !list.Any(x => x.Pinned));
                            if (IsUsable(candidate) && !list.Any(x => x.Kind == candidate.Kind && String.Equals(x.Root, candidate.Root, StringComparison.OrdinalIgnoreCase)))
                                list.Add(candidate);
                        }
                        catch (FormatException) { }
                        catch (DecoderFallbackException) { }
                    }
                }
                return list.ToArray();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            return new WatchPreference[0];
        }

        internal static bool Save(string file, WatchPreference[] preferences)
        {
            string temporary = null;
            try
            {
                file = Path.GetFullPath(file);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var lines = new StringBuilder(Header).Append('\n');
                bool pinned = false;
                foreach (var pref in preferences.Where(IsUsable).Take(3))
                {
                    bool active = pref.Pinned && !pinned;
                    pinned |= active;
                    lines.Append(pref.Kind == WatchKind.AppIdentity ? "A\t" : "E\t").Append(active ? "1\t" : "0\t")
                        .Append(Encode(pref.Root)).Append('\t').Append(Encode(pref.Name)).Append('\n');
                }
                byte[] bytes = Encoding.GetBytes(lines.ToString());
                if (bytes.Length > MaximumBytes) return false;
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                // 先完整写入同目录临时文件，再原子替换。不支持替换时保留旧文件。
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            finally
            {
                if (temporary != null)
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                }
            }
            return false;
        }
        private static string Encode(string v) { return Convert.ToBase64String(Encoding.GetBytes(v)); }
        private static string Decode(string v) { return Encoding.GetString(Convert.FromBase64String(v)); }
    }
}
