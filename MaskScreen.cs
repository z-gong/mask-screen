// Mask Screen - reserve broken edges of a monitor so Windows treats only the
// working part as usable (maximized / snapped windows stay inside it).
// Uses AppBars (same mechanism as the taskbar): no admin rights required,
// nothing permanent is changed - quitting the app restores the full screen.
//
// Build: C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe
//        /out:MaskScreen.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll MaskScreen.cs

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Mask Screen")]
[assembly: System.Reflection.AssemblyProduct("Mask Screen")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace MaskScreen
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int left, top, right, bottom;
            public static RECT From(Rectangle r)
            {
                RECT x; x.left = r.Left; x.top = r.Top; x.right = r.Right; x.bottom = r.Bottom; return x;
            }
            public Rectangle ToRectangle() { return Rectangle.FromLTRB(left, top, right, bottom); }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uCallbackMessage;
            public int uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rc, IntPtr data);

        public const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
        public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
        public const int ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;

        [DllImport("shell32.dll")]
        public static extern UIntPtr SHAppBarMessage(int dwMessage, ref APPBARDATA pData);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string msg);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX mi);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int pid);
    }

    // ------------------------------------------------------------------ monitors
    class MonitorInfo
    {
        public string Device;
        public Rectangle Bounds;
        public Rectangle Work;
        public bool Primary;

        public override string ToString()
        {
            return Device.Replace(@"\\.\", "") + "  (" + Bounds.Width + " x " + Bounds.Height + ")" + (Primary ? "  - primary" : "");
        }

        public static List<MonitorInfo> GetAll()
        {
            List<MonitorInfo> list = new List<MonitorInfo>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr h, IntPtr hdc, ref Native.RECT rc, IntPtr d)
            {
                Native.MONITORINFOEX mi = new Native.MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (Native.GetMonitorInfo(h, ref mi))
                {
                    MonitorInfo m = new MonitorInfo();
                    m.Device = mi.szDevice;
                    m.Bounds = mi.rcMonitor.ToRectangle();
                    m.Work = mi.rcWork.ToRectangle();
                    m.Primary = (mi.dwFlags & 1) != 0;
                    list.Add(m);
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static MonitorInfo Find(string device)
        {
            List<MonitorInfo> all = GetAll();
            foreach (MonitorInfo m in all) if (m.Device == device) return m;
            foreach (MonitorInfo m in all) if (m.Primary) return m;
            return all.Count > 0 ? all[0] : null;
        }
    }

    // ------------------------------------------------------------------ settings
    class Settings
    {
        public string Monitor = "";
        public int Left = 0, Top = 0, Right = 200, Bottom = 150;
        public bool Enabled = true;

        static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MaskScreen"); }
        }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    int n; int.TryParse(v, out n);
                    switch (k)
                    {
                        case "monitor": s.Monitor = v; break;
                        case "left": s.Left = n; break;
                        case "top": s.Top = n; break;
                        case "right": s.Right = n; break;
                        case "bottom": s.Bottom = n; break;
                        case "enabled": s.Enabled = v != "0"; break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new string[] {
                    "monitor=" + Monitor, "left=" + Left, "top=" + Top,
                    "right=" + Right, "bottom=" + Bottom, "enabled=" + (Enabled ? "1" : "0") });
            }
            catch { }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "MaskScreen";

        public static bool StartWithWindows
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue(RunName) != null;
                }
                catch { return false; }
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" /startup");
                    else k.DeleteValue(RunName, false);
                }
            }
        }
    }

    // ------------------------------------------------------------------ one black AppBar
    class MaskBar : Form
    {
        static readonly int CallbackMsg = Native.RegisterWindowMessage("MaskScreen.AppBarCallback");
        static readonly int TaskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3, WM_DPICHANGED = 0x02E0;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);

        readonly int edge;
        Rectangle intended = Rectangle.Empty;
        Rectangle lastRect = Rectangle.Empty;
        string device = "";
        bool registered, fullscreenApp;

        public MaskBar(int edge)
        {
            this.edge = edge;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Text = "Mask Screen bar";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 /*WS_EX_TOOLWINDOW*/ | 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x8 /*WS_EX_TOPMOST*/;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void Configure(Rectangle rect, string monitorDevice)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                Unregister();
                if (Visible) Hide();
                intended = Rectangle.Empty;
                return;
            }
            if (monitorDevice != device) Unregister();   // moving to another monitor: re-register
            device = monitorDevice;
            intended = rect;
            Register();
            lastRect = Rectangle.Empty;                 // force SETPOS
            UpdatePosition();
        }

        Native.APPBARDATA NewData()
        {
            Native.APPBARDATA abd = new Native.APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            abd.hWnd = Handle;
            abd.uEdge = edge;
            return abd;
        }

        void Register()
        {
            if (registered) return;
            Native.APPBARDATA abd = NewData();
            abd.uCallbackMessage = CallbackMsg;
            Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
            registered = true;
        }

        public void Unregister()
        {
            if (!registered || !IsHandleCreated) { registered = false; return; }
            Native.APPBARDATA abd = NewData();
            Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
            registered = false;
        }

        static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }

        // Keep the inner edge fixed at the user's line; accept the shell's adjustment
        // of the outer edge (e.g. to sit next to the taskbar) and of the cross extent.
        Rectangle Sanitize(Native.RECT q)
        {
            Rectangle i = intended;
            int l = i.Left, t = i.Top, r = i.Right, b = i.Bottom;
            bool vOk = q.top >= i.Top && q.bottom <= i.Bottom && q.bottom > q.top;
            bool hOk = q.left >= i.Left && q.right <= i.Right && q.right > q.left;
            switch (edge)
            {
                case Native.ABE_RIGHT: r = Clamp(q.right, i.Left, i.Right); if (vOk) { t = q.top; b = q.bottom; } break;
                case Native.ABE_LEFT: l = Clamp(q.left, i.Left, i.Right); if (vOk) { t = q.top; b = q.bottom; } break;
                case Native.ABE_BOTTOM: b = Clamp(q.bottom, i.Top, i.Bottom); if (hOk) { l = q.left; r = q.right; } break;
                case Native.ABE_TOP: t = Clamp(q.top, i.Top, i.Bottom); if (hOk) { l = q.left; r = q.right; } break;
            }
            return Rectangle.FromLTRB(l, t, r, b);
        }

        void UpdatePosition()
        {
            if (!registered || IsDisposed || intended.IsEmpty) return;
            Native.APPBARDATA abd = NewData();
            abd.rc = Native.RECT.From(intended);
            Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
            Rectangle r = Sanitize(abd.rc);
            if (r.Width <= 0 || r.Height <= 0)
            {
                // The area is already reserved by something else (e.g. the taskbar).
                Unregister();
                if (Visible) Hide();
                return;
            }
            if (r == lastRect && Visible) return;   // nothing changed: avoids notification ping-pong
            abd.rc = Native.RECT.From(r);
            Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
            lastRect = r;
            Bounds = r;
            if (!Visible) Show();
            ApplyZOrder();
        }

        void ApplyZOrder()
        {
            if (!IsHandleCreated) return;
            Native.SetWindowPos(Handle, fullscreenApp ? HWND_NOTOPMOST : HWND_TOPMOST, 0, 0, 0, 0,
                0x0001 /*NOSIZE*/ | 0x0002 /*NOMOVE*/ | 0x0010 /*NOACTIVATE*/);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == CallbackMsg)
            {
                int code = m.WParam.ToInt32();
                if (code == Native.ABN_POSCHANGED)
                    BeginInvoke(new MethodInvoker(UpdatePosition));
                else if (code == Native.ABN_FULLSCREENAPP)
                {
                    fullscreenApp = m.LParam != IntPtr.Zero;
                    ApplyZOrder();
                }
                return;
            }
            if (m.Msg == TaskbarCreatedMsg)
            {
                // Explorer restarted: all AppBars were forgotten, register again.
                registered = false;
                BeginInvoke(new MethodInvoker(delegate { Configure(intended, device); }));
            }
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = new IntPtr(MA_NOACTIVATE); return; }
            if (m.Msg == WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }   // we position in physical pixels ourselves
            base.WndProc(ref m);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            Unregister();
            base.OnHandleDestroyed(e);
        }
    }

    // ------------------------------------------------------------------ settings window
    class SettingsForm : Form
    {
        readonly Controller c;
        readonly ComboBox monitorBox = new ComboBox();
        readonly NumericUpDown nRight = new NumericUpDown(), nBottom = new NumericUpDown(),
                               nLeft = new NumericUpDown(), nTop = new NumericUpDown();
        readonly CheckBox chkEnabled = new CheckBox(), chkStartup = new CheckBox();
        readonly Label info = new Label();
        readonly System.Windows.Forms.Timer infoTimer = new System.Windows.Forms.Timer();
        bool loading;
        public bool AllowClose;

        public SettingsForm(Controller controller)
        {
            c = controller;
            Text = "Mask Screen - usable screen area";
            Icon = c.AppIcon;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            StartPosition = FormStartPosition.Manual;

            int dpi;
            using (Graphics g = CreateGraphics()) dpi = (int)g.DpiX;
            int numW = 90 * dpi / 96;

            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = 2;
            t.AutoSize = true;
            t.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            t.Padding = new Padding(12 * dpi / 96);
            t.Dock = DockStyle.Fill;

            monitorBox.DropDownStyle = ComboBoxStyle.DropDownList;
            monitorBox.Width = 260 * dpi / 96;
            AddRow(t, "Monitor:", monitorBox);
            AddRow(t, "Mask from RIGHT edge (px):", Setup(nRight, numW));
            AddRow(t, "Mask from BOTTOM edge (px):", Setup(nBottom, numW));
            AddRow(t, "Mask from LEFT edge (px):", Setup(nLeft, numW));
            AddRow(t, "Mask from TOP edge (px):", Setup(nTop, numW));

            chkEnabled.Text = "Mask enabled";
            chkEnabled.AutoSize = true;
            AddWide(t, chkEnabled);
            chkStartup.Text = "Start automatically when I sign in to Windows";
            chkStartup.AutoSize = true;
            AddWide(t, chkStartup);

            info.AutoSize = true;
            info.ForeColor = Color.DarkBlue;
            info.Margin = new Padding(3, 10, 3, 3);
            AddWide(t, info);

            Label help = new Label();
            help.AutoSize = true;
            help.MaximumSize = new Size(420 * dpi / 96, 0);
            help.ForeColor = Color.DimGray;
            help.Margin = new Padding(3, 8, 3, 3);
            help.Text = "Increase the numbers until the black bars cover the whole broken area. " +
                        "Windows then maximizes and snaps windows only into the remaining area. Changes apply immediately.\n\n" +
                        "Closing this window keeps the mask running. To reopen it, run MaskScreen.exe again " +
                        "(or use the tray icon).";
            AddWide(t, help);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Dock = DockStyle.Fill;
            buttons.Margin = new Padding(0, 10, 0, 0);
            Button btnHide = new Button(); btnHide.Text = "Close window"; btnHide.AutoSize = true;
            Button btnExit = new Button(); btnExit.Text = "Quit Mask Screen"; btnExit.AutoSize = true;
            btnHide.Click += delegate { Hide(); };
            btnExit.Click += delegate { c.ExitApp(); };
            buttons.Controls.Add(btnHide);
            buttons.Controls.Add(btnExit);
            AddWide(t, buttons);

            Controls.Add(t);
            AcceptButton = btnHide;
            CancelButton = btnHide;

            EventHandler changed = delegate { OnValuesChanged(); };
            nRight.ValueChanged += changed;
            nBottom.ValueChanged += changed;
            nLeft.ValueChanged += changed;
            nTop.ValueChanged += changed;
            chkEnabled.CheckedChanged += changed;
            monitorBox.SelectedIndexChanged += changed;
            chkStartup.CheckedChanged += delegate
            {
                if (loading) return;
                try { Settings.StartWithWindows = chkStartup.Checked; }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not change the startup setting:\n" + ex.Message, "Mask Screen");
                }
            };

            infoTimer.Interval = 1000;
            infoTimer.Tick += delegate { RefreshInfo(); };
        }

        static NumericUpDown Setup(NumericUpDown n, int width)
        {
            n.Minimum = 0;
            n.Maximum = 5000;
            n.Increment = 5;
            n.Width = width;
            return n;
        }

        static void AddRow(TableLayoutPanel t, string label, Control ctl)
        {
            Label l = new Label();
            l.Text = label;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left;
            t.Controls.Add(l);
            ctl.Anchor = AnchorStyles.Left;
            t.Controls.Add(ctl);
        }

        static void AddWide(TableLayoutPanel t, Control ctl)
        {
            t.Controls.Add(ctl);
            t.SetColumnSpan(ctl, 2);
        }

        public void LoadValues()
        {
            loading = true;
            Settings s = c.S;
            monitorBox.Items.Clear();
            MonitorInfo current = MonitorInfo.Find(s.Monitor);
            foreach (MonitorInfo m in MonitorInfo.GetAll())
            {
                int idx = monitorBox.Items.Add(m);
                if (current != null && m.Device == current.Device) monitorBox.SelectedIndex = idx;
            }
            nRight.Value = Math.Min(nRight.Maximum, Math.Max(0, s.Right));
            nBottom.Value = Math.Min(nBottom.Maximum, Math.Max(0, s.Bottom));
            nLeft.Value = Math.Min(nLeft.Maximum, Math.Max(0, s.Left));
            nTop.Value = Math.Min(nTop.Maximum, Math.Max(0, s.Top));
            chkEnabled.Checked = s.Enabled;
            chkStartup.Checked = Settings.StartWithWindows;
            loading = false;
            RefreshInfo();
        }

        void OnValuesChanged()
        {
            if (loading) return;
            Settings s = c.S;
            MonitorInfo m = monitorBox.SelectedItem as MonitorInfo;
            if (m != null) s.Monitor = m.Device;
            s.Right = (int)nRight.Value;
            s.Bottom = (int)nBottom.Value;
            s.Left = (int)nLeft.Value;
            s.Top = (int)nTop.Value;
            s.Enabled = chkEnabled.Checked;
            c.ScheduleApply();
        }

        public void SetEnabledCheck(bool on)
        {
            loading = true;
            chkEnabled.Checked = on;
            loading = false;
        }

        public void RefreshInfo()
        {
            MonitorInfo m = MonitorInfo.Find(c.S.Monitor);
            if (m == null) { info.Text = "No monitor found."; return; }
            info.Text = "Screen: " + m.Bounds.Width + " x " + m.Bounds.Height + " px\n" +
                        "Usable area Windows reports now: " + m.Work.Width + " x " + m.Work.Height +
                        " px at (" + (m.Work.X - m.Bounds.X) + ", " + (m.Work.Y - m.Bounds.Y) + ")";
        }

        public void CenterInWorkArea()
        {
            MonitorInfo m = MonitorInfo.Find(c.S.Monitor);
            if (m == null) return;
            Rectangle w = m.Work;
            Location = new Point(w.X + Math.Max(0, (w.Width - Width) / 2), w.Y + Math.Max(0, (w.Height - Height) / 2));
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) infoTimer.Start(); else infoTimer.Stop();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }
    }

    // ------------------------------------------------------------------ app controller
    class Controller : ApplicationContext
    {
        public readonly Settings S;
        public readonly Icon AppIcon;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem miEnabled = new ToolStripMenuItem("Mask enabled");
        readonly MaskBar[] bars;
        readonly Control invoker = new Control();
        readonly System.Windows.Forms.Timer applyTimer = new System.Windows.Forms.Timer();
        SettingsForm form;
        bool exiting;

        public Controller(bool showSettings)
        {
            S = Settings.Load();
            AppIcon = MakeIcon();
            IntPtr h = invoker.Handle;   // create the handle on the UI thread

            // Side bars first (full height), then top/bottom bars between them.
            bars = new MaskBar[] {
                new MaskBar(Native.ABE_RIGHT), new MaskBar(Native.ABE_LEFT),
                new MaskBar(Native.ABE_BOTTOM), new MaskBar(Native.ABE_TOP) };

            applyTimer.Interval = 150;
            applyTimer.Tick += delegate { applyTimer.Stop(); Apply(); };

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Settings...", null, delegate { ShowSettings(); });
            miEnabled.Click += delegate { SetEnabled(!S.Enabled); };
            menu.Items.Add(miEnabled);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, delegate { ExitApp(); });
            tray.ContextMenuStrip = menu;
            tray.Icon = AppIcon;
            tray.Text = "Mask Screen";
            tray.DoubleClick += delegate { ShowSettings(); };
            tray.Visible = true;

            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

            Apply();
            if (showSettings) ShowSettings();
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            // Resolution / monitor changes: re-apply after things settle.
            RunOnUi(delegate { applyTimer.Stop(); applyTimer.Interval = 1000; applyTimer.Start(); });
        }

        void RunOnUi(MethodInvoker action)
        {
            try { if (!exiting) invoker.BeginInvoke(action); } catch { }
        }

        public void RequestShow() { RunOnUi(ShowSettings); }

        public void ScheduleApply()
        {
            applyTimer.Stop();
            applyTimer.Interval = 150;
            applyTimer.Start();
        }

        void SetEnabled(bool on)
        {
            S.Enabled = on;
            if (form != null && !form.IsDisposed) form.SetEnabledCheck(on);
            Apply();
        }

        void Apply()
        {
            if (exiting) return;
            MonitorInfo m = MonitorInfo.Find(S.Monitor);
            if (m == null) return;
            Rectangle b = m.Bounds;

            int L = 0, T = 0, R = 0, B = 0;
            if (S.Enabled)
            {
                // Always leave at least 200 px usable in each direction.
                R = Math.Max(0, Math.Min(S.Right, b.Width - 200));
                L = Math.Max(0, Math.Min(S.Left, b.Width - 200 - R));
                B = Math.Max(0, Math.Min(S.Bottom, b.Height - 200));
                T = Math.Max(0, Math.Min(S.Top, b.Height - 200 - B));
            }

            bars[0].Configure(Rectangle.FromLTRB(b.Right - R, b.Top, b.Right, b.Bottom), m.Device);
            bars[1].Configure(Rectangle.FromLTRB(b.Left, b.Top, b.Left + L, b.Bottom), m.Device);
            bars[2].Configure(Rectangle.FromLTRB(b.Left + L, b.Bottom - B, b.Right - R, b.Bottom), m.Device);
            bars[3].Configure(Rectangle.FromLTRB(b.Left + L, b.Top, b.Right - R, b.Top + T), m.Device);

            miEnabled.Checked = S.Enabled;
            S.Save();
            if (form != null && !form.IsDisposed && form.Visible) form.RefreshInfo();
        }

        public void ShowSettings()
        {
            if (exiting) return;
            if (form == null || form.IsDisposed) form = new SettingsForm(this);
            form.LoadValues();
            if (!form.Visible)
            {
                form.Show();
                form.CenterInWorkArea();
            }
            form.WindowState = FormWindowState.Normal;
            form.Activate();
            form.BringToFront();
        }

        public void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            applyTimer.Stop();
            foreach (MaskBar bar in bars)
            {
                bar.Unregister();
                bar.Close();
            }
            tray.Visible = false;
            tray.Dispose();
            if (form != null && !form.IsDisposed) { form.AllowClose = true; form.Close(); }
            ExitThread();
        }

        static Icon MakeIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.FillRectangle(Brushes.DimGray, 1, 3, 30, 22);          // bezel
                    g.FillRectangle(Brushes.DeepSkyBlue, 3, 5, 26, 18);      // screen
                    g.FillRectangle(Brushes.Black, 21, 5, 8, 18);            // right mask
                    g.FillRectangle(Brushes.Black, 3, 17, 26, 6);            // bottom mask
                    g.FillRectangle(Brushes.DimGray, 13, 25, 6, 3);          // stand
                    g.FillRectangle(Brushes.DimGray, 8, 28, 16, 2);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    // ------------------------------------------------------------------ entry point
    static class Program
    {
        const string MutexName = @"Local\MaskScreen.SingleInstance";
        const string ShowEventName = @"Local\MaskScreen.ShowSettings";

        [STAThread]
        static void Main(string[] args)
        {
            // Work in physical pixels on every monitor.
            try
            {
                if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware();
            }
            catch { try { Native.SetProcessDPIAware(); } catch { } }

            bool startup = false;
            foreach (string a in args)
                if (a.Equals("/startup", StringComparison.OrdinalIgnoreCase)) startup = true;

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // Already running: ask the running copy to show its settings window.
                    try
                    {
                        Native.AllowSetForegroundWindow(-1);
                        using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set();
                    }
                    catch { }
                    return;
                }

                using (EventWaitHandle ev = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);

                    Controller ctx = new Controller(!startup);
                    Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                    {
                        MessageBox.Show("Unexpected error:\n" + e.Exception.Message, "Mask Screen");
                    };

                    Thread listener = new Thread(delegate()
                    {
                        try { while (true) { ev.WaitOne(); ctx.RequestShow(); } }
                        catch { }
                    });
                    listener.IsBackground = true;
                    listener.Start();

                    Application.Run(ctx);
                }
                GC.KeepAlive(mutex);
            }
        }
    }
}
