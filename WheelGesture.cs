// WheelGesture: hold the scroll wheel, move the mouse, get a Windows gesture. MIT licence.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class WheelGesture
{
    const int Threshold = 45;      // pixels of movement before a gesture fires
    const int TurnThreshold = 60;  // pixels in a new direction, without pausing, before the next one fires
    const int RestMs = 200;        // a pause this long allows the same direction to fire again
    const int RestPixels = 8;      // hand jitter that still counts as a pause
    static readonly IntPtr Tag = new IntPtr(0x57474553); // marks our own injected clicks

    static readonly string[] Dirs = { "Up", "Down", "Left", "Right" };
    static readonly string[] Defaults = { "Task View", "Show desktop", "Next desktop", "Previous desktop" };
    const ushort WIN = 0x5B, CTRL = 0x11, ALT = 0x12, SHIFT = 0x10, TAB = 0x09;
    const ushort LEFT = 0x25, UP = 0x26, RIGHT = 0x27, DOWN = 0x28;

    static readonly string[] ActionNames = {
        "Task View", "Show desktop", "Next desktop", "Previous desktop", "Start menu",
        "Switch to last app", "Snap window left", "Snap window right", "Maximize window",
        "Minimize window", "Back", "Forward", "Close window", "Screenshot", "Do nothing" };
    static readonly ushort[][] ActionKeys = {
        new[]{WIN,TAB}, new[]{WIN,(ushort)'D'}, new[]{WIN,CTRL,RIGHT}, new[]{WIN,CTRL,LEFT}, new[]{WIN},
        new[]{ALT,TAB}, new[]{WIN,LEFT}, new[]{WIN,RIGHT}, new[]{WIN,UP},
        new[]{WIN,DOWN}, new[]{ALT,LEFT}, new[]{ALT,RIGHT}, new[]{ALT,(ushort)0x73}, new[]{WIN,SHIFT,(ushort)'S'}, new ushort[0] };

    const string SettingsKey = @"Software\WheelGesture", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static string[] map = new string[4];
    static bool paused, held, fired, mirror, haveOrigin;
    static int dx, dy, firedAt, lastDir;
    static POINT origin;               // where the cursor is frozen while the wheel is held
    struct Move { public int t, x, y; }
    static readonly Queue<Move> recent = new Queue<Move>(); // movement during the last RestMs
    static string logFile;             // --dry-run <file>: log instead of acting
    static HookProc proc;
    static IntPtr hook;
    static Control ui;

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--dry-run") { logFile = args[1]; mirror = args.Length > 2 && args[2] == "--mirror"; }
        bool first;
        using (var mutex = new Mutex(true, "WheelGesture.SingleInstance", out first))
        {
            if (!first) { MessageBox.Show("WheelGesture is already running. Look for its icon in the system tray.", "WheelGesture"); return; }
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
            using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey))
            {
                if (k != null && logFile == null) mirror = k.GetValue("Mirror") as string == "1";
                for (int i = 0; i < 4; i++)
                {
                    string v = k == null || logFile != null ? null : k.GetValue(Dirs[i]) as string;
                    map[i] = Array.IndexOf(ActionNames, v) >= 0 ? v : Defaults[i];
                }
            }
            ui = new Control(); ui.CreateControl(); var force = ui.Handle;
            proc = OnMouse;
            hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) { MessageBox.Show("Could not listen to the mouse (error " + Marshal.GetLastWin32Error() + ").", "WheelGesture"); return; }
            using (var tray = BuildTray()) { Application.Run(); tray.Visible = false; }
            UnhookWindowsHookEx(hook);
        }
    }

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
        string action = Mirrored(map[dir]);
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

    static NotifyIcon BuildTray()
    {
        var menu = new ContextMenuStrip();
        Action titles = null;
        for (int d = 0; d < 4; d++)
        {
            int dir = d;
            var parent = new ToolStripMenuItem();
            Action title = () => parent.Text = "Hold wheel + " + Dirs[dir].ToLower() + ":  " + Mirrored(map[dir]);
            title(); titles += title;
            foreach (var n in ActionNames)
            {
                string name = n;
                var item = new ToolStripMenuItem(name);
                item.Click += delegate {
                    map[dir] = Mirrored(name); title();   // stored unmirrored, so the picked action is what happens
                    using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue(Dirs[dir], map[dir]);
                };
                parent.DropDownItems.Add(item);
            }
            parent.DropDownOpening += delegate { foreach (ToolStripMenuItem i in parent.DropDownItems) i.Checked = i.Text == Mirrored(map[dir]); };
            menu.Items.Add(parent);
        }
        menu.Items.Add(new ToolStripSeparator());
        var mir = new ToolStripMenuItem("Mirror desktop switching") { Checked = mirror };
        mir.Click += delegate {
            mirror = !mirror; mir.Checked = mirror; titles();
            using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("Mirror", mirror ? "1" : "0");
        };
        menu.Items.Add(mir);

        var tray = new NotifyIcon { Icon = MakeIcon(false), Text = "WheelGesture", ContextMenuStrip = menu };
        var pause = new ToolStripMenuItem("Pause");
        EventHandler toggle = delegate {
            paused = !paused; held = false; pause.Checked = paused;
            tray.Icon = MakeIcon(paused); tray.Text = paused ? "WheelGesture (paused)" : "WheelGesture";
        };
        pause.Click += toggle; tray.DoubleClick += toggle;
        menu.Items.Add(pause);

        var auto = new ToolStripMenuItem("Start with Windows");
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) auto.Checked = k != null && k.GetValue("WheelGesture") != null;
        auto.Click += delegate {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (auto.Checked) k.DeleteValue("WheelGesture", false);
                else k.SetValue("WheelGesture", "\"" + Application.ExecutablePath + "\"");
            auto.Checked = !auto.Checked;
        };
        menu.Items.Add(auto);
        menu.Items.Add("Exit", null, delegate { Application.Exit(); });
        tray.Visible = true;
        return tray;
    }

    static Icon MakeIcon(bool off)
    {
        using (var b = new Bitmap(32, 32))
        using (var g = Graphics.FromImage(b))
        using (var body = new SolidBrush(off ? Color.Gray : Color.FromArgb(0, 120, 215)))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(body, 5, 1, 22, 30);
            g.FillRectangle(Brushes.White, 14, 6, 4, 10);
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
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
}
