using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Win32;

[assembly: AssemblyTitle("رقيب")]
[assembly: AssemblyProduct("رقيب")]
[assembly: AssemblyDescription("يراقب استهلاك كل برنامج للإنترنت ويمنع ما تختاره")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Raqib
{
    static class Program
    {
        const string ShowEvent = "RaqibShow";
        static EventWaitHandle show;
        static Main main;

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--check") return Check.Run(args);
            bool tray = args.Contains("--tray"), view = args.Contains("--view");
            // Already running, maybe with more rights than this copy: ask that one to come forward.
            EventWaitHandle other;
            if (EventWaitHandle.TryOpenExisting(ShowEvent, EventWaitHandleRights.Modify, out other))
            {
                if (!tray) other.Set();
                return 0;
            }
            if (!Machine.Admin && !view && Elevate(tray ? "--tray" : "")) return 0;
            if (args.Contains("--light")) Raqib.Main.ForceLight = true;
            if (args.Contains("--dark")) Raqib.Main.ForceLight = false;
            Claim();

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) => { Log(e.Exception); };
            TaskScheduler.UnobservedTaskException += (s, e) => { Log(e.Exception); e.SetObserved(); };
            app.Startup += (s, e) =>
            {
                main = new Main();
                if (!tray) main.Show();
            };
            app.SessionEnding += (s, e) => main.Shutdown();
            app.Run();
            show.Dispose();
            return 0;
        }

        static void Claim()
        {
            var acl = new EventWaitHandleSecurity();
            acl.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User,
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool created;
            show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent, out created, acl);
            ThreadPool.RegisterWaitForSingleObject(show, (s, timeout) =>
            {
                var a = Application.Current;
                if (a != null) a.Dispatcher.BeginInvoke(new Action(() => { if (main != null) main.Show(); }));
            }, null, -1, false);
        }

        /// False when the person said no to the Windows prompt.
        public static bool Elevate(string args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Machine.Self, args) { UseShellExecute = true, Verb = "runas" });
                return true;
            }
            catch (Win32Exception) { return false; }
        }

        public static bool RestartElevated()
        {
            show.Dispose();
            if (Elevate("")) return true;
            Claim();
            return false;
        }

        public static void Log(Exception e)
        {
            try
            {
                Directory.CreateDirectory(Store.Folder);
                var f = Store.File("errors.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 200000) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("s") + " " + e + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public class Row : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public string Key;
        public Row(string key) { Key = key; Name = ""; }

        readonly Dictionary<string, object> v = new Dictionary<string, object>();
        T Get<T>(string n) { object o; return v.TryGetValue(n, out o) ? (T)o : default(T); }
        void Set(string n, object x)
        {
            object o;
            if (v.TryGetValue(n, out o) && Equals(o, x)) return;
            v[n] = x;
            var p = PropertyChanged;
            if (p != null) p(this, new PropertyChangedEventArgs(n));
        }

        public string Name { get { return Get<string>("Name"); } set { Set("Name", value); Set("Letter", value.Trim('\u200E').Length > 0 ? value.Trim('\u200E').Substring(0, 1) : ""); Set("SwitchName", "الإنترنت لبرنامج " + value); } }
        public string Letter { get { return Icon == null ? Get<string>("Letter") : ""; } }
        public string SwitchName { get { return Get<string>("SwitchName"); } }
        public ImageSource Icon { get { return Get<ImageSource>("Icon"); } set { Set("Icon", value); if (value != null) Set("Letter", ""); } }
        public string Split { get { return Get<string>("Split"); } set { Set("Split", value); } }
        public string Percent { get { return Get<string>("Percent"); } set { Set("Percent", value); } }
        public double Share { get { return Get<double>("Share"); } set { Set("Share", value); } }
        public string Total { get { return Get<string>("Total"); } set { Set("Total", value); } }
        public string Now { get { return Get<string>("Now"); } set { Set("Now", value); } }
        public bool Allowed { get { return Get<bool>("Allowed"); } set { Set("Allowed", value); } }
        public bool Blockable { get { return Get<bool>("Blockable"); } set { Set("Blockable", value); } }
        public string State { get { return Get<string>("State"); } set { Set("State", value); } }
        public bool Expanded { get { return Get<bool>("Expanded"); } set { Set("Expanded", value); } }
        public IList<DayValue> Week { get { return Get<IList<DayValue>>("Week"); } set { Set("Week", value); } }
        public string About { get { return Get<string>("About"); } set { Set("About", value); } }
        public string Where { get { return Get<string>("Where"); } set { Set("Where", value); } }
        public bool HasFile { get { return Get<bool>("HasFile"); } set { Set("HasFile", value); } }
        public string File;
        public bool Looked;
    }

    /// Icons as pictures any thread may use.
    static class Icons
    {
        public static ImageSource Of(string key, string file)
        {
            try
            {
                if (key.StartsWith("pkg:"))
                {
                    var logo = Logo(key);
                    if (logo != null) return logo;
                }
                if (file == null) return null;
                using (var i = System.Drawing.Icon.ExtractAssociatedIcon(file))
                {
                    var b = Imaging.CreateBitmapSourceFromHIcon(i.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    b.Freeze();
                    return b;
                }
            }
            catch (Exception e)
            {
                // A program without a readable icon shows its first letter.
                if (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException
                    || e is FileFormatException || e is Win32Exception || e is System.Xml.XmlException) return null;
                throw;
            }
        }

        static ImageSource Logo(string key)
        {
            var p = Paths.Package(key);
            if (p == null) return null;
            var manifest = Path.Combine(p.Root, "AppxManifest.xml");
            if (!File.Exists(manifest)) return null;
            var name = XDocument.Load(manifest).Descendants().Attributes("Square44x44Logo").Select(a => a.Value).FirstOrDefault();
            if (name == null) return null;
            var full = Path.Combine(p.Root, name);
            var dir = Path.GetDirectoryName(full);
            if (!Directory.Exists(dir)) return null;
            var stem = Path.GetFileNameWithoutExtension(full);
            var best = Directory.GetFiles(dir, stem + "*.png")
                .OrderBy(f => f.Contains("contrast") ? 1 : 0)
                .ThenBy(f => f.Contains("targetsize-48") ? 0 : f.Contains("targetsize-32") ? 1 : f.Contains("scale-200") ? 2 : 3)
                .FirstOrDefault();
            return best == null ? null : Load(System.IO.File.ReadAllBytes(best));
        }

        public static ImageSource Load(byte[] png)
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.StreamSource = new MemoryStream(png);
            b.EndInit();
            b.Freeze();
            return b;
        }
    }

    sealed class Main
    {
        readonly Window w;
        readonly History history = new History();
        readonly Settings settings = Settings.Load();
        Recorder recorder = new Recorder();
        readonly bool admin = Machine.Admin;
        readonly System.Windows.Forms.NotifyIcon tray;
        readonly ObservableCollection<Row> shown = new ObservableCollection<Row>();
        readonly Dictionary<string, Row> rows = new Dictionary<string, Row>();
        readonly Dictionary<string, string> keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly SemaphoreSlim firewall = new SemaphoreSlim(1);
        readonly DispatcherTimer second = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };

        /// The day on show, or null for the last 30 days.
        DateTime? day = DateTime.Today;
        DateTime today = DateTime.Today;
        /// What Windows is really blocking. Null when it cannot be read without rights.
        HashSet<string> enforced;
        bool reading, leaving, blockFailed, readFailed;
        DateTime lastRead = DateTime.MinValue;
        Dictionary<string, Flow> before = new Dictionary<string, Flow>();
        Flow netBefore;
        volatile NetworkInterface[] adapters = new NetworkInterface[0];
        int ticks;
        Action undo;

        T Get<T>(string name) where T : class
        {
            var o = w.FindName(name) as T;
            if (o == null) throw new InvalidOperationException("missing " + name);
            return o;
        }
        TextBlock Text(string name) { return Get<TextBlock>(name); }
        void On(string button, Action a) { Get<Button>(button).Click += (s, e) => a(); }
        static Visibility If(bool b) { return b ? Visibility.Visible : Visibility.Collapsed; }

        public Main()
        {
            Theme();
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml")) w = (Window)XamlReader.Load(s);
            byte[] png;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
            using (var m = new MemoryStream()) { s.CopyTo(m); png = m.ToArray(); }
            var logo = Icons.Load(png);
            w.Icon = logo;
            Get<Image>("Logo").Source = logo;

            On("Min", () => w.WindowState = WindowState.Minimized);
            On("Max", () => w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            On("Close", () => w.Close());
            w.StateChanged += (s, e) =>
            {
                bool max = w.WindowState == WindowState.Maximized;
                // A borderless window hangs over the screen edge by its frame when maximised.
                Get<Grid>("Root").Margin = new Thickness(max ? 7 : 0);
                Get<Button>("Max").Content = max ? "\uE923" : "\uE922";
            };
            w.Closing += OnClosing;
            w.PreviewKeyDown += OnKey;

            Get<DayBars>("Week").Picked += d => { day = d; Render(); };
            On("MonthButton", () => { day = day == null ? today : (DateTime?)null; Render(); });
            var search = Get<TextBox>("Search");
            search.TextChanged += (s, e) => RenderList();
            Get<RadioButton>("ShowAll").Checked += (s, e) => RenderList();
            Get<RadioButton>("ShowBlocked").Checked += (s, e) => RenderList();
            var list = Get<ListBox>("List");
            list.ItemsSource = shown;
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnRowClick));
            list.AddHandler(Switch.AskedEvent, new RoutedEventHandler(OnRowClick));

            On("PlanEdit", EditPlan);
            On("PlanSave", SavePlan);
            On("PlanClear", () => { settings.PlanBytes = 0; settings.Save(); CloseDialog(); Render(); });
            On("PlanCancel", CloseDialog);
            On("Options", EditOptions);
            On("OptionsDone", CloseDialog);
            On("Quit", Shutdown);
            On("Clear", ClearBlocks);
            Get<Switch>("AutoStart").AddHandler(Switch.AskedEvent, new RoutedEventHandler((s, e) => SetAutoStart()));
            On("ToastUndo", () => { var u = undo; HideToast(); if (u != null) u(); });
            toastTimer.Tick += (s, e) => HideToast();

            tray = new System.Windows.Forms.NotifyIcon { Text = "رقيب", Visible = true };
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.ico")) tray.Icon = new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            tray.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) Show(); };
            tray.BalloonTipClicked += (s, e) => Show();
            var menu = new System.Windows.Forms.ContextMenuStrip { RightToLeft = System.Windows.Forms.RightToLeft.Yes };
            menu.Items.Add("فتح رقيب", null, (s, e) => Show());
            menu.Items.Add("إيقاف الحظر 15 دقيقة", null, (s, e) => { if (settings.Paused) Resume(); else Pause(); });
            menu.Items.Add("إنهاء", null, (s, e) => Shutdown());
            menu.Opening += (s, e) =>
            {
                menu.Items[1].Text = settings.Paused ? "استئناف الحظر" : "إيقاف الحظر 15 دقيقة";
                menu.Items[1].Enabled = admin && settings.On && settings.Blocks.Count > 0;
            };
            tray.ContextMenuStrip = menu;

            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category == UserPreferenceCategory.General) w.Dispatcher.BeginInvoke(new Action(Theme));
            };
            history.Changed += () => w.Dispatcher.BeginInvoke(new Action(Render));

            if (admin)
            {
                Record();
                Task.Run(() => { try { Machine.UpdateInstalled(); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
                Apply();
            }
            NetworkChange.NetworkAddressChanged += (s, e) => FindAdapters();
            Task.Run(() => FindAdapters());
            second.Tick += (s, e) => Tick();
            second.Start();
            Render();
            Read();
        }

        // ---- window

        public void Show()
        {
            w.Show();
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            if (DateTime.Now - lastRead > TimeSpan.FromSeconds(60)) Read();
        }

        void OnClosing(object s, CancelEventArgs e)
        {
            if (leaving) return;
            // Without rights there is nothing to keep doing in the background.
            if (!admin) { e.Cancel = true; w.Dispatcher.BeginInvoke(new Action(Shutdown)); return; }
            e.Cancel = true;
            w.Hide();
            if (settings.TrayTold) return;
            settings.TrayTold = true;
            settings.Save();
            tray.ShowBalloonTip(5000, "رقيب ما زال يعمل", "تجده بجانب الساعة. للإغلاق التام اختر «إنهاء» من قائمته.", System.Windows.Forms.ToolTipIcon.None);
        }

        void OnKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Get<Grid>("Dialog").Visibility == Visibility.Visible) { CloseDialog(); e.Handled = true; }
            else if (e.Key == Key.F5) { Read(); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Get<TextBox>("Search").Focus(); e.Handled = true; }
        }

        public void Shutdown()
        {
            if (leaving) return;
            leaving = true;
            second.Stop();
            tray.Visible = false;
            tray.Dispose();
            if (admin)
            {
                SaveTunnel();
                recorder.Dispose();
                // A pause ends with the program: nobody would be left to end it.
                if (settings.Paused)
                {
                    settings.PausedUntil = DateTime.MinValue;
                    settings.Save();
                    try { firewall.Wait(5000); Firewall.Sync(Wanted()); }
                    catch (InvalidOperationException e) { Program.Log(e); }
                }
            }
            Application.Current.Shutdown();
        }

        /// Set by --light or --dark, to look at either without changing Windows.
        public static bool? ForceLight;

        static void Theme()
        {
            bool light = true;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                if (k != null) light = !Equals(k.GetValue("AppsUseLightTheme"), 0);
            light = ForceLight ?? light;
            var c = light
                ? "Ink=10211E Muted=5A6D68 Surface=F2F5F1 Card=FFFFFF Raised=E3E9E3 Off=9DACA6 Accent=0B5F55 OnAccent=FFFFFF Bar=1F8A78 Hero=0B3B36 Danger=B92F26 ToastAction=D7F26B"
                : "Ink=EAF1EC Muted=94A8A2 Surface=0D1614 Card=16221F Raised=23332F Off=50645E Accent=D7F26B OnAccent=12211E Bar=5FB8A0 Hero=12302B Danger=FF7A6B ToastAction=0B5F55";
            foreach (var p in (c + " OnHero=F2F7EE Lime=D7F26B").Split(' '))
            {
                var kv = p.Split('=');
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + kv[1]));
                b.Freeze();
                Application.Current.Resources[kv[0]] = b;
            }
        }

        // ---- reading

        async void Read()
        {
            if (reading) return;
            reading = true;
            Render();
            try { await Task.Run(() => history.Refresh(false)); readFailed = false; }
            catch (Exception e) { Program.Log(e); readFailed = true; }
            lastRead = DateTime.Now;
            reading = false;
            Render();
            Alert();
        }

        /// Listing the adapters costs hundreds of times more than reading them, so it is done only on a change.
        void FindAdapters()
        {
            try
            {
                adapters = NetworkInterface.GetAllNetworkInterfaces().Where(i => i.OperationalStatus == OperationalStatus.Up
                    && i.NetworkInterfaceType != NetworkInterfaceType.Loopback && !Recorder.IsTunnel(i)
                    && i.GetIPProperties().GatewayAddresses.Count > 0).ToArray();
            }
            catch (NetworkInformationException) { }
        }

        Flow Network()
        {
            var f = new Flow();
            try
            {
                foreach (var i in adapters)
                {
                    var s = i.GetIPStatistics();
                    f += new Flow { Down = s.BytesReceived, Up = s.BytesSent };
                }
            }
            catch (NetworkInformationException) { }
            return f;
        }

        string KeyFor(string path)
        {
            string k;
            if (!keys.TryGetValue(path, out k)) keys[path] = k = Paths.KeyOf(path);
            return k;
        }

        Dictionary<string, Flow> ByKey(Dictionary<string, Flow> byPath)
        {
            var r = new Dictionary<string, Flow>();
            foreach (var p in byPath)
            {
                var k = KeyFor(p.Key);
                Flow f;
                r.TryGetValue(k, out f);
                r[k] = f + p.Value;
            }
            return r;
        }

        void Record()
        {
            try { recorder.Start(); }
            catch (InvalidOperationException e) { Program.Log(e); }
        }

        void SaveTunnel()
        {
            try { history.AddTunnel(ByKey(recorder.TakeTunnel())); }
            catch (IOException e) { Program.Log(e); }
        }

        void Tick()
        {
            ticks++;
            if (DateTime.Today != today)
            {
                if (day == today) day = DateTime.Today;
                today = DateTime.Today;
                Read();
            }
            if (settings.PausedUntil != DateTime.MinValue && !settings.Paused) Resume();
            // Updates move some programs to a new folder; follow them.
            if (admin && ticks % 60 == 0 && settings.Blocks.Count > 0) Apply();
            if (admin && ticks % 30 == 0)
            {
                SaveTunnel();
                if (!recorder.Running)
                {
                    // Another program, or a system tool, ended the recording.
                    recorder.Dispose();
                    recorder = new Recorder();
                    before = new Dictionary<string, Flow>();
                    Record();
                }
            }
            var wait = w.IsVisible ? 60 : 600;
            if ((DateTime.Now - lastRead).TotalSeconds > wait) Read();

            var net = Network();
            var d = net - netBefore;
            bool first = netBefore.Sum == 0;
            netBefore = net;
            if (first || d.Down < 0 || d.Up < 0) d = new Flow(); // an adapter came or went
            Get<Spark>("Speed").Push(d.Sum);
            if (!w.IsVisible && ticks % 5 != 0) return;
            Text("SpeedDown").Text = Say.Speed(d.Down);
            Text("SpeedUp").Text = Say.Speed(d.Up);
            if (!recorder.Running) return;
            var now = ByKey(recorder.Totals());
            foreach (var r in rows.Values)
            {
                Flow a, b;
                now.TryGetValue(r.Key, out a);
                before.TryGetValue(r.Key, out b);
                var s = (a - b).Sum / (w.IsVisible ? 1 : 5);
                r.Now = s < 100 ? "" : Say.Speed(s);
            }
            before = now;
        }

        // ---- showing

        void Render()
        {
            if (leaving) return;
            var all = history.Days(History.KeptDays);
            var week = all.Skip(all.Count - 7).ToList();
            Get<DayBars>("Week").Items = week.Select(d => new DayValue { Day = d.Key, Bytes = d.Value.Sum, Selected = d.Key == day }).ToList();
            var sum = new Flow();
            foreach (var d in all.Skip(all.Count - History.MonthDays)) if (day == null || d.Key == day) sum += d.Value;
            var parts = Say.Parts(sum.Sum);
            Text("BigNumber").Text = parts[0];
            Text("BigUnit").Text = parts[1];
            Text("BigSplit").Text = "تنزيل " + Say.Bytes(sum.Down) + "، رفع " + Say.Bytes(sum.Up);
            Text("RangeTitle").Text = day == null ? "استهلاك آخر 30 يومًا" : day == today ? "استهلاك اليوم"
                : day == today.AddDays(-1) ? "استهلاك أمس" : "استهلاك " + DayBars.Names[(int)day.Value.DayOfWeek];
            Get<Button>("MonthButton").Content = day == null ? "عرض اليوم" : "آخر 30 يومًا";
            RenderPlan(all);
            RenderBanner();
            RenderList();
        }

        void RenderPlan(List<KeyValuePair<DateTime, Flow>> days)
        {
            var p = Plan.Of(settings, days, today);
            Get<StackPanel>("PlanBody").Visibility = If(p != null);
            Get<Button>("PlanEdit").Content = p == null ? "حدّدها" : "ضبط";
            if (p == null) { Text("PlanText").Text = "حدّد حجم باقتك لتعرف نسبة ما استهلكته منها."; return; }
            Text("PlanPercent").Text = Say.Percent(p.Share);
            Get<ShareBar>("PlanBar").Value = p.Share;
            var renew = p.DaysLeft <= 1 ? "تتجدد غدًا" : "تتجدد بعد " + Say.Count(p.DaysLeft, "يوم", "يومين", "أيام", "يومًا");
            Text("PlanText").Text = (p.Used > p.Size ? "تجاوزتها بمقدار " + Say.Bytes(p.Used - p.Size)
                : "بقي " + Say.Bytes(p.Left) + " من " + Say.Bytes(p.Size)) + "، " + renew + ".";
        }

        void Alert()
        {
            var p = Plan.Of(settings, history.Days(History.KeptDays), today);
            if (p == null || p.Share < .8) return;
            int level = p.Share >= 1 ? 100 : 80;
            var mark = Store.Day(p.Start) + "-" + level + "-" + p.Size;
            if (settings.Alerted == mark) return;
            settings.Alerted = mark;
            settings.Save();
            tray.ShowBalloonTip(8000, level == 100 ? "انتهت الباقة" : "استُهلك " + Say.Percent(p.Share) + " من الباقة",
                level == 100 ? "تجاوز استهلاك هذا الجهاز حجم باقتك." : "بقي " + Say.Bytes(p.Left) + ".", System.Windows.Forms.ToolTipIcon.None);
        }

        Action bannerMain, bannerQuiet;
        bool bannerWired;

        void Banner(string title, string text, string main, Action onMain, string quiet = null, Action onQuiet = null)
        {
            Get<Border>("Banner").Visibility = If(title != null);
            if (title == null) return;
            Text("BannerTitle").Text = title;
            Text("BannerText").Text = text;
            Get<Button>("BannerMain").Content = main;
            Get<Button>("BannerQuiet").Content = quiet;
            Get<Button>("BannerQuiet").Visibility = If(quiet != null);
            bannerMain = onMain;
            bannerQuiet = onQuiet;
            if (bannerWired) return;
            bannerWired = true;
            On("BannerMain", () => bannerMain());
            On("BannerQuiet", () => bannerQuiet());
        }

        void RenderBanner()
        {
            int n = settings.Blocks.Count;
            var count = Say.Count(n, "برنامج واحد محظور", "برنامجان محظوران", "برامج محظورة", "برنامجًا محظورًا");
            if (!admin)
                Banner("وضع العرض فقط", "يحتاج الحظر وسرعة كل برنامج إلى صلاحية المسؤول.", "تشغيل كمسؤول", AskRights);
            else if (blockFailed)
                Banner("تعذر تطبيق الحظر", "لم يقبل ويندوز التغيير، وبقي الحظر كما كان قبله.", "إعادة المحاولة", Apply);
            else if (n == 0) Banner(null, null, null, null);
            else if (settings.Paused)
                Banner("الحظر متوقف مؤقتًا", "يعود عند " + settings.PausedUntil.ToString("h:mm", System.Globalization.CultureInfo.InvariantCulture)
                    + (settings.PausedUntil.Hour < 12 ? " ص" : " م") + ".", "استئناف الآن", Resume);
            else if (!settings.On)
                Banner("الحظر متوقف", "القائمة محفوظة: " + count + ".", "تشغيل الحظر", () => { settings.On = true; settings.Save(); Apply(); });
            else
                Banner(count, "يبقى الحظر حتى بعد إغلاق رقيب أو إعادة التشغيل.", "إيقاف 15 دقيقة", Pause,
                    "إيقاف الحظر", () => { settings.On = false; settings.Save(); Apply(); });
        }

        Row RowFor(string key)
        {
            Row r;
            if (rows.TryGetValue(key, out r)) return r;
            rows[key] = r = new Row(key) { Name = key == "" ? "" : key.Substring(key.LastIndexOf('\\') + 1), Blockable = key != "" };
            Look(r);
            return r;
        }

        /// Names and icons come from the disk, so they arrive a moment after the row.
        async void Look(Row r)
        {
            var key = r.Key;
            var found = await Task.Run(() =>
            {
                var name = Paths.NameOf(key);
                var files = Paths.Files(key);
                var file = files.FirstOrDefault();
                return Tuple.Create(name, file, Icons.Of(key, file));
            });
            r.Name = "\u200E" + found.Item1 + "\u200E"; // keeps brackets in Latin names the right way round
            r.File = found.Item2;
            r.HasFile = found.Item2 != null;
            r.Icon = found.Item3;
            r.Looked = true;
            if (r.Expanded) Describe(r);
            if (Get<TextBox>("Search").Text != "") RenderList();
        }

        void RenderList()
        {
            if (leaving) return;
            var usage = history.Programs(day);
            var onlyBlocked = Get<RadioButton>("ShowBlocked").IsChecked == true;
            foreach (var b in settings.Blocks) if (!usage.ContainsKey(b)) usage[b] = new Flow();
            double sum = Math.Max(1, usage.Values.Sum(f => f.Sum));
            foreach (var u in usage)
            {
                var r = RowFor(u.Key);
                r.Share = u.Value.Sum / sum;
                r.Percent = Say.Percent(r.Share);
                r.Total = Say.Bytes(u.Value.Sum);
                r.Split = "تنزيل " + Say.Bytes(u.Value.Down) + "، رفع " + Say.Bytes(u.Value.Up);
                bool blocked = settings.Blocks.Contains(u.Key);
                r.Allowed = !blocked;
                r.State = u.Key == "" ? "أساسي" : !blocked ? "مسموح" : settings.On && !settings.Paused ? "محظور" : "متوقف";
                if (r.Expanded) Describe(r);
            }
            var q = Get<TextBox>("Search").Text.Trim();
            var want = usage.Where(u => !onlyBlocked || settings.Blocks.Contains(u.Key))
                .Where(u => q == "" || rows[u.Key].Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                    || u.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(u => u.Value.Sum).ThenBy(u => u.Key, StringComparer.Ordinal)
                .Select(u => rows[u.Key]).ToList();
            // Changed in place, so the list keeps its scroll position.
            var keep = new HashSet<Row>(want);
            for (int i = shown.Count - 1; i >= 0; i--) if (!keep.Contains(shown[i])) shown.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
            {
                if (i < shown.Count && shown[i] == want[i]) continue;
                int at = shown.IndexOf(want[i]);
                if (at < 0) shown.Insert(i, want[i]); else shown.Move(at, i);
            }
            var empty = Text("Empty");
            empty.Visibility = If(want.Count == 0);
            empty.Text = q != "" ? "لا يوجد برنامج بهذا الاسم." : onlyBlocked ? "لا توجد برامج محظورة.\nأوقف مفتاح أي برنامج لتمنعه من الإنترنت."
                : reading ? "يقرأ رقيب سجل الاستهلاك من ويندوز.\nقد يستغرق ذلك نصف دقيقة في المرة الأولى."
                : readFailed ? "تعذرت قراءة سجل الاستهلاك من ويندوز.\nاضغط F5 لإعادة المحاولة." : "لا يوجد استهلاك مسجل في هذا اليوم.";
        }

        void Describe(Row r)
        {
            r.Week = Enumerable.Range(0, 7).Select(i =>
            {
                var d = today.AddDays(i - 6);
                Flow f;
                history.Programs(d).TryGetValue(r.Key, out f);
                return new DayValue { Day = d, Bytes = f.Sum, Unknown = !history.Knows(d) };
            }).ToList();
            r.Where = r.File ?? "";
            r.About = r.Key == "" ? "يجمع هذا السطر خدمات النظام، مثل التحديثات والاتصال بالشبكة، والبرامج التي لم يعد ويندوز يعرف اسمها. لا يمكن حظره لأن الإنترنت كله يتوقف معه."
                : Paths.IsVpn(r.Key) ? "ينسب ويندوز كل ما يمر عبر هذا الـVPN إليه. يعيد رقيب إلى كل برنامج ما سجّله له، والباقي هنا مرّ حين لم يكن رقيب يعمل. حظر هذا البرنامج يقطع الـVPN."
                : r.Looked && r.File == null ? "لم يعد هذا البرنامج موجودًا في مكانه، وبقي استهلاكه في السجل."
                : settings.Blocks.Contains(r.Key) ? "محظور من الإنترنت والشبكة المحلية. يبقى اتصاله داخل الجهاز (localhost) مسموحًا."
                : "إن حُظر، ينقطع عن الإنترنت والشبكة المحلية، ويبقى اتصاله داخل الجهاز (localhost) مسموحًا.";
        }

        void OnRowClick(object s, RoutedEventArgs e)
        {
            var b = e.OriginalSource as ButtonBase;
            var r = b == null ? null : b.DataContext as Row;
            if (r == null) return;
            switch (b.Tag as string)
            {
                case "open":
                    if (!r.Expanded) Describe(r);
                    r.Expanded = !r.Expanded;
                    break;
                case "folder":
                    if (r.File != null) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + r.File + "\"");
                    break;
                case "net":
                    if (e.RoutedEvent != Switch.AskedEvent) break; // the click that follows the request
                    if (!admin) AskRights(); else SetBlocked(r, r.Allowed);
                    break;
            }
        }

        // ---- blocking

        void AskRights()
        {
            if (!Program.RestartElevated()) { Toast("بقي رقيب في وضع العرض، لأن الإذن لم يُمنح."); return; }
            Shutdown();
        }

        void SetBlocked(Row r, bool block)
        {
            if (block) settings.Blocks.Add(r.Key); else settings.Blocks.Remove(r.Key);
            // Asking to block means wanting it blocked now.
            if (block) { settings.On = true; settings.PausedUntil = DateTime.MinValue; }
            settings.Save();
            Apply();
            Toast(block ? "حُظر " + r.Name + " من الإنترنت" : "عاد الإنترنت إلى " + r.Name, () => SetBlocked(r, !block));
        }

        void Pause() { settings.PausedUntil = DateTime.Now.AddMinutes(15); settings.Save(); Apply(); }
        void Resume() { settings.PausedUntil = DateTime.MinValue; settings.Save(); Apply(); }

        List<string> Wanted()
        {
            if (!settings.On || settings.Paused) return new List<string>();
            return settings.Blocks.ToList().SelectMany(Paths.Files).ToList();
        }

        async void Apply()
        {
            Render();
            await firewall.WaitAsync();
            try
            {
                var on = settings.On && !settings.Paused;
                var blocks = settings.Blocks.ToList();
                enforced = await Task.Run(() =>
                {
                    Firewall.Sync(on ? blocks.SelectMany(Paths.Files) : new string[0]);
                    return Firewall.Blocked();
                });
                blockFailed = false;
            }
            catch (InvalidOperationException e) { Program.Log(e); blockFailed = true; }
            finally { firewall.Release(); }
            Render();
        }

        void ClearBlocks()
        {
            if (!admin) { CloseDialog(); AskRights(); return; }
            var old = settings.Blocks;
            settings.Blocks = new HashSet<string>();
            settings.Save();
            CloseDialog();
            Apply();
            if (old.Count > 0) Toast("أُلغي كل الحظر", () => { settings.Blocks = old; settings.Save(); Apply(); });
        }

        // ---- dialogs and messages

        void OpenDialog(string form)
        {
            Get<StackPanel>("PlanForm").Visibility = If(form == "PlanForm");
            Get<StackPanel>("OptionsForm").Visibility = If(form == "OptionsForm");
            Get<Grid>("Dialog").Visibility = Visibility.Visible;
        }

        void CloseDialog() { Get<Grid>("Dialog").Visibility = Visibility.Collapsed; }

        void EditPlan()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Get<TextBox>("PlanSize").Text = settings.PlanBytes == 0 ? "" : (settings.PlanBytes / 1e9).ToString("0.##", inv);
            Get<TextBox>("PlanDay").Text = settings.PlanDay.ToString(inv);
            Get<Button>("PlanClear").Visibility = If(settings.PlanBytes > 0);
            Text("PlanError").Visibility = Visibility.Collapsed;
            OpenDialog("PlanForm");
            w.Dispatcher.BeginInvoke(new Action(() => Get<TextBox>("PlanSize").Focus()), DispatcherPriority.Input);
        }

        /// Reads 12.5, 12,5 and Arabic digits alike.
        public static double? Number(string s)
        {
            var c = s.Trim().Select(x => x >= '٠' && x <= '٩' ? (char)(x - '٠' + '0') : x == ',' || x == '٫' ? '.' : x).ToArray();
            double v;
            return double.TryParse(new string(c), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out v) ? v : (double?)null;
        }

        void SavePlan()
        {
            if (Get<StackPanel>("PlanForm").Visibility != Visibility.Visible || Get<Grid>("Dialog").Visibility != Visibility.Visible) return;
            var size = Number(Get<TextBox>("PlanSize").Text);
            var d = Number(Get<TextBox>("PlanDay").Text);
            string wrong = size == null || size <= 0 || size > 100000 ? "اكتب حجم الباقة رقمًا أكبر من صفر، مثل 100."
                : d == null || d < 1 || d > 31 || d != Math.Floor(d.Value) ? "اكتب يوم التجديد رقمًا من 1 إلى 31." : null;
            Text("PlanError").Text = wrong ?? "";
            Text("PlanError").Visibility = If(wrong != null);
            if (wrong != null) return;
            settings.PlanBytes = (long)(size.Value * 1e9);
            settings.PlanDay = (int)d.Value;
            settings.Save();
            CloseDialog();
            Render();
            Alert();
        }

        async void EditOptions()
        {
            var t = Get<ToggleButton>("AutoStart");
            t.IsEnabled = false;
            OpenDialog("OptionsForm");
            t.IsChecked = await Task.Run(() => Machine.StartsWithWindows);
            t.IsEnabled = admin;
        }

        async void SetAutoStart()
        {
            var t = Get<ToggleButton>("AutoStart");
            bool on = t.IsChecked != true;
            t.IsEnabled = false;
            try { await Task.Run(() => Machine.SetStartsWithWindows(on)); t.IsChecked = on; }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException || e is Win32Exception)) throw;
                Program.Log(e);
                Toast("تعذر تغيير التشغيل مع ويندوز، وبقي كما كان.");
            }
            t.IsEnabled = true;
        }

        void Toast(string text, Action onUndo = null)
        {
            undo = onUndo;
            Text("ToastText").Text = text;
            Get<Button>("ToastUndo").Visibility = If(onUndo != null);
            Get<Border>("Toast").Visibility = Visibility.Visible;
            toastTimer.Stop();
            toastTimer.Start();
        }

        void HideToast() { toastTimer.Stop(); undo = null; Get<Border>("Toast").Visibility = Visibility.Collapsed; }
    }
}
