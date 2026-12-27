using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Net;
using System.Text;
using System.Threading;

namespace Raqib
{
    /// Self checks: "--check rules" needs nothing; "--check system <probe.exe> <report>" needs an administrator
    /// and touches only the filters of the probe program it is given.
    static class Check
    {
        static readonly StringBuilder report = new StringBuilder();
        static int failed;

        static void Is(string what, object got, object want)
        {
            bool ok = Equals(got, want);
            if (!ok) failed++;
            report.AppendLine((ok ? "ok    " : "FAIL  ") + what + (ok ? "" : "\n      got  " + got + "\n      want " + want));
        }

        public static int Run(string[] a)
        {
            try { if (a[1] == "rules") Rules(); else if (a[1] == "history") Reading(); else Machine_(a[2]); }
            catch (Exception e) { failed++; report.AppendLine("FAIL  " + e); }
            report.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            File.WriteAllText(a[a.Length - 1], report.ToString(), Encoding.UTF8);
            return failed;
        }

        static Flow F(long d, long u) { return new Flow { Down = d, Up = u }; }

        static void Rules()
        {
            // keys
            Is("versioned folder", Paths.KeyOf(@"C:\Users\x\AppData\Local\Discord\app-1.0.9012\Discord.exe"), @"c:\users\x\appdata\local\discord\*\discord.exe");
            Is("hash folder", Paths.KeyOf(@"C:\vs\c1c08d4bc3\code.exe"), @"c:\vs\*\code.exe");
            Is("ordinary folder kept", Paths.KeyOf(@"C:\Program Files\nodejs\node.exe"), @"c:\program files\nodejs\node.exe");
            Is("word that looks like hex kept", Paths.KeyOf(@"C:\deadbeefed\a.exe"), @"c:\deadbeefed\a.exe");
            Is("store file and family agree", Paths.KeyOf(@"C:\Program Files\WindowsApps\Claude_1.2.3.0_x64__pzs8sxrjxfjjc\app\claude.exe"), Paths.KeyOf("Claude_pzs8sxrjxfjjc"));
            Is("system host is not a program", Paths.KeyOf(@"C:\Windows\System32\svchost.exe"), "");
            Is("empty", Paths.KeyOf(""), "");
            Is("service name", Paths.KeyOf("Dnscache"), "");
            var self = Machine.Self;
            Is("device path round trip", Paths.FromDevice(Paths.ToDevice(self)).ToLowerInvariant(), self.ToLowerInvariant());
            Is("file found from key", Paths.Files(self.ToLowerInvariant()).Count, 1);
            Is("missing program", Paths.Files(@"c:\nope\*\nope.exe").Count, 0);
            var root = Path.Combine(Path.GetTempPath(), "raqib-check-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            foreach (var v in new[] { "app-1.0.1", "app-1.0.2", "other" })
            {
                Directory.CreateDirectory(Path.Combine(root, v));
                File.WriteAllText(Path.Combine(root, v, "p.exe"), "");
            }
            Is("every installed version, nothing else", Paths.Files(Paths.KeyOf(Path.Combine(root, "app-1.0.1", "p.exe"))).Count, 2);
            Directory.Delete(root, true);

            // vpn
            var vpn = @"c:\p\amneziavpn-service.exe";
            var u = new Dictionary<string, Flow> { { vpn, F(1000, 100) }, { "a", F(50, 5) } };
            var r = History.Unwrap(u, new Dictionary<string, Flow> { { "a", F(300, 30) }, { "b", F(200, 20) } });
            Is("vpn share returned to a", r["a"].Sum, 385L);
            Is("vpn share returned to b", r["b"].Sum, 220L);
            Is("total unchanged", r.Values.Sum(f => f.Sum), 1155L);
            r = History.Unwrap(u, new Dictionary<string, Flow> { { "b", F(4000, 400) } });
            Is("never below zero", r[vpn].Sum, 0L);
            Is("total still unchanged", r.Values.Sum(f => f.Sum), 1155L);
            r = History.Unwrap(new Dictionary<string, Flow> { { "a", F(50, 5) } }, new Dictionary<string, Flow> { { "a", F(300, 30) } });
            Is("no vpn, nothing added", r["a"].Sum, 55L);

            // plan
            var days = Enumerable.Range(0, 35).Select(i => new KeyValuePair<DateTime, Flow>(new DateTime(2027, 3, 5).AddDays(-34 + i), F(1000, 0))).ToList();
            var s = new Settings { PlanBytes = 10000, PlanDay = 31 };
            var p = Plan.Of(s, days, new DateTime(2027, 3, 5));
            Is("short month start", p.Start, new DateTime(2027, 2, 28));
            Is("short month next", p.Next, new DateTime(2027, 3, 31));
            Is("used in cycle", p.Used, 6000L);
            Is("no plan", Plan.Of(new Settings(), days, DateTime.Today), null);
            p = Plan.Of(new Settings { PlanBytes = 1, PlanDay = 5 }, days, new DateTime(2027, 3, 5));
            Is("renews today", p.Start, new DateTime(2027, 3, 5));

            // words
            Is("bytes", Say.Bytes(1250000000), "\u200E1.25 GB\u200E");
            Is("percent small", Say.Percent(.0004), "\u200E<0.1%\u200E");
            Is("percent", Say.Percent(.0456), "\u200E4.6%\u200E");
            Is("percent big", Say.Percent(.456), "\u200E46%\u200E");
            Is("count 11", Say.Count(11, "", "", "few", "many"), "11 many");
            Is("count 3", Say.Count(3, "", "", "few", "many"), "3 few");
            Is("arabic number", Raqib.Main.Number("١٢٫٥"), 12.5);
            Is("not a number", Raqib.Main.Number("12x"), null);

            // settings survive a round trip
            var keep = Store.Folder;
            Store.Folder = Path.Combine(Path.GetTempPath(), "raqib-check-store");
            s.Blocks.Add("c:\\a=b\\p.exe"); s.On = false; s.PausedUntil = new DateTime(2027, 1, 1); s.Save(); s.Save();
            var t = Settings.Load();
            Is("settings", string.Join("|", t.Blocks) + t.On + t.PausedUntil.Ticks + t.PlanBytes + t.PlanDay, "c:\\a=b\\p.exe" + false + new DateTime(2027, 1, 1).Ticks + 10000 + 31);
            Directory.Delete(Store.Folder, true);
            Store.Folder = keep;
        }

        /// Reads the real usage into a store of its own and compares the program totals with the network totals.
        static void Reading()
        {
            Store.Folder = Path.Combine(Path.GetTempPath(), "raqib-check-history");
            if (Directory.Exists(Store.Folder)) Directory.Delete(Store.Folder, true);
            var clock = Stopwatch.StartNew();
            var h = new History();
            h.Refresh(false);
            report.AppendLine("      first read " + clock.ElapsedMilliseconds + " ms");
            clock.Restart();
            h.Refresh(false);
            report.AppendLine("      next read " + clock.ElapsedMilliseconds + " ms");
            double net = h.Days(History.MonthDays).Sum(d => d.Value.Sum), apps = h.Programs(null).Values.Sum(f => f.Sum);
            Is("programs add up to the network, within 2%", Math.Abs(apps / net - 1) < .02, true);
            var again = new History();
            Is("kept on disk", again.Programs(null).Values.Sum(f => f.Sum), h.Programs(null).Values.Sum(f => f.Sum));
            Is("days kept on disk", again.Days(7).Sum(d => d.Value.Sum), h.Days(7).Sum(d => d.Value.Sum));
            Directory.Delete(Store.Folder, true);
        }

        static string Ask(string probe, string args)
        {
            using (var p = Process.Start(new ProcessStartInfo(probe, args) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }))
            {
                var o = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return o;
            }
        }

        static void Machine_(string probe)
        {
            const string site = "http://www.msftconnecttest.com/connecttest.txt";
            var before = Firewall.Blocked();
            var others = before.ToList();
            using (var rec = new Recorder { Session = "RaqibCheck" })
            {
                rec.Start();
                var local = new TcpListener(IPAddress.Loopback, 0);
                local.Start();
                var stop = false;
                var serve = new Thread(() =>
                {
                    while (!stop)
                        try
                        {
                            using (var c = local.AcceptTcpClient())
                            {
                                c.GetStream().Read(new byte[4096], 0, 4096);
                                var b = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nlocal");
                                c.GetStream().Write(b, 0, b.Length);
                            }
                        }
                        catch (SocketException) { }
                        catch (IOException) { }
                }) { IsBackground = true };
                serve.Start();
                var here = "http://127.0.0.1:" + ((IPEndPoint)local.LocalEndpoint).Port + "/";
                try
                {
                    Is("before: internet works", Ask(probe, site), "OK");
                    Is("before: localhost works", Ask(probe, here), "OK");
                    Firewall.Sync(others.Concat(new[] { probe }));
                    Is("Windows lists it as blocked", Firewall.Blocked().Contains(probe), true);
                    Is("blocked: internet refused", Ask(probe, site), "BLOCKED");
                    Is("blocked: localhost still works", Ask(probe, here), "OK");
                    Is("blocked: another program unaffected", Mine(site), "OK");
                    Firewall.Sync(others.Concat(new[] { probe })); // again, nothing to change
                    Is("blocking twice is harmless", Ask(probe, site), "BLOCKED");
                }
                finally { Firewall.Sync(others); }
                Is("after: internet works again", Ask(probe, site), "OK");
                Is("after: no filter left behind", Firewall.Blocked().SetEquals(before), true);
                Is("open connection is cut", Cut(probe, others), "CUT");
                Is("after cut: no filter left behind", Firewall.Blocked().SetEquals(before), true);
                stop = true;
                local.Stop();
                Thread.Sleep(2500);
                Flow f;
                rec.Totals().TryGetValue(probe, out f);
                report.AppendLine("      recorded for the probe: down " + f.Down + " up " + f.Up);
                Is("recorder names the program", f.Down > 100000, true);
                // Four short requests besides the long one, each at least 60 bytes, by a program gone in an instant.
                Is("recorder names programs that end at once", f.Up > 200, true);
                var t = rec.TakeTunnel();
                report.AppendLine("      programs seen inside a VPN: " + t.Count + ", bytes " + t.Values.Sum(x => x.Sum));
                Is("recorder still running", rec.Running, true);
            }
        }

        static string Mine(string url)
        {
            try { using (var c = new WebClient()) c.DownloadString(url); return "OK"; }
            catch (WebException e) { return e.Status.ToString(); }
        }

        /// Blocks the probe in the middle of a slow download.
        static string Cut(string probe, List<string> others)
        {
            using (var p = Process.Start(new ProcessStartInfo(probe, "--long http://speed.cloudflare.com/__down?bytes=50000000")
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }))
            {
                var first = p.StandardOutput.ReadLine();
                if (first != "STARTED") return "never started: " + first;
                try
                {
                    Firewall.Sync(others.Concat(new[] { probe }));
                    var o = p.StandardOutput.ReadLine();
                    if (!p.WaitForExit(20000)) { p.Kill(); return "still open"; }
                    return o;
                }
                finally { Firewall.Sync(others); }
            }
        }
    }
}
