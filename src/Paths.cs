using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Raqib
{
    /// Turns the many ways Windows names a program into one key, and back into files on disk.
    ///   exe key:  c:\...\discord\*\discord.exe   (* is a folder named after a version, which updates change)
    ///   pkg key:  pkg:Claude_pzs8sxrjxfjjc       (a program from the Store)
    ///   "":       Windows itself
    static class Paths
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint QueryDosDeviceW(string drive, StringBuilder target, int max);
        [DllImport("kernel32.dll")]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref int size);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder target, int max, IntPtr reserved);

        static Dictionary<string, string> devices;

        static Dictionary<string, string> Devices()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder(512);
            for (char c = 'A'; c <= 'Z'; c++)
                if (QueryDosDeviceW(c + ":", sb, 512) != 0) d[c + ":"] = sb.ToString();
            return devices = d;
        }

        public static string ToDevice(string path)
        {
            string dev;
            if (path.Length > 2 && path[1] == ':' && Devices().TryGetValue(path.Substring(0, 2), out dev))
                return dev + path.Substring(2);
            return path;
        }

        public static string FromDevice(string path)
        {
            foreach (var d in devices ?? Devices())
                if (path.StartsWith(d.Value + "\\", StringComparison.OrdinalIgnoreCase))
                    return d.Key + path.Substring(d.Value.Length);
            return path;
        }

        public static string OfProcess(int pid)
        {
            var h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        static readonly Regex Version = new Regex(
            @"^((app-|v)?\d+(\.\d+)+([-_+].*)?|(?=.*\d)[0-9a-f]{10,40})$", RegexOptions.IgnoreCase);
        static readonly Regex StoreFolder = new Regex(
            @"\\WindowsApps\\([^\\_]+)_[^\\]*__([a-z0-9]{13})\\", RegexOptions.IgnoreCase);
        static readonly Regex SystemApp = new Regex(
            @"\\SystemApps\\([^\\]+_[a-z0-9]{13})\\", RegexOptions.IgnoreCase);
        static readonly Regex Family = new Regex(@"^[^\\/:]+_[a-z0-9]{13}(!.*)?$", RegexOptions.IgnoreCase);

        /// id is a device path, a drive path, a Store family name, a service name, or empty.
        public static string KeyOf(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "";
            if (Family.IsMatch(id)) return "pkg:" + id.Split('!')[0].ToLowerInvariant();
            if (id.StartsWith("\\device\\", StringComparison.OrdinalIgnoreCase)) id = FromDevice(id);
            if (id.IndexOf('\\') < 0) return "";
            var m = StoreFolder.Match(id);
            if (m.Success) return "pkg:" + (m.Groups[1].Value + "_" + m.Groups[2].Value).ToLowerInvariant();
            m = SystemApp.Match(id);
            if (m.Success) return "pkg:" + m.Groups[1].Value.ToLowerInvariant();
            var parts = id.ToLowerInvariant().Split('\\');
            for (int i = 1; i < parts.Length - 1; i++) if (Version.IsMatch(parts[i])) parts[i] = "*";
            var key = string.Join("\\", parts);
            return Core.Contains(key) ? "" : key;
        }

        static readonly HashSet<string> Core = new HashSet<string>(
            new[] { "svchost.exe", "lsass.exe", "services.exe", "wininit.exe", "spoolsv.exe", "ntoskrnl.exe" }
                .Select(n => Path.Combine(Environment.SystemDirectory, n).ToLowerInvariant()));

        /// The files a key stands for today. Empty when the program is no longer installed.
        public static List<string> Files(string key)
        {
            if (key.StartsWith("pkg:"))
            {
                var p = Package(key);
                if (p == null) return new List<string>();
                try { return Directory.EnumerateFiles(p.Root, "*.exe", SearchOption.AllDirectories).Take(300).ToList(); }
                catch (Exception e) { if (!Disk(e)) throw; return new List<string>(); }
            }
            var found = new List<string>();
            if (key != "") Walk(key.Split('\\'), 1, key.Split('\\')[0], found);
            return found;
        }

        static void Walk(string[] parts, int i, string at, List<string> found)
        {
            if (i == parts.Length)
            {
                if (File.Exists(at)) found.Add(at);
                return;
            }
            if (parts[i] != "*") { Walk(parts, i + 1, at + "\\" + parts[i], found); return; }
            string[] dirs;
            try { dirs = Directory.GetDirectories(at + "\\"); }
            catch (Exception e) { if (!Disk(e)) throw; return; }
            foreach (var d in dirs)
                if (Version.IsMatch(Path.GetFileName(d))) Walk(parts, i + 1, d, found);
        }

        static bool Disk(Exception e) { return e is IOException || e is UnauthorizedAccessException; }

        public sealed class Pkg { public string Root, Name; }

        public static Pkg Package(string key)
        {
            var family = key.Substring(4);
            int cut = family.LastIndexOf('_');
            string name = family.Substring(0, cut) + "_", tail = "__" + family.Substring(cut + 1);
            using (var all = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
            {
                if (all == null) return null;
                foreach (var full in all.GetSubKeyNames())
                {
                    if (!full.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                        || !full.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) continue;
                    using (var k = all.OpenSubKey(full))
                    {
                        var root = k.GetValue("PackageRootFolder") as string;
                        if (root == null || !Directory.Exists(root)) continue;
                        return new Pkg { Root = root, Name = Readable(k.GetValue("DisplayName") as string) };
                    }
                }
            }
            return null;
        }

        static string Readable(string s)
        {
            if (s == null || !s.StartsWith("@")) return s;
            var sb = new StringBuilder(512);
            return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0 ? sb.ToString() : null;
        }

        static string Pretty(string file)
        {
            var n = Path.GetFileNameWithoutExtension(file);
            return n.Length == 0 ? file : char.ToUpperInvariant(n[0]) + n.Substring(1);
        }

        public static string NameOf(string key)
        {
            if (key == "") return "خدمات ويندوز";
            if (key.StartsWith("pkg:"))
            {
                var p = Package(key);
                if (p != null && !string.IsNullOrWhiteSpace(p.Name)) return p.Name;
                var bare = key.Substring(4, key.LastIndexOf('_') - 4);
                return Pretty(bare.Substring(bare.LastIndexOf('.') + 1) + ".exe");
            }
            var f = Files(key).FirstOrDefault();
            if (f != null)
                try
                {
                    var v = FileVersionInfo.GetVersionInfo(f);
                    var d = (v.FileDescription ?? "").Trim();
                    if (d.Length > 1 && d.Length <= 48) return d;
                    if (!string.IsNullOrWhiteSpace(v.ProductName)) return v.ProductName.Trim();
                }
                catch (Exception e) { if (!Disk(e)) throw; }
            return Pretty(key.Substring(key.LastIndexOf('\\') + 1));
        }

        static readonly Regex Vpn = new Regex(
            @"vpn|wireguard|warp-svc|xray|v2ray|sing-box|tailscaled|zerotier|clash|psiphon|outline", RegexOptions.IgnoreCase);
        public static bool IsVpn(string key) { return Vpn.IsMatch(key.Substring(key.LastIndexOf('\\') + 1)); }
    }
}
