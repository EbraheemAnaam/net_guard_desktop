using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Raqib
{
    struct Flow
    {
        public long Down, Up;
        public long Sum { get { return Down + Up; } }
        public static Flow operator +(Flow a, Flow b) { return new Flow { Down = a.Down + b.Down, Up = a.Up + b.Up }; }
        public static Flow operator -(Flow a, Flow b) { return new Flow { Down = a.Down - b.Down, Up = a.Up - b.Up }; }
    }

    /// Listens to the Windows kernel's network events, which name the process behind each transfer. This gives
    /// live speeds, and tells what each program moved through a VPN, which Windows' own history cannot.
    sealed class Recorder : IDisposable
    {
        static Guid Kernel = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        static Guid Processes = new Guid("22fb2cd6-0e7b-422b-a0c7-2fad1fd0e716");
        /// The self check records under its own name, so it never stops the running program's recording.
        public string Session = "RaqibNetwork";

        delegate void EventCallback(IntPtr record);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern uint StartTraceW(out ulong session, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern uint ControlTraceW(ulong session, string name, IntPtr props, uint control);
        [DllImport("advapi32.dll")]
        static extern uint EnableTraceEx2(ulong session, ref Guid provider, uint code, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")]
        static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")]
        static extern uint CloseTrace(ulong handle);

        readonly object gate = new object();
        readonly Dictionary<string, Flow> all = new Dictionary<string, Flow>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Flow> tunnel = new Dictionary<string, Flow>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, KeyValuePair<string, int>> names = new Dictionary<int, KeyValuePair<string, int>>();
        volatile HashSet<string> tunnelAddresses = new HashSet<string>();
        EventCallback callback;
        ulong session, trace;

        public bool Running { get; private set; }

        public void Start()
        {
            FindTunnels();
            NetworkChange.NetworkAddressChanged += OnAddresses;
            var props = Props();
            try
            {
                ControlTraceW(0, Session, props, 1); // left over from a run that was killed
                Marshal.FreeHGlobal(props);
                props = Props();
                var r = StartTraceW(out session, Session, props);
                if (r != 0) throw new InvalidOperationException("StartTrace " + r);
                r = EnableTraceEx2(session, ref Kernel, 1, 4, 0x30, 0, 0, IntPtr.Zero);
                if (r != 0) throw new InvalidOperationException("EnableTrace " + r);
                // Names programs that end before their traffic is read. Without it the rest still works.
                EnableTraceEx2(session, ref Processes, 1, 4, 0x10, 0, 0, IntPtr.Zero);
            }
            finally { Marshal.FreeHGlobal(props); }

            callback = OnEvent;
            var log = Zeroed(448);
            var name = Marshal.StringToHGlobalUni(Session);
            Marshal.WriteIntPtr(log, 8, name);
            Marshal.WriteInt32(log, 28, 0x10000100); // real time, event records
            Marshal.WriteIntPtr(log, 424, Marshal.GetFunctionPointerForDelegate(callback));
            trace = OpenTraceW(log);
            if (trace == ulong.MaxValue) throw new InvalidOperationException("OpenTrace " + Marshal.GetLastWin32Error());
            var t = new Thread(() =>
            {
                ProcessTrace(new[] { trace }, 1, IntPtr.Zero, IntPtr.Zero);
                Running = false;
            }) { IsBackground = true, Name = "network events" };
            Running = true;
            t.Start();
        }

        static IntPtr Zeroed(int n)
        {
            var p = Marshal.AllocHGlobal(n);
            Marshal.Copy(new byte[n], 0, p, n);
            return p;
        }

        static IntPtr Props()
        {
            const int size = 120 + 256;
            var p = Zeroed(size);
            Marshal.WriteInt32(p, 0, size);
            Marshal.WriteInt32(p, 40, 1);
            Marshal.WriteInt32(p, 44, 0x20000);
            Marshal.WriteInt32(p, 48, 64);     // KB per buffer
            Marshal.WriteInt32(p, 52, 8);
            Marshal.WriteInt32(p, 56, 64);
            Marshal.WriteInt32(p, 64, 0x100);  // real time
            Marshal.WriteInt32(p, 68, 1);      // flush every second
            Marshal.WriteInt32(p, 116, 120);
            return p;
        }

        void OnEvent(IntPtr r)
        {
            try
            {
                if (Marshal.ReadInt32(r, 24) == 0x22fb2cd6)
                {
                    if (Marshal.ReadInt16(r, 40) == 1) OnProcess(Marshal.ReadIntPtr(r, 96), (ushort)Marshal.ReadInt16(r, 86));
                    return;
                }
                bool down, v6;
                switch ((ushort)Marshal.ReadInt16(r, 40))
                {
                    case 10: case 42: down = false; v6 = false; break;
                    case 11: case 43: down = true; v6 = false; break;
                    case 26: case 58: down = false; v6 = true; break;
                    case 27: case 59: down = true; v6 = true; break;
                    default: return;
                }
                var data = Marshal.ReadIntPtr(r, 96);
                int length = (ushort)Marshal.ReadInt16(r, 86), n = v6 ? 16 : 4;
                if (length < 8 + n * 2) return;
                int pid = Marshal.ReadInt32(data, 0);
                long size = (uint)Marshal.ReadInt32(data, 4);
                string a = Address(data, 8, n), b = Address(data, 8 + n, n);
                if (Loopback(a) || Loopback(b)) return;
                var tunnels = tunnelAddresses;
                bool inTunnel = tunnels.Contains(a) || tunnels.Contains(b);
                var flow = down ? new Flow { Down = size } : new Flow { Up = size };
                lock (gate)
                {
                    var path = NameOf(pid);
                    Flow f;
                    all.TryGetValue(path, out f);
                    all[path] = f + flow;
                    if (!inTunnel) return;
                    tunnel.TryGetValue(path, out f);
                    tunnel[path] = f + flow;
                }
            }
            catch { /* one unreadable event must not stop the recording */ }
        }

        /// A program started. Its number comes first; its device path sits at a place that varies by Windows version.
        void OnProcess(IntPtr data, int length)
        {
            var b = new byte[length];
            Marshal.Copy(data, b, 0, length);
            for (int at = 4; at + 16 < length; at++)
            {
                if (b[at] != '\\' || Encoding.Unicode.GetString(b, at, 16) != "\\Device\\") continue;
                int end = at;
                while (end + 1 < length && (b[end] | b[end + 1]) != 0) end += 2;
                var path = Paths.FromDevice(Encoding.Unicode.GetString(b, at, end - at));
                lock (gate) names[BitConverter.ToInt32(b, 0)] = new KeyValuePair<string, int>(path, Environment.TickCount);
                return;
            }
        }

        static string Address(IntPtr p, int at, int n)
        {
            var c = new char[n / 2];
            for (int i = 0; i < c.Length; i++) c[i] = (char)(ushort)Marshal.ReadInt16(p, at + i * 2);
            return new string(c);
        }

        static string Address(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            var c = new char[b.Length / 2];
            for (int i = 0; i < c.Length; i++) c[i] = (char)(b[i * 2] | b[i * 2 + 1] << 8);
            return new string(c);
        }

        static readonly string Loop6 = Address(IPAddress.IPv6Loopback);
        static bool Loopback(string a) { return a.Length == 2 ? (a[0] & 0xFF) == 127 : a == Loop6; }

        string NameOf(int pid)
        {
            if (pid <= 4) return "";
            KeyValuePair<string, int> known;
            int now = Environment.TickCount;
            // Windows reuses process numbers, so a name is trusted for half a minute only.
            if (names.TryGetValue(pid, out known) && unchecked(now - known.Value) < 30000) return known.Key;
            var path = Paths.OfProcess(pid) ?? known.Key ?? "";
            names[pid] = new KeyValuePair<string, int>(path, now);
            return path;
        }

        void OnAddresses(object s, EventArgs e) { FindTunnels(); }

        static readonly Regex TunnelName = new Regex(
            @"wireguard|wintun|tap-windows|tap-|openvpn|\bvpn\b|tunnel|tailscale|zerotier|warp|amnezia", RegexOptions.IgnoreCase);

        void FindTunnels()
        {
            try
            {
                tunnelAddresses = new HashSet<string>(
                    NetworkInterface.GetAllNetworkInterfaces()
                        .Where(i => i.OperationalStatus == OperationalStatus.Up && IsTunnel(i))
                        .SelectMany(i => i.GetIPProperties().UnicastAddresses)
                        .Select(u => Address(u.Address)));
            }
            catch (NetworkInformationException) { }
        }

        public static bool IsTunnel(NetworkInterface i)
        {
            return (int)i.NetworkInterfaceType == 53 || i.NetworkInterfaceType == NetworkInterfaceType.Ppp
                || TunnelName.IsMatch(i.Description) || TunnelName.IsMatch(i.Name);
        }

        /// Everything each program moved since the start.
        public Dictionary<string, Flow> Totals()
        {
            lock (gate) return new Dictionary<string, Flow>(all, StringComparer.OrdinalIgnoreCase);
        }

        /// What each program moved through a VPN since the last call.
        public Dictionary<string, Flow> TakeTunnel()
        {
            lock (gate)
            {
                var t = tunnel;
                tunnel = new Dictionary<string, Flow>(StringComparer.OrdinalIgnoreCase);
                return t;
            }
        }

        public void Dispose()
        {
            NetworkChange.NetworkAddressChanged -= OnAddresses;
            if (session == 0) return;
            var p = Props();
            ControlTraceW(0, Session, p, 1); // by name: Windows may have given an ended session's number to another
            Marshal.FreeHGlobal(p);
            if (trace != 0 && trace != ulong.MaxValue) CloseTrace(trace);
            session = 0;
        }
    }
}
