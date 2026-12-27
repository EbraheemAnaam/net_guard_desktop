using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Raqib
{
    /// Blocks programs with the Windows Filtering Platform, the layer below Windows Firewall, so it works
    /// even when the firewall is switched off. The filters are persistent: they outlive this program and a restart.
    static class Firewall
    {
        static readonly Guid Provider = new Guid("5b1c7f52-3a0e-4c55-9d0b-6f1f2f7a1d01");
        static readonly Guid SubLayer = new Guid("5b1c7f52-3a0e-4c55-9d0b-6f1f2f7a1d02");
        static readonly Guid AppIdField = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        static readonly Guid FlagsField = new Guid("632ce23b-5167-435c-86d7-e903684aa80c");
        static readonly Guid[] Layers =
        {
            new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82"), // connect, IPv4
            new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4"), // connect, IPv6
            new Guid("e1cd9fe7-f4b5-4273-96c0-592e487b8650"), // accept, IPv4
            new Guid("a3b42c97-9f04-4672-b87e-cee9c483257f"), // accept, IPv6
        };

        const uint Persistent = 1, ActionBlock = 0x1001, AlreadyExists = 0x80320009, NotFound = 0x80320003;
        const uint TypeUInt32 = 3, TypeBlob = 12, MatchEqual = 0, MatchNoneSet = 8, FlagLoopback = 1;
        const int FilterSize = 200, ConditionSize = 40;

        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmEngineOpen0(IntPtr server, uint auth, IntPtr id, IntPtr session, out IntPtr engine);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmEngineClose0(IntPtr engine);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmTransactionCommit0(IntPtr engine);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmTransactionAbort0(IntPtr engine);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmProviderAdd0(IntPtr engine, IntPtr provider, IntPtr sd);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmProviderDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmSubLayerAdd0(IntPtr engine, IntPtr subLayer, IntPtr sd);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmFilterAdd0(IntPtr engine, IntPtr filter, IntPtr sd, out ulong id);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmFilterDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmFilterCreateEnumHandle0(IntPtr engine, IntPtr template, out IntPtr h);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmFilterEnum0(IntPtr engine, IntPtr h, uint want, out IntPtr entries, out uint got);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmFilterDestroyEnumHandle0(IntPtr engine, IntPtr h);
        [DllImport("fwpuclnt.dll")]
        static extern void FwpmFreeMemory0(ref IntPtr p);

        static void Check(uint code, string what)
        {
            if (code != 0) throw new InvalidOperationException(what + " (0x" + code.ToString("X8") + ")");
        }

        static IntPtr Open()
        {
            IntPtr e;
            Check(FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, IntPtr.Zero, out e), "FwpmEngineOpen");
            return e;
        }

        static Guid KeyOf(string path, int layer)
        {
            using (var md5 = MD5.Create())
                return new Guid(md5.ComputeHash(Encoding.Unicode.GetBytes(path.ToLowerInvariant() + "|" + layer)));
        }

        /// Our filters as Windows holds them now: filter key -> program path.
        static Dictionary<Guid, string> Ours(IntPtr engine)
        {
            var found = new Dictionary<Guid, string>();
            IntPtr h;
            Check(FwpmFilterCreateEnumHandle0(engine, IntPtr.Zero, out h), "FwpmFilterCreateEnumHandle");
            try
            {
                while (true)
                {
                    IntPtr entries;
                    uint got;
                    Check(FwpmFilterEnum0(engine, h, 256, out entries, out got), "FwpmFilterEnum");
                    for (int i = 0; i < got; i++)
                    {
                        var f = Marshal.ReadIntPtr(entries, i * IntPtr.Size);
                        var provider = Marshal.ReadIntPtr(f, 40);
                        if (provider == IntPtr.Zero || ReadGuid(provider) != Provider) continue;
                        found[ReadGuid(f)] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(f, 24)) ?? "";
                    }
                    if (entries != IntPtr.Zero) FwpmFreeMemory0(ref entries);
                    if (got < 256) break;
                }
            }
            finally { FwpmFilterDestroyEnumHandle0(engine, h); }
            return found;
        }

        static Guid ReadGuid(IntPtr p) { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); }

        /// Programs that Windows is blocking for us right now, all four filters in place.
        public static HashSet<string> Blocked()
        {
            var e = Open();
            try
            {
                return new HashSet<string>(
                    Ours(e).Values.GroupBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() == Layers.Length).Select(g => g.Key),
                    StringComparer.OrdinalIgnoreCase);
            }
            finally { FwpmEngineClose0(e); }
        }

        /// Makes the blocked programs exactly these. All or nothing: a failure leaves the filters as they were.
        public static void Sync(IEnumerable<string> paths)
        {
            var want = new Dictionary<Guid, KeyValuePair<string, int>>();
            foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                for (int l = 0; l < Layers.Length; l++)
                    want[KeyOf(p, l)] = new KeyValuePair<string, int>(p, l);
            var e = Open();
            try
            {
                var have = Ours(e);
                if (have.Count == want.Count && want.Keys.All(have.ContainsKey)) return;
                Check(FwpmTransactionBegin0(e, 0), "FwpmTransactionBegin");
                try
                {
                    foreach (var old in have.Keys.Where(k => !want.ContainsKey(k)))
                    {
                        var k = old;
                        Check(FwpmFilterDeleteByKey0(e, ref k), "FwpmFilterDeleteByKey");
                    }
                    if (want.Count > 0) AddOwner(e);
                    foreach (var w in want.Where(w => !have.ContainsKey(w.Key)))
                        AddFilter(e, w.Key, w.Value.Key, Layers[w.Value.Value]);
                    if (want.Count == 0) RemoveOwner(e);
                    Check(FwpmTransactionCommit0(e), "FwpmTransactionCommit");
                }
                catch
                {
                    FwpmTransactionAbort0(e);
                    throw;
                }
            }
            finally { FwpmEngineClose0(e); }
        }

        static void AddOwner(IntPtr e)
        {
            using (var m = new Block())
            {
                var p = m.Alloc(64);
                m.Put(p, 0, Provider);
                m.Put(p, 16, m.Text("Raqib"));
                Marshal.WriteInt32(p, 32, (int)Persistent);
                var r = FwpmProviderAdd0(e, p, IntPtr.Zero);
                if (r != AlreadyExists) Check(r, "FwpmProviderAdd");

                var s = m.Alloc(72);
                m.Put(s, 0, SubLayer);
                m.Put(s, 16, m.Text("Raqib"));
                Marshal.WriteInt32(s, 32, (int)Persistent);
                m.Put(s, 40, m.Of(Provider));
                Marshal.WriteInt16(s, 64, unchecked((short)0xFFFF));
                r = FwpmSubLayerAdd0(e, s, IntPtr.Zero);
                if (r != AlreadyExists) Check(r, "FwpmSubLayerAdd");
            }
        }

        static void RemoveOwner(IntPtr e)
        {
            var k = SubLayer;
            var r = FwpmSubLayerDeleteByKey0(e, ref k);
            if (r != 0 && (r & 0xFFFF0000) != 0x80320000) Check(r, "FwpmSubLayerDelete");
            k = Provider;
            r = FwpmProviderDeleteByKey0(e, ref k);
            if (r != 0 && (r & 0xFFFF0000) != 0x80320000) Check(r, "FwpmProviderDelete");
        }

        static void AddFilter(IntPtr e, Guid key, string path, Guid layer)
        {
            using (var m = new Block())
            {
                // The program id is its lower-case device path with the ending zero.
                var id = Encoding.Unicode.GetBytes(Paths.ToDevice(path).ToLowerInvariant() + "\0");
                var data = m.Alloc(id.Length);
                Marshal.Copy(id, 0, data, id.Length);
                var blob = m.Alloc(16);
                Marshal.WriteInt32(blob, 0, id.Length);
                m.Put(blob, 8, data);

                var c = m.Alloc(ConditionSize * 2);
                m.Put(c, 0, AppIdField);
                Marshal.WriteInt32(c, 16, (int)MatchEqual);
                Marshal.WriteInt32(c, 24, (int)TypeBlob);
                m.Put(c, 32, blob);
                // Traffic inside this computer (localhost) stays allowed.
                m.Put(c, ConditionSize, FlagsField);
                Marshal.WriteInt32(c, ConditionSize + 16, (int)MatchNoneSet);
                Marshal.WriteInt32(c, ConditionSize + 24, (int)TypeUInt32);
                Marshal.WriteInt32(c, ConditionSize + 32, (int)FlagLoopback);

                var f = m.Alloc(FilterSize);
                m.Put(f, 0, key);
                m.Put(f, 16, m.Text("Raqib"));
                m.Put(f, 24, m.Text(path));
                Marshal.WriteInt32(f, 32, (int)Persistent);
                m.Put(f, 40, m.Of(Provider));
                m.Put(f, 64, layer);
                m.Put(f, 80, SubLayer);
                Marshal.WriteInt32(f, 112, 2);
                m.Put(f, 120, c);
                Marshal.WriteInt32(f, 128, unchecked((int)ActionBlock));
                ulong fid;
                Check(FwpmFilterAdd0(e, f, IntPtr.Zero, out fid), "FwpmFilterAdd");
            }
        }

        /// Zeroed native memory, freed together.
        sealed class Block : IDisposable
        {
            readonly List<IntPtr> all = new List<IntPtr>();
            public IntPtr Alloc(int n)
            {
                var p = Marshal.AllocHGlobal(n);
                all.Add(p);
                Marshal.Copy(new byte[n], 0, p, n);
                return p;
            }
            public IntPtr Text(string s)
            {
                var b = Encoding.Unicode.GetBytes(s + "\0");
                var p = Alloc(b.Length);
                Marshal.Copy(b, 0, p, b.Length);
                return p;
            }
            public IntPtr Of(Guid g) { var p = Alloc(16); Put(p, 0, g); return p; }
            public void Put(IntPtr p, int at, Guid g) { Marshal.Copy(g.ToByteArray(), 0, IntPtr.Add(p, at), 16); }
            public void Put(IntPtr p, int at, IntPtr v) { Marshal.WriteIntPtr(p, at, v); }
            public void Dispose() { foreach (var p in all) Marshal.FreeHGlobal(p); }
        }
    }
}
