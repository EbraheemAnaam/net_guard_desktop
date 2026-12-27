using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Raqib
{
    sealed class Settings
    {
        public HashSet<string> Blocks = new HashSet<string>();
        public bool On = true, TrayTold;
        public DateTime PausedUntil;
        public long PlanBytes;
        public int PlanDay = 1;
        /// The plan cycle and level (80 or 100) already announced, so each is said once.
        public string Alerted = "";

        public static Settings Load()
        {
            var s = new Settings();
            foreach (var l in Store.Read("settings.txt"))
            {
                int i = l.IndexOf('=');
                if (i < 0) continue;
                var v = l.Substring(i + 1);
                long n;
                long.TryParse(v, out n);
                switch (l.Substring(0, i))
                {
                    case "block": s.Blocks.Add(v); break;
                    case "on": s.On = v == "1"; break;
                    case "paused": if (n > 0 && n < DateTime.MaxValue.Ticks) s.PausedUntil = new DateTime(n); break;
                    case "plan": s.PlanBytes = Math.Max(0, n); break;
                    case "planDay": s.PlanDay = (int)Math.Max(1, Math.Min(31, n)); break;
                    case "alerted": s.Alerted = v; break;
                    case "trayTold": s.TrayTold = v == "1"; break;
                }
            }
            return s;
        }

        public void Save()
        {
            Store.Write("settings.txt", Blocks.OrderBy(b => b, StringComparer.Ordinal).Select(b => "block=" + b).Concat(new[]
            {
                "on=" + (On ? 1 : 0), "paused=" + PausedUntil.Ticks, "plan=" + PlanBytes, "planDay=" + PlanDay,
                "alerted=" + Alerted, "trayTold=" + (TrayTold ? 1 : 0),
            }));
        }

        public bool Paused { get { return PausedUntil > DateTime.Now; } }
    }

    sealed class Plan
    {
        public long Size, Used;
        public DateTime Start, Next;
        public double Share { get { return (double)Used / Size; } }
        public long Left { get { return Math.Max(0, Size - Used); } }
        public int DaysLeft { get { return (Next - DateTime.Today).Days; } }

        static DateTime Renewal(DateTime month, int day)
        {
            return new DateTime(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
        }

        public static Plan Of(Settings s, IEnumerable<KeyValuePair<DateTime, Flow>> days, DateTime today)
        {
            if (s.PlanBytes == 0) return null;
            var first = new DateTime(today.Year, today.Month, 1);
            var start = Renewal(first, s.PlanDay);
            if (start > today) start = Renewal(first.AddMonths(-1), s.PlanDay);
            return new Plan
            {
                Size = s.PlanBytes, Start = start,
                Next = Renewal(new DateTime(start.Year, start.Month, 1).AddMonths(1), s.PlanDay),
                Used = days.Where(d => d.Key >= start).Sum(d => d.Value.Sum),
            };
        }
    }

    static class Say
    {
        public static string[] Parts(double b)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (b >= 1000 && i < units.Length - 1) { b /= 1000; i++; }
            var digits = i <= 1 || b >= 100 ? "0" : b >= 10 ? "0.0" : "0.00";
            return new[] { b.ToString(digits, System.Globalization.CultureInfo.InvariantCulture), units[i] };
        }

        /// Wrapped in left-to-right marks so the unit stays on the right of the number inside Arabic text.
        public static string Bytes(double b) { var p = Parts(b); return "\u200E" + p[0] + " " + p[1] + "\u200E"; }
        public static string Speed(double b) { var p = Parts(b); return "\u200E" + p[0] + " " + p[1] + "/s\u200E"; }

        public static string Percent(double share)
        {
            double p = share * 100;
            string s = p <= 0 ? "0" : p < 0.1 ? "<0.1" : p < 10
                ? p.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                : p.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            return "\u200E" + s + "%\u200E";
        }

        /// One and two have their own words, 3 to 10 take the plural, the rest the singular.
        public static string Count(int n, string one, string two, string few, string many)
        {
            if (n == 1) return one;
            if (n == 2) return two;
            return n + " " + (n % 100 >= 3 && n % 100 <= 10 ? few : many);
        }
    }

    static class Machine
    {
        public static bool Admin
        {
            get
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static string Self { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        // The copy that starts with Windows runs with full rights and without asking, so it must sit where
        // only an administrator can replace it. The desktop is not such a place.
        static readonly string Installed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Raqib", "Raqib.exe");
        const string Task = "Raqib";

        static int Schtasks(string args)
        {
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit(15000);
                return p.HasExited ? p.ExitCode : -1;
            }
        }

        public static bool StartsWithWindows { get { return Schtasks("/query /tn " + Task) == 0; } }

        static void CopySelf()
        {
            if (string.Equals(Self, Installed, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Installed));
            File.Copy(Self, Installed, true);
        }

        /// Keeps the installed copy the same as the newer one just opened.
        public static void UpdateInstalled()
        {
            if (File.Exists(Installed) && File.GetLastWriteTimeUtc(Self) > File.GetLastWriteTimeUtc(Installed)) CopySelf();
        }

        public static void SetStartsWithWindows(bool on)
        {
            if (!on)
            {
                if (Schtasks("/delete /f /tn " + Task) != 0) throw new InvalidOperationException("schtasks /delete");
                // A running program cannot delete itself; then only the unused copy stays.
                if (!string.Equals(Self, Installed, StringComparison.OrdinalIgnoreCase)) File.Delete(Installed);
                return;
            }
            CopySelf();
            var user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
            var xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Triggers><LogonTrigger><UserId>" + user + "</UserId></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"A\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType>" +
                "<RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>" +
                "<Actions Context=\"A\"><Exec><Command>" + SecurityElement.Escape(Installed) + "</Command>" +
                "<Arguments>--tray</Arguments></Exec></Actions></Task>";
            // Not in the temp folder, where another program could swap it before it is read.
            var f = Path.Combine(Path.GetDirectoryName(Installed), "task.xml");
            try
            {
                File.WriteAllText(f, xml, Encoding.Unicode);
                if (Schtasks("/create /f /tn " + Task + " /xml \"" + f + "\"") != 0)
                    throw new InvalidOperationException("schtasks /create");
            }
            finally { File.Delete(f); }
        }
    }
}
