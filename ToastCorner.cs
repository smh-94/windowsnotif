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
[assembly: System.Reflection.AssemblyVersion("1.0.2.0")]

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
    public static bool Glass = true; // redraw notifications on refracting glass
    public static int Opacity = 100; // notification opacity, percent
    public static int ToastFrost = 45; // how cloudy the notification glass is, percent
    public static int Frost = 55;    // how cloudy the settings window's glass is, percent
    public static int OffsetX = 0;   // pixels in from the side edge
    public static int OffsetY = 0;   // pixels in from the top or bottom edge

    public static bool AutoUpdate = true; // look for a new version at startup and once a day

    public static bool Glow = true;       // flash an orange glow when a notification arrives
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
    static volatile ToastPicture picture; // latest copy of the notification's contents
    static GlassToast[] glassToasts; // created in Main, after the DPI setup
    static GlassToast openToast; // the notification the user expanded, if any
    static int openedAt;
    static bool toastHidden; // the real notification is nearly invisible while our glass copy shows
    static int lastGlass;    // when glass was last on screen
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

            glassToasts = new GlassToast[] { new GlassToast(), new GlassToast(), new GlassToast() };
            openToast = new GlassToast();
            // Never leave the real notification hidden if the app crashes
            AppDomain.CurrentDomain.UnhandledException += delegate { RestoreToast(); };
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

            // The first UI Automation call is slow, so get it over with before a notification needs it
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { AutomationElement.RootElement.FindFirst(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition); }
                catch (Exception) { }
            });

            HandleExistingToast();
            if (Array.IndexOf(args, "/tray") < 0) ShowSettings();
            Application.Run();

            UnhookWinEvent(showHook);
            UnhookWinEvent(moveHook);
            UnhookWinEvent(uncloakHook);
            updateTimer.Stop();
            mouseTimer.Stop();
            HideGlass();
            openToast.HideCard();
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
        tray.ShowBalloonTip(5000, AppName, "This should appear at: " + Corner + ". It is long on purpose, so you can try the arrow "
            + "in the bottom right corner. Clicking the arrow opens the whole message and keeps it on screen until you close it "
            + "with the X.", ToolTipIcon.Info);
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
    public static void CheckForUpdates(bool asked)
    {
        if (updating) return;
        updating = true;
        settings.SetUpdateText("Checking...", false);
        Updater.Check(settings, delegate(Release release, string error)
        {
            updating = false;
            updateItem.Text = release == null ? "Check for updates" : "Update to " + release.Version;
            settings.SetUpdateText(updateItem.Text, release != null);

            if (!asked)
            {
                if (release != null)
                    tray.ShowBalloonTip(5000, "ToastCorner " + release.Version + " is available",
                        "Right-click the tray icon to update.", ToolTipIcon.Info);
            }
            else if (error != null)
                MessageBox.Show(MessageOwner(), "Couldn't check for updates.\n\n" + error, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (release == null)
                MessageBox.Show(MessageOwner(), "You have the latest version (" + Updater.Current + ").", AppName);
            else if (MessageBox.Show(MessageOwner(), "Install version " + release.Version + " and restart ToastCorner?\nYou have " + Updater.Current + ".",
                AppName, MessageBoxButtons.YesNo) == DialogResult.Yes)
                InstallUpdate(release);
        });
    }

    // Keeps messages in front of the settings window when it's open.
    static IWin32Window MessageOwner()
    {
        return settings.Visible ? settings : null;
    }

    static void InstallUpdate(Release release)
    {
        updating = true;
        settings.SetUpdateText("Updating...", false);
        Updater.Install(settings, release, delegate(Release installed, string error)
        {
            updating = false;
            if (error == null) Application.Exit();
            else settings.SetUpdateText(updateItem.Text, true);
            if (error != null) MessageBox.Show(MessageOwner(), "The update wasn't installed.\n\n" + error, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            picture = null;
            lastGlass = Environment.TickCount;
            SetToastHidden(Glass && GlassToast.Supported);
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
        int inset = OffsetY + (openToast.Visible ? openToast.CardHeight : 0); // stack past an expanded one
        int y = Corner.StartsWith("Top") ? area.Top + inset : area.Bottom - (win.Bottom - win.Top) - inset;
        if (x == win.Left && y == win.Top) return;

        // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    // ---- Click-through ----

    static void WatchToast()
    {
        if (openToast.Visible) openToast.UpdateOpen(ToastFrost / 100f, Opacity);

        if (!(ClickThrough || Glass) || !IsOnScreen(toast))
        {
            HideGlass();
            SetToastHidden(false);
            TrackMouse(Cursor.Position);
            if (!openToast.Visible) mouseTimer.Stop();
            return;
        }

        if (Environment.TickCount - lastScan > 100) ScanToast(toast);

        // Take clicks only while the mouse is over an X. The arrow is on our glass,
        // below the real notification, so clicks have to pass through to it.
        Point mouse = Cursor.Position;
        bool overArrow = TrackMouse(mouse);
        SetClickThrough(toast, overArrow || (ClickThrough && !IsOverCloseButton(mouse)));
        UpdateGlassToasts();
    }

    // Lets our glass take clicks only on its own buttons. True if the mouse is over one.
    static bool TrackMouse(Point mouse)
    {
        bool over = openToast.TrackMouse(mouse);
        foreach (GlassToast glass in glassToasts) over |= glass.TrackMouse(mouse);
        return over;
    }

    // Moves a notification onto its own taller glass and dismisses the original.
    public static void OpenToast(ToastPicture.Card card)
    {
        HideGlass();
        openedAt = Environment.TickCount;
        openToast.Open(card, Corner.StartsWith("Top"));
        IntPtr hwnd = toast;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try { ToastPicture.Dismiss(AutomationElement.FromHandle(hwnd), card); }
            catch (Exception) { } // it already closed by itself
        });
    }

    static void UpdateGlassToasts()
    {
        ToastPicture current = picture;
        if (!Glass || !GlassToast.Supported)
        {
            HideGlass();
            SetToastHidden(false);
            return;
        }

        int now = Environment.TickCount;
        int count = current == null ? 0 : Math.Min(current.Cards.Length, glassToasts.Length);
        for (int i = 0; i < glassToasts.Length; i++)
        {
            // The original of a just-expanded notification takes a moment to go away
            bool leaving = i < count && openToast.Visible && now - openedAt < 1500 && current.Cards[i].Key == openToast.Key;
            if (i < count && !leaving) glassToasts[i].ShowCard(current.Cards[i], ToastFrost / 100f, Opacity);
            else glassToasts[i].HideCard();
        }

        if (count > 0)
        {
            lastGlass = now;
            SetToastHidden(true);
        }
        else if (now - lastGlass > 1000) SetToastHidden(false); // no copy yet: show the real one meanwhile
    }

    static void HideGlass()
    {
        foreach (GlassToast glass in glassToasts) glass.HideCard();
    }

    static void SetToastHidden(bool hidden)
    {
        if (toastHidden == hidden) return;
        toastHidden = hidden;
        ApplyOpacity(toast);
    }

    static bool IsOnScreen(IntPtr hwnd)
    {
        int cloaked = 0;
        DwmGetWindowAttribute(hwnd, 14, out cloaked, 4); // DWMWA_CLOAKED
        return IsWindowVisible(hwnd) && cloaked == 0;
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

    // UI Automation can be slow, so read the notification off the UI thread.
    static void ScanToast(IntPtr hwnd)
    {
        if (Interlocked.Exchange(ref scanning, 1) == 1) return;
        lastScan = Environment.TickCount;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                closeButtons = FindRects(root, "DismissButton");
                if (Glass && GlassToast.Supported) picture = ToastPicture.Take(hwnd, root);
            }
            catch (Exception)
            {
                // The notification closed mid-scan; the next scan starts fresh
                closeButtons = new Rectangle[0];
                picture = null;
            }
            finally { Interlocked.Exchange(ref scanning, 0); }
        });
    }

    static Rectangle[] FindRects(AutomationElement root, string automationId)
    {
        List<Rectangle> rects = new List<Rectangle>();
        foreach (AutomationElement element in root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId)))
        {
            Rectangle bounds = ToastPicture.Bounds(element);
            if (!bounds.IsEmpty) rects.Add(bounds);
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
        if (enable) ApplyOpacity(hwnd);
    }

    static void ApplyOpacity(IntPtr hwnd)
    {
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        bool layered = (style & WS_EX_LAYERED) != 0;
        if (!layered && Opacity == 100 && !toastHidden) return;
        if (!layered) SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_LAYERED);
        // At 1 of 255 it can't be seen, but it still takes clicks on the X
        SetLayeredWindowAttributes(hwnd, 0, (byte)(toastHidden ? 1 : 255 * Opacity / 100), 2); // LWA_ALPHA
    }

    // Undo click-through and opacity when the app exits.
    static void RestoreToast()
    {
        IntPtr hwnd = FindWindow(ToastClass, ToastTitle);
        if (hwnd == IntPtr.Zero) return;
        SetClickThrough(hwnd, false);
        if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0) SetLayeredWindowAttributes(hwnd, 0, 255, 2);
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
            Glow = (key.GetValue("Glow") as string) != "0";
            Preview = (key.GetValue("Preview") as string) != "0";
            Opacity = ReadNumber(key, "ToastOpacity", 100, 30, 100);
            ToastFrost = ReadNumber(key, "ToastFrost", 45, 10, 90);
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
            key.SetValue("Glow", Glow ? "1" : "0");
            key.SetValue("Preview", Preview ? "1" : "0");
            key.SetValue("ToastOpacity", Opacity.ToString());
            key.SetValue("ToastFrost", ToastFrost.ToString());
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

// A copy of the notification window's contents, taken on a background thread.
class ToastPicture
{
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    public class Card
    {
        public Rectangle Bounds; // on screen
        public int[] Pixels;
        // Everything below is relative to the card
        public List<Rectangle> Images = new List<Rectangle>();
        public List<Text> Texts = new List<Text>(); // title and message, top to bottom
        public Rectangle Close;
        public bool HasButtons; // such as Reply, below the text

        // Identifies the notification between scans
        public string Key
        {
            get
            {
                string key = "";
                foreach (Text text in Texts) key += text.Value + "\n";
                return key;
            }
        }
    }

    public class Text
    {
        public Rectangle Area;
        public string Value; // the whole text, even if the notification cuts it short
        public bool IsTitle;
    }

    public Card[] Cards;

    // Returns null if there is nothing usable.
    public static ToastPicture Take(IntPtr hwnd, AutomationElement root)
    {
        RECT win;
        if (!GetWindowRect(hwnd, out win) || win.Right <= win.Left || win.Bottom <= win.Top) return null;
        Rectangle window = Rectangle.FromLTRB(win.Left, win.Top, win.Right, win.Bottom);

        List<Card> cards = new List<Card>();
        AutomationElementCollection found = Find(root, AutomationElement.AutomationIdProperty, "NormalToastView");
        if (found.Count == 0) found = Find(root, AutomationElement.AutomationIdProperty, "PriorityToastView");
        foreach (AutomationElement element in found)
        {
            Card card = new Card();
            card.Bounds = Rectangle.Intersect(Bounds(element), window);
            if (card.Bounds.Width < 40 || card.Bounds.Height < 30) continue;
            ReadParts(element, card);
            cards.Add(card);
        }
        if (cards.Count == 0) return null;

        using (Bitmap image = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppRgb))
        {
            using (Graphics g = Graphics.FromImage(image))
            {
                IntPtr dc = g.GetHdc();
                bool copied = PrintWindow(hwnd, dc, 2); // PW_RENDERFULLCONTENT
                g.ReleaseHdc(dc);
                if (!copied) return null;
            }
            foreach (Card card in cards)
            {
                Rectangle part = card.Bounds;
                part.Offset(-window.X, -window.Y);
                card.Pixels = new int[part.Width * part.Height];
                BitmapData data = image.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                for (int y = 0; y < part.Height; y++)
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), card.Pixels, y * part.Width, part.Width);
                image.UnlockBits(data);
                if (!IsReadable(card)) return null;
            }
        }

        ToastPicture result = new ToastPicture();
        result.Cards = cards.ToArray();
        return result;
    }

    static void ReadParts(AutomationElement element, Card card)
    {
        List<Rectangle> buttons = new List<Rectangle>();
        foreach (AutomationElement part in element.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
        {
            Rectangle area = Bounds(part);
            if (area.IsEmpty) continue;
            area.Offset(-card.Bounds.X, -card.Bounds.Y);
            ControlType type = part.Current.ControlType;
            string id = part.Current.AutomationId;

            if (type == ControlType.Image) card.Images.Add(area);
            else if (id == "DismissButton") card.Close = area;
            else if (type == ControlType.Button) buttons.Add(area);
            else if (type == ControlType.Text && id.Contains("Text"))
            {
                Text text = new Text();
                text.Area = area;
                text.Value = part.Current.Name;
                text.IsTitle = id.StartsWith("Title");
                card.Texts.Add(text);
            }
        }
        card.Texts.Sort(delegate(Text a, Text b) { return a.Area.Y.CompareTo(b.Area.Y); });
        if (card.Texts.Count == 0) return;
        int bottom = card.Texts[card.Texts.Count - 1].Area.Bottom;
        foreach (Rectangle button in buttons) if (button.Top >= bottom - 4) card.HasButtons = true;
    }

    // Presses the X of the notification that the card was copied from.
    public static void Dismiss(AutomationElement root, Card card)
    {
        foreach (AutomationElement button in Find(root, AutomationElement.AutomationIdProperty, "DismissButton"))
        {
            Rectangle area = Bounds(button);
            area.Offset(-card.Bounds.X, -card.Bounds.Y);
            if (area == card.Close) ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }
    }

    // The card must be mostly one flat color with something drawn on it.
    static bool IsReadable(Card card)
    {
        int back = Background(card.Pixels), different = 0;
        foreach (int p in card.Pixels) if (Difference(p, back) > 12) different++;
        return different > 40 && different < card.Pixels.Length * 0.7;
    }

    // The most common color.
    public static int Background(int[] pixels)
    {
        Dictionary<int, int> counts = new Dictionary<int, int>();
        int best = 0, bestCount = 0;
        foreach (int p in pixels)
        {
            int color = p & 0xFFFFFF, n;
            counts.TryGetValue(color, out n);
            counts[color] = ++n;
            if (n > bestCount) { best = color; bestCount = n; }
        }
        return best;
    }

    public static int Difference(int a, int b)
    {
        return Math.Max(Math.Abs((a >> 16 & 255) - (b >> 16 & 255)),
            Math.Max(Math.Abs((a >> 8 & 255) - (b >> 8 & 255)), Math.Abs((a & 255) - (b & 255))));
    }

    static AutomationElementCollection Find(AutomationElement root, AutomationProperty property, object value)
    {
        return root.FindAll(TreeScope.Descendants, new PropertyCondition(property, value));
    }

    public static Rectangle Bounds(AutomationElement element)
    {
        System.Windows.Rect b = element.Current.BoundingRectangle;
        return b.IsEmpty ? Rectangle.Empty : new Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
    }
}

// Draws one notification on glass. The real notification sits on top, nearly
// invisible, and still handles its own X. If the text is cut short, an arrow opens
// the whole message in a separate GlassToast that outlives the original.
class GlassToast : Form
{
    [DllImport("user32.dll")]
    static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll")]
    static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    // False if Windows can't leave our windows out of screen captures (before Windows 10 2004)
    public static bool Supported = true;

    GlassLens lens;
    Bitmap behind, content;
    ToastPicture.Card card;
    bool isOpen, isTall; // isOpen: detached from the real notification; isTall: showing the whole message
    bool growsDown;
    int raisedAt;
    int glowStart; // when the arrival glow began
    string glowKey; // the notification it was for
    int shortSince; // when an open notification was collapsed again
    Rectangle arrow; // relative to the card, empty if there is nothing more to read
    readonly float scale;
    readonly Font bodyFont, titleFont;
    bool contentIsDark;
    int margin; // room around the card for its shadow and glow
    int alpha;

    public GlassToast()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        Cursor = Cursors.Hand;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        margin = (int)(28 * scale);
        bodyFont = new Font("Segoe UI", 14 * scale, GraphicsUnit.Pixel);
        titleFont = new Font("Segoe UI", 14 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        // A layered window needs its opacity set before it can be left out of captures
        SetLayeredWindowAttributes(Handle, 0, 0, 2);
        if (!SetWindowDisplayAffinity(Handle, 0x11)) Supported = false; // WDA_EXCLUDEFROMCAPTURE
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

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public string Key { get { return card == null ? null : card.Key; } }
    public int CardHeight { get { return Height - 2 * margin; } }

    // Called about 40 times a second while the notification is up.
    public void ShowCard(ToastPicture.Card next, float frost, int opacity)
    {
        if (next.Key != glowKey)
        {
            glowKey = next.Key;
            glowStart = Environment.TickCount;
        }
        Present(next, next.Bounds, frost, opacity);
    }

    // Two flashes, the second fading out slowly.
    float GlowLevel()
    {
        if (isOpen || !Program.Glow) return 0;
        int t = Environment.TickCount - glowStart;
        if (t < 600) return Pulse(t / 600f);
        if (t < 900) return Pulse((t - 600) / 600f);
        if (t < 2400) { float left = 1 - (t - 900) / 1500f; return left * left; }
        return 0;
    }

    static float Pulse(float x)
    {
        float wave = (float)Math.Sin(Math.PI * x);
        return wave * wave;
    }

    // ---- Expanding ----

    public void Open(ToastPicture.Card source, bool down)
    {
        isOpen = isTall = true;
        growsDown = down;
        card = source;
        ResetContent();
        // It replaces glass that is already visible, so don't fade in
        alpha = 255 * Program.Opacity / 100;
        SetLayeredWindowAttributes(Handle, 0, (byte)alpha, 2);
        UpdateOpen(Program.ToastFrost / 100f, Program.Opacity);
    }

    public void UpdateOpen(float frost, int opacity)
    {
        if (!isTall && Environment.TickCount - shortSince > 5000) { HideCard(); return; }
        Rectangle area = card.Bounds;
        if (isTall)
        {
            int height = Math.Min(TallHeight(card), Screen.FromRectangle(area).WorkingArea.Height * 8 / 10);
            if (!growsDown) area.Y -= height - area.Height;
            area.Height = height;
        }
        Present(card, area, frost, opacity);
    }

    public bool TrackMouse(Point mouse)
    {
        if (!Visible || card == null) return false;
        const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20;
        mouse.Offset(-Left, -Top);
        bool over = ButtonArea(arrow).Contains(mouse) || (isOpen && ButtonArea(card.Close).Contains(mouse));
        int style = GetWindowLong(Handle, GWL_EXSTYLE);
        int wanted = over ? style & ~WS_EX_TRANSPARENT : style | WS_EX_TRANSPARENT;
        if (wanted != style) SetWindowLong(Handle, GWL_EXSTYLE, wanted);
        return over;
    }

    // From card coordinates to this window's, with a little slack
    Rectangle ButtonArea(Rectangle button)
    {
        if (button.IsEmpty) return button;
        button.Offset(margin, margin);
        return Rectangle.Inflate(button, (int)(4 * scale), (int)(4 * scale));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || card == null) return;
        if (isOpen && ButtonArea(card.Close).Contains(e.Location)) HideCard();
        else if (!ButtonArea(arrow).Contains(e.Location)) return;
        else if (!isOpen) Program.OpenToast(card);
        else
        {
            isTall = !isTall;
            shortSince = Environment.TickCount;
            ResetContent();
        }
    }

    int TallHeight(ToastPicture.Card source)
    {
        if (source.Texts.Count == 0) return source.Bounds.Height;
        float y = source.Texts[0].Area.Y;
        foreach (ToastPicture.Text text in source.Texts) y += TextHeight(text) + 2 * scale;
        return Math.Max(source.Bounds.Height, (int)(y + 40 * scale)); // room for the arrow
    }

    float TextHeight(ToastPicture.Text text)
    {
        using (Graphics g = CreateGraphics())
            return g.MeasureString(text.Value, text.IsTitle ? titleFont : bodyFont,
                new SizeF(text.Area.Width, 10000), StringFormat.GenericTypographic).Height;
    }

    Rectangle FindArrow(ToastPicture.Card source, int height)
    {
        bool cutShort = false;
        foreach (ToastPicture.Text text in source.Texts)
            if (TextHeight(text) > text.Area.Height + 9 * scale) cutShort = true;
        if (!cutShort) return Rectangle.Empty;

        int size = (int)(24 * scale), gap = (int)(8 * scale);
        int bottom = height - gap;
        if (source.HasButtons && !isTall) bottom = source.Texts[source.Texts.Count - 1].Area.Bottom; // stay above Reply
        return new Rectangle(source.Bounds.Width - gap - size, bottom - size, size, size);
    }

    // The lifted contents, with the whole message drawn in if expanded, plus the arrow.
    Bitmap BuildContent(int height, bool dark)
    {
        Bitmap lifted = LiftContent(card, dark, scale);
        Color ink = dark ? Color.White : Color.FromArgb(20, 22, 28);
        Bitmap image = new Bitmap(lifted.Width, height, PixelFormat.Format32bppArgb);
        using (lifted)
        using (Graphics g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            if (!isTall) g.DrawImageUnscaled(lifted, 0, 0);
            else
            {
                // Keep the header and the icon beside the text, then write out the text
                Rectangle first = card.Texts[0].Area;
                Rectangle header = new Rectangle(0, 0, lifted.Width, first.Y);
                Rectangle icon = new Rectangle(0, first.Y, Math.Max(1, first.X - 2), lifted.Height - first.Y);
                g.DrawImage(lifted, header, header, GraphicsUnit.Pixel);
                g.DrawImage(lifted, icon, icon, GraphicsUnit.Pixel);

                float y = first.Y;
                foreach (ToastPicture.Text text in card.Texts)
                {
                    float room = Math.Min(TextHeight(text) + 1, height - y - 36 * scale);
                    if (room < 10) break;
                    using (Brush brush = new SolidBrush(Color.FromArgb(text.IsTitle ? 255 : 205, ink)))
                    using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
                    {
                        format.Trimming = StringTrimming.EllipsisWord;
                        g.DrawString(text.Value, text.IsTitle ? titleFont : bodyFont, brush,
                            new RectangleF(text.Area.X, y, text.Area.Width, room), format);
                    }
                    y += room + 2 * scale;
                }
            }

            if (!arrow.IsEmpty)
            {
                // Clear any text under the arrow first
                g.CompositingMode = CompositingMode.SourceCopy;
                g.FillEllipse(Brushes.Transparent, RectangleF.Inflate(arrow, 4 * scale, 4 * scale));
                g.CompositingMode = CompositingMode.SourceOver;
                using (Brush fill = new SolidBrush(Color.FromArgb(dark ? 60 : 32, ink))) g.FillEllipse(fill, arrow);
                float x = arrow.X + arrow.Width / 2f, middle = arrow.Y + arrow.Height / 2f, w = 4.5f * scale;
                float tip = isTall ? -2.5f * scale : 2.5f * scale;
                using (Pen pen = new Pen(ink, 1.7f * scale))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new PointF[] { new PointF(x - w, middle - tip), new PointF(x, middle + tip), new PointF(x + w, middle - tip) });
                }
            }
        }
        return image;
    }

    void ResetContent()
    {
        if (content != null) content.Dispose();
        content = null;
    }

    // ---- Drawing ----

    void Present(ToastPicture.Card next, Rectangle bounds, float frost, int opacity)
    {
        Rectangle area = Rectangle.Inflate(bounds, margin, margin);
        if (lens == null || lens.Image.Size != area.Size)
        {
            if (behind != null) { behind.Dispose(); lens.Image.Dispose(); }
            lens = new GlassLens(area.Width, area.Height, scale, 22, 20, 44, margin);
            ResetContent();
            behind = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        }
        if (Bounds != area) Bounds = area;

        try
        {
            using (Graphics g = Graphics.FromImage(behind)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        }
        catch (System.ComponentModel.Win32Exception) { return; } // the screen is locked
        bool changed = lens.Render(behind, frost, GlowLevel());

        if (next != card || contentIsDark != lens.Dark || content == null)
        {
            card = next;
            contentIsDark = lens.Dark;
            ResetContent();
            arrow = FindArrow(card, bounds.Height);
            content = BuildContent(bounds.Height, lens.Dark);
            changed = true;
        }
        if (changed) Invalidate();

        // Fade in to the chosen opacity
        int target = 255 * opacity / 100;
        if (alpha != target)
        {
            alpha = Math.Min(target, alpha + 50);
            SetLayeredWindowAttributes(Handle, 0, (byte)alpha, 2);
        }
        if (!Visible) { Show(); raisedAt = Environment.TickCount - 1000; }
        // Stay above other always-on-top windows, which move up when they're activated
        if (Environment.TickCount - raisedAt > 300)
        {
            raisedAt = Environment.TickCount;
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE | NOMOVE | NOACTIVATE
        }
    }

    public void HideCard()
    {
        if (!Visible) return;
        Hide();
        alpha = 0;
        card = null;
        isOpen = isTall = false;
        glowKey = null;
        arrow = Rectangle.Empty;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (lens == null) return;
        e.Graphics.DrawImageUnscaled(lens.Image, 0, 0);
        if (content != null) e.Graphics.DrawImageUnscaled(content, margin, margin);
    }

    // Lifts text, icons and buttons off the card's flat background. Text is
    // recolored so it stays readable on the glass; pictures keep their colors.
    static Bitmap LiftContent(ToastPicture.Card card, bool dark, float scale)
    {
        int width = card.Bounds.Width, height = card.Bounds.Height;
        int back = ToastPicture.Background(card.Pixels);
        float backLight = Light(back), range = backLight < 128 ? 255 - backLight : backLight;
        int ink = dark ? 0xFFFFFF : 0x14161C;
        int[] result = new int[card.Pixels.Length];
        byte[] icons = FindIcons(card.Pixels, back, width);
        bool[] frame = FindFrame(card.Pixels, back, width, (int)(10 * scale));

        for (int i = 0; i < result.Length; i++)
        {
            int p = card.Pixels[i] & 0xFFFFFF;
            int difference = ToastPicture.Difference(p, back);
            if (frame[i] || (difference <= 4 && icons[i] != 2)) continue;

            bool keep = icons[i] > 0 || IsColorful(p);
            foreach (Rectangle image in card.Images)
                if (image.Contains(i % width, i / width)) keep = true;

            float strength = icons[i] == 2 ? 1 : keep ? (difference - 4) / 28f : Math.Abs(Light(p) - backLight) / range * 1.15f;
            int a = (int)(255 * Math.Min(1, strength));
            result[i] = a << 24 | (keep ? p : ink);
        }

        // Large pictures are photos: copy them whole so dark areas don't turn into holes
        foreach (Rectangle image in card.Images)
        {
            if (image.Width < 80 && image.Height < 80) continue;
            Rectangle part = Rectangle.Intersect(image, new Rectangle(0, 0, width, height));
            for (int y = part.Top; y < part.Bottom; y++)
            for (int x = part.Left; x < part.Right; x++)
                result[y * width + x] = card.Pixels[y * width + x] | unchecked((int)0xFF000000);
        }

        Bitmap image32 = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        BitmapData data = image32.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(result, 0, data.Scan0, result.Length);
        image32.UnlockBits(data);
        return image32;
    }

    // Marks the card's own outline and corners, which would show through as a second
    // border: anything drawn that touches the edge, up to `reach` pixels in.
    static bool[] FindFrame(int[] pixels, int back, int width, int reach)
    {
        int height = pixels.Length / width;
        bool[] frame = new bool[pixels.Length];
        Queue<int> open = new Queue<int>();
        for (int i = 0; i < pixels.Length; i++)
        {
            int x = i % width, y = i / width;
            if (x > 0 && y > 0 && x < width - 1 && y < height - 1) continue;
            frame[i] = true;
            open.Enqueue(i);
        }
        while (open.Count > 0)
        {
            int at = open.Dequeue();
            foreach (int next in Neighbors(at, width, pixels.Length))
            {
                int x = next % width, y = next / width;
                if (frame[next] || Math.Min(Math.Min(x, y), Math.Min(width - 1 - x, height - 1 - y)) > reach) continue;
                if (ToastPicture.Difference(pixels[next], back) <= 2) continue;
                frame[next] = true;
                open.Enqueue(next);
            }
        }
        return frame;
    }

    // Marks connected shapes that are largely colored as icons (1), so their white parts
    // aren't mistaken for text, and anything they enclose (2), so it doesn't turn into a hole.
    static byte[] FindIcons(int[] pixels, int back, int width)
    {
        byte[] icon = new byte[pixels.Length];
        bool[] seen = new bool[pixels.Length];
        List<int> shape = new List<int>();
        for (int start = 0; start < pixels.Length; start++)
        {
            if (seen[start] || ToastPicture.Difference(pixels[start], back) <= 12) continue;
            shape.Clear();
            shape.Add(start);
            seen[start] = true;
            int colored = 0, left = width, right = 0, top = pixels.Length, bottom = 0;
            for (int n = 0; n < shape.Count; n++)
            {
                int at = shape[n];
                if (IsColorful(pixels[at])) colored++;
                left = Math.Min(left, at % width);
                right = Math.Max(right, at % width);
                top = Math.Min(top, at / width);
                bottom = Math.Max(bottom, at / width);
                foreach (int next in Neighbors(at, width, pixels.Length))
                {
                    if (seen[next] || ToastPicture.Difference(pixels[next], back) <= 12) continue;
                    seen[next] = true;
                    shape.Add(next);
                }
            }
            if (colored * 4 <= shape.Count) continue;
            foreach (int at in shape) icon[at] = 1;
            FillInside(icon, width, Rectangle.FromLTRB(left, top, right + 1, bottom + 1));
        }
        return icon;
    }

    static void FillInside(byte[] icon, int width, Rectangle box)
    {
        // Whatever can't be reached from the edge of the box is inside the icon
        bool[] outside = new bool[icon.Length];
        Queue<int> open = new Queue<int>();
        for (int y = box.Top; y < box.Bottom; y++)
        for (int x = box.Left; x < box.Right; x++)
        {
            int at = y * width + x;
            bool edge = x == box.Left || y == box.Top || x == box.Right - 1 || y == box.Bottom - 1;
            if (edge && icon[at] != 1) { outside[at] = true; open.Enqueue(at); }
        }
        while (open.Count > 0)
            foreach (int next in Neighbors(open.Dequeue(), width, icon.Length))
                if (!outside[next] && icon[next] != 1 && box.Contains(next % width, next / width))
                {
                    outside[next] = true;
                    open.Enqueue(next);
                }
        for (int y = box.Top; y < box.Bottom; y++)
        for (int x = box.Left; x < box.Right; x++)
        {
            int at = y * width + x;
            if (outside[at]) continue;
            // Only the icon's rim keeps its soft edge
            bool inside = true;
            foreach (int next in Neighbors(at, width, icon.Length)) if (outside[next] || !box.Contains(next % width, next / width)) inside = false;
            if (inside || icon[at] == 0) icon[at] = 2;
        }
    }

    static IEnumerable<int> Neighbors(int at, int width, int count)
    {
        int x = at % width;
        if (x > 0) yield return at - 1;
        if (x < width - 1) yield return at + 1;
        if (at >= width) yield return at - width;
        if (at + width < count) yield return at + width;
    }

    static bool IsColorful(int p)
    {
        int r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255;
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 24;
    }

    static float Light(int p)
    {
        return 0.3f * (p >> 16 & 255) + 0.59f * (p >> 8 & 255) + 0.11f * (p & 255);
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
    readonly float[] rim, cover, shine, edge, shadow, glow;
    readonly int smallW, smallH;
    readonly float[][] small = new float[3][];
    readonly float[] scratch;
    float lastFrost = -1, lastGlow = -1;
    static readonly int[] GlowColor = { 255, 132, 20 };

    public readonly Bitmap Image;
    public bool Dark { get; private set; } // true when the background calls for white text

    // radius, band (width of the bent rim) and bend are in unscaled pixels.
    // margin is real pixels around the glass where only its shadow is drawn.
    public GlassLens(int width, int height, float scale, float radius, float band, float bend, int margin)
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
        shadow = new float[count];
        glow = new float[count];
        smallW = (width + Shrink - 1) / Shrink;
        smallH = (height + Shrink - 1) / Shrink;
        for (int c = 0; c < 3; c++) small[c] = new float[smallW * smallH];
        scratch = new float[smallW * smallH];
        Image = new Bitmap(width, height, PixelFormat.Format32bppRgb);

        // The shape never changes, so work out the bending and lighting once
        radius *= scale;
        band *= scale;
        bend *= scale;
        float halfW = width / 2f - margin, halfH = height / 2f - margin;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = y * width + x;
            float px = x + 0.5f - width / 2f, py = y + 0.5f - height / 2f;
            float qx = Math.Abs(px) - (halfW - radius), qy = Math.Abs(py) - (halfH - radius);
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
            float away = depth / (6 * scale);
            if (margin > 0 && depth < 1) shadow[i] = 0.3f * (float)Math.Exp(-away * away);
            float spread = depth / ((depth < 0 ? 12 : 9) * scale);
            if (margin > 0) glow[i] = 0.95f * (float)Math.Exp(-spread * spread);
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
    public bool Render(Bitmap behind, float frost, float glowLevel)
    {
        Rectangle all = new Rectangle(0, 0, width, height);
        BitmapData data = behind.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        behind.UnlockBits(data);

        bool same = frost == lastFrost && glowLevel == lastGlow;
        for (int i = 0; same && i < pixels.Length; i++) same = pixels[i] == previous[i];
        if (same) return false;
        Array.Copy(pixels, previous, pixels.Length);
        lastFrost = frost;
        lastGlow = glowLevel;

        float brightness = ShrinkAndBlur();
        if (brightness < 115) Dark = true;
        else if (brightness > 140) Dark = false; // the gap stops flicker near the middle
        float tint = Dark ? 18 : 250;

        for (int i = 0; i < pixels.Length; i++)
        {
            int outside = previous[i];
            float sx = sourceX[i], sy = sourceY[i], k = rim[i];
            // Colors bend by slightly different amounts, like light through real glass
            float spreadX = (i % width - sx) * 0.1f, spreadY = (i / width - sy) * 0.1f;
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
                if (clear > 0)
                {
                    int cx = (int)Clamp(sx + spreadX * (c - 1), 0, width - 1), cy = (int)Clamp(sy + spreadY * (c - 1), 0, height - 1);
                    v += (((previous[cy * width + cx] >> bits) & 255) - v) * clear;
                }
                v += (tint - v) * cloud;
                v += (255 - v) * light;
                v -= v * edge[i];
                float raw = ((outside >> bits) & 255) * (1 - shadow[i]);
                v = raw + (v - raw) * cover[i];
                v += (GlowColor[c] - v) * glow[i] * glowLevel;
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
        public bool Primary; // a blue button
        public bool ChangesToast; // worth previewing with a test notification
    }

    const int W = 400, H = 690; // layout units; multiplied by `scale` for the display's DPI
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
    Item hover, pressed, focused, updateButton;
    bool showFocus;

    [DllImport("user32.dll")]
    static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")]
    static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    public SettingsForm()
    {
        // Match the display's scaling, but always fit on the screen
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        using (Graphics g = CreateGraphics()) scale = Math.Min(g.DpiX / 96f, (area.Height - 8) / (float)H);
        Text = "ToastCorner";
        Icon = MakeIcon();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size((int)(W * scale), (int)(H * scale));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        lens = new GlassLens(ClientSize.Width, ClientSize.Height, scale, 30, 24, 34, 0);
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
        AddSlider("Notification frost", 326, 10, 90, "%", delegate { return Program.ToastFrost; }, delegate(int v) { Program.ToastFrost = v; }).ChangesToast = true;
        AddSlider("Window frost", 360, 20, 90, "%", delegate { return Program.Frost; }, delegate(int v) { Program.Frost = v; });

        AddToggle("Liquid glass notifications", 402, delegate { return Program.Glass ? 1 : 0; }, delegate(int v) { Program.Glass = v == 1; }).ChangesToast = true;
        AddToggle("Orange glow on arrival", 438, delegate { return Program.Glow ? 1 : 0; }, delegate(int v) { Program.Glow = v == 1; }).ChangesToast = true;
        AddToggle("Click through, except the X", 474, delegate { return Program.ClickThrough ? 1 : 0; }, delegate(int v) { Program.ClickThrough = v == 1; }).ChangesToast = true;
        AddToggle("Preview changes as you make them", 510, delegate { return Program.Preview ? 1 : 0; }, delegate(int v) { Program.Preview = v == 1; });
        AddToggle("Start with Windows", 546, delegate { return Program.StartsWithWindows() ? 1 : 0; }, delegate(int v) { Program.SetStartup(v == 1); });

        AddToggle("Check for updates daily", 582, delegate { return Program.AutoUpdate ? 1 : 0; }, delegate(int v) { Program.AutoUpdate = v == 1; });

        Add(Kind.Button, "Send test", 24, 628, 170, 40, null, delegate { Program.SendTest(); }).Primary = true;
        updateButton = Add(Kind.Button, "Check for updates", 206, 628, 170, 40, null, delegate { Program.CheckForUpdates(true); });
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

    // Changes the update button's label; highlight it when a new version is ready.
    public void SetUpdateText(string text, bool highlight)
    {
        updateButton.Text = text;
        updateButton.Primary = highlight;
        Invalidate();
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
        if (lens.Render(behind, Program.Frost / 100f, 0)) Invalidate();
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
            bool filled = on || item.Primary;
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
