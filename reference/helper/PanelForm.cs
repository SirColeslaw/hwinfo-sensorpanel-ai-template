using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace SensorPanelHelper;

// Randloses Fenster ohne Taskleisten-Eintrag, das keinen Fokus nimmt.
public sealed class PanelForm : Form
{
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Config _cfg;
    private readonly string _url;
    private readonly string _udf;
    private WebView2 _web = NewWebView();
    private const int WebViewTries = 10, WebViewRetryMs = 3000;   // z. B. direkt nach der Anmeldung ist die Sitzung noch nicht fertig (0x80070490)
    private readonly System.Windows.Forms.Timer _posTimer = new() { Interval = 30_000 };

    public PanelForm(Config cfg, string url, string userDataFolder)
    {
        _cfg = cfg; _url = url; _udf = userDataFolder;
        Text = "SensorPanel";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(11, 13, 16);
        AutoScaleMode = AutoScaleMode.None;
        Controls.Add(_web);
        Place();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _posTimer.Tick += (_, _) => Place();
        _posTimer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    private static WebView2 NewWebView() => new()
    {
        Dock = DockStyle.Fill,
        DefaultBackgroundColor = Color.FromArgb(11, 13, 16)
    };

    // Ein WebView2-Element, dessen Start fehlschlug, nicht erneut verwenden – frisches Element einsetzen.
    private void ResetWebView()
    {
        Controls.Remove(_web);
        try { _web.Dispose(); } catch { }
        _web = NewWebView();
        Controls.Add(_web);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        for (int i = 1; i <= WebViewTries; i++)
        {
            try
            {
                await InitWebView();
                Log.Write(i == 1 ? "Panel-Fenster geöffnet" : $"Panel-Fenster geöffnet (Versuch {i})");
                return;
            }
            catch (Exception ex)
            {
                Log.Write($"WebView2 konnte nicht gestartet werden (Versuch {i}/{WebViewTries}): {ex.Message}");
                if (i == WebViewTries) { Log.Write("WebView2: gebe auf – Aufgabe \\SensorPanel Helper neu starten"); return; }
                try { await Task.Delay(WebViewRetryMs); } catch { }
                if (IsDisposed) return;
                ResetWebView();
            }
        }
    }

    private async Task InitWebView()
    {
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _udf);
            await _web.EnsureCoreWebView2Async(env);
            var s = _web.CoreWebView2.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsStatusBarEnabled = false;
            _web.CoreWebView2.ProcessFailed += (_, a) =>
            {
                Log.Write($"WebView2-Prozess ausgefallen ({a.ProcessFailedKind}) – lade neu");
                try { _web.CoreWebView2.Navigate(_url); } catch { }
            };
            _web.CoreWebView2.Navigate(_url);
        }
    }

    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated) BeginInvoke(Place);
    }

    private Screen PickScreen()
    {
        var all = System.Windows.Forms.Screen.AllScreens;
        if (!string.IsNullOrWhiteSpace(_cfg.Window.Screen))
        {
            var named = all.FirstOrDefault(s => string.Equals(s.DeviceName, _cfg.Window.Screen, StringComparison.OrdinalIgnoreCase));
            if (named is not null) return named;
        }
        return all.FirstOrDefault(s => s.Bounds.Height > s.Bounds.Width) ?? System.Windows.Forms.Screen.PrimaryScreen!;
    }

    private void Place()
    {
        var wa = PickScreen().WorkingArea;
        int w = Math.Min(_cfg.Window.Width, wa.Width);
        int h = Math.Min(_cfg.Window.Height, wa.Height);
        int y = string.Equals(_cfg.Window.Anchor, "top", StringComparison.OrdinalIgnoreCase) ? wa.Top : wa.Bottom - h;
        var target = new Rectangle(wa.Left, y, w, h);
        if (Bounds != target) Bounds = target;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _posTimer.Dispose();
        base.OnFormClosed(e);
    }
}
