// The Windows 11 style settings flyout. Only loaded when it is first opened.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

class Flyout : Window
{
    static readonly string[] Icons = {
        "\uE7C4", "\uE7F4", "\uE76C", "\uE76B", "\uE71D", "\uE8AB", "\uE90C", "\uE90D", "\uE922",
        "\uE921", "\uE72B", "\uE72A", "\uE8BB", "\uE7A8", "\uF140" };

    static Flyout current;
    static int closedAt = Environment.TickCount - 1000;

    readonly FrameworkElement root;
    readonly Button[] tiles = new Button[4];
    readonly System.Drawing.Rectangle workArea;
    bool closing, loading = true;
    int picking;

    public static void Toggle()
    {
        if (current != null) { current.Activate(); return; }
        // Clicking the tray icon already closed the flyout by taking focus, so don't reopen it.
        if (unchecked(Environment.TickCount - closedAt) < 300) return;
        current = new Flyout();
        current.Show();
        current.Activate();
    }

    Flyout()
    {
        workArea = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        Title = WheelGesture.AppName;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;

        using (var s = typeof(Flyout).Assembly.GetManifestResourceStream("Flyout.xaml")) root = (FrameworkElement)XamlReader.Load(s);
        Content = root;

        Get<TextBlock>("AppTitle").Text = WheelGesture.AppName;
        for (int i = 0; i < 4; i++)
        {
            int dir = i;
            tiles[i] = Get<Button>(WheelGesture.Dirs[i]);
            tiles[i].Click += delegate { OpenPicker(dir); };
        }
        Bind("Enabled", !WheelGesture.Paused, v => WheelGesture.Paused = !v);
        Bind("Mirror", WheelGesture.Mirror, v => WheelGesture.Mirror = v);
        Bind("Autostart", WheelGesture.Autostart, v => WheelGesture.Autostart = v);
        AutomationProperties.SetName(Get<CheckBox>("Enabled"), "Gestures");
        Get<Button>("Back").Click += delegate { ClosePicker(); };
        Get<Button>("Exit").Click += delegate { WheelGesture.Quit(); };
        Refresh();
        loading = false;

        SourceInitialized += delegate { Glass(); };
        SizeChanged += delegate { Place(); };
        ContentRendered += delegate { Place(); Dwm(13, 0); SlideUp(); };
        Deactivated += delegate { if (!closing) Close(); };
        Closing += delegate { closing = true; WheelGesture.Preview = null; };
        Closed += delegate { current = null; closedAt = Environment.TickCount; };
        PreviewKeyDown += (s, e) => {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (Get<StackPanel>("Picker").IsVisible) ClosePicker(); else Close();
        };
        // While the flyout is open, gestures light up their tile instead of acting.
        WheelGesture.Preview = dir => Dispatcher.BeginInvoke((Action)(() => { if (!closing) Light(dir); }));
    }

    T Get<T>(string name) where T : class { return (T)root.FindName(name); }

    void Bind(string name, bool value, Action<bool> set)
    {
        var box = Get<CheckBox>(name);
        box.IsChecked = value;
        RoutedEventHandler changed = delegate { if (!loading) { set(box.IsChecked == true); Refresh(); } };
        box.Checked += changed; box.Unchecked += changed;
    }

    void Refresh()
    {
        for (int i = 0; i < 4; i++)
        {
            string action = WheelGesture.GetAction(i);
            var panel = new StackPanel();
            panel.Children.Add(MakeIcon(action, 20));
            panel.Children.Add(new TextBlock { Text = action, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            tiles[i].Content = panel;
            tiles[i].Padding = new Thickness(6, 0, 6, 0);
            AutomationProperties.SetName(tiles[i], "Move " + WheelGesture.Dirs[i].ToLower() + ": " + action);
        }
        bool paused = WheelGesture.Paused;
        Get<Grid>("Compass").Opacity = paused ? 0.4 : 1;
        Get<TextBlock>("Hint").Text = paused ? "Gestures are off. The wheel works as usual." : "Hold the wheel and move to try a gesture";
    }

    TextBlock MakeIcon(string action, double size)
    {
        return new TextBlock {
            Style = (Style)root.FindResource("Icon"), FontSize = size, HorizontalAlignment = HorizontalAlignment.Center,
            Text = Icons[Array.IndexOf(WheelGesture.ActionNames, action)] };
    }

    void OpenPicker(int dir)
    {
        picking = dir;
        Get<TextBlock>("PickerTitle").Text = "Hold wheel and move " + WheelGesture.Dirs[dir].ToLower();
        var list = Get<System.Windows.Controls.Primitives.UniformGrid>("Actions");
        list.Children.Clear();
        Button selected = null;
        foreach (var n in WheelGesture.ActionNames)
        {
            string name = n;
            bool on = name == WheelGesture.GetAction(dir);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = MakeIcon(name, 16); icon.Width = 20;
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = name, FontSize = 13, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = row, Height = 38, Margin = new Thickness(1), Padding = new Thickness(8, 0, 4, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left, Style = (Style)root.FindResource(on ? "Filled" : "Subtle") };
            if (on)
            {
                selected = b;
                b.SetResourceReference(Control.BorderBrushProperty, "Accent");
                icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            }
            AutomationProperties.SetName(b, on ? name + ", selected" : name);
            b.Click += delegate { WheelGesture.SetAction(picking, name); Refresh(); ClosePicker(); };
            list.Children.Add(b);
        }
        Swap("Main", "Picker");
        if (selected != null) selected.Focus();
    }

    void ClosePicker() { Swap("Picker", "Main"); tiles[picking].Focus(); }

    void Swap(string from, string to)
    {
        Get<StackPanel>(from).Visibility = Visibility.Hidden;
        var page = Get<StackPanel>(to);
        page.Visibility = Visibility.Visible;
        page.UpdateLayout();
        // A fade, not a slide: the keyboard focus ring doesn't follow moving content.
        if (SystemParameters.ClientAreaAnimation) page.BeginAnimation(OpacityProperty, Ease(0, 1, 150));
    }

    void SlideUp()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var t = new TranslateTransform(); root.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.YProperty, Ease(12, 0, 180));
    }

    static DoubleAnimation Ease(double from, double to, int ms)
    {
        return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
    }

    void Light(int dir)
    {
        if (!Get<StackPanel>("Main").IsVisible) return;
        var accent = ((SolidColorBrush)Resources["Accent"]).Color;
        var rest = ((SolidColorBrush)Resources["Fill"]).Color;
        var brush = new SolidColorBrush(rest);
        tiles[dir].Background = brush;
        var glow = new ColorAnimationUsingKeyFrames();
        glow.KeyFrames.Add(new DiscreteColorKeyFrame(Color.FromArgb(150, accent.R, accent.G, accent.B), TimeSpan.Zero));
        glow.KeyFrames.Add(new LinearColorKeyFrame(Color.FromArgb(150, accent.R, accent.G, accent.B), TimeSpan.FromMilliseconds(350)));
        glow.KeyFrames.Add(new LinearColorKeyFrame(rest, TimeSpan.FromMilliseconds(800)));
        brush.BeginAnimation(SolidColorBrush.ColorProperty, glow);
        if (!SystemParameters.ClientAreaAnimation) return;
        var shift = Get<TranslateTransform>("MouseShift");
        shift.BeginAnimation(dir < 2 ? TranslateTransform.YProperty : TranslateTransform.XProperty, Ease(dir % 2 == 0 ? -10 : 10, 0, 350));
    }

    // ---- Look: system theme, accent colour and acrylic ----

    void Glass()
    {
        Dwm(13, 1); // stay invisible until placed and drawn
        const string personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        bool light = Convert.ToInt32(Registry.GetValue(personalize, "SystemUsesLightTheme", 0) ?? 0) == 1;
        bool transparency = Convert.ToInt32(Registry.GetValue(personalize, "EnableTransparency", 1) ?? 1) == 1;

        ((HwndSource)PresentationSource.FromVisual(this)).CompositionTarget.BackgroundColor = Colors.Transparent;
        var all = new MARGINS { l = -1, r = -1, t = -1, b = -1 };
        DwmExtendFrameIntoClientArea(Handle, ref all);
        Dwm(20, light ? 0 : 1);                                   // dark mode
        Dwm(33, 2);                                               // rounded corners
        bool glass = Dwm(38, 3) == 0 && transparency && !SystemParameters.HighContrast; // acrylic, Windows 11 22H2+

        if (SystemParameters.HighContrast)
        {
            Set("Backdrop", SystemColors.WindowColor); Set("Text", SystemColors.WindowTextColor); Set("SecondaryText", SystemColors.WindowTextColor);
            Set("Fill", SystemColors.WindowColor); Set("FillHover", SystemColors.WindowColor); Set("FillPressed", SystemColors.WindowColor);
            Set("Stroke", SystemColors.WindowTextColor); Set("StrongStroke", SystemColors.WindowTextColor);
            Set("Accent", SystemColors.HighlightColor); Set("OnAccent", SystemColors.HighlightTextColor);
            return;
        }
        Set("Backdrop", glass ? Hex(light ? "#30F3F3F3" : "#38202020") : Hex(light ? "#F3F3F3" : "#202020"));
        Set("Text", Hex(light ? "#E4000000" : "#FFFFFF")); Set("SecondaryText", Hex(light ? "#9E000000" : "#C5FFFFFF"));
        Set("Fill", Hex(light ? "#B3FFFFFF" : "#0FFFFFFF")); Set("FillHover", Hex(light ? "#80F9F9F9" : "#1CFFFFFF")); Set("FillPressed", Hex(light ? "#4DF9F9F9" : "#08FFFFFF"));
        Set("Stroke", Hex(light ? "#14000000" : "#18FFFFFF")); Set("StrongStroke", Hex(light ? "#72000000" : "#8BFFFFFF"));
        Set("Accent", AccentColor(light)); Set("OnAccent", light ? Colors.White : Colors.Black);
    }

    void Set(string key, Color c) { Resources[key] = new SolidColorBrush(c); }
    static Color Hex(string s) { return (Color)ColorConverter.ConvertFromString(s); }

    // Windows uses a lighter shade of the accent on dark surfaces and a darker one on light surfaces.
    static Color AccentColor(bool light)
    {
        var p = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
        if (p == null || p.Length < 32) return Hex(light ? "#005FB8" : "#60CDFF");
        int i = light ? 16 : 4;
        return Color.FromRgb(p[i], p[i + 1], p[i + 2]);
    }

    IntPtr Handle { get { return new WindowInteropHelper(this).Handle; } }

    void Place()
    {
        if (Handle == IntPtr.Zero) return;
        const uint keepSizeAndOrder = 0x1 | 0x4 | 0x10;
        RECT r;
        SetWindowPos(Handle, IntPtr.Zero, workArea.Right - 420, workArea.Bottom - 520, 0, 0, keepSizeAndOrder); // onto the right screen first, for its DPI
        GetWindowRect(Handle, out r);
        int gap = (int)(12 * GetDpiForWindow(Handle) / 96.0);
        SetWindowPos(Handle, IntPtr.Zero, workArea.Right - (r.r - r.l) - gap, workArea.Bottom - (r.b - r.t) - gap, 0, 0, keepSizeAndOrder);
    }

    int Dwm(int attribute, int value) { return DwmSetWindowAttribute(Handle, attribute, ref value, 4); }

    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int l, r, t, b; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int l, t, r, b; }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
}
