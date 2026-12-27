using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace Raqib
{
    using Apps = Dictionary<string, Flow>;

    static class Store
    {
        public static string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Raqib");

        public static string File(string name) { return Path.Combine(Folder, name); }

        /// Written beside the old file and swapped in, so a power cut never leaves half a file.
        public static void Write(string name, IEnumerable<string> lines)
        {
            var f = File(name);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            System.IO.File.WriteAllLines(f + ".new", lines, new UTF8Encoding(false));
            if (System.IO.File.Exists(f)) System.IO.File.Replace(f + ".new", f, null);
            else System.IO.File.Move(f + ".new", f);
        }

        public static string[] Read(string name)
        {
            var f = File(name);
            return System.IO.File.Exists(f) ? System.IO.File.ReadAllLines(f, Encoding.UTF8) : new string[0];
        }

        public static void WriteApps(string name, Apps apps)
        {
            Write(name, apps.Select(a => a.Key + "\t" + a.Value.Down + "\t" + a.Value.Up));
        }

        public static Apps ReadApps(string name)
        {
            var r = new Apps();
            foreach (var l in Read(name))
            {
                var c = l.Split('\t');
                long d, u;
                if (c.Length == 3 && long.TryParse(c[1], out d) && long.TryParse(c[2], out u))
                    r[c[0]] = new Flow { Down = d, Up = u };
            }
            return r;
        }

        public static string Day(DateTime d) { return d.ToString("yyyyMMdd", CultureInfo.InvariantCulture); }
    }

    /// Per-program usage as Windows itself records it, for every network this computer used in the last
    /// weeks. Windows answers one question at a time (about a second each), so past answers are kept.
    sealed class History
    {
        public const int MonthDays = 30, KeptDays = 35;

        readonly object gate = new object();
        // network -> day -> total
        readonly Dictionary<string, Dictionary<DateTime, Flow>> days = new Dictionary<string, Dictionary<DateTime, Flow>>();
        // day -> network -> programs; DateTime.MinValue holds the last 30 days together
        readonly Dictionary<DateTime, Dictionary<string, Apps>> apps = new Dictionary<DateTime, Dictionary<string, Apps>>();
        readonly Dictionary<DateTime, Apps> tunnel = new Dictionary<DateTime, Apps>();
        HashSet<string> live = new HashSet<string>();
        DateTime probed;
        static readonly DateTime Month = DateTime.MinValue;

        public event Action Changed;

        public History()
        {
            foreach (var l in Store.Read("days.tsv"))
            {
                var c = l.Split('\t');
                DateTime d;
                long down, up;
                if (c.Length != 4 || !DateTime.TryParseExact(c[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                    || !long.TryParse(c[2], out down) || !long.TryParse(c[3], out up)) continue;
                Of(days, c[1])[d] = new Flow { Down = down, Up = up };
            }
            var saved = Store.ReadApps("month.tsv");
            if (saved.Count > 0) Of(apps, Month)["saved"] = saved;
            for (int i = 0; i < MonthDays; i++)
            {
                var d = DateTime.Today.AddDays(-i);
                var a = Store.ReadApps("apps\\" + Store.Day(d) + ".tsv");
                if (a.Count > 0) Of(apps, d)["saved"] = a;
                a = Store.ReadApps("tunnel\\" + Store.Day(d) + ".tsv");
                if (a.Count > 0) tunnel[d] = a;
            }
        }

        static Dictionary<B, C> Of<A, B, C>(Dictionary<A, Dictionary<B, C>> m, A k)
        {
            Dictionary<B, C> v;
            if (!m.TryGetValue(k, out v)) m[k] = v = new Dictionary<B, C>();
            return v;
        }

        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var c = new TaskCompletionSource<T>();
            op.Completed = (o, s) =>
            {
                try { c.SetResult(o.GetResults()); }
                catch (Exception e) { c.SetException(e); }
            };
            if (!c.Task.Wait(20000)) throw new TimeoutException();
            return c.Task.Result;
        }

        static readonly NetworkUsageStates Any = new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare };

        static Apps AskApps(ConnectionProfile p, DateTime from, DateTime to)
        {
            var r = new Apps();
            foreach (var u in Wait(p.GetAttributedNetworkUsageAsync(from, to, Any)))
                Add(r, Paths.KeyOf(u.AttributionId), new Flow { Down = (long)u.BytesReceived, Up = (long)u.BytesSent });
            return r;
        }

        static Dictionary<DateTime, Flow> AskDays(ConnectionProfile p)
        {
            var r = new Dictionary<DateTime, Flow>();
            var d = DateTime.Today.AddDays(1 - KeptDays);
            foreach (var u in Wait(p.GetNetworkUsageAsync(d, DateTime.Now, DataUsageGranularity.PerDay, Any)))
            {
                if (u.BytesReceived + u.BytesSent > 0) r[d] = new Flow { Down = (long)u.BytesReceived, Up = (long)u.BytesSent };
                d = d.AddDays(1);
            }
            return r;
        }

        static void Add(Apps to, string key, Flow f)
        {
            Flow had;
            to.TryGetValue(key, out had);
            to[key] = had + f;
        }

        void Tell() { var c = Changed; if (c != null) c(); }

        /// Reads what may have changed. Runs on a background thread, one call at a time.
        public void Refresh(bool everything)
        {
            var today = DateTime.Today;
            var names = new Dictionary<string, ConnectionProfile>();
            foreach (var p in NetworkInformation.GetConnectionProfiles())
            {
                var n = (p.ProfileName ?? "").Replace('\t', ' ');
                while (names.ContainsKey(n)) n += "+";
                names[n] = p;
            }
            var connected = names.Where(p => p.Value.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
                .Select(p => p.Key).ToList();
            // A network left a moment ago may still have unread usage.
            var ask = connected.Union(live).Where(names.ContainsKey).ToList();
            live = new HashSet<string>(connected);

            foreach (var n in ask) ReadDay(n, names[n], today);
            Tell();

            bool probe = everything || probed != today;
            var known = probe ? names.Keys.OrderBy(n => ask.Contains(n) ? 0 : days.ContainsKey(n) ? 1 : 2).ToList() : ask;
            var month = new Dictionary<string, Apps>();
            foreach (var n in known)
            {
                var a = AskApps(names[n], today.AddDays(1 - MonthDays), DateTime.Now);
                if (a.Count == 0) continue;
                month[n] = a;
                if (!ask.Contains(n)) ReadDay(n, names[n], today);
            }
            lock (gate)
            {
                var m = Of(apps, Month);
                if (probe) { m.Clear(); probed = today; }
                foreach (var a in month) m[a.Key] = a.Value;
            }
            Tell();

            for (int i = 1; i < 7 && probe; i++)
            {
                var d = today.AddDays(-i);
                if (File.Exists(Store.File("apps\\" + Store.Day(d) + ".tsv"))) continue;
                List<string> used;
                lock (gate) used = names.Keys.Where(n => days.ContainsKey(n) && days[n].ContainsKey(d)).ToList();
                var read = used.ToDictionary(n => n, n => AskApps(names[n], d, d.AddDays(1)));
                lock (gate) apps[d] = read;
                // Windows writes usage down with a delay, so a day is final only a while after it ends.
                if (DateTime.Now > d.AddDays(1).AddHours(2)) Store.WriteApps("apps\\" + Store.Day(d) + ".tsv", Merge(d));
                Tell();
            }
            Save();
        }

        void ReadDay(string n, ConnectionProfile p, DateTime today)
        {
            var d = AskDays(p);
            var a = d.ContainsKey(today) ? AskApps(p, today, DateTime.Now) : new Apps();
            lock (gate)
            {
                days[n] = d;
                var t = Of(apps, today);
                t.Remove("saved");
                t[n] = a;
            }
        }

        void Save()
        {
            List<string> lines;
            lock (gate)
                lines = days.SelectMany(n => n.Value.Select(d =>
                    Store.Day(d.Key) + "\t" + n.Key + "\t" + d.Value.Down + "\t" + d.Value.Up)).ToList();
            Store.Write("days.tsv", lines);
            Store.WriteApps("month.tsv", Merge(Month));
        }

        Apps Merge(DateTime day)
        {
            var r = new Apps();
            lock (gate)
            {
                Dictionary<string, Apps> by;
                if (apps.TryGetValue(day, out by))
                    foreach (var n in by.Values) foreach (var a in n) Add(r, a.Key, a.Value);
            }
            return r;
        }

        public void AddTunnel(Dictionary<string, Flow> byKey)
        {
            if (byKey.Count == 0) return;
            var today = DateTime.Today;
            Apps t;
            lock (gate)
            {
                if (!tunnel.TryGetValue(today, out t)) tunnel[today] = t = new Apps();
                foreach (var a in byKey) if (a.Key != "" && !Paths.IsVpn(a.Key)) Add(t, a.Key, a.Value);
                t = new Apps(t);
            }
            Store.WriteApps("tunnel\\" + Store.Day(today) + ".tsv", t);
        }

        /// Total of each of the last n days, oldest first, whatever the network.
        public List<KeyValuePair<DateTime, Flow>> Days(int n)
        {
            var r = new List<KeyValuePair<DateTime, Flow>>();
            lock (gate)
                for (int i = n - 1; i >= 0; i--)
                {
                    var d = DateTime.Today.AddDays(-i);
                    var sum = new Flow();
                    foreach (var p in days.Values) { Flow f; if (p.TryGetValue(d, out f)) sum += f; }
                    r.Add(new KeyValuePair<DateTime, Flow>(d, sum));
                }
            return r;
        }

        public bool Knows(DateTime? day) { lock (gate) return apps.ContainsKey(day ?? Month); }

        /// Usage by program on one day, or over the last 30 days when day is null.
        public Apps Programs(DateTime? day)
        {
            var r = Merge(day ?? Month);
            var through = new Apps();
            lock (gate)
                foreach (var t in tunnel)
                    if (day == null ? t.Key > DateTime.Today.AddDays(-MonthDays) : t.Key == day)
                        foreach (var a in t.Value) Add(through, a.Key, a.Value);
            return Unwrap(r, through);
        }

        /// Windows counts everything inside a VPN as the VPN program's own. Hands back to each program what
        /// was recorded as its, and takes that from the VPN, so the total stays the same.
        public static Apps Unwrap(Apps usage, Apps through)
        {
            var r = new Apps(usage);
            var vpns = r.Where(a => Paths.IsVpn(a.Key)).OrderByDescending(a => a.Value.Sum).ToList();
            if (vpns.Count == 0 || through.Count == 0) return r;
            var v = vpns[0];
            var sum = through.Values.Aggregate(new Flow(), (a, b) => a + b);
            // What was recorded may be ahead of what Windows wrote down so far.
            double down = sum.Down == 0 ? 0 : Math.Min(1, (double)v.Value.Down / sum.Down);
            double up = sum.Up == 0 ? 0 : Math.Min(1, (double)v.Value.Up / sum.Up);
            var left = v.Value;
            foreach (var a in through)
            {
                var f = new Flow { Down = (long)(a.Value.Down * down), Up = (long)(a.Value.Up * up) };
                Add(r, a.Key, f);
                left -= f;
            }
            r[v.Key] = left;
            return r;
        }
    }
}
