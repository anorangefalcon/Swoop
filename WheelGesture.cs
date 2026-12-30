// WheelGesture: hold the scroll wheel, move the mouse, get a Windows gesture. MIT licence.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")] // modern per-monitor scaling

static class WheelGesture
{
    public const string AppName = "WheelGesture";
    const int Threshold = 45;      // pixels of movement before a gesture fires
    const int TurnThreshold = 60;  // pixels in a new direction, without pausing, before the next one fires
    const int RestMs = 200;        // a pause this long allows the same direction to fire again
    const int RestPixels = 8;      // hand jitter that still counts as a pause
    static readonly IntPtr Tag = new IntPtr(0x57474553); // marks our own injected clicks

    public static readonly string[] Dirs = { "Up", "Down", "Left", "Right" };
    static readonly string[] Defaults = { "Task View", "Show desktop", "Next desktop", "Previous desktop" };
    const ushort WIN = 0x5B, CTRL = 0x11, ALT = 0x12, SHIFT = 0x10, TAB = 0x09;
    const ushort LEFT = 0x25, UP = 0x26, RIGHT = 0x27, DOWN = 0x28;

    public static readonly string[] ActionNames = {
        "Task View", "Show desktop", "Next desktop", "Previous desktop", "Start menu",
        "Switch to last app", "Snap window left", "Snap window right", "Maximize window",
        "Minimize window", "Back", "Forward", "Close window", "Screenshot", "Do nothing" };
    static readonly ushort[][] ActionKeys = {
        new[]{WIN,TAB}, new[]{WIN,(ushort)'D'}, new[]{WIN,CTRL,RIGHT}, new[]{WIN,CTRL,LEFT}, new[]{WIN},
        new[]{ALT,TAB}, new[]{WIN,LEFT}, new[]{WIN,RIGHT}, new[]{WIN,UP},
        new[]{WIN,DOWN}, new[]{ALT,LEFT}, new[]{ALT,RIGHT}, new[]{ALT,(ushort)0x73}, new[]{WIN,SHIFT,(ushort)'S'}, new ushort[0] };

    const string SettingsKey = @"Software\" + AppName, RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static string[] map = new string[4];
    static volatile bool paused, mirror;
    static bool held, fired, haveOrigin;
    static int dx, dy, firedAt, lastDir;
    static POINT origin;               // where the cursor is frozen while the wheel is held
    struct Move { public int t, x, y; }
    static readonly Queue<Move> recent = new Queue<Move>(); // movement during the last RestMs
    static string logFile;             // --dry-run <file>: log instead of acting
    static HookProc proc;
    static IntPtr hook;
    static Control ui;                 // lives on the hook thread
    static Dispatcher main;
    static NotifyIcon tray;
    public static volatile Action<int> Preview; // set while the flyout is open: show the gesture instead of doing it

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--dry-run") { logFile = args[1]; mirror = args.Length > 2 && args[2] == "--mirror"; }
        bool first;
        using (var open = new EventWaitHandle(false, EventResetMode.AutoReset, AppName + ".Open", out first))
        {
            if (!first) { open.Set(); return; }   // already running: show its flyout instead
            Load();
            main = Dispatcher.CurrentDispatcher;
            // The hook gets its own thread so drawing the UI can never make the mouse lag.
            var thread = new Thread(RunHook) { IsBackground = true, Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            tray = new NotifyIcon { Visible = true };
            UpdateTray();
            tray.MouseUp += delegate { Flyout.Toggle(); };
            ThreadPool.RegisterWaitForSingleObject(open, delegate { main.BeginInvoke((Action)OpenFlyout); }, null, -1, false);
            Dispatcher.Run();
            tray.Visible = false;
        }
    }

    static void OpenFlyout() { Flyout.Toggle(); }
    public static void Quit() { main.BeginInvokeShutdown(DispatcherPriority.Normal); }

    static void RunHook()
    {
        ui = new Control(); ui.CreateControl(); var force = ui.Handle;
        proc = OnMouse;
        hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero)
        {
            MessageBox.Show("Could not listen to the mouse (error " + Marshal.GetLastWin32Error() + ").", AppName);
            Quit(); return;
        }
        Application.Run();
    }

    // ---- Settings ----

    static void Load()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey))
        {
            if (k != null && logFile == null) mirror = k.GetValue("Mirror") as string == "1";
            for (int i = 0; i < 4; i++)
            {
                string v = k == null || logFile != null ? null : k.GetValue(Dirs[i]) as string;
                map[i] = Array.IndexOf(ActionNames, v) >= 0 ? v : Defaults[i];
            }
        }
    }

    static void Save(string name, string value)
    {
        if (logFile != null) return;
        using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue(name, value);
    }

    // Actions are stored unmirrored; these two always deal in what really happens.
    public static string GetAction(int dir) { return Mirrored(map[dir]); }
    public static void SetAction(int dir, string action) { map[dir] = Mirrored(action); Save(Dirs[dir], map[dir]); }

    public static bool Mirror { get { return mirror; } set { mirror = value; Save("Mirror", value ? "1" : "0"); } }
    public static bool Paused { get { return paused; } set { paused = value; UpdateTray(); } }
    public static bool Autostart
    {
        get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(AppName) != null; }
        set
        {
            if (logFile != null) return;
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (value) k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(AppName, false);
        }
    }

    // ---- Mouse ----

    static IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
            if (m.extra != Tag)
            {
                int msg = wParam.ToInt32();
                if (msg == 0x207 && !paused) 
                {
                    held = true; fired = haveOrigin = false; lastDir = -1; dx = dy = 0; recent.Clear();
                    return new IntPtr(1);
                }
                // Another button pressed: hand the mouse back.
                if (held && (msg == 0x201 || msg == 0x204 || msg == 0x20B)) held = false;
                if (msg == 0x208 && held)
                {
                    held = false;
                    if (!fired) ui.BeginInvoke((Action)MiddleClick);
                    return new IntPtr(1);
                }
                if (msg == 0x200 && held && Track(m)) return new IntPtr(1);
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    // Follows the hand while the wheel is held. Returns false if the wheel is no longer really held.
    static bool Track(MSLLHOOKSTRUCT m)
    {
        POINT c; GetCursorPos(out c);
        if (!haveOrigin) { origin = c; haveOrigin = true; }
        else if (Math.Abs(c.x - origin.x) > 2 || Math.Abs(c.y - origin.y) > 2)
        {
            // The frozen cursor moved, so input bypassed us (UAC prompt, lock screen, admin window)
            // and the wheel release was probably missed too. Let go instead of trapping the cursor.
            held = false; return false;
        }

        int now = unchecked((int)m.time);
        while (recent.Count > 0 && unchecked(now - recent.Peek().t) > RestMs) recent.Dequeue();
        int path = 0;
        foreach (var r in recent) path += Math.Abs(r.x) + Math.Abs(r.y);
        if (lastDir >= 0 && path < RestPixels) { lastDir = -1; dx = dy = 0; }  // paused: ready for any direction

        var step = new Move { t = now, x = m.pt.x - c.x, y = m.pt.y - c.y };
        recent.Enqueue(step);
        if (lastDir < 0)
        {
            dx += step.x; dy += step.y;
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) >= Threshold) Fire(Direction(dx, dy), now);
        }
        else if (unchecked(now - firedAt) >= RestMs)
        {
            // Still moving after a gesture: only a clear change of direction counts, so one long swipe fires once.
            int wx = 0, wy = 0;
            foreach (var r in recent) { wx += r.x; wy += r.y; }
            int big = Math.Max(Math.Abs(wx), Math.Abs(wy)), small = Math.Min(Math.Abs(wx), Math.Abs(wy));
            int dir = Direction(wx, wy);
            if (dir != lastDir && big >= TurnThreshold && big * 2 >= small * 3) Fire(dir, now);
        }
        return true;
    }

    static int Direction(int x, int y) { return Math.Abs(x) > Math.Abs(y) ? (x < 0 ? 2 : 3) : (y < 0 ? 0 : 1); }

    static void Fire(int dir, int now)
    {
        fired = true; lastDir = dir; firedAt = now;
        ui.BeginInvoke((Action)(() => Perform(dir)));
    }

    // Swaps next/previous desktop when mirroring is on; every other action is unchanged.
    static string Mirrored(string action)
    {
        if (!mirror) return action;
        return action == "Next desktop" ? "Previous desktop" : action == "Previous desktop" ? "Next desktop" : action;
    }

    static void Perform(int dir)
    {
        string action = GetAction(dir);
        var preview = Preview;
        if (preview != null) { preview(dir); return; }
        if (logFile != null) { File.AppendAllText(logFile, Dirs[dir] + " -> " + action + "\n"); return; }
        var keys = ActionKeys[Array.IndexOf(ActionNames, action)];
        var list = new List<INPUT>();
        foreach (var k in keys) list.Add(Key(k, false));
        for (int i = keys.Length - 1; i >= 0; i--) list.Add(Key(keys[i], true));
        Send(list);
    }

    static void MiddleClick()
    {
        if (logFile != null) { File.AppendAllText(logFile, "click\n"); return; }
        var d = new INPUT(); d.mflags = 0x20; d.mextra = Tag;
        var u = new INPUT(); u.mflags = 0x40; u.mextra = Tag;
        Send(new List<INPUT> { d, u });
    }

    static INPUT Key(ushort vk, bool up)
    {
        var i = new INPUT(); i.type = 1; i.vk = vk;
        bool ext = vk == WIN || (vk >= LEFT && vk <= DOWN);
        i.kflags = (uint)((ext ? 1 : 0) | (up ? 2 : 0));
        return i;
    }

    static void Send(List<INPUT> l)
    {
        if (l.Count > 0) SendInput((uint)l.Count, l.ToArray(), Marshal.SizeOf(typeof(INPUT)));
    }

    static void UpdateTray()
    {
        tray.Text = paused ? AppName + " (off)" : AppName;
        var old = tray.Icon;
        tray.Icon = MakeIcon(paused);
        if (old != null) { DestroyIcon(old.Handle); old.Dispose(); }
    }

    // A thin mouse outline that matches the Windows 11 tray icons.
    static Icon MakeIcon(bool off)
    {
        object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        var ink = Color.FromArgb(off ? 110 : 255, v is int && (int)v == 1 ? Color.Black : Color.White);
        using (var b = new Bitmap(32, 32))
        using (var g = Graphics.FromImage(b))
        using (var pen = new Pen(ink, 2.6f))
        using (var wheel = new Pen(ink, 4f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        using (var body = new System.Drawing.Drawing2D.GraphicsPath())
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            body.AddArc(6.5f, 2, 19, 19, 180, 180); body.AddArc(6.5f, 11, 19, 19, 0, 180); body.CloseFigure();
            g.DrawPath(pen, body);
            g.DrawLine(wheel, 16, 9, 16, 14);
            return Icon.FromHandle(b.GetHicon());
        }
    }

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT   // x64 layout
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(20)] public uint mflags; [FieldOffset(32)] public IntPtr mextra;
        [FieldOffset(8)] public ushort vk; [FieldOffset(12)] public uint kflags;
    }
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int c, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
}
