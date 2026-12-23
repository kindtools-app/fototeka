using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Fototeka;

/// <summary>Small dark window in the bottom-right corner: "the last phone backup is N days old" (Reminder.cs).</summary>
public sealed class ReminderWindow : Window
{
    // Kindtools palette (Quick Pair, Volume Leveler)
    static readonly Brush Bg = Hex("#242424"), Line = Hex("#3c3c3c"), Text = Hex("#ffffff"), Muted = Hex("#c5c5c5"),
        Accent = Hex("#60cdff"), AccentHover = Hex("#7ad6ff"), Btn = Hex("#2e2e2e"), BtnHover = Hex("#3a3a3a");
    static readonly CultureInfo Pl = CultureInfo.GetCultureInfo("pl-PL");

    readonly string _dataDir;
    readonly StackPanel _body = new();

    public ReminderWindow(string dataDir, IReadOnlyList<Reminder.Due> due, int days)
    {
        _dataDir = dataDir;
        Title = "Fototeka – " + T("przypomnienie o kopii zdjęć");
        Icon = AppIcon.Get();
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = true;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var close = Link("✕", Muted, Close);
        close.FontSize = 14;
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new TextBlock { Text = "📱  " + T("Czas na kopię zdjęć"), Foreground = Text, FontSize = 16, FontWeight = FontWeights.SemiBold });
        _body.Children.Add(head);

        foreach (var d in due)
            _body.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Foreground = Text,
                Margin = new Thickness(0, 0, 0, 4),
                Inlines =
                {
                    new System.Windows.Documents.Run(d.Name) { FontWeight = FontWeights.SemiBold },
                    new System.Windows.Documents.Run($": ostatnia kopia {d.Days} dni temu ({d.LastRun.ToString("d MMMM yyyy", Pl)})."),
                },
            });
        _body.Children.Add(new TextBlock
        {
            Text = T("Podłącz telefon kablem USB (na telefonie wybierz „Przesyłanie plików”) — Fototeka skopiuje nowe zdjęcia."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Muted,
            Margin = new Thickness(0, 4, 0, 14),
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Button(T("Otwórz Fototekę"), primary: true, () => { Reminder.OpenFototeka(); Close(); }));
        buttons.Children.Add(Button(T("Przypomnij za tydzień"), primary: false, () => { Snooze(); Close(); }));
        _body.Children.Add(buttons);
        var off = Link(T("Wyłącz przypomnienia (teraz: po {0} dniach bez kopii)", days), Muted, TurnOff);
        off.Margin = new Thickness(0, 12, 0, 0);
        off.FontSize = 12;
        _body.Children.Add(off);

        Content = new Border
        {
            Background = Bg,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 16),
            Margin = new Thickness(14), // room for the shadow
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 },
            Child = _body,
        };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 4;
            Top = wa.Bottom - ActualHeight - 4;
            System.Media.SystemSounds.Asterisk.Play();
            Activate();
        };
    }

    void Snooze()
    {
        var s = Reminder.Load(_dataDir, out bool held);
        if (held) { FileOps.Log("przypomnienie: nie odłożone, ustawienia zajęte przez inny program"); return; }
        s.SnoozeUntil = DateTime.Now.AddDays(7);
        Reminder.Save(_dataDir, s);
        FileOps.Log($"przypomnienie: odłożone do {s.SnoozeUntil:yyyy-MM-dd HH:mm}");
    }

    void TurnOff()
    {
        var s = Reminder.Load(_dataDir, out bool held);
        s.Enabled = false;
        if (held) FileOps.Log("przypomnienie: wyłączenia nie zapisano, ustawienia zajęte przez inny program");
        else Reminder.Save(_dataDir, s);
        // a test profile never touches the user's scheduled task (see Program.Main)
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOTOTEKA_DATA")))
            try { Reminder.Unregister(Reminder.CurrentTaskName); } catch (Exception ex) { FileOps.Log($"przypomnienie: usunięcie zadania: {ex.Message}"); }
        FileOps.Log("przypomnienie: wyłączone w okienku przypomnienia");
        _body.Children.Clear();
        _body.Children.Add(new TextBlock
        {
            Text = T("Przypomnienia wyłączone. Możesz je włączyć z powrotem w Fototece, w oknie Urządzenia."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Text,
        });
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        t.Tick += (_, _) => { t.Stop(); Close(); };
        t.Start();
    }

    static Border Button(string text, bool primary, Action click)
    {
        var normal = primary ? Accent : Btn;
        var hover = primary ? AccentHover : BtnHover;
        var b = new Border
        {
            Background = normal,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0),
            Cursor = Cursors.Hand,
            Child = new TextBlock { Text = text, Foreground = primary ? Brushes.Black : Text, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal },
        };
        b.MouseEnter += (_, _) => b.Background = hover;
        b.MouseLeave += (_, _) => b.Background = normal;
        b.MouseLeftButtonDown += (_, e) => e.Handled = true; // not a window drag
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    static TextBlock Link(string text, Brush color, Action click)
    {
        var t = new TextBlock { Text = text, Foreground = color, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        t.MouseEnter += (_, _) => t.TextDecorations = TextDecorations.Underline;
        t.MouseLeave += (_, _) => t.TextDecorations = null;
        t.MouseLeftButtonDown += (_, e) => e.Handled = true;
        t.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return t;
    }

    static SolidColorBrush Hex(string h)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
        b.Freeze();
        return b;
    }
}
