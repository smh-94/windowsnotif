// ToastCorner: tray app that moves Windows notification pop-ups to a chosen corner
// and lets clicks pass through them, except on the X.
// Build with build.bat (uses the C# compiler that ships with Windows, so keep to C# 5).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

// Raise this for each release, then push a matching tag such as v1.0.0
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]

static class Program
{
    // Title of the notification window. It is localized: change it if Windows isn't in English.
    const string ToastTitle = "New notification";
    const string ToastClass = "Windows.UI.Core.CoreWindow";

    const string SettingsKey = @"Software\ToastCorner";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppName = "ToastCorner";

    public static readonly string[] Corners = { "Top left", "Top right", "Bottom left", "Bottom right" };

    // Current options, edited by SettingsForm
    public static string Corner = "Top right";
    public static bool ClickThrough = true;
    public static bool Glass = true; // frosted panel behind translucent notifications
    public static int Opacity = 80;  // notification opacity, percent
    public static int Frost = 55;    // how cloudy the settings window's glass is, percent
    public static int OffsetX = 0;   // pixels in from the side edge
    public static int OffsetY = 0;   // pixels in from the top or bottom edge

    public static bool AutoUpdate = true; // look for a new version at startup and once a day

    public static bool Preview = true;    // show a test notification when a setting changes

    static readonly System.Windows.Forms.Timer previewTimer = new System.Windows.Forms.Timer();
    static NotifyIcon tray;
    static ToolStripItem updateItem;
    static bool updating;
    static SettingsForm settings;

    // While a notification is on screen, this timer tracks the mouse and the glass
    static readonly System.Windows.Forms.Timer mouseTimer = new System.Windows.Forms.Timer();
    static IntPtr toast;
    static volatile Rectangle[] closeButtons = new Rectangle[0];
    static volatile Rectangle[] cards = new Rectangle[0];
    static GlassBacking[] backings; // created in Main, after the DPI setup
    static int scanning; // 1 while a background scan of the notification is running
    static int lastScan;

    static WinEventProc hookProc; // held in a field so the GC doesn't collect the callback

    [STAThread]
    static void Main(string[] args)
    {
        bool isFirst;
        using (EventWaitHandle showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "ToastCorner_Show"))
        using (Mutex single = new Mutex(false, "ToastCorner_SingleInstance"))
        {
            // After an update, give the old version time to close
            bool updated = Array.IndexOf(args, "/updated") >= 0;
            try { isFirst = single.WaitOne(updated ? 15000 : 0); }
            catch (AbandonedMutexException) { isFirst = true; }

            // Already running: ask that copy to open its window instead
            if (!isFirst) { showSignal.Set(); return; }

            // Per-monitor DPI awareness, so coordinates are real pixels on every display.
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Updater.CleanUp();
            LoadSettings();
            mouseTimer.Interval = 25;
            mouseTimer.Tick += delegate { WatchToast(); };

            backings = new GlassBacking[] { new GlassBacking(), new GlassBacking(), new GlassBacking() };
            settings = new SettingsForm();
            IntPtr created = settings.Handle; // create the handle now so BeginInvoke works while hidden
            ThreadPool.RegisterWaitForSingleObject(showSignal, delegate
            {
                settings.BeginInvoke((MethodInvoker)ShowSettings);
            }, null, -1, false);

            previewTimer.Interval = 500;
            previewTimer.Tick += delegate
            {
                previewTimer.Stop();
                IntPtr current = FindWindow(ToastClass, ToastTitle);
                if (current == IntPtr.Zero || !IsOnScreen(current)) SendTest();
            };

            // Create the tray icon
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Settings", null, delegate { ShowSettings(); });
            menu.Items.Add("Send test notification", null, delegate { SendTest(); });
            updateItem = menu.Items.Add("Check for updates", null, delegate { CheckForUpdates(true); });
            menu.Items.Add("Exit", null, delegate { Application.Exit(); });
            tray = new NotifyIcon();
            tray.Icon = settings.Icon;
            tray.Text = AppName;
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowSettings(); };
            tray.Visible = true;

            // React when any window is shown, moved or uncloaked
            hookProc = OnWinEvent;
            IntPtr showHook = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, hookProc, 0, 0, 0);
            IntPtr moveHook = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, hookProc, 0, 0, 0);
            IntPtr uncloakHook = SetWinEventHook(0x8018, 0x8018, IntPtr.Zero, hookProc, 0, 0, 0);

            // First automatic check shortly after startup, then daily
            System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();
            updateTimer.Interval = 15000;
            updateTimer.Tick += delegate
            {
                updateTimer.Interval = 24 * 60 * 60 * 1000;
                if (AutoUpdate) CheckForUpdates(false);
            };
            updateTimer.Start();

            HandleExistingToast();
            if (Array.IndexOf(args, "/tray") < 0) ShowSettings();
            Application.Run();

            UnhookWinEvent(showHook);
            UnhookWinEvent(moveHook);
            UnhookWinEvent(uncloakHook);
            updateTimer.Stop();
            mouseTimer.Stop();
            HideBackings();
            RestoreToast();
            tray.Dispose();
        }
    }

    static void ShowSettings()
    {
        settings.PrepareBackdrop();
        settings.Show();
        settings.WindowState = FormWindowState.Normal;
        settings.Activate();
    }

    public static void SendTest()
    {
        tray.ShowBalloonTip(5000, AppName, "This should appear at: " + Corner, ToolTipIcon.Info);
    }

    // Shows a test notification once the user stops adjusting. If one is already
    // on screen, ApplySettings has updated it, so no new one is sent.
    public static void ShowPreview()
    {
        if (!Preview) return;
        previewTimer.Stop();
        previewTimer.Start();
    }

    // Automatic checks only announce a new version; installing always asks first.
    static void CheckForUpdates(bool asked)
    {
        if (updating) return;
        updating = true;
        Updater.Check(settings, delegate(Release release, string error)
        {
            updating = false;
            if (release != null) updateItem.Text = "Update to " + release.Version;

            if (!asked)
            {
                if (release != null)
                    tray.ShowBalloonTip(5000, "ToastCorner " + release.Version + " is available",
                        "Right-click the tray icon to update.", ToolTipIcon.Info);
            }
            else if (error != null)
                MessageBox.Show("Couldn't check for updates.\n\n" + error, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (release == null)
                MessageBox.Show("You have the latest version (" + Updater.Current + ").", AppName);
            else if (MessageBox.Show("Install version " + release.Version + " and restart ToastCorner?\nYou have " + Updater.Current + ".",
                AppName, MessageBoxButtons.YesNo) == DialogResult.Yes)
                InstallUpdate(release);
        });
    }

    static void InstallUpdate(Release release)
    {
        updating = true;
        Updater.Install(settings, release, delegate(Release installed, string error)
        {
            updating = false;
            if (error == null) Application.Exit();
            else MessageBox.Show("The update wasn't installed.\n\n" + error, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
    }

    // Saves the options and applies them to any notification on screen.
    public static void ApplySettings()
    {
        SaveSettings();
        IntPtr hwnd = FindWindow(ToastClass, ToastTitle);
        if (hwnd == IntPtr.Zero) return;
        if (!ClickThrough) SetClickThrough(hwnd, false);
        HandleToast(hwnd);
    }

    // ---- Moving the notification ----

    static void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd != IntPtr.Zero && idObject == 0 && IsToast(hwnd)) HandleToast(hwnd);
    }

    static bool IsToast(IntPtr hwnd)
    {
        StringBuilder text = new StringBuilder(256);
        GetClassName(hwnd, text, text.Capacity);
        if (text.ToString() != ToastClass) return false;

        text.Length = 0;
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString() == ToastTitle;
    }

    static void HandleExistingToast()
    {
        IntPtr hwnd = FindWindow(ToastClass, ToastTitle);
        if (hwnd != IntPtr.Zero) HandleToast(hwnd);
    }

    static void HandleToast(IntPtr hwnd)
    {
        MoveToast(hwnd);
        ApplyOpacity(hwnd);
        toast = hwnd;
        if ((ClickThrough || Glass) && !mouseTimer.Enabled)
        {
            closeButtons = new Rectangle[0];
            cards = new Rectangle[0];
            lastScan = Environment.TickCount - 1000;
            mouseTimer.Start();
            WatchToast();
        }
    }

    static void MoveToast(IntPtr hwnd)
    {
        RECT win;
        MONITORINFO monitor = new MONITORINFO();
        monitor.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
        if (!GetWindowRect(hwnd, out win)) return;
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor)) return;

        // The work area excludes the taskbar
        RECT area = monitor.rcWork;
        int x = Corner.EndsWith("left") ? area.Left + OffsetX : area.Right - (win.Right - win.Left) - OffsetX;
        int y = Corner.StartsWith("Top") ? area.Top + OffsetY : area.Bottom - (win.Bottom - win.Top) - OffsetY;
        if (x == win.Left && y == win.Top) return;

        // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    // ---- Click-through ----

    static void WatchToast()
    {
        if (!(ClickThrough || Glass) || !IsOnScreen(toast))
        {
            mouseTimer.Stop();
            HideBackings();
            return;
        }

        if (Environment.TickCount - lastScan > 100) ScanToast(toast);

        // Take clicks only while the mouse is over an X
        if (ClickThrough) SetClickThrough(toast, !IsOverCloseButton(Cursor.Position));

        Rectangle[] current = Glass && Opacity < 100 ? cards : new Rectangle[0];
        for (int i = 0; i < backings.Length; i++)
        {
            if (i < current.Length) backings[i].ShowAt(current[i]);
            else if (backings[i].Visible) backings[i].Hide();
        }
    }

    static bool IsOnScreen(IntPtr hwnd)
    {
        int cloaked = 0;
        DwmGetWindowAttribute(hwnd, 14, out cloaked, 4); // DWMWA_CLOAKED
        return IsWindowVisible(hwnd) && cloaked == 0;
    }

    static void HideBackings()
    {
        foreach (GlassBacking backing in backings)
            if (backing.Visible) backing.Hide();
    }

    static bool IsOverCloseButton(Point mouse)
    {
        Rectangle[] buttons = closeButtons;
        foreach (Rectangle button in buttons)
            if (button.Contains(mouse)) return true;
        if (buttons.Length > 0) return false;

        // X not found: treat the top right of the notification as the X
        RECT win;
        if (!GetWindowRect(toast, out win)) return false;
        int size = 64 * (int)GetDpiForWindow(toast) / 96;
        return new Rectangle(win.Right - size, win.Top, size, size).Contains(mouse);
    }

    // UI Automation can be slow, so find the cards and X buttons off the UI thread.
    static void ScanToast(IntPtr hwnd)
    {
        if (Interlocked.Exchange(ref scanning, 1) == 1) return;
        lastScan = Environment.TickCount;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                closeButtons = FindRects(hwnd, "DismissButton");
                Rectangle[] found = FindRects(hwnd, "NormalToastView");
                cards = found.Length > 0 ? found : FindRects(hwnd, "PriorityToastView");
            }
            catch (Exception)
            {
                // The notification closed mid-scan; the next scan starts fresh
                closeButtons = new Rectangle[0];
                cards = new Rectangle[0];
            }
            finally { Interlocked.Exchange(ref scanning, 0); }
        });
    }

    static Rectangle[] FindRects(IntPtr hwnd, string automationId)
    {
        List<Rectangle> rects = new List<Rectangle>();
        foreach (AutomationElement element in AutomationElement.FromHandle(hwnd).FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId)))
        {
            System.Windows.Rect b = element.Current.BoundingRectangle;
            if (!b.IsEmpty) rects.Add(new Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height));
        }
        return rects.ToArray();
    }

    const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;

    static void SetClickThrough(IntPtr hwnd, bool enable)
    {
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        int wanted = enable ? style | WS_EX_LAYERED | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        if (wanted == style) return;

        SetWindowLong(hwnd, GWL_EXSTYLE, wanted);
        if (enable) SetAlpha(hwnd, Opacity);
    }

    static void ApplyOpacity(IntPtr hwnd)
    {
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        bool layered = (style & WS_EX_LAYERED) != 0;
        if (!layered && Opacity == 100) return;
        if (!layered) SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_LAYERED);
        SetAlpha(hwnd, Opacity);
    }

    static void SetAlpha(IntPtr hwnd, int percent)
    {
        SetLayeredWindowAttributes(hwnd, 0, (byte)(255 * percent / 100), 2); // LWA_ALPHA
    }

    // Undo click-through and opacity when the app exits.
    static void RestoreToast()
    {
        IntPtr hwnd = FindWindow(ToastClass, ToastTitle);
        if (hwnd == IntPtr.Zero) return;
        SetClickThrough(hwnd, false);
        if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0) SetAlpha(hwnd, 100);
    }

    // ---- Settings (current user only) ----

    static void LoadSettings()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey))
        {
            if (key == null) return;
            string saved = key.GetValue("Corner") as string;
            if (Array.IndexOf(Corners, saved) >= 0) Corner = saved;
            ClickThrough = (key.GetValue("ClickThrough") as string) != "0";
            AutoUpdate = (key.GetValue("AutoUpdate") as string) != "0";
            Preview = (key.GetValue("Preview") as string) != "0";
            Opacity = ReadNumber(key, "Opacity", 80, 30, 100);
            Frost = ReadNumber(key, "Frost", 55, 20, 90);
            Glass = (key.GetValue("Glass") as string) != "0";
            OffsetX = ReadNumber(key, "OffsetX", 0, 0, 300);
            OffsetY = ReadNumber(key, "OffsetY", 0, 0, 300);
        }
    }

    static int ReadNumber(RegistryKey key, string name, int fallback, int min, int max)
    {
        int value;
        if (!int.TryParse(key.GetValue(name) as string, out value)) return fallback;
        return Math.Max(min, Math.Min(max, value));
    }

    static void SaveSettings()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
        {
            key.SetValue("Corner", Corner);
            key.SetValue("ClickThrough", ClickThrough ? "1" : "0");
            key.SetValue("AutoUpdate", AutoUpdate ? "1" : "0");
            key.SetValue("Preview", Preview ? "1" : "0");
            key.SetValue("Opacity", Opacity.ToString());
            key.SetValue("Frost", Frost.ToString());
            key.SetValue("Glass", Glass ? "1" : "0");
            key.SetValue("OffsetX", OffsetX.ToString());
            key.SetValue("OffsetY", OffsetY.ToString());
        }
    }

    public static bool StartsWithWindows()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && key.GetValue(AppName) != null;
    }

    public static void SetStartup(bool enable)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enable) key.SetValue(AppName, "\"" + Application.ExecutablePath + "\" /tray");
            else key.DeleteValue(AppName, false);
        }
    }

    // ---- Win32 ----

    delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")]
    static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}

// A blurred, click-through panel that sits under a translucent notification.
class GlassBacking : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy { public int State, Flags, Tint, Animation; }

    [StructLayout(LayoutKind.Sequential)]
    struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }

    [DllImport("user32.dll")]
    static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);
    [DllImport("user32.dll")]
    static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public GlassBacking()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black; // black shows as clear once the blur is on
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            // LAYERED | NOACTIVATE | TOOLWINDOW | TRANSPARENT | TOPMOST
            p.ExStyle |= 0x80000 | 0x8000000 | 0x80 | 0x20 | 0x8;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetLayeredWindowAttributes(Handle, 0, 255, 2);

        int round = 2; // DWMWCP_ROUND, ignored on Windows 10
        DwmSetWindowAttribute(Handle, 33, ref round, 4);

        AccentPolicy accent = new AccentPolicy();
        accent.State = 4; // acrylic blur
        accent.Tint = 0x30FFFFFF; // AABBGGRR
        int size = Marshal.SizeOf(typeof(AccentPolicy));
        IntPtr memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, memory, false);
            CompositionData data = new CompositionData();
            data.Attribute = 19; // WCA_ACCENT_POLICY
            data.Data = memory;
            data.Size = size;
            SetWindowCompositionAttribute(Handle, ref data);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    public void ShowAt(Rectangle bounds)
    {
        if (Bounds != bounds) Bounds = bounds;
        if (!Visible) Show();
    }
}

// Turns a picture of what is behind the window into rounded glass:
// blurred and tinted in the middle, bent and brightly lit around the rim.
class GlassLens
{
    const int Shrink = 4; // the blur works on a quarter-size copy

    readonly int width, height;
    readonly int[] pixels, previous;
    readonly float[] sourceX, sourceY; // where each pixel looks through the glass
    readonly float[] rim, cover, shine, edge;
    readonly int smallW, smallH;
    readonly float[][] small = new float[3][];
    readonly float[] scratch;
    float lastFrost = -1;

    public readonly Bitmap Image;
    public bool Dark { get; private set; } // true when the background calls for white text

    public GlassLens(int width, int height, float scale)
    {
        this.width = width;
        this.height = height;
        int count = width * height;
        pixels = new int[count];
        previous = new int[count];
        sourceX = new float[count];
        sourceY = new float[count];
        rim = new float[count];
        cover = new float[count];
        shine = new float[count];
        edge = new float[count];
        smallW = (width + Shrink - 1) / Shrink;
        smallH = (height + Shrink - 1) / Shrink;
        for (int c = 0; c < 3; c++) small[c] = new float[smallW * smallH];
        scratch = new float[smallW * smallH];
        Image = new Bitmap(width, height, PixelFormat.Format32bppRgb);

        // The shape never changes, so work out the bending and lighting once
        float radius = 30 * scale, band = 24 * scale, bend = 34 * scale;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = y * width + x;
            float px = x + 0.5f - width / 2f, py = y + 0.5f - height / 2f;
            float qx = Math.Abs(px) - (width / 2f - radius), qy = Math.Abs(py) - (height / 2f - radius);
            float ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
            float corner = (float)Math.Sqrt(ox * ox + oy * oy);
            float depth = radius - corner - Math.Min(Math.Max(qx, qy), 0); // distance in from the edge

            // Direction pointing out of the glass
            float nx = 0, ny = 0;
            if (corner > 0) { nx = ox / corner; ny = oy / corner; }
            else if (qx > qy) nx = 1;
            else ny = 1;
            if (px < 0) nx = -nx;
            if (py < 0) ny = -ny;

            float k = Clamp(1 - depth / band, 0, 1);
            float shift = k * k * k * bend;
            sourceX[i] = Clamp(x - nx * shift, 0, width - 1);
            sourceY[i] = Clamp(y - ny * shift, 0, height - 1);
            rim[i] = k;
            cover[i] = Clamp(depth + 0.5f, 0, 1);

            // Light from the top left, with a fainter glint opposite
            float facing = -(nx * 0.55f + ny * 0.83f);
            float glint = facing > 0 ? facing : -facing * 0.6f;
            float line = Clamp(1 - Math.Abs(depth - scale) / (1.3f * scale), 0, 1);
            edge[i] = 0.22f * Clamp(1 - depth / (1.2f * scale), 0, 1); // thin dark outline
            shine[i] = line * (0.25f + 0.6f * glint) + k * k * 0.10f * glint;
        }
    }

    // Returns false when nothing changed since the last call.
    public bool Render(Bitmap behind, float frost)
    {
        Rectangle all = new Rectangle(0, 0, width, height);
        BitmapData data = behind.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        behind.UnlockBits(data);

        bool same = frost == lastFrost;
        for (int i = 0; same && i < pixels.Length; i++) same = pixels[i] == previous[i];
        if (same) return false;
        Array.Copy(pixels, previous, pixels.Length);
        lastFrost = frost;

        float brightness = ShrinkAndBlur();
        if (brightness < 115) Dark = true;
        else if (brightness > 140) Dark = false; // the gap stops flicker near the middle
        float tint = Dark ? 18 : 250;

        for (int i = 0; i < pixels.Length; i++)
        {
            int outside = previous[i];
            float sx = sourceX[i], sy = sourceY[i], k = rim[i];
            int sharp = previous[(int)sy * width + (int)sx];
            float clear = k * 0.75f, cloud = frost * (1 - k * 0.5f), light = Math.Min(shine[i], 1);

            // Position in the small blurred copy
            float bx = Clamp((sx + 0.5f) / Shrink - 0.5f, 0, smallW - 1.001f);
            float by = Clamp((sy + 0.5f) / Shrink - 0.5f, 0, smallH - 1.001f);
            int x0 = (int)bx, y0 = (int)by, at = y0 * smallW + x0;
            float fx = bx - x0, fy = by - y0;

            int result = 0;
            for (int c = 0; c < 3; c++)
            {
                int bits = 16 - 8 * c;
                float[] s = small[c];
                float top = s[at] + (s[at + 1] - s[at]) * fx;
                float bottom = s[at + smallW] + (s[at + smallW + 1] - s[at + smallW]) * fx;
                float v = top + (bottom - top) * fy;
                v += (((sharp >> bits) & 255) - v) * clear;
                v += (tint - v) * cloud;
                v += (255 - v) * light;
                v -= v * edge[i];
                float raw = (outside >> bits) & 255;
                v = raw + (v - raw) * cover[i];
                result |= (int)v << bits;
            }
            pixels[i] = result;
        }

        data = Image.LockBits(all, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        Image.UnlockBits(data);
        return true;
    }

    float ShrinkAndBlur()
    {
        float brightness = 0;
        for (int c = 0; c < 3; c++)
        {
            int bits = 16 - 8 * c;
            float[] s = small[c];
            for (int y = 0; y < smallH; y++)
            for (int x = 0; x < smallW; x++)
            {
                int endX = Math.Min(width, (x + 1) * Shrink), endY = Math.Min(height, (y + 1) * Shrink);
                int sum = 0, n = 0;
                for (int yy = y * Shrink; yy < endY; yy++)
                for (int xx = x * Shrink; xx < endX; xx++) { sum += (previous[yy * width + xx] >> bits) & 255; n++; }
                s[y * smallW + x] = (float)sum / n;
            }
            for (int pass = 0; pass < 2; pass++)
            {
                Blur(s, scratch, smallW, smallH, 1, smallW);
                Blur(scratch, s, smallH, smallW, smallW, 1);
            }
            float total = 0;
            foreach (float v in s) total += v;
            brightness += total / s.Length * (c == 0 ? 0.3f : c == 1 ? 0.59f : 0.11f);
        }
        return brightness;
    }

    // Box blur along lines of `length` samples spaced `step` apart.
    static void Blur(float[] from, float[] to, int length, int lines, int step, int lineStep)
    {
        const int Reach = 3;
        for (int line = 0; line < lines; line++)
        for (int i = 0; i < length; i++)
        {
            float sum = 0;
            for (int d = -Reach; d <= Reach; d++)
                sum += from[line * lineStep + Math.Max(0, Math.Min(length - 1, i + d)) * step];
            to[line * lineStep + i * step] = sum / (2 * Reach + 1);
        }
    }

    static float Clamp(float v, float min, float max) { return v < min ? min : v > max ? max : v; }
}

// The settings window. Changes apply immediately; closing it leaves the app in the tray.
class SettingsForm : Form
{
    enum Kind { Close, Corner, Slider, Toggle, Button }

    class Item
    {
        public Kind Kind;
        public string Text, Unit;
        public RectangleF Area;
        public int Min, Max;
        public Func<int> Get; // for Toggle and Corner, 1 means on
        public Action<int> Set;
        public bool ChangesToast; // worth previewing with a test notification
    }

    const int W = 400, H = 620; // layout units; multiplied by `scale` for the display's DPI
    const float TrackLeft = 196, TrackRight = 318;
    static readonly Color Accent = Color.FromArgb(0, 122, 255);

    readonly List<Item> items = new List<Item>();
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer();
    readonly Font font = new Font("Segoe UI", 13, GraphicsUnit.Pixel);
    readonly Font bold = new Font("Segoe UI Semibold", 13, GraphicsUnit.Pixel);
    readonly Font title = new Font("Segoe UI Semibold", 18, GraphicsUnit.Pixel);
    readonly float scale;
    readonly GlassLens lens;
    readonly Bitmap behind;
    Bitmap still; // screenshot used when Windows can't leave this window out of live captures
    readonly bool live;
    Item hover, pressed, focused;
    bool showFocus;

    [DllImport("user32.dll")]
    static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")]
    static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    public SettingsForm()
    {
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        Text = "ToastCorner";
        Icon = MakeIcon();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size((int)(W * scale), (int)(H * scale));
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        lens = new GlassLens(ClientSize.Width, ClientSize.Height, scale);
        behind = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppRgb);
        try { live = SetWindowDisplayAffinity(Handle, 0x11); } // WDA_EXCLUDEFROMCAPTURE
        catch (EntryPointNotFoundException) { }

        refresh.Interval = 50;
        refresh.Tick += delegate { UpdateGlass(); };

        AddItems();
    }

    void AddItems()
    {
        Add(Kind.Close, "Close", 352, 18, 28, 28, null, delegate { Hide(); });

        for (int i = 0; i < Program.Corners.Length; i++)
        {
            string name = Program.Corners[i];
            Add(Kind.Corner, name, i % 2 == 0 ? 34 : 254, i < 2 ? 70 : 156, 112, 42,
                delegate { return Program.Corner == name ? 1 : 0; }, delegate { Program.Corner = name; }).ChangesToast = true;
        }

        AddSlider("Side distance", 224, 0, 300, " px", delegate { return Program.OffsetX; }, delegate(int v) { Program.OffsetX = v; }).ChangesToast = true;
        AddSlider("Top/bottom distance", 258, 0, 300, " px", delegate { return Program.OffsetY; }, delegate(int v) { Program.OffsetY = v; }).ChangesToast = true;
        AddSlider("Notification opacity", 292, 30, 100, "%", delegate { return Program.Opacity; }, delegate(int v) { Program.Opacity = v; }).ChangesToast = true;
        AddSlider("Window frost", 326, 20, 90, "%", delegate { return Program.Frost; }, delegate(int v) { Program.Frost = v; });

        AddToggle("Glass behind notifications", 368, delegate { return Program.Glass ? 1 : 0; }, delegate(int v) { Program.Glass = v == 1; }).ChangesToast = true;
        AddToggle("Click through, except the X", 404, delegate { return Program.ClickThrough ? 1 : 0; }, delegate(int v) { Program.ClickThrough = v == 1; }).ChangesToast = true;
        AddToggle("Preview changes as you make them", 440, delegate { return Program.Preview ? 1 : 0; }, delegate(int v) { Program.Preview = v == 1; });
        AddToggle("Start with Windows", 476, delegate { return Program.StartsWithWindows() ? 1 : 0; }, delegate(int v) { Program.SetStartup(v == 1); });

        AddToggle("Check for updates daily", 512, delegate { return Program.AutoUpdate ? 1 : 0; }, delegate(int v) { Program.AutoUpdate = v == 1; });

        Add(Kind.Button, "Send test notification", 24, 558, 352, 40, null, delegate { Program.SendTest(); });
    }

    Item Add(Kind kind, string text, float x, float y, float w, float h, Func<int> get, Action<int> set)
    {
        Item item = new Item();
        item.Kind = kind;
        item.Text = text;
        item.Area = new RectangleF(x, y, w, h);
        item.Get = get;
        item.Set = set;
        items.Add(item);
        return item;
    }

    Item AddSlider(string text, float y, int min, int max, string unit, Func<int> get, Action<int> set)
    {
        Item item = Add(Kind.Slider, text, 24, y, 352, 30, get, set);
        item.Min = min;
        item.Max = max;
        item.Unit = unit;
        return item;
    }

    Item AddToggle(string text, float y, Func<int> get, Action<int> set)
    {
        return Add(Kind.Toggle, text, 24, y, 352, 32, get, set);
    }

    // ---- Glass ----

    // Call just before showing the window.
    public void PrepareBackdrop()
    {
        if (!live && !Visible)
        {
            Rectangle desktop = SystemInformation.VirtualScreen;
            if (still != null) still.Dispose();
            still = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(still)) g.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size);
        }
        UpdateGlass();
    }

    void UpdateGlass()
    {
        try
        {
            using (Graphics g = Graphics.FromImage(behind))
            {
                if (live) g.CopyFromScreen(Location, Point.Empty, behind.Size);
                else if (still != null)
                {
                    Rectangle desktop = SystemInformation.VirtualScreen;
                    g.DrawImageUnscaled(still, desktop.X - Left, desktop.Y - Top);
                }
            }
        }
        catch (System.ComponentModel.Win32Exception) { return; } // the screen is locked: keep the last picture
        if (lens.Render(behind, Program.Frost / 100f)) Invalidate();
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        if (Visible && lens != null) { UpdateGlass(); Update(); }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        refresh.Enabled = Visible && live;
    }

    // ---- Drawing ----

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.DrawImageUnscaled(lens.Image, 0, 0);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        Color ink = lens.Dark ? Color.White : Color.FromArgb(20, 22, 28);

        DrawText(g, "ToastCorner", title, ink, new RectangleF(24, 16, 300, 32), StringAlignment.Near);

        DrawText(g, "v" + Updater.Current + " beta", font, Color.FromArgb(170, ink), new RectangleF(140, 18, 140, 32), StringAlignment.Near);

        // The little screen behind the corner buttons
        DrawGlass(g, new RectangleF(24, 60, 352, 148), 20, Shade(26));

        foreach (Item item in items) DrawItem(g, item, ink);
    }

    void DrawItem(Graphics g, Item item, Color ink)
    {
        RectangleF a = item.Area;
        bool on = item.Get != null && item.Kind != Kind.Slider && item.Get() == 1;
        int lift = item == pressed ? 90 : item == hover ? 70 : 45;

        if (item.Kind == Kind.Close)
        {
            DrawGlass(g, a, 14, Shade(lift));
            using (Pen pen = new Pen(ink, 1.6f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, a.X + 10, a.Y + 10, a.Right - 10, a.Bottom - 10);
                g.DrawLine(pen, a.Right - 10, a.Y + 10, a.X + 10, a.Bottom - 10);
            }
        }
        else if (item.Kind == Kind.Corner || item.Kind == Kind.Button)
        {
            bool filled = on || item.Kind == Kind.Button;
            Color fill = filled ? Color.FromArgb(item == hover ? 255 : 230, Accent) : Shade(lift);
            DrawGlass(g, a, item.Kind == Kind.Button ? 20 : 14, fill);
            DrawText(g, item.Text, filled ? bold : font, filled ? Color.White : ink, a, StringAlignment.Center);
        }
        else if (item.Kind == Kind.Toggle)
        {
            DrawText(g, item.Text, font, ink, a, StringAlignment.Near);
            RectangleF track = new RectangleF(a.Right - 46, a.Y + 3, 46, 26);
            DrawGlass(g, track, 13, on ? Color.FromArgb(235, Accent) : Shade(70));
            using (Brush white = new SolidBrush(Color.White))
                g.FillEllipse(white, on ? track.Right - 23 : track.X + 3, track.Y + 3, 20, 20);
        }
        else
        {
            int value = item.Get();
            float y = a.Y + a.Height / 2;
            float x = TrackLeft + (TrackRight - TrackLeft) * (value - item.Min) / (item.Max - item.Min);
            DrawText(g, item.Text, font, ink, a, StringAlignment.Near);
            DrawText(g, value + item.Unit, font, ink, a, StringAlignment.Far);
            FillRound(g, new RectangleF(TrackLeft, y - 3, TrackRight - TrackLeft, 6), 3, Shade(80));
            if (x - TrackLeft > 6) FillRound(g, new RectangleF(TrackLeft, y - 3, x - TrackLeft, 6), 3, Accent);
            RectangleF knob = new RectangleF(x - 13, y - 9, 26, 18);
            FillRound(g, new RectangleF(knob.X, knob.Y + 1.5f, knob.Width, knob.Height), 9, Color.FromArgb(50, 0, 0, 0));
            FillRound(g, knob, 9, Color.FromArgb(item == pressed ? 200 : 250, 255, 255, 255));
        }

        if (showFocus && item == focused)
            using (Pen pen = new Pen(ink, 2))
            using (GraphicsPath path = Round(RectangleF.Inflate(a, 3, 3), 14)) g.DrawPath(pen, path);
    }

    // A translucent fill that stands out on the current glass
    Color Shade(int alpha)
    {
        return lens.Dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha * 6 / 10, 30, 45, 70);
    }

    static void DrawGlass(Graphics g, RectangleF area, float radius, Color fill)
    {
        FillRound(g, area, radius, fill);
        // Bright on top, fading, then a faint glint along the bottom
        using (LinearGradientBrush light = new LinearGradientBrush(
            RectangleF.Inflate(area, 1, 1), Color.White, Color.White, LinearGradientMode.Vertical))
        {
            ColorBlend blend = new ColorBlend();
            blend.Positions = new float[] { 0, 0.5f, 1 };
            blend.Colors = new Color[] { Color.FromArgb(190, 255, 255, 255), Color.FromArgb(30, 255, 255, 255), Color.FromArgb(100, 255, 255, 255) };
            light.InterpolationColors = blend;
            using (Pen pen = new Pen(light, 1.2f))
            using (GraphicsPath path = Round(RectangleF.Inflate(area, -0.6f, -0.6f), radius - 0.6f)) g.DrawPath(pen, path);
        }
    }

    static void FillRound(Graphics g, RectangleF area, float radius, Color color)
    {
        using (Brush brush = new SolidBrush(color))
        using (GraphicsPath path = Round(area, radius)) g.FillPath(brush, path);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        GraphicsPath path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    static void DrawText(Graphics g, string text, Font font, Color color, RectangleF area, StringAlignment align)
    {
        using (Brush brush = new SolidBrush(color))
        using (StringFormat format = new StringFormat(StringFormatFlags.NoWrap))
        {
            format.Alignment = align;
            format.LineAlignment = StringAlignment.Center;
            g.DrawString(text, font, brush, area, format);
        }
    }

    // ---- Mouse and keyboard ----

    Item ItemAt(Point p)
    {
        foreach (Item item in items)
            if (item.Area.Contains(p.X / scale, p.Y / scale)) return item;
        return null;
    }

    void Change(Item item, int value)
    {
        if (item.Kind == Kind.Slider)
        {
            value = Math.Max(item.Min, Math.Min(item.Max, value));
            if (value == item.Get()) return;
        }
        item.Set(value);
        if (item.Kind != Kind.Close && item.Kind != Kind.Button) Program.ApplySettings();
        if (item.ChangesToast) Program.ShowPreview();
        if (Visible) { UpdateGlass(); Invalidate(); }
    }

    void Activate(Item item)
    {
        if (item.Kind != Kind.Slider) Change(item, item.Kind == Kind.Toggle ? 1 - item.Get() : 1);
    }

    void DragSlider(Item item, int mouseX)
    {
        float t = (mouseX / scale - TrackLeft) / (TrackRight - TrackLeft);
        Change(item, (int)Math.Round(item.Min + t * (item.Max - item.Min)));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        showFocus = false;
        pressed = focused = ItemAt(e.Location);
        if (pressed == null)
        {
            // Drag the window by any empty spot
            ReleaseCapture();
            SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }
        else if (pressed.Kind == Kind.Slider && e.X / scale > TrackLeft - 13) DragSlider(pressed, e.X);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (pressed != null && pressed.Kind == Kind.Slider) { DragSlider(pressed, e.X); return; }
        Item now = ItemAt(e.Location);
        if (now != hover) { hover = now; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Item item = pressed;
        pressed = null;
        if (item != null && item == ItemAt(e.Location)) Activate(item);
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        int step = key == Keys.Right || key == Keys.Up ? 1 : key == Keys.Left || key == Keys.Down ? -1 : 0;
        if (key == Keys.Escape) Hide();
        else if (key == Keys.Tab || key == (Keys.Tab | Keys.Shift))
        {
            int at = items.IndexOf(focused);
            int next = key == Keys.Tab ? at + 1 : Math.Max(at, 0) - 1 + items.Count;
            focused = items[next % items.Count];
            showFocus = true;
        }
        else if ((key == Keys.Space || key == Keys.Enter) && focused != null) Activate(focused);
        else if (step != 0 && focused != null && focused.Kind == Kind.Slider) Change(focused, focused.Get() + step);
        else return base.ProcessCmdKey(ref msg, key);
        Invalidate();
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing hides the window; Exit in the tray menu really quits
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    // A screen with a notification in its top right corner
    static Icon MakeIcon()
    {
        using (Bitmap image = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(image))
            using (Brush blue = new SolidBrush(Accent))
            {
                g.FillRectangle(blue, 1, 4, 30, 24);
                g.FillRectangle(Brushes.White, 15, 8, 12, 8);
            }
            return Icon.FromHandle(image.GetHicon());
        }
    }
}
