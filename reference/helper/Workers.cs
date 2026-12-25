using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace SensorPanelHelper;

// ---------------------------------------------------------------- gemeinsamer Zustand
public sealed class PanelState
{
    private readonly object _lock = new();
    private readonly Config _cfg;
    private string _hwState = "start", _hwMsg = "Warte auf HWiNFO …";
    private long _hwLastOk;
    private int _hwCount;
    private JsonObject _values = new();
    private JsonNode? _fps;
    private readonly Dictionary<string, double?> _ping = new();
    private JsonArray _drives = new();
    private JsonObject? _display;
    private JsonNode? _pc2;
    private long _pc2LastOk;

    public PresentMonWorker? Pm { get; set; }

    public PanelState(Config cfg) { _cfg = cfg; }

    // FPS-Block: eigene PresentMon-Messung, wenn vorhanden; sonst HWiNFO (src = "hwinfo")
    private JsonNode? FpsJson()
    {
        string? hwProc = _fps?["proc"]?.GetValue<string>();
        var pm = Pm?.Stats(hwProc);
        if (pm is not null) return pm;
        if (_fps is not JsonObject hw) return null;
        var o = (JsonObject)hw.DeepClone();
        o["src"] = "hwinfo";
        return o;
    }
    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void SetHwinfo(string st, string msg) { lock (_lock) { _hwState = st; _hwMsg = msg; } }

    public void SetValues(JsonObject v, JsonNode? fps, int count)
    {
        lock (_lock) { _values = v; _fps = fps; _hwCount = count; _hwLastOk = Now(); _hwState = "ok"; _hwMsg = ""; }
    }

    public void SetPing(string name, double? ms) { lock (_lock) _ping[name] = ms; }
    public void SetSystem(JsonArray drives, JsonObject? display) { lock (_lock) { _drives = drives; _display = display; } }
    public void SetPc2(JsonNode data) { lock (_lock) { _pc2 = data; _pc2LastOk = Now(); } }

    // PC2-Block: online = letzte gültige Antwort jünger als OfflineAfterMs; letzte Werte bleiben stehen
    private JsonObject? Pc2Json()
    {
        if (string.IsNullOrWhiteSpace(_cfg.Pc2.Url)) return null;
        long age = _pc2LastOk == 0 ? -1 : Now() - _pc2LastOk;
        return new JsonObject
        {
            ["online"] = age >= 0 && age <= _cfg.Pc2.OfflineAfterMs,
            ["ageMs"] = age >= 0 ? age : null,
            ["data"] = _pc2?.DeepClone()
        };
    }

    public string ToJson()
    {
        lock (_lock)
        {
            var ping = new JsonArray();
            foreach (var p in _cfg.Ping)
                ping.Add(new JsonObject
                {
                    ["name"] = p.Name,
                    ["ms"] = _ping.TryGetValue(p.Name, out var ms) && ms.HasValue ? JsonValue.Create(ms.Value) : null
                });
            var o = new JsonObject
            {
                ["ts"] = Now(),
                ["hwinfo"] = new JsonObject { ["state"] = _hwState, ["msg"] = _hwMsg, ["lastOk"] = _hwLastOk, ["count"] = _hwCount },
                ["v"] = _values.DeepClone(),
                ["fps"] = FpsJson(),
                ["fpsIgnore"] = FpsIgnore.EventJson(),
                ["ping"] = ping,
                ["drives"] = _drives.DeepClone(),
                ["display"] = _display?.DeepClone(),
                ["pc2"] = Pc2Json(),
            };
            return o.ToJsonString();
        }
    }
}

// ---------------------------------------------------------------- HWiNFO
public sealed class HwinfoPoller
{
    private readonly Config _cfg;
    private readonly PanelState _st;
    private readonly string _root;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private long _lastFilterApply = long.MinValue / 2;
    private string _lastLogged = "";

    public HwinfoPoller(Config cfg, PanelState st, string root) { _cfg = cfg; _st = st; _root = root; }

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_cfg.HwinfoIntervalMs));
        do { await PollOnce(ct); } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task PollOnce(CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(_cfg.HwinfoBase + "/api/sensors/read", ct);
            if (resp.StatusCode == HttpStatusCode.ServiceUnavailable) { Fail("notrunning", "HWiNFO läuft nicht"); return; }
            if (!resp.IsSuccessStatusCode) { Fail("error", $"HWiNFO-API: HTTP {(int)resp.StatusCode}"); return; }

            var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)) as JsonObject;
            if (root is null) { Fail("error", "HWiNFO-API: Antwort ist kein JSON-Objekt"); return; }
            int? ver = root["Version"] is JsonValue jv && jv.TryGetValue<int>(out var vi) ? vi : null;
            if (ver != 1) { Fail("error", $"HWiNFO-API: unbekannte Version {ver?.ToString() ?? "–"}"); return; }

            int count = CountValues(root);
            if (count > _cfg.FilterMaxValues) await ReapplyFilter(count, ct);

            var vals = new JsonObject();
            foreach (var (key, m) in _cfg.Map) vals[key] = Extract(root, m);
            _st.SetValues(vals, ExtractFps(root), count);
            LogOnce("ok", $"HWiNFO-API ok, {count} Werte");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException)
        {
            var ps = Process.GetProcessesByName("HWiNFO64");
            bool running = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            if (running) Fail("stopped", "HWiNFO-API gestoppt (ohne Lizenz: 12-h-Limit?) – im Remote Center auf „Start“ klicken");
            else Fail("notrunning", "HWiNFO läuft nicht");
        }
        catch (TaskCanceledException) { Fail("error", "HWiNFO-API antwortet nicht (Timeout)"); }
        catch (Exception ex) { Fail("error", "HWiNFO-Fehler: " + ex.Message); }
    }

    private void Fail(string state, string msg) { _st.SetHwinfo(state, msg); LogOnce(state, msg); }

    private void LogOnce(string key, string msg)
    {
        if (key == _lastLogged) return;
        _lastLogged = key;
        Log.Write(msg);
    }

    private async Task ReapplyFilter(int count, CancellationToken ct)
    {
        long now = Environment.TickCount64;
        if (now - _lastFilterApply < 60_000) return;
        _lastFilterApply = now;
        string path = Path.GetFullPath(Path.Combine(_root, _cfg.FilterFile));
        if (!File.Exists(path)) { Log.Write($"{count} Werte aktiv, Filterdatei fehlt: {path}"); return; }
        using var content = new StringContent(await File.ReadAllTextAsync(path, ct), Encoding.UTF8, "text/plain");
        using var r = await _http.PostAsync(_cfg.HwinfoBase + "/api/sensors/filter/apply", content, ct);
        Log.Write($"{count} Werte aktiv (Grenze {_cfg.FilterMaxValues}) – Filter neu gesetzt: HTTP {(int)r.StatusCode} {await r.Content.ReadAsStringAsync(ct)}");
    }

    private static int CountValues(JsonNode? n)
    {
        if (n is not JsonObject o) return 0;
        if (o.ContainsKey("Value")) return 1;
        int c = 0;
        foreach (var kv in o) c += CountValues(kv.Value);
        return c;
    }

    private static bool IsDigits(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

    // Wert eines Knotens: direkt "Value" oder unter dem Typ-Knoten ("1", "8", …)
    private static double? ReadNumber(JsonObject node)
    {
        if (node["Value"] is JsonValue v) return Parse(v);
        foreach (var (k, child) in node)
            if (IsDigits(k) && child is JsonObject co && co["Value"] is JsonValue cv) return Parse(cv);
        return null;
    }

    private static double? Parse(JsonValue v)
    {
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) &&
            double.TryParse(s.Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        if (s is not null && s.Trim().Equals("Yes", StringComparison.OrdinalIgnoreCase)) return 1; // Yes/No-Sensoren (Limiter, Throttling)
        if (s is not null && s.Trim().Equals("No", StringComparison.OrdinalIgnoreCase)) return 0;
        return null;
    }

    private static JsonObject? Walk(JsonObject group, string[] path)
    {
        JsonObject? node = group;
        foreach (var p in path) node = node?[p] as JsonObject;
        return node;
    }

    private static JsonNode? Extract(JsonObject root, MapEntry m)
    {
        foreach (var (gName, gNode) in root)
        {
            if (gNode is not JsonObject g || !m.Rx!.IsMatch(gName)) continue;
            var node = Walk(g, m.Path);
            if (node is null) return null;
            if (!m.Children)
            {
                var v = ReadNumber(node);
                return v.HasValue ? JsonValue.Create(v.Value) : null;
            }
            var arr = new JsonArray();
            foreach (var (cName, cNode) in node)
            {
                if (IsDigits(cName) || cNode is not JsonObject co) continue;
                var v = ReadNumber(co);
                arr.Add(v.HasValue ? JsonValue.Create(v.Value) : null);
            }
            return arr;
        }
        return null;
    }

    private JsonNode? ExtractFps(JsonObject root)
    {
        var f = _cfg.Fps;
        foreach (var (gName, gNode) in root)
        {
            if (gNode is not JsonObject g) continue;
            var mt = f.Rx!.Match(gName);
            if (!mt.Success) continue;
            string proc = mt.Groups["proc"].Success ? mt.Groups["proc"].Value : "";
            if (FpsIgnore.Contains(proc)) return null;
            var node = Walk(g, f.Path);
            double? v = node is null ? null : ReadNumber(node);
            var o = new JsonObject { ["proc"] = proc, ["value"] = v.HasValue ? JsonValue.Create(v.Value) : null };
            foreach (var (key, path) in f.Extra)
            {
                var n = Walk(g, path);
                double? x = n is null ? null : ReadNumber(n);
                o[key] = x.HasValue ? JsonValue.Create(x.Value) : null;
            }
            return o;
        }
        return null;
    }
}

// ---------------------------------------------------------------- PresentMon (eigene Messung)
// Startet presentmon.exe (Konsole, eigene ETW-Sitzung), liest die CSV von STDOUT und hält je Prozess
// die angezeigten Frames der letzten WindowSec Sekunden. 1 %/0,1 % low = Mittelwert der langsamsten
// 1 %/0,1 % Frames (wie FrameView/CapFrameX), umgerechnet in fps.
public sealed class PresentMonWorker
{
    private readonly Config _cfg;
    private readonly PresentMonConfig _pc;
    private readonly HashSet<string> _exclude;   // fest an PresentMon (--exclude); die Ignorierliste filtert live in Stats()
    private readonly object _lk = new();
    private readonly Dictionary<int, FrameBuf> _bufs = new();
    private Process? _proc;

    public PresentMonWorker(Config cfg)
    {
        _cfg = cfg; _pc = cfg.Fps.PresentMon;
        _exclude = new HashSet<string>(_pc.Exclude, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FrameBuf
    {
        public string Name = "";
        public readonly List<double> T = new(), D = new();
        public int Head;
        public long LastSeen;                        // Environment.TickCount64 beim letzten Frame
        public int Count => T.Count - Head;
        public double LastT => T[^1];

        public void Add(double t, double d, double windowMs)
        {
            T.Add(t); D.Add(d);
            while (Head < T.Count && T[Head] < t - windowMs) Head++;
            if (Head > 4096 && Head > T.Count / 2) { T.RemoveRange(0, Head); D.RemoveRange(0, Head); Head = 0; }
        }

        // Frames, deren Zeitstempel jünger als LastT - ms ist (von hinten gezählt)
        public (int n, double sumMs) Since(double ms)
        {
            double lim = LastT - ms; int n = 0; double s = 0;
            for (int i = T.Count - 1; i >= Head && T[i] > lim; i--) { n++; s += D[i]; }
            return (n, s);
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        string exe = Environment.ExpandEnvironmentVariables(_pc.Path);
        bool missingLogged = false;
        while (!ct.IsCancellationRequested)
        {
            if (!File.Exists(exe))
            {
                if (!missingLogged) { Log.Write("PresentMon nicht gefunden: " + exe + " – nur HWiNFO-Werte"); missingLogged = true; }
                await Task.Delay(30_000, ct);
                continue;
            }
            missingLogged = false;
            var started = Environment.TickCount64;
            try { await RunOnce(exe, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log.Write("PresentMon-Fehler: " + ex.Message); }
            finally { lock (_lk) _bufs.Clear(); }
            if (ct.IsCancellationRequested) break;
            // kurz gelaufen = Problem (z. B. fehlende Rechte) -> länger warten
            int wait = Environment.TickCount64 - started < 10_000 ? 30_000 : 3_000;
            Log.Write($"PresentMon beendet – Neustart in {wait / 1000} s");
            await Task.Delay(wait, ct);
        }
    }

    private async Task RunOnce(string exe, CancellationToken ct)
    {
        var args = new StringBuilder();
        args.Append($"--session_name {_pc.SessionName} --stop_existing_session --output_stdout --no_console_stats {_pc.Args}");
        foreach (var x in _exclude) if (!x.StartsWith('<')) args.Append(" --exclude \"").Append(x).Append('"');

        var psi = new ProcessStartInfo(exe, args.ToString())
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Start fehlgeschlagen");
        _proc = p;
        Job.Assign(p);
        Log.Write($"PresentMon gestartet (PID {p.Id}, Fenster {_pc.WindowSec} s)");

        int errLines = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                string? e;
                while ((e = await p.StandardError.ReadLineAsync()) is not null)
                    if (!string.IsNullOrWhiteSpace(e) && errLines++ < 20) Log.Write("PresentMon: " + e.Trim());
            }
            catch { }
        });

        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        int iApp = -1, iPid = -1, iT = -1, iD = -1, need = 0;
        double windowMs = _pc.WindowSec * 1000.0;
        string? line;
        while ((line = await p.StandardOutput.ReadLineAsync(ct)) is not null)
        {
            if (iD < 0)
            {
                if (!line.StartsWith("Application,")) continue;
                var h = line.Split(',');
                iApp = Array.IndexOf(h, "Application"); iPid = Array.IndexOf(h, "ProcessID");
                iT = Array.IndexOf(h, "CPUStartTimeInMs"); iD = Array.IndexOf(h, "MsBetweenDisplayChange");
                if (iPid < 0 || iT < 0 || iD < 0) throw new InvalidDataException("CSV-Spalten fehlen: " + line);
                need = Math.Max(Math.Max(iApp, iPid), Math.Max(iT, iD)) + 1;
                continue;
            }
            var c = line.Split(',');
            if (c.Length < need) continue;
            if (!double.TryParse(c[iD], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || d <= 0) continue; // NA = nicht angezeigt
            if (!double.TryParse(c[iT], NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) continue;
            if (!int.TryParse(c[iPid], out var pid)) continue;
            lock (_lk)
            {
                if (!_bufs.TryGetValue(pid, out var b)) _bufs[pid] = b = new FrameBuf { Name = c[iApp] };
                b.Add(t, d, windowMs);
                b.LastSeen = Environment.TickCount64;
            }
        }
        await p.WaitForExitAsync(CancellationToken.None);
        _proc = null;
    }

    // Kennzahlen für den Zielprozess: bevorzugt der von HWiNFO gemeldete, sonst der mit den meisten Frames
    public JsonObject? Stats(string? preferred)
    {
        lock (_lk)
        {
            long now = Environment.TickCount64;
            foreach (var k in _bufs.Where(kv => now - kv.Value.LastSeen > _pc.WindowSec * 1000L).Select(kv => kv.Key).ToList())
                _bufs.Remove(k);

            FrameBuf? best = null; int bestN = 0; bool bestPref = false;
            foreach (var b in _bufs.Values)
            {
                if (b.Count == 0 || now - b.LastSeen > 2000 || FpsIgnore.Contains(b.Name)) continue;
                int n = b.Since(2000).n;
                bool pref = preferred is not null && string.Equals(b.Name, preferred, StringComparison.OrdinalIgnoreCase);
                if (best is null || (pref && !bestPref) || (pref == bestPref && n > bestN)) { best = b; bestN = n; bestPref = pref; }
            }
            if (best is null || bestN < 10) return null;   // < 5 fps: kein Spiel

            int cnt = best.Count;
            var ds = new double[cnt];
            best.D.CopyTo(best.Head, ds, 0, cnt);
            double sum = 0; foreach (var x in ds) sum += x;
            var cur = best.Since(_pc.CurrentMs);

            var o = new JsonObject
            {
                ["proc"] = best.Name,
                ["value"] = cur.n > 0 ? Math.Round(1000.0 * cur.n / cur.sumMs, 1) : null,
                ["avg"] = Math.Round(1000.0 * cnt / sum, 1),
                ["src"] = "pm",
                ["win"] = _pc.WindowSec,
                ["span"] = Math.Round(sum / 1000.0, 1),
                ["frames"] = cnt,
                ["warm"] = sum < _pc.WindowSec * 1000.0 * 0.95,
            };
            if (cnt >= _pc.MinFrames)
            {
                Array.Sort(ds); Array.Reverse(ds);           // langsamste zuerst
                o["low1"] = Math.Round(LowFps(ds, 0.01), 1);
                o["low01"] = Math.Round(LowFps(ds, 0.001), 1);
            }
            else { o["low1"] = null; o["low01"] = null; }
            return o;
        }
    }

    private static double LowFps(double[] desc, double share)
    {
        int k = Math.Max(1, (int)Math.Round(desc.Length * share));
        double s = 0; for (int i = 0; i < k; i++) s += desc[i];
        return 1000.0 / (s / k);
    }

    // Job-Objekt: Kindprozesse enden mit dem Hilfsdienst
    private static class Job
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BASIC { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinWs, MaxWs; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass; }
        [StructLayout(LayoutKind.Sequential)]
        struct IOC { public ulong a, b, c, d, e, f; }
        [StructLayout(LayoutKind.Sequential)]
        struct EXT { public BASIC Basic; public IOC Io; public UIntPtr ProcMem, JobMem, PeakProc, PeakJob; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string? n);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr j, int cls, ref EXT info, int len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);

        private static readonly IntPtr H = Create();
        private static IntPtr Create()
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            var e = new EXT(); e.Basic.LimitFlags = 0x2000;   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            SetInformationJobObject(h, 9, ref e, Marshal.SizeOf<EXT>());
            return h;
        }
        public static void Assign(Process p)
        {
            if (H == IntPtr.Zero || !AssignProcessToJobObject(H, p.Handle)) Log.Write("PresentMon: Job-Objekt nicht zugewiesen");
        }
    }
}

// ---------------------------------------------------------------- Ping
public sealed class Pinger
{
    private readonly Config _cfg;
    private readonly PanelState _st;
    public Pinger(Config cfg, PanelState st) { _cfg = cfg; _st = st; }

    public async Task RunAsync(CancellationToken ct)
    {
        using var ping = new Ping();
        foreach (var t in _cfg.Ping) { try { await ping.SendPingAsync(t.Address, _cfg.PingTimeoutMs); } catch { } } // Aufwärmen
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_cfg.PingIntervalMs));
        var sw = new Stopwatch();
        // Letzte n Messungen je Ziel (null = Verlust). Ausgabe = Median der erfolgreichen, null erst wenn alle n verloren.
        int n = Math.Max(1, _cfg.PingMedianOf);
        var hist = new Dictionary<string, Queue<double?>>();
        do
        {
            foreach (var t in _cfg.Ping)
            {
                double? ms = null;
                try
                {
                    sw.Restart();
                    var r = await ping.SendPingAsync(t.Address, _cfg.PingTimeoutMs);
                    sw.Stop();
                    if (r.Status == IPStatus.Success) ms = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
                }
                catch { }
                if (!hist.TryGetValue(t.Name, out var q)) hist[t.Name] = q = new Queue<double?>();
                q.Enqueue(ms);
                while (q.Count > n) q.Dequeue();
                _st.SetPing(t.Name, Median(q));
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private static double? Median(IEnumerable<double?> values)
    {
        var v = values.Where(x => x.HasValue).Select(x => x!.Value).OrderBy(x => x).ToArray();
        if (v.Length == 0) return null;
        double m = v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
        return Math.Round(m, 1);
    }
}

// ---------------------------------------------------------------- PC2 (Dienst PC2Sensors)
public sealed class Pc2Poller
{
    private readonly Config _cfg;
    private readonly PanelState _st;
    private readonly HttpClient _http;
    public Pc2Poller(Config cfg, PanelState st)
    {
        _cfg = cfg; _st = st;
        _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(cfg.Pc2.TimeoutMs) };
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_cfg.Pc2.Url)) return;   // deaktiviert
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_cfg.Pc2.IntervalMs));
        bool wasOk = true;
        do
        {
            try
            {
                var txt = await _http.GetStringAsync(_cfg.Pc2.Url, ct);
                var node = JsonNode.Parse(txt);
                if (node is JsonObject o && o.ContainsKey("cpuLoad"))
                {
                    _st.SetPc2(o);
                    if (!wasOk) { Log.Write("PC2 wieder erreichbar"); wasOk = true; }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (wasOk) { Log.Write("PC2 nicht erreichbar: " + ex.Message); wasOk = false; }
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

// ---------------------------------------------------------------- Laufwerke + Bildschirm
public sealed class SystemPoller
{
    private readonly Config _cfg;
    private readonly PanelState _st;
    public SystemPoller(Config cfg, PanelState st) { _cfg = cfg; _st = st; }

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_cfg.SystemIntervalMs));
        do
        {
            var drives = new JsonArray();
            foreach (var d in _cfg.Drives)
            {
                var o = new JsonObject { ["drive"] = d.TrimEnd('\\') };
                try
                {
                    var di = new DriveInfo(d);
                    o["freeGB"] = Math.Round(di.AvailableFreeSpace / 1073741824.0, 1);
                    o["totalGB"] = Math.Round(di.TotalSize / 1073741824.0, 1);
                }
                catch { o["freeGB"] = null; o["totalGB"] = null; }
                drives.Add(o);
            }
            JsonObject? disp = null;
            try { disp = Display.Primary(); } catch (Exception ex) { Log.Write("Bildschirmmodus: " + ex.Message); }
            _st.SetSystem(drives, disp);
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

public static class Display
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE dd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE dm);

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;

    public static JsonObject? Primary()
    {
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            if ((dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0)
            {
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (!EnumDisplaySettings(dd.DeviceName, ENUM_CURRENT_SETTINGS, ref dm)) return null;
                return new JsonObject { ["w"] = dm.dmPelsWidth, ["h"] = dm.dmPelsHeight, ["hz"] = dm.dmDisplayFrequency };
            }
            dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
        }
        return null;
    }
}

// ---------------------------------------------------------------- Log
public static class Log
{
    private static string? _path;
    private static readonly object L = new();

    public static void Init(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _path = path;
    }

    public static void Write(string msg)
    {
        if (_path is null) return;
        lock (L)
        {
            try
            {
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(_path, _path + ".old", true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}", new UTF8Encoding(false));
            }
            catch { }
        }
    }
}

// ---------------------------------------------------------------- FPS-Ignorierliste (Datei, Hot-Reload)
// fps-ignore.txt: ein Prozessname pro Zeile, '#' leitet einen Kommentar ein (auch am Zeilenende).
// Fehlt die Datei, gilt Fps.Ignore aus config.json. Änderungen werden nach ca. 1 s übernommen.
// Gepflegt per Hand oder mit tools\fps-ignore.ps1 (Stream-Deck-Taste, inkl. Rückgängig).
public static class FpsIgnore
{
    private static readonly object Lk = new();
    private static string _path = "";
    private static List<string> _fallback = new();
    private static HashSet<string> _set = new(StringComparer.OrdinalIgnoreCase) { "<unknown>", "<error>" };
    private static DateTime _stamp = DateTime.MaxValue;   // MaxValue = noch nie geladen
    private static long _nextCheck;

    public static void Init(string path, IEnumerable<string> fallback)
    {
        lock (Lk) { _path = path; _fallback = fallback.ToList(); _stamp = DateTime.MaxValue; _nextCheck = 0; Refresh(); }
    }

    public static bool Contains(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        lock (Lk) { Refresh(); return _set.Contains(name); }
    }

    // Letzte Änderung der Liste fürs Panel (Rückmeldung zur Stream-Deck-Taste, Toasts sind im Spiel stumm).
    // seq zählt hoch, kind = "add" (gesperrt) | "del" (freigegeben). null = seit Dienststart nichts geändert.
    private static long _seq, _evTs;
    private static string _evKind = "", _evName = "";

    public static JsonObject? EventJson()
    {
        lock (Lk)
        {
            Refresh();
            if (_seq == 0) return null;
            return new JsonObject { ["seq"] = _seq, ["kind"] = _evKind, ["name"] = _evName, ["ts"] = _evTs };
        }
    }

    private static void Refresh()
    {
        long now = Environment.TickCount64;
        if (now < _nextCheck) return;
        _nextCheck = now + 1000;
        DateTime st = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;   // MinValue = Datei fehlt
        if (st == _stamp) return;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "<unknown>", "<error>" };
        if (st == DateTime.MinValue)
        {
            foreach (var x in _fallback) if (!string.IsNullOrWhiteSpace(x)) set.Add(x.Trim());
            Log.Write($"FPS-Ignorierliste: {_path} fehlt – {set.Count - 2} Einträge aus config.json");
        }
        else
        {
            try
            {
                foreach (var raw in File.ReadAllLines(_path))
                {
                    int h = raw.IndexOf('#');
                    var s = (h >= 0 ? raw[..h] : raw).Trim();
                    if (s.Length > 0) set.Add(s);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _nextCheck = now + 1000;   // gerade gesperrt (wird geschrieben) -> gleich nochmal
                return;
            }
            Log.Write($"FPS-Ignorierliste geladen: {set.Count - 2} Einträge");
        }
        if (_stamp != DateTime.MaxValue)   // nicht beim ersten Laden nach Dienststart
        {
            var added = set.Where(x => !_set.Contains(x)).ToList();
            var removed = _set.Where(x => !set.Contains(x)).ToList();
            if (added.Count > 0 || removed.Count > 0)
            {
                bool add = added.Count > 0;
                _seq++;
                _evKind = add ? "add" : "del";
                _evName = string.Join(", ", add ? added : removed);
                _evTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
        }
        _set = set;
        _stamp = st;
    }
}
