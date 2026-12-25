// SensorPanel-Hilfsdienst PC1
// Liefert /api/panel (HWiNFO-Werte, Ping, Laufwerke, Bildschirmmodus), die Panel-Seite
// und zeigt sie in einem randlosen WebView2-Fenster auf dem Hochkant-Monitor an.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SensorPanelHelper;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\SensorPanelHelper", out bool first);
        if (!first) return; // läuft schon

        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        string cfgPath = args.Length > 0 ? args[0] : Path.Combine(root, "config.json");
        Log.Init(Path.Combine(root, "logs", "helper.log"));

        Config cfg;
        try { cfg = Config.Load(cfgPath); }
        catch (Exception ex) { Log.Write("Konfiguration fehlerhaft: " + ex.Message); return; }
        Log.Write($"Start, Konfiguration {cfgPath}");

        string panelDir = Path.GetFullPath(Path.Combine(root, cfg.PanelDir));
        Directory.CreateDirectory(panelDir);

        FpsIgnore.Init(Path.GetFullPath(Path.Combine(root, cfg.Fps.IgnoreFile)), cfg.Fps.Ignore);
        var state = new PanelState(cfg);
        using var cts = new CancellationTokenSource();
        if (cfg.Fps.PresentMon.Enabled)
        {
            var pm = new PresentMonWorker(cfg);
            state.Pm = pm;
            _ = Task.Run(() => Guard("PresentMon", () => pm.RunAsync(cts.Token)));
        }
        _ = Task.Run(() => Guard("HWiNFO", () => new HwinfoPoller(cfg, state, root).RunAsync(cts.Token)));
        _ = Task.Run(() => Guard("Ping", () => new Pinger(cfg, state).RunAsync(cts.Token)));
        _ = Task.Run(() => Guard("System", () => new SystemPoller(cfg, state).RunAsync(cts.Token)));
        _ = Task.Run(() => Guard("PC2", () => new Pc2Poller(cfg, state).RunAsync(cts.Token)));

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args, ContentRootPath = root, WebRootPath = panelDir
        });
        builder.Logging.ClearProviders();
        string url = $"http://127.0.0.1:{cfg.Port}/";
        builder.WebHost.UseUrls(url);
        var app = builder.Build();
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-store"
        });
        app.MapGet("/api/panel", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Text(state.ToJson(), "application/json; charset=utf-8");
        });

        try { app.StartAsync().GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Write("Webserver-Fehler: " + ex.Message); return; }

        if (cfg.Window.Enabled)
        {
            System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
            System.Windows.Forms.Application.Run(new PanelForm(cfg, url, Path.Combine(root, "webview2")));
        }
        else
        {
            app.WaitForShutdown();
        }

        cts.Cancel();
        try { app.StopAsync().Wait(3000); } catch { }
        Log.Write("Ende");
    }

    // Startet eine Schleife neu, falls sie unerwartet abbricht.
    static async Task Guard(string name, Func<Task> loop)
    {
        while (true)
        {
            try { await loop(); return; }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Write($"{name}-Schleife abgebrochen: {ex.Message} – Neustart in 5 s"); }
            await Task.Delay(5000);
        }
    }
}

// ---------------------------------------------------------------- Konfiguration
public sealed class Config
{
    public int Port { get; set; } = 8090;
    public string HwinfoBase { get; set; } = "http://127.0.0.1:8080";
    public int HwinfoIntervalMs { get; set; } = 1000;
    public string PanelDir { get; set; } = "panel";
    public string FilterFile { get; set; } = @"tools\panel.flt.json";
    public int FilterMaxValues { get; set; } = 150;
    public int PingIntervalMs { get; set; } = 2000;
    public int PingTimeoutMs { get; set; } = 1000;
    public int PingMedianOf { get; set; } = 3;
    public List<PingTarget> Ping { get; set; } = new();
    public int SystemIntervalMs { get; set; } = 5000;
    public List<string> Drives { get; set; } = new();
    public FpsConfig Fps { get; set; } = new();
    public WindowConfig Window { get; set; } = new();
    public Pc2Config Pc2 { get; set; } = new();
    public Dictionary<string, MapEntry> Map { get; set; } = new();

    public static Config Load(string path)
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        var c = JsonSerializer.Deserialize<Config>(File.ReadAllText(path), opts)
                ?? throw new InvalidDataException("leere Konfiguration");
        foreach (var m in c.Map.Values) m.Compile();
        c.Fps.Compile();
        return c;
    }
}

public sealed class PingTarget
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
}

public sealed class MapEntry
{
    public string Group { get; set; } = "";
    public string[] Path { get; set; } = Array.Empty<string>();
    public bool Children { get; set; }
    public Regex? Rx;
    public void Compile() => Rx = new Regex(Group, RegexOptions.CultureInvariant);
}

public sealed class FpsConfig
{
    public string Group { get; set; } = @"^PresentMon \[(?<proc>[^\]]+)\]$";
    public string[] Path { get; set; } = { "Framerate Displayed (avg)" };
    public string IgnoreFile { get; set; } = "fps-ignore.txt";                        // Ignorierliste (relativ zum Projektordner), Hot-Reload
    public List<string> Ignore { get; set; } = new() { "explorer.exe", "dwm.exe" };   // Rückfall, wenn IgnoreFile fehlt
    public Dictionary<string, string[]> Extra { get; set; } = new();   // weitere PresentMon-Werte, z. B. low1/low01
    public PresentMonConfig PresentMon { get; set; } = new();           // eigene Messung (Fenster für Ø/1 %/0,1 % low)
    public Regex? Rx;
    public void Compile() => Rx = new Regex(Group, RegexOptions.CultureInvariant);
}

public sealed class PresentMonConfig
{
    public bool Enabled { get; set; } = true;
    public string Path { get; set; } = @"%LOCALAPPDATA%\Microsoft\WinGet\Links\presentmon.exe";
    public string SessionName { get; set; } = "SensorPanel";
    public string Args { get; set; } = "--no_track_input --no_track_gpu";
    public int WindowSec { get; set; } = 60;      // Fenster für Ø, 1 % und 0,1 % low
    public int CurrentMs { get; set; } = 1000;    // Fenster für die aktuelle Framerate
    public int MinFrames { get; set; } = 200;     // darunter keine Lows
    public List<string> Exclude { get; set; } = new();   // fest per --exclude an PresentMon (wirkt erst nach Neustart); Ignorierliste filtert live bei der Auswertung
}

public sealed class Pc2Config
{
    public string Url { get; set; } = "";          // leer = PC2-Abfrage aus
    public int IntervalMs { get; set; } = 2000;
    public int TimeoutMs { get; set; } = 1500;
    public int OfflineAfterMs { get; set; } = 6000;
}

public sealed class WindowConfig
{
    public bool Enabled { get; set; } = true;
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 640;
    public string Screen { get; set; } = "";       // leer = erster Hochkant-Monitor
    public string Anchor { get; set; } = "bottom"; // bottom | top
}
