using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

/// A tiny program that only goes online, for the self checks to block.
static class Probe
{
    static int Main(string[] a)
    {
        bool slow = a[0] == "--long";
        try
        {
            var r = (HttpWebRequest)WebRequest.Create(a[a.Length - 1]);
            r.Timeout = r.ReadWriteTimeout = 8000;
            r.Proxy = null;
            using (var s = r.GetResponse().GetResponseStream())
            {
                var b = new byte[8192];
                int n = s.Read(b, 0, b.Length), total = n;
                if (slow)
                {
                    // Enough for the recorder to see, slow enough to be caught in the middle.
                    while (total < 200000) total += s.Read(b, 0, b.Length);
                    Console.WriteLine("STARTED");
                    while ((n = s.Read(b, 0, b.Length)) > 0) { total += n; Thread.Sleep(20); }
                    Console.WriteLine("FINISHED " + total);
                    return 0;
                }
            }
            Console.WriteLine("OK");
        }
        catch (Exception e)
        {
            if (slow) { Console.WriteLine("CUT"); return 0; }
            var w = e as WebException;
            Console.WriteLine(w != null && (w.Status == WebExceptionStatus.ConnectFailure || w.Status == WebExceptionStatus.NameResolutionFailure
                || w.Status == WebExceptionStatus.Timeout) ? "BLOCKED" : e.Message);
        }
        return 0;
    }
}
