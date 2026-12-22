// Midnight extras: game detection from Roblox's logs, rejoin / links / server picker, disconnect alerts,
// per-game profiles, window labels + tiling, background throttle + mute, screenshot / clip keys,
// Discord status, mods folder, session stats, start with Windows. C# 5 only (see build.bat).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Media;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// ================= game detection (Roblox writes every join / leave to its log) =================
public class GameSession
{
    public string Log;
    public long Pos;
    public DateTime LogStartUtc;
    public int Pid;
    public long PlaceId, UniverseId;
    public string JobId;
    public bool InGame, Joined;
    public DateTime JoinedAt;
    public DateTime? DropAt; // left the server; a teleport joins again within seconds, a kick doesn't
}

class RobloxLogs
{
    static readonly Regex JoinRx = new Regex(@"! Joining game '([0-9a-fA-F\-]{36})' place (\d+)");
    static readonly Regex UniverseRx = new Regex(@"game_join_loadtime:.*?universeid:(\d+)");
    static readonly Regex StampRx = new Regex(@"_(\d{8}T\d{6})Z_Player_");
    public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs"); } }

    public readonly object Sync = new object();
    public readonly Dictionary<string, GameSession> Sessions = new Dictionary<string, GameSession>(StringComparer.OrdinalIgnoreCase);
    public GameSession Last; // most recent game joined, for Rejoin
    public Action<GameSession, string> Changed; // "joined", "left", "dropped", "closed" (called on the watcher thread)

    // One log line. Returns the event it causes, or null. Pure, so the self-test can feed it lines.
    public static string Feed(GameSession s, string line, DateTime now)
    {
        if (line.IndexOf("! Joining game", StringComparison.Ordinal) >= 0)
        {
            var m = JoinRx.Match(line);
            if (!m.Success) return null;
            s.JobId = m.Groups[1].Value;
            s.PlaceId = long.Parse(m.Groups[2].Value);
            s.InGame = true;
            s.Joined = false;
            s.DropAt = null;
            return null;
        }
        if (line.IndexOf("game_join_loadtime", StringComparison.Ordinal) >= 0)
        {
            var m = UniverseRx.Match(line);
            if (m.Success) s.UniverseId = long.Parse(m.Groups[1].Value);
            return null;
        }
        if (line.IndexOf("[FLog::Network] serverId:", StringComparison.Ordinal) >= 0 && s.InGame && !s.Joined)
        {
            s.Joined = true;
            s.JoinedAt = now;
            return "joined";
        }
        if (line.IndexOf("Time to disconnect replication data", StringComparison.Ordinal) >= 0 && s.InGame)
        {
            s.DropAt = now;
            return null;
        }
        if (line.IndexOf("leaveUGCGameInternal", StringComparison.Ordinal) >= 0 && s.InGame)
        {
            s.InGame = s.Joined = false;
            s.DropAt = null;
            return "left"; // left on purpose: Leave button, or closing the window
        }
        return null;
    }

    DateTime nextScan;
    string[] files = new string[0];

    public void Poll()
    {
        var now = DateTime.Now;
        if (now >= nextScan) // listing the logs folder is the slow part (it keeps hundreds of old logs): every 3 s is plenty
        {
            nextScan = now.AddSeconds(3);
            files = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*_Player_*_last.log") : new string[0];
        }
        var fired = new List<KeyValuePair<GameSession, string>>();
        lock (Sync)
        {
            foreach (var f in files)
            {
                if (f.IndexOf("CrashHandler", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                GameSession s;
                if (!Sessions.TryGetValue(f, out s))
                {
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes > 10) continue; // an old session
                    s = new GameSession { Log = f };
                    var st = StampRx.Match(Path.GetFileName(f));
                    DateTime t;
                    if (st.Success && DateTime.TryParseExact(st.Groups[1].Value, "yyyyMMdd'T'HHmmss", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out t))
                        s.LogStartUtc = t;
                    Sessions[f] = s;
                    Read(s, now, null); // catch up quietly: no alerts for what happened before Midnight looked
                    if (!Alive(s)) s.InGame = false;
                    if (s.Joined && (Last == null || s.JoinedAt >= Last.JoinedAt)) Last = s;
                    continue;
                }
                Read(s, now, fired);
            }
            foreach (var s in Sessions.Values)
            {
                if (!s.InGame) continue;
                bool alive = Alive(s);
                if (s.DropAt.HasValue && (now - s.DropAt.Value).TotalSeconds > 8) { s.InGame = s.Joined = false; s.DropAt = null; fired.Add(new KeyValuePair<GameSession, string>(s, alive ? "dropped" : "closed")); }
                else if (!alive) { s.InGame = s.Joined = false; s.DropAt = null; fired.Add(new KeyValuePair<GameSession, string>(s, "closed")); }
            }
            foreach (var dead in Sessions.Where(x => !x.Value.InGame && x.Value != Last && !Alive(x.Value)).Select(x => x.Key).ToList()) Sessions.Remove(dead);
            foreach (var e in fired) if (e.Value == "joined") Last = e.Key;
        }
        if (Changed != null) foreach (var e in fired) Changed(e.Key, e.Value);
    }

    void Read(GameSession s, DateTime now, List<KeyValuePair<GameSession, string>> fired)
    {
        try
        {
            using (var fs = new FileStream(s.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length < s.Pos) s.Pos = 0;
                if (fs.Length == s.Pos) return;
                fs.Seek(s.Pos, SeekOrigin.Begin);
                var buf = new byte[(int)Math.Min(fs.Length - s.Pos, 64 * 1024 * 1024)];
                int n = 0, r;
                while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
                int end = Array.LastIndexOf(buf, (byte)'\n', n - 1);
                if (end < 0) return; // no full line yet
                s.Pos += end + 1;
                foreach (var line in Encoding.UTF8.GetString(buf, 0, end).Split('\n'))
                {
                    var ev = Feed(s, line, now);
                    if (ev != null && fired != null) fired.Add(new KeyValuePair<GameSession, string>(s, ev));
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // The Roblox process that writes this log: started at the time in the log's name.
    public static bool Alive(GameSession s)
    {
        if (s.Pid == 0)
        {
            foreach (var p in Process.GetProcessesByName("RobloxPlayerBeta"))
            {
                try { if (Math.Abs((p.StartTime.ToUniversalTime() - s.LogStartUtc).TotalSeconds) < 10) s.Pid = p.Id; } catch { }
                p.Dispose();
            }
            if (s.Pid == 0) return (DateTime.UtcNow - s.LogStartUtc).TotalSeconds < 30; // still starting up
        }
        try { using (var p = Process.GetProcessById(s.Pid)) return !p.HasExited && p.ProcessName == "RobloxPlayerBeta"; }
        catch { return false; }
    }
}

// Names, icons and root places from Roblox's public web API, cached.
static class GameInfo
{
    public class Info { public string Name, Icon; public long RootPlace; }
    static readonly Dictionary<long, Info> cache = new Dictionary<long, Info>();
    static readonly HashSet<long> asked = new HashSet<long>();
    public static Action Loaded;

    public static Info Get(long universe)
    {
        if (universe <= 0) return null;
        lock (cache)
        {
            Info i;
            if (cache.TryGetValue(universe, out i)) return i;
            if (!asked.Add(universe)) return null;
        }
        new Thread(() =>
        {
            var info = new Info();
            try
            {
                var ser = new JavaScriptSerializer();
                var g = (Dictionary<string, object>)((object[])((Dictionary<string, object>)ser.DeserializeObject(Installer.Http("https://games.roblox.com/v1/games?universeIds=" + universe, 8000)))["data"])[0];
                info.Name = g["name"] as string;
                info.RootPlace = Convert.ToInt64(g["rootPlaceId"]);
                var t = (Dictionary<string, object>)((object[])((Dictionary<string, object>)ser.DeserializeObject(Installer.Http("https://thumbnails.roblox.com/v1/games/icons?universeIds=" + universe + "&size=512x512&format=Png", 8000)))["data"])[0];
                var url = t["imageUrl"] as string;
                if (url != null && url.StartsWith("https://", StringComparison.Ordinal)) info.Icon = url;
            }
            catch { }
            lock (cache) cache[universe] = info;
            if (Loaded != null) Loaded();
        }) { IsBackground = true }.Start();
        return null;
    }

    public static string Name(long universe) { var i = Get(universe); return i == null ? null : i.Name; }
}

// ================= links =================
static class Links
{
    static readonly Regex Guid = new Regex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
    static readonly Regex Code = new Regex(@"^[A-Za-z0-9_\-]{1,100}$");

    public static string Join(long place, string job)
    {
        if (place <= 0) return null;
        string uri = "roblox://experiences/start?placeId=" + place;
        if (job != null && Guid.IsMatch(job)) uri += "&gameInstanceId=" + job;
        return uri;
    }

    // Turns a pasted roblox.com link (game, private server, share link) into a launch link. Null if it isn't one.
    public static string FromPaste(string text)
    {
        text = (text ?? "").Trim();
        Uri u;
        if (!Uri.TryCreate(text, UriKind.Absolute, out u) || u.Scheme != "https") return null;
        string host = u.Host.ToLowerInvariant();
        if (host != "roblox.com" && host != "www.roblox.com" && host != "web.roblox.com") return null;
        var q = Query(u.Query);
        string v;
        if (u.AbsolutePath.TrimEnd('/') == "/share")
        {
            string type;
            if (!q.TryGetValue("code", out v) || !Code.IsMatch(v) || !q.TryGetValue("type", out type) || !Code.IsMatch(type)) return null;
            return "roblox://navigation/share_links?code=" + v + "&type=" + type;
        }
        var m = Regex.Match(u.AbsolutePath, @"^/games/(\d{1,20})(/|$)");
        long place;
        if (!m.Success || !long.TryParse(m.Groups[1].Value, out place)) return null;
        if (q.TryGetValue("privateServerLinkCode", out v)) return Code.IsMatch(v) ? "roblox://experiences/start?placeId=" + place + "&linkCode=" + v : null;
        if (q.TryGetValue("gameInstanceId", out v)) return Join(place, v);
        return Join(place, null);
    }

    public static long PlaceFrom(string text)
    {
        text = (text ?? "").Trim();
        long id;
        if (long.TryParse(text, out id) && id > 0) return id;
        var m = Regex.Match(text, @"roblox\.com/games/(\d{1,20})");
        return m.Success && long.TryParse(m.Groups[1].Value, out id) ? id : 0;
    }

    static Dictionary<string, string> Query(string q)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in q.TrimStart('?').Split('&'))
        {
            int i = part.IndexOf('=');
            if (i > 0) d[Uri.UnescapeDataString(part.Substring(0, i))] = Uri.UnescapeDataString(part.Substring(i + 1).Replace('+', ' '));
        }
        return d;
    }
}

// ================= Discord status (Discord's local RPC pipe) =================
class DiscordRpc
{
    readonly BlockingCollection<Dictionary<string, object>> queue = new BlockingCollection<Dictionary<string, object>>();
    NamedPipeClientStream pipe;
    string connectedId;
    public volatile string AppId;

    public DiscordRpc() { new Thread(Loop) { IsBackground = true }.Start(); }

    public void Set(Dictionary<string, object> activity) { queue.Add(activity ?? new Dictionary<string, object>()); } // empty = clear

    void Loop()
    {
        foreach (var activity in queue.GetConsumingEnumerable())
        {
            string id = AppId;
            if (id == null || !Regex.IsMatch(id, @"^\d{17,20}$")) { Close(); continue; }
            try
            {
                if (pipe == null || connectedId != id) { Close(); Connect(id); }
                Send(1, new Dictionary<string, object> {
                    { "cmd", "SET_ACTIVITY" },
                    { "args", new Dictionary<string, object> { { "pid", Process.GetCurrentProcess().Id }, { "activity", activity.Count == 0 ? null : activity } } },
                    { "nonce", System.Guid.NewGuid().ToString() } });
                Receive();
            }
            catch { Close(); } // Discord isn't running: try again with the next update
        }
    }

    void Connect(string id)
    {
        for (int i = 0; i < 10; i++)
        {
            var p = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut);
            try
            {
                p.Connect(200);
                uint pid;
                string owner = "";
                if (Win.GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out pid))
                    try { using (var proc = Process.GetProcessById((int)pid)) owner = proc.ProcessName; } catch { }
                if (owner.StartsWith("Discord", StringComparison.OrdinalIgnoreCase)) { pipe = p; break; } // not Discord: someone else's pipe, skip it
                p.Dispose();
            }
            catch { p.Dispose(); }
        }
        if (pipe == null) throw new IOException("Discord isn't running");
        Send(0, new Dictionary<string, object> { { "v", 1 }, { "client_id", id } });
        Receive();
        connectedId = id;
    }

    void Send(int op, object payload)
    {
        var body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(payload));
        var frame = new byte[8 + body.Length];
        BitConverter.GetBytes(op).CopyTo(frame, 0);
        BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
        body.CopyTo(frame, 8);
        pipe.Write(frame, 0, frame.Length);
        pipe.Flush();
    }

    void Receive()
    {
        var head = ReadExact(8);
        int len = BitConverter.ToInt32(head, 4);
        if (len < 0 || len > 1 << 20) throw new IOException("bad frame");
        ReadExact(len);
    }

    byte[] ReadExact(int n)
    {
        var b = new byte[n];
        int got = 0;
        while (got < n) { int r = pipe.Read(b, got, n - got); if (r <= 0) throw new IOException("closed"); got += r; }
        return b;
    }

    void Close()
    {
        if (pipe != null) try { pipe.Dispose(); } catch { }
        pipe = null;
        connectedId = null;
    }
}

// ================= mute other Roblox windows (Windows' per-app volume mixer) =================
static class AppAudio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { int NotImpl1(); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object iface); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2 { int NotImpl1(); int NotImpl2(); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, out IAudioSessionControl2 s); }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4(); int NotImpl5(); int NotImpl6(); int NotImpl7(); int NotImpl8(); int NotImpl9();
        int NotImpl10(); int NotImpl11();
        [PreserveSig] int GetProcessId(out uint pid);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6F24A2E3F23F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume { int NotImpl1(); int NotImpl2(); [PreserveSig] int SetMute(bool mute, ref Guid ctx); }

    // Mutes / unmutes the audio of the given processes. Must run on an MTA thread.
    public static void Apply(Dictionary<int, bool> mute)
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice dev;
        if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0) return;
        var iid = typeof(IAudioSessionManager2).GUID;
        object o;
        if (dev.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return;
        IAudioSessionEnumerator list;
        if (((IAudioSessionManager2)o).GetSessionEnumerator(out list) != 0) return;
        int n;
        list.GetCount(out n);
        var ctx = System.Guid.Empty;
        for (int i = 0; i < n; i++)
        {
            IAudioSessionControl2 s;
            uint pid;
            bool want;
            if (list.GetSession(i, out s) != 0) continue;
            if (s.GetProcessId(out pid) == 0 && mute.TryGetValue((int)pid, out want)) ((ISimpleAudioVolume)s).SetMute(want, ref ctx);
            Marshal.ReleaseComObject(s);
        }
    }
}

// ================= session stats =================
public class Stats
{
    public Dictionary<string, Dictionary<string, double>> Days = new Dictionary<string, Dictionary<string, double>>(); // day -> universe -> seconds
    public Dictionary<string, string> Names = new Dictionary<string, string>();
    public Dictionary<string, int> Moves = new Dictionary<string, int>();
    public double CpsSum;
    public long CpsSamples, Clicks;
    public int TopCps;

    [ScriptIgnore] string lastSaved;
    static string FilePath { get { return Path.Combine(App.Root, "stats.json"); } }

    public static Stats Load()
    {
        try { if (File.Exists(FilePath)) return new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Deserialize<Stats>(File.ReadAllText(FilePath)) ?? new Stats(); } catch { }
        return new Stats();
    }

    public void Save()
    {
        string json = new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Serialize(this);
        if (json == lastSaved) return;
        Directory.CreateDirectory(App.Root);
        File.WriteAllText(FilePath, json);
        lastSaved = json;
    }

    public void AddTime(long universe, string name, double seconds, DateTime now)
    {
        string day = now.ToString("yyyy-MM-dd"), key = universe.ToString();
        Dictionary<string, double> d;
        if (!Days.TryGetValue(day, out d)) Days[day] = d = new Dictionary<string, double>();
        double have;
        d.TryGetValue(key, out have);
        d[key] = have + seconds;
        if (name != null) Names[key] = name;
    }

    public void CountMove(string name)
    {
        int n;
        Moves.TryGetValue(name, out n);
        Moves[name] = n + 1;
    }

    // Game | Today | This week | All time, most played first.
    public List<string[]> TimeRows(DateTime now)
    {
        var total = new Dictionary<string, double[]>();
        foreach (var day in Days)
        {
            DateTime d;
            if (!DateTime.TryParse(day.Key, out d)) continue;
            int ago = (now.Date - d.Date).Days;
            foreach (var g in day.Value)
            {
                double[] t;
                if (!total.TryGetValue(g.Key, out t)) total[g.Key] = t = new double[3];
                if (ago == 0) t[0] += g.Value;
                if (ago >= 0 && ago < 7) t[1] += g.Value;
                t[2] += g.Value;
            }
        }
        return total.OrderByDescending(x => x.Value[2]).Select(x =>
        {
            string name;
            if (!Names.TryGetValue(x.Key, out name)) name = "Game " + x.Key;
            return new[] { name, Dur(x.Value[0]), Dur(x.Value[1]), Dur(x.Value[2]) };
        }).ToList();
    }

    public static string Dur(double s)
    {
        if (s < 60) return s < 1 ? "-" : (int)s + "s";
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? (int)t.TotalHours + "h " + t.Minutes + "m" : t.Minutes + "m";
    }
}

// A simple dark table: header + rows, scrolls with the wheel, click selects, double-click activates.
class TableView : Smooth
{
    public string[] Headers = new string[0];
    public float[] Widths = new float[0]; // fractions of the width; the last column is right-aligned
    public List<string[]> Rows = new List<string[]>();
    public string Empty = "";
    public int Selected = -1;
    public bool Selectable;
    public event EventHandler Activated;
    int scroll;
    const int RowH = 28, HeadH = 24;

    public TableView() { BackColor = Ui.Card; }

    public void SetRows(List<string[]> rows)
    {
        Rows = rows;
        if (Selected >= rows.Count) Selected = -1;
        scroll = Math.Max(0, Math.Min(scroll, MaxScroll()));
        Invalidate();
    }

    int MaxScroll() { return Math.Max(0, Rows.Count - (Height - HeadH) / RowH); }

    protected override void OnMouseWheel(MouseEventArgs e) { scroll = Math.Max(0, Math.Min(MaxScroll(), scroll - Math.Sign(e.Delta) * 3)); Invalidate(); base.OnMouseWheel(e); }
    protected override void OnMouseEnter(EventArgs e) { Focus(); base.OnMouseEnter(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (Selectable && e.Y > HeadH) { int i = scroll + (e.Y - HeadH) / RowH; Selected = i < Rows.Count ? i : -1; Invalidate(); }
        base.OnMouseClick(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (Selectable && Selected >= 0 && Activated != null) Activated(this, EventArgs.Empty);
        base.OnMouseDoubleClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        int x = 0;
        for (int c = 0; c < Headers.Length; c++)
        {
            int w = (int)(Width * Widths[c]);
            bool last = c == Headers.Length - 1;
            TextRenderer.DrawText(g, Headers[c], Ui.Caps, new Rectangle(x, 0, w - 8, HeadH), Ui.Faint, (last ? TextFormatFlags.Right : 0) | TextFormatFlags.VerticalCenter);
            x += w;
        }
        if (Rows.Count == 0) { TextRenderer.DrawText(g, Empty, Ui.Small, new Rectangle(0, HeadH + 6, Width, Height - HeadH), Ui.Dim, TextFormatFlags.WordBreak); return; }
        int y = HeadH;
        for (int i = scroll; i < Rows.Count && y + RowH <= Height; i++, y += RowH)
        {
            if (i == Selected) Ui.Fill(g, Ui.Mix(Ui.Card, Ui.Accent, 0.25f), new RectangleF(0, y + 1, Width - 1, RowH - 2), 6);
            else if ((i & 1) == 1) Ui.Fill(g, Ui.Mix(Ui.Card, Ui.Field, 0.5f), new RectangleF(0, y + 1, Width - 1, RowH - 2), 6);
            x = 0;
            for (int c = 0; c < Headers.Length && c < Rows[i].Length; c++)
            {
                int w = (int)(Width * Widths[c]);
                bool last = c == Headers.Length - 1;
                TextRenderer.DrawText(g, Rows[i][c], c == 0 ? Ui.Bold : Ui.Body, new Rectangle(x + (c == 0 ? 8 : 0), y, w - 16, RowH),
                    c == 0 ? Ui.Text : Ui.Dim, (last ? TextFormatFlags.Right : 0) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                x += w;
            }
        }
        if (MaxScroll() > 0) TextRenderer.DrawText(g, "scroll for more", Ui.Small, new Rectangle(0, Height - 18, Width - 4, 18), Ui.Faint, TextFormatFlags.Right);
    }
}

static class Win
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetWindowText(IntPtr h, string s);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, int flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, int flags, UIntPtr extra);
    [DllImport("kernel32.dll")] public static extern bool SetProcessInformation(IntPtr h, int cls, ref Throttle info, int size);
    [DllImport("kernel32.dll")] public static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint pid);
    [StructLayout(LayoutKind.Sequential)] public struct Throttle { public uint Version, ControlMask, StateMask; }

    public static string Title(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
}


// ================= small secrets at rest (Windows DPAPI: only this Windows user can read them back) =================
static class Secret
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Midnight.secret.v1");

    public static string Seal(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        try { return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    public static string Open(string sealedText)
    {
        if (string.IsNullOrEmpty(sealedText)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedText), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; } // made by another user / PC: unreadable, treated as empty
    }
}

// ================= graphics FastFlags (only flags Roblox's allowlist accepts) =================
static class GraphicsFlags
{
    public static readonly string[] Msaa = { "Default", "1x (off)", "2x", "4x", "8x" };
    public static readonly string[] Texture = { "Default", "Lowest", "Low", "Medium", "High" };
    public static readonly string[] Render = { "Default", "Direct3D 11", "Direct3D 10", "Vulkan", "OpenGL" };
    public static readonly string[] Light = { "Default", "Voxel (fastest)", "ShadowMap", "Future (prettiest)" };

    public static Dictionary<string, string> Build(Settings s)
    {
        var f = new Dictionary<string, string>();
        int msaa = Clamp(s.Msaa, Msaa.Length), tex = Clamp(s.TextureQuality + 1, Texture.Length), ren = Clamp(s.RenderMode, Render.Length), light = Clamp(s.Lighting, Light.Length);
        if (msaa > 0) f["FIntDebugForceMSAASamples"] = new[] { "", "1", "2", "4", "8" }[msaa];
        if (tex > 0) { f["DFFlagTextureQualityOverrideEnabled"] = "True"; f["DFIntTextureQualityOverride"] = (tex - 1).ToString(); }
        if (ren == 1) f["FFlagDebugGraphicsPreferD3D11"] = "True";
        if (ren == 2) f["FFlagDebugGraphicsPreferD3D11FL10"] = "True";
        if (ren == 3) f["FFlagDebugGraphicsPreferVulkan"] = "True";
        if (ren == 4) f["FFlagDebugGraphicsPreferOpenGL"] = "True";
        if (light == 1) f["DFFlagDebugRenderForceTechnologyVoxel"] = "True";
        if (light == 2) f["FFlagDebugForceFutureIsBrightPhase2"] = "True";
        if (light == 3) f["FFlagDebugForceFutureIsBrightPhase3"] = "True";
        if (s.RenderKPixels > 0) f["DFIntDebugDynamicRenderKiloPixels"] = Math.Min(s.RenderKPixels, 100000).ToString();
        if (s.GraySky) f["FFlagDebugSkyGray"] = "True";
        if (s.NoGrass) { f["FIntFRMMinGrassDistance"] = "0"; f["FIntFRMMaxGrassDistance"] = "0"; f["FIntRenderGrassDetailStrands"] = "0"; }
        if (s.LowFrm) f["DFIntDebugFRMQualityLevelOverride"] = "1";
        if (s.NoShadows) f["FIntRenderShadowIntensity"] = "0";
        if (s.NoPostFx) f["FFlagDisablePostFx"] = "True";
        return f;
    }

    // "Texture quality  High" chips for what's changed from Roblox's defaults.
    public static List<string[]> Summary(Settings s)
    {
        var l = new List<string[]>();
        int msaa = Clamp(s.Msaa, Msaa.Length), tex = Clamp(s.TextureQuality + 1, Texture.Length), ren = Clamp(s.RenderMode, Render.Length), light = Clamp(s.Lighting, Light.Length);
        if (msaa > 0) l.Add(new[] { "MSAA", Msaa[msaa] });
        if (tex > 0) l.Add(new[] { "Texture quality", Texture[tex] });
        if (ren > 0) l.Add(new[] { "Rendering", Render[ren] });
        if (light > 0) l.Add(new[] { "Lighting", Light[light] });
        if (s.RenderKPixels > 0) l.Add(new[] { "Render resolution", s.RenderKPixels + " kpx" });
        if (s.GraySky) l.Add(new[] { "Gray sky", "On" });
        if (s.NoGrass) l.Add(new[] { "No grass", "On" });
        if (s.LowFrm) l.Add(new[] { "Lowest FRM", "On" });
        if (s.NoShadows) l.Add(new[] { "No shadows", "On" });
        if (s.NoPostFx) l.Add(new[] { "No post-processing", "On" });
        return l;
    }

    static int Clamp(int v, int n) { return v < 0 || v >= n ? 0 : v; }
}

// Dark menus (tray menu + dropdowns) that follow the theme.
class DarkMenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return Ui.Card; } }
    public override Color ImageMarginGradientBegin { get { return Ui.Card; } }
    public override Color ImageMarginGradientMiddle { get { return Ui.Card; } }
    public override Color ImageMarginGradientEnd { get { return Ui.Card; } }
    public override Color MenuBorder { get { return Ui.Border; } }
    public override Color MenuItemBorder { get { return Ui.Mix(Ui.Card, Ui.Accent, 0.5f); } }
    public override Color MenuItemSelected { get { return Ui.Mix(Ui.Card, Ui.Accent, 0.3f); } }
    public override Color MenuItemSelectedGradientBegin { get { return MenuItemSelected; } }
    public override Color MenuItemSelectedGradientEnd { get { return MenuItemSelected; } }
    public override Color MenuItemPressedGradientBegin { get { return MenuItemSelected; } }
    public override Color MenuItemPressedGradientEnd { get { return MenuItemSelected; } }
    public override Color SeparatorDark { get { return Ui.Border; } }
    public override Color SeparatorLight { get { return Ui.Card; } }
    public override Color CheckBackground { get { return Ui.Mix(Ui.Card, Ui.Accent, 0.4f); } }
    public override Color CheckSelectedBackground { get { return Ui.Mix(Ui.Card, Ui.Accent, 0.5f); } }
    public override Color CheckPressedBackground { get { return CheckSelectedBackground; } }
}

static class DarkMenu
{
    public static readonly ToolStripProfessionalRenderer Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()) { RoundedEdges = false };

    public static void Style(ToolStrip m)
    {
        m.Renderer = Renderer;
        m.ForeColor = Ui.Text;
        foreach (ToolStripItem i in m.Items)
        {
            i.ForeColor = Ui.Text;
            var mi = i as ToolStripMenuItem;
            if (mi != null && mi.HasDropDownItems) Style(mi.DropDown);
        }
    }
}

// A pill that opens a dark menu of choices.
class Dropdown : Pill
{
    readonly string[] options;
    int index;
    public event EventHandler Changed;
    public int Index { get { return index; } }

    public Dropdown(string[] options, int index) : base("", false)
    {
        this.options = options;
        this.index = index < 0 || index >= options.Length ? 0 : index;
        Text = options[this.index] + "   \u25BE";
    }

    protected override void OnClick(EventArgs e)
    {
        var m = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, Font = Ui.Body };
        for (int i = 0; i < options.Length; i++)
        {
            int k = i;
            var it = new ToolStripMenuItem(options[i]) { Checked = i == index, AutoSize = false, Width = Math.Max(Width, 160), Height = 30 };
            it.Click += delegate { index = k; Text = options[k] + "   \u25BE"; if (Changed != null) Changed(this, EventArgs.Empty); };
            m.Items.Add(it);
        }
        DarkMenu.Style(m);
        m.Closed += delegate { BeginInvoke((Action)m.Dispose); };
        m.Show(this, new Point(0, Height + 2));
        base.OnClick(e);
    }
}

// ================= the pages and the glue =================
partial class MainForm
{
    readonly RobloxLogs logs = new RobloxLogs();
    Stats stats;
    DiscordRpc discord;
    string discordSent;
    DateTime nextSecond, nextStatsSave, nextDiscordResend, rejoinAt, nextLabels;
    GameSession rejoinFor, alertFor;
    volatile int fgPid;
    int lastFgPid;
    Label gameInfo, modsInfo, clickStats, discordInfo;
    TableView serverList, windowList, modList, timeTable, moveTable;
    FieldBox placeBox;
    List<string> serverIds = new List<string>();
    long serverPlace;
    Slider cpsSlider;
    Action<bool> setClickMode;
    FieldBox keysField;
    Toggle startupToggle;

    // ---------- startup / shutdown ----------
    void StartExtras()
    {
        stats = Stats.Load();
        discord = new DiscordRpc { AppId = S.DiscordAppId };
        GameInfo.Loaded = () => Post(() => { RefreshGameInfo(); UpdateDiscord(true); });
        logs.Changed = (s, ev) => Post(() => OnGameEvent(s, ev));
        Background(() => { while (true) { try { logs.Poll(); } catch { } Thread.Sleep(1000); } });
        var bg = new Thread(BackgroundWindowsLoop) { IsBackground = true };
        bg.SetApartmentState(ApartmentState.MTA);
        bg.Start();
        if (Startup.Enabled()) Startup.Set(true); // fixes the path if Midnight.exe moved
        tray.BalloonTipClicked += delegate
        {
            if (alertFor != null) { var s = alertFor; alertFor = null; Rejoin(s); }
            else if (lastShot != null && File.Exists(lastShot)) Process.Start("explorer.exe", "/select,\"" + lastShot + "\"");
        };
    }

    void StopExtras()
    {
        stopBackground = true;
        RestoreBackgroundWindows();
        if (S.WindowLabels) LabelWindows(false);
        if (discord != null) discord.Set(null);
        if (stats != null) try { stats.Save(); } catch { }
    }

    void ExtraTrayItems(ContextMenuStrip menu, int at)
    {
        var rejoin = new ToolStripMenuItem("Rejoin last server", null, delegate { Rejoin(null); });
        var windows = new ToolStripMenuItem("Roblox windows");
        var tile = new ToolStripMenuItem("Tile Roblox windows", null, delegate { TileWindows(true); });
        menu.Items.Insert(at, rejoin);
        menu.Items.Insert(at + 1, windows);
        menu.Items.Insert(at + 2, tile);
        menu.Opening += delegate
        {
            rejoin.Enabled = LastGame() != null;
            windows.DropDownItems.Clear();
            foreach (var w in RobloxWindows())
            {
                var h = w.Value;
                windows.DropDownItems.Add(Win.Title(h), null, delegate { Native.ShowWindow(h, 9); Native.SetForegroundWindow(h); });
            }
            windows.Enabled = tile.Enabled = windows.DropDownItems.Count > 0;
            DarkMenu.Style(menu);
        };
    }

    // Every 50-150 ms from Tick; the heavier work runs once a second.
    void TickExtras(DateTime now, IntPtr fg)
    {
        if (fg != IntPtr.Zero)
        {
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            fgPid = robloxFocused ? (int)pid : 0;
        }
        if (robloxFocused && fgPid != lastFgPid)
        {
            var s = SessionFor(fgPid);
            if (s != null && s.UniverseId > 0) SwitchProfile(s.UniverseId); // each Roblox window uses its game's profile
            UpdateDiscord(false);
        }
        lastFgPid = robloxFocused ? fgPid : lastFgPid;

        if (rejoinFor != null && now >= rejoinAt)
        {
            var s = rejoinFor;
            rejoinFor = null;
            if (s.Pid != 0) try { using (var p = Process.GetProcessById(s.Pid)) if (p.ProcessName == "RobloxPlayerBeta") p.Kill(); } catch { }
            Rejoin(s, false);
        }

        if (now < nextSecond) return;
        double dt = nextSecond == default(DateTime) ? 1 : Math.Min(5, (now - nextSecond).TotalSeconds + 1);
        nextSecond = now.AddSeconds(1);

        // stats: time in each game (once per game, however many windows), and clicking speed
        var games = new HashSet<long>();
        lock (logs.Sync) foreach (var s in logs.Sessions.Values) if (s.Joined && s.UniverseId > 0) games.Add(s.UniverseId);
        foreach (var u in games) stats.AddTime(u, GameInfo.Name(u), dt, now);
        int cps = Cps();
        if (cps > 0) { stats.CpsSum += cps; stats.CpsSamples++; stats.TopCps = Math.Max(stats.TopCps, cps); }
        if (now >= nextStatsSave) { nextStatsSave = now.AddMinutes(1); try { stats.Save(); } catch { } }

        if (S.WindowLabels && now >= nextLabels) { nextLabels = now.AddSeconds(3); LabelWindows(true); } // finding window handles isn't free
        if (S.DiscordOn && now >= nextDiscordResend) { nextDiscordResend = now.AddSeconds(60); UpdateDiscord(true); } // also picks Discord up if it starts later

        if (Visible)
        {
            RefreshGameInfo();
            if (windowList != null && windowList.Parent.Parent.Visible) RefreshWindowList();
            if (timeTable != null && timeTable.Parent.Parent.Visible) RefreshStats();
        }
    }

    // ---------- games ----------
    GameSession LastGame() { lock (logs.Sync) return logs.Last; }

    GameSession SessionFor(int pid)
    {
        if (pid == 0) return null;
        lock (logs.Sync)
        {
            foreach (var s in logs.Sessions.Values) if (s.Pid == pid && s.InGame) return s;
            foreach (var s in logs.Sessions.Values) if (s.Pid == 0 && s.InGame) RobloxLogs.Alive(s); // maps the log to its window
            foreach (var s in logs.Sessions.Values) if (s.Pid == pid && s.InGame) return s;
        }
        return null;
    }

    // The game the focused Roblox window is in, else the last one joined.
    GameSession CurrentGame()
    {
        var s = robloxFocused ? SessionFor(fgPid) : null;
        if (s != null) return s;
        var last = LastGame();
        return last != null && last.Joined ? last : null;
    }

    string GameLabel(GameSession s) { var n = s == null ? null : GameInfo.Name(s.UniverseId); return n ?? (s == null ? "your game" : "place " + s.PlaceId); }

    void OnGameEvent(GameSession s, string ev)
    {
        if (ev == "joined")
        {
            GameInfo.Get(s.UniverseId);
            if (robloxFocused && SessionFor(fgPid) == s || RobloxCount() == 1) SwitchProfile(s.UniverseId);
            UpdateDiscord(true);
        }
        else if (ev == "left") UpdateDiscord(true);
        else if (ev == "dropped" || ev == "closed")
        {
            UpdateDiscord(true);
            string what = ev == "dropped" ? "Disconnected from " + GameLabel(s) : "Roblox closed while in " + GameLabel(s);
            if (S.AlertDrop)
            {
                SystemSounds.Exclamation.Play();
                alertFor = s;
                tray.ShowBalloonTip(8000, what, S.AutoRejoin ? "Rejoining in " + S.RejoinDelay + " seconds." : "Click here to rejoin.", ToolTipIcon.Warning);
                Webhook("Midnight: " + what + " (" + DateTime.Now.ToString("t") + ")" + (S.AutoRejoin ? ", rejoining." : "."));
            }
            if (S.AutoRejoin) { rejoinFor = s; rejoinAt = DateTime.Now.AddSeconds(S.RejoinDelay); }
        }
    }

    void Rejoin(GameSession s, bool sameServer = true)
    {
        if (s == null) s = LastGame();
        if (s == null) { MessageBox.Show(this, "Join a game first: Midnight remembers the last server you were in.", "Midnight"); return; }
        var info = GameInfo.Get(s.UniverseId);
        long root = info != null && info.RootPlace > 0 ? info.RootPlace : s.PlaceId;
        // A place you teleported into usually can't be joined directly, so that goes through the game's start place.
        StartLaunch(Links.Join(root, sameServer && root == s.PlaceId ? s.JobId : null), false);
    }

    void Webhook(string text)
    {
        string url = S.Webhook;
        if (!ValidWebhook(url)) return;
        Background(() =>
        {
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.ContentType] = "application/json";
                    wc.Encoding = Encoding.UTF8;
                    wc.UploadString(url, new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                        { "content", text.Length > 1900 ? text.Substring(0, 1900) : text },
                        { "allowed_mentions", new Dictionary<string, object> { { "parse", new object[0] } } } })); // a game called "@everyone" can't ping anyone
                }
            }
            catch { }
        });
    }

    public static bool ValidWebhook(string url)
    {
        return url != null && Regex.IsMatch(url, @"^https://(ptb\.|canary\.)?discord(app)?\.com/api/webhooks/\d{1,25}/[A-Za-z0-9_\-]{1,100}$");
    }

    // ---------- per-game profiles ----------
    void SwitchProfile(long universe)
    {
        int i = S.Areas.FindIndex(a => a.UniverseId == universe);
        if (i < 0 || i == S.ActiveArea) return;
        S.SnapshotProfile();
        S.ActiveArea = i;
        S.LoadProfile(S.Areas[i]);
        ApplyProfileUi();
        Moves.Clear();
        RefreshGames();
        S.Save();
    }

    void ApplyProfileUi()
    {
        clickKey = App.ParseKey(S.ClickKey);
        if (cpsSlider != null) { cpsSlider.Value = S.Cps; cpsBig.Text = S.Cps.ToString(); }
        if (setClickMode != null) setClickMode(S.ClickHold);
        if (keysField != null) keysField.Box.Text = S.Keys;
        overlay.Location = new Point(S.OverlayX, S.OverlayY);
        keyOverlay.Location = new Point(S.KeysX, S.KeysY);
        keyOverlay.Dirty();
    }

    void LinkAreaToGame(Area a, IntPtr window)
    {
        uint pid;
        Native.GetWindowThreadProcessId(window, out pid);
        var s = SessionFor((int)pid) ?? CurrentGame();
        if (s == null || s.UniverseId <= 0) return;
        a.UniverseId = s.UniverseId;
        var name = GameInfo.Name(s.UniverseId);
        if (name != null) { a.GameName = name; if (a.Name == "My game" || a.Name.StartsWith("Game ")) a.Name = name; }
    }

    // ---------- Servers page ----------
    void BuildServers()
    {
        var p = Page("\uE774", "Servers", "Rejoin, join links, find an emptier server, and get told when you disconnect.");
        var cur = AddCard(p, "Current game", 32, 104, 716, 132);
        gameInfo = Txt(cur, "", 18, 40, 680, Ui.Body, Ui.Dim);
        gameInfo.Height = 24;
        Button(cur, "Rejoin", true, 18, 74, 130, 40, () => Rejoin(null));
        Button(cur, "Copy server link", false, 160, 74, 160, 40, () =>
        {
            var s = LastGame();
            if (s == null) return;
            Clipboard.SetText("https://www.roblox.com/games/start?placeId=" + s.PlaceId + "&gameInstanceId=" + s.JobId);
            gameInfo.Text = "Copied. Friends can open that link to join your server.";
        });
        Button(cur, "Game page", false, 332, 74, 130, 40, () => { var s = LastGame(); if (s != null) Process.Start("https://www.roblox.com/games/" + s.PlaceId); });

        var link = AddCard(p, "Join a link", 32, 250, 716, 104);
        var paste = Put(link, new FieldBox(false), 18, 46, 540, 38);
        var joinLink = Button(link, "Join", true, 570, 46, 128, 38, null);
        Txt(link, "", 0, 0, 1, Ui.Small, Ui.Dim);
        joinLink.Click += delegate
        {
            var uri = Links.FromPaste(paste.Box.Text);
            if (uri == null) { MessageBox.Show(this, "Paste a roblox.com game, private server or share link.", "Midnight"); return; }
            StartLaunch(uri, false);
        };

        var pick = AddCard(p, "Server picker", 32, 368, 400, 332);
        placeBox = Put(pick, new FieldBox(false), 18, 44, 220, 36);
        Button(pick, "Load servers", false, 248, 44, 134, 36, LoadServers);
        serverList = Put(pick, new TableView { Headers = new[] { "PLAYERS", "PING", "" }, Widths = new[] { 0.45f, 0.35f, 0.2f }, Selectable = true,
            Empty = "Paste a game link or place ID (your current game is filled in), then Load servers. Emptiest first." }, 18, 90, 364, 184);
        serverList.Activated += delegate { JoinPicked(); };
        Button(pick, "Join selected", true, 18, 282, 170, 36, JoinPicked);
        Button(pick, "Join emptiest", false, 198, 282, 184, 36, () => { if (serverIds.Count > 0) { serverList.Selected = 0; JoinPicked(); } });

        var alert = AddCard(p, "Disconnect alert", 446, 368, 302, 332);
        int y = 44;
        y = Row(alert, y, "Alert me", "Sound + popup when Roblox disconnects or crashes.", Tog(S.AlertDrop, on => S.AlertDrop = on));
        y = Row(alert, y, "Auto-rejoin", "Closes the dead window and joins again.", Tog(S.AutoRejoin, on => S.AutoRejoin = on));
        y = Row(alert, y, "Wait", null, SliderBox(3, 60, S.RejoinDelay, v => v + "s", v => S.RejoinDelay = v, 160));
        Txt(alert, "Discord webhook (optional)", 18, y - 6, 260, Ui.Bold, Ui.Text);
        var hook = Put(alert, new FieldBox(false), 18, y + 18, 266, 34);
        hook.Box.Text = S.Webhook ?? "";
        hook.Box.UseSystemPasswordChar = true; // a webhook URL lets anyone post to that channel
        hook.Box.TextChanged += delegate { S.Webhook = hook.Box.Text.Trim(); hook.BackColor = S.Webhook.Length == 0 || ValidWebhook(S.Webhook) ? Ui.Field : Color.FromArgb(70, 30, 34); };
    }

    void RefreshGameInfo()
    {
        if (gameInfo == null) return;
        var s = CurrentGame() ?? LastGame();
        if (s == null) { gameInfo.Text = "No game yet. Join one and it shows up here."; return; }
        gameInfo.Text = (s.Joined ? "In " : "Last: ") + GameLabel(s) + "   \u00B7   place " + s.PlaceId + "   \u00B7   server " + (s.JobId ?? "?").Substring(0, Math.Min(8, (s.JobId ?? "?").Length));
        if (placeBox != null && placeBox.Box.Text.Length == 0) placeBox.Box.Text = s.PlaceId.ToString();
    }

    void LoadServers()
    {
        long place = Links.PlaceFrom(placeBox.Box.Text);
        if (place <= 0) { MessageBox.Show(this, "Paste a game link or a place ID.", "Midnight"); return; }
        serverList.Empty = "Loading...";
        serverList.SetRows(new List<string[]>());
        Background(() =>
        {
            var rows = new List<string[]>();
            var ids = new List<string>();
            string error = null;
            try
            {
                var data = (object[])((Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
                    Installer.Http("https://games.roblox.com/v1/games/" + place + "/servers/Public?sortOrder=Asc&excludeFullGames=true&limit=100", 10000)))["data"];
                foreach (Dictionary<string, object> d in data.OrderBy(x => Convert.ToInt32(((Dictionary<string, object>)x)["playing"] ?? 0)))
                {
                    var id = d["id"] as string;
                    if (id == null) continue;
                    object ping;
                    ids.Add(id);
                    rows.Add(new[] { d["playing"] + " / " + d["maxPlayers"], d.TryGetValue("ping", out ping) && ping != null ? ping + " ms" : "?", "" });
                }
            }
            catch (Exception e) { error = e.Message; }
            Post(() =>
            {
                serverIds = ids;
                serverPlace = place;
                serverList.Empty = error != null ? "Couldn't load servers: " + error : "No public servers with space right now. Some games (like ones with a lobby) only have 1-player servers here.";
                serverList.Selected = -1;
                serverList.SetRows(rows);
            });
        });
    }

    void JoinPicked()
    {
        if (serverList.Selected < 0 || serverList.Selected >= serverIds.Count) return;
        StartLaunch(Links.Join(serverPlace, serverIds[serverList.Selected]), false);
    }

    // ---------- Windows page ----------
    void BuildWindows()
    {
        var p = Page("\uE737", "Windows", "Name, arrange and quiet your Roblox windows, and capture them.");
        var w = AddCard(p, "Roblox windows", 32, 104, 716, 250);
        windowList = Put(w, new TableView { Headers = new[] { "WINDOW", "GAME", "" }, Widths = new[] { 0.4f, 0.5f, 0.1f }, Empty = "No Roblox open." }, 18, 44, 680, 120);
        Button(w, "Tile windows", true, 18, 180, 150, 40, () => TileWindows(true));
        Button(w, "Stack", false, 180, 180, 110, 40, () => TileWindows(false));
        var labels = Tog(S.WindowLabels, on => { S.WindowLabels = on; LabelWindows(on); });
        Txt(w, "Label windows", 330, 184, 200, Ui.Bold, Ui.Text);
        Txt(w, "Roblox 1 - game name", 330, 204, 220, Ui.Small, Ui.Dim);
        Put(w, labels, 650, 188, labels.Width, labels.Height);

        var bgc = AddCard(p, "Background windows", 32, 368, 350, 272);
        int y = 44;
        y = Row(bgc, y, "Low-resource mode", "Roblox windows you're not in get less CPU, so they use less power and heat. Only with 2+ Roblox open.", Tog(S.LowResource, on => S.LowResource = on));
        y = Row(bgc, y, "Mute background", "Only the Roblox window you're in plays sound. Only with 2+ Roblox open.", Tog(S.MuteBackground, on => S.MuteBackground = on));

        var cap = AddCard(p, "Capture", 396, 368, 352, 272);
        y = 44;
        y = Row(cap, y, "Screenshot key", "Saves the Roblox window to Pictures\\Midnight.", HotkeyBox(S.ShotKey, k => S.ShotKey = k));
        y = Row(cap, y, "Clip key", "Saves the last 30 s with Windows' Game Bar.", HotkeyBox(S.ClipKey, k => S.ClipKey = k));
        Button(cap, "Open folder", false, 18, y, 140, 36, () => { Directory.CreateDirectory(ShotDir); Process.Start("explorer.exe", "\"" + ShotDir + "\""); });
        Button(cap, "Game Bar settings", false, 168, y, 166, 36, () => Process.Start("ms-settings:gaming-gamedvr"));
    }

    FieldBox HotkeyBox(string value, Action<string> set)
    {
        var key = new FieldBox(false) { Size = new Size(110, 36) };
        key.Box.Text = value;
        key.Box.ReadOnly = true;
        key.Box.BackColor = Ui.Field;
        key.Box.KeyDown += (s, e) =>
        {
            string k = e.KeyCode == Keys.Escape || e.KeyCode == Keys.Back || e.KeyCode == Keys.Delete ? "None" : e.KeyCode.ToString();
            key.Box.Text = k;
            set(k);
            hotkeys = null;
            e.SuppressKeyPress = true;
        };
        return key;
    }

    List<KeyValuePair<int, IntPtr>> RobloxWindows()
    {
        var list = new List<KeyValuePair<int, IntPtr>>();
        var procs = Process.GetProcessesByName("RobloxPlayerBeta");
        foreach (var p in procs.OrderBy(x => { try { return x.StartTime; } catch { return DateTime.MaxValue; } }))
            if (p.MainWindowHandle != IntPtr.Zero) list.Add(new KeyValuePair<int, IntPtr>(p.Id, p.MainWindowHandle));
        foreach (var p in procs) p.Dispose();
        return list;
    }

    void LabelWindows(bool on)
    {
        var wins = RobloxWindows();
        for (int i = 0; i < wins.Count; i++)
        {
            string want = "Roblox";
            if (on)
            {
                var s = SessionFor(wins[i].Key);
                var name = s == null ? null : GameInfo.Name(s.UniverseId);
                want = "Roblox " + (i + 1) + (name != null ? " - " + name : "");
            }
            if (Win.Title(wins[i].Value) != want) Win.SetWindowText(wins[i].Value, want);
        }
    }

    void RefreshWindowList()
    {
        var rows = new List<string[]>();
        foreach (var w in RobloxWindows())
        {
            var s = SessionFor(w.Key);
            rows.Add(new[] { Win.Title(w.Value), s == null ? "Menu" : GameLabel(s), w.Key == fgPid && robloxFocused ? "\u25CF" : "" });
        }
        windowList.SetRows(rows);
    }

    // Tile: a grid filling the screen. Stack: cascaded at a normal size.
    void TileWindows(bool grid)
    {
        var wins = RobloxWindows();
        if (wins.Count == 0) return;
        var area = Screen.FromHandle(wins[0].Value).WorkingArea;
        int cols = (int)Math.Ceiling(Math.Sqrt(wins.Count)), rows = (int)Math.Ceiling(wins.Count / (double)cols);
        for (int i = 0; i < wins.Count; i++)
        {
            var h = wins[i].Value;
            Native.ShowWindow(h, 9);
            if (grid)
            {
                int w = area.Width / cols, ht = area.Height / rows;
                Win.MoveWindow(h, area.Left + (i % cols) * w, area.Top + (i / cols) * ht, w, ht, true);
            }
            else Win.MoveWindow(h, area.Left + 40 + i * 40, area.Top + 40 + i * 40, Math.Min(1280, area.Width - 200), Math.Min(760, area.Height - 200), true);
        }
    }

    // ---------- background throttle + mute (own thread, a few times a second) ----------
    volatile bool stopBackground;
    readonly Dictionary<int, IntPtr> throttled = new Dictionary<int, IntPtr>(); // pid -> original CPU affinity
    readonly Dictionary<int, bool> muted = new Dictionary<int, bool>();
    DateTime nextMuteRefresh;

    void BackgroundWindowsLoop()
    {
        while (!stopBackground)
        {
            bool idle;
            lock (throttled) idle = !S.LowResource && !S.MuteBackground && throttled.Count == 0 && !muted.Values.Any(m => m);
            if (idle) { muted.Clear(); Thread.Sleep(1000); continue; } // both features off: don't even list processes
            try
            {
                var procs = Process.GetProcessesByName("RobloxPlayerBeta");
                int fgp = fgPid;
                bool many = procs.Length >= 2;
                var want = new Dictionary<int, bool>();
                foreach (var p in procs)
                {
                    bool background = many && p.Id != fgp;
                    lock (throttled)
                    {
                        bool isThrottled = throttled.ContainsKey(p.Id);
                        if (S.LowResource && background && !isThrottled) Throttle(p, true);
                        else if ((!S.LowResource || !background) && isThrottled) Throttle(p, false);
                    }
                    want[p.Id] = S.MuteBackground && background;
                    p.Dispose();
                }
                lock (throttled) foreach (var gone in throttled.Keys.Where(k => !want.ContainsKey(k)).ToList()) throttled.Remove(gone);
                bool changed = want.Count != muted.Count || want.Any(x => { bool m; return !muted.TryGetValue(x.Key, out m) || m != x.Value; });
                if (changed || DateTime.Now >= nextMuteRefresh)
                {
                    nextMuteRefresh = DateTime.Now.AddSeconds(3); // Roblox may open new audio sessions later
                    if (changed || want.Values.Any(v => v)) AppAudio.Apply(want);
                    muted.Clear();
                    foreach (var x in want) muted[x.Key] = x.Value;
                }
            }
            catch { }
            Thread.Sleep(300);
        }
    }

    // Lower priority, one CPU core and Windows' efficiency mode: the window keeps running, just slower.
    void Throttle(Process p, bool on)
    {
        try
        {
            var info = new Win.Throttle { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u };
            if (on)
            {
                var mask = p.ProcessorAffinity;
                long m = mask.ToInt64(), top = 1;
                for (long b = 1L << 62; b > 0; b >>= 1) if ((m & b) != 0) { top = b; break; }
                p.PriorityClass = ProcessPriorityClass.Idle;
                p.ProcessorAffinity = (IntPtr)top;
                Win.SetProcessInformation(p.Handle, 4, ref info, 12);
                throttled[p.Id] = mask;
            }
            else
            {
                IntPtr mask;
                if (throttled.TryGetValue(p.Id, out mask)) p.ProcessorAffinity = mask;
                p.PriorityClass = ProcessPriorityClass.Normal;
                Win.SetProcessInformation(p.Handle, 4, ref info, 12);
                throttled.Remove(p.Id);
            }
        }
        catch { if (on) throttled[p.Id] = IntPtr.Zero; } // Windows refused: don't keep retrying this window
    }

    void RestoreBackgroundWindows()
    {
        lock (throttled)
            foreach (var pid in throttled.Keys.ToList())
                try { using (var p = Process.GetProcessById(pid)) if (p.ProcessName == "RobloxPlayerBeta") Throttle(p, false); } catch { }
        try
        {
            var all = new Dictionary<int, bool>();
            foreach (var pid in muted.Keys) all[pid] = false;
            if (all.Count > 0)
            {
                var t = new Thread(() => { try { AppAudio.Apply(all); } catch { } });
                t.SetApartmentState(ApartmentState.MTA);
                t.Start();
                t.Join(2000);
            }
        }
        catch { }
    }

    // ---------- screenshot + clip keys (called from the keyboard hook: just queue the work) ----------
    Dictionary<Keys, Action> hotkeys;
    string lastShot;
    static string ShotDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Midnight"); } }

    void ExtraKey(Keys k)
    {
        if (!robloxFocused) return;
        if (hotkeys == null)
        {
            hotkeys = new Dictionary<Keys, Action>();
            var shot = App.ParseKey(S.ShotKey);
            var clip = App.ParseKey(S.ClipKey);
            if (shot != Keys.None) hotkeys[shot] = Screenshot;
            if (clip != Keys.None && clip != shot) hotkeys[clip] = Clip;
        }
        Action a;
        if (hotkeys.TryGetValue(k, out a)) BeginInvoke(a);
    }

    void Screenshot()
    {
        var h = robloxWindow;
        Native.RECT r;
        if (h == IntPtr.Zero || !Win.GetWindowRect(h, out r) || r.R <= r.L || r.B <= r.T) return;
        var client = Native.ClientArea(h);
        using (var bmp = new Bitmap(r.R - r.L, r.B - r.T, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                var dc = g.GetHdc();
                bool ok = Win.PrintWindow(h, dc, 2); // 2 = whole content, works for DirectX windows
                g.ReleaseHdc(dc);
                if (!ok || Blank(bmp)) g.CopyFromScreen(r.L, r.T, 0, 0, bmp.Size); // overlays are hidden from captures
            }
            var crop = new Rectangle(client.X - r.L, client.Y - r.T, client.Width, client.Height);
            crop.Intersect(new Rectangle(Point.Empty, bmp.Size));
            Directory.CreateDirectory(ShotDir);
            lastShot = Path.Combine(ShotDir, "Roblox " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".png");
            using (var c = crop.Width > 0 && crop.Height > 0 ? bmp.Clone(crop, bmp.PixelFormat) : (Bitmap)bmp.Clone()) c.Save(lastShot, ImageFormat.Png);
        }
        alertFor = null;
        tray.ShowBalloonTip(2000, "Screenshot saved", Path.GetFileName(lastShot) + " (click to show)", ToolTipIcon.None);
    }

    static bool Blank(Bitmap b)
    {
        for (int i = 1; i < 10; i++) if (b.GetPixel(b.Width * i / 10, b.Height / 2).ToArgb() != Color.Black.ToArgb()) return false;
        return true;
    }

    // Windows' Game Bar already records the last 30 s when Background recording is on: press its shortcut, Win+Alt+G.
    void Clip()
    {
        const int up = 2;
        Win.keybd_event(0x5B, 0, 0, UIntPtr.Zero); Win.keybd_event(0x12, 0, 0, UIntPtr.Zero); Win.keybd_event(0x47, 0, 0, UIntPtr.Zero);
        Win.keybd_event(0x47, 0, up, UIntPtr.Zero); Win.keybd_event(0x12, 0, up, UIntPtr.Zero); Win.keybd_event(0x5B, 0, up, UIntPtr.Zero);
    }

    // ---------- Discord ----------
    void UpdateDiscord(bool force)
    {
        if (discord == null) return;
        discord.AppId = S.DiscordAppId;
        var s = S.DiscordOn ? CurrentGame() : null;
        Dictionary<string, object> activity = null;
        if (s != null && s.Joined)
        {
            int windows = RobloxCount();
            var info = GameInfo.Get(s.UniverseId);
            string name = Cut(info != null && info.Name != null ? info.Name : "Roblox", 100);
            activity = new Dictionary<string, object> {
                { "details", "Playing " + name },
                { "state", windows > 1 ? windows + " Roblox windows" : "In a server" },
                { "timestamps", new Dictionary<string, object> { { "start", (long)(s.JoinedAt.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalSeconds } } } };
            if (info != null && info.Icon != null) activity["assets"] = new Dictionary<string, object> { { "large_image", info.Icon }, { "large_text", name } };
            if (S.DiscordJoin) activity["buttons"] = new object[] { new Dictionary<string, object> {
                { "label", "Join server" }, { "url", "https://www.roblox.com/games/start?placeId=" + s.PlaceId + "&gameInstanceId=" + s.JobId } } };
        }
        string key = activity == null ? "" : new JavaScriptSerializer().Serialize(activity);
        if (!force && key == discordSent) return;
        discordSent = key;
        discord.Set(activity);
    }

    static string Cut(string s, int max) { return s.Length > max ? s.Substring(0, max - 1) + "\u2026" : s; }

    // ---------- Mods page ----------
    void BuildMods()
    {
        var p = Page("\uE771", "Mods", "Swap Roblox's sounds, cursors, fonts and textures. Reapplied on every launch, so updates never undo them.");
        var how = AddCard(p, "How it works", 32, 104, 716, 214);
        Txt(how, "Put files in the Mods folder with the same path they have inside Roblox. For example:\n" +
            "    Mods\\content\\sounds\\ouch.ogg  (death sound)\n" +
            "    Mods\\content\\textures\\Cursors\\KeyboardMouse\\ArrowCursor.png  (cursor)\n" +
            "Only sounds, images, fonts and models in content folders are used. Programs and scripts are blocked.\n" +
            "Remove a file to get Roblox's original back. Changes apply the next time Roblox launches.", 18, 40, 680, Ui.Small, Ui.Dim);
        Button(how, "Open Mods folder", true, 18, 160, 170, 36, () => { Directory.CreateDirectory(Installer.ModsDir); Process.Start("explorer.exe", "\"" + Installer.ModsDir + "\""); });
        Button(how, "Refresh", false, 200, 160, 110, 36, RefreshMods);

        var list = AddCard(p, "Your mods", 32, 332, 460, 368);
        modList = Put(list, new TableView { Headers = new[] { "FILE", "SIZE" }, Widths = new[] { 0.8f, 0.2f }, Empty = "No mods yet." }, 18, 44, 424, 306);

        var presets = AddCard(p, "Quick presets", 506, 332, 242, 368);
        modsInfo = Txt(presets, "Uses files from Roblox's own folder.", 18, 40, 206, Ui.Small, Ui.Dim);
        Button(presets, "Death sound: oof", false, 18, 84, 206, 38, () => TogglePreset(@"content\sounds\oof.ogg", @"content\sounds\ouch.ogg"));
        Txt(presets, "Swaps the death sound for the oof.ogg file Roblox ships. Press again to undo.", 18, 130, 206, Ui.Small, Ui.Dim);
        RefreshMods();
    }

    void TogglePreset(string from, string to)
    {
        var target = Path.Combine(Installer.ModsDir, to);
        if (File.Exists(target)) File.Delete(target);
        else
        {
            var dir = Installer.Installed();
            var src = dir == null ? null : Path.Combine(dir, from + Installer.OrigSuffix);
            if (src == null || !File.Exists(src)) src = dir == null ? null : Path.Combine(dir, from);
            if (src == null || !File.Exists(src)) { modsInfo.Text = "Install Roblox first (press Play once)."; return; }
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(src, target, true);
        }
        RefreshMods();
    }

    void RefreshMods()
    {
        var rows = new List<string[]>();
        if (Directory.Exists(Installer.ModsDir))
            foreach (var f in Directory.GetFiles(Installer.ModsDir, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(Installer.ModsDir.Length + 1);
                rows.Add(new[] { rel, Installer.ModAllowed(rel) ? Math.Max(1, new FileInfo(f).Length / 1024) + " KB" : "blocked" });
            }
        modList.SetRows(rows);
    }

    // ---------- Stats page ----------
    void BuildStats()
    {
        var p = Page("\uE9D2", "Stats", "Kept on this PC only.");
        var time = AddCard(p, "Time played", 32, 104, 716, 290);
        timeTable = Put(time, new TableView { Headers = new[] { "GAME", "TODAY", "THIS WEEK", "ALL TIME" }, Widths = new[] { 0.46f, 0.18f, 0.18f, 0.18f }, Empty = "Play a game and it shows up here." }, 18, 44, 680, 230);
        var moves = AddCard(p, "Most used moves", 32, 408, 400, 232);
        moveTable = Put(moves, new TableView { Headers = new[] { "MOVE", "USES" }, Widths = new[] { 0.75f, 0.25f }, Empty = "Moves count when their cooldown starts." }, 18, 44, 364, 172);
        var click = AddCard(p, "Clicking", 446, 408, 302, 232);
        clickStats = Txt(click, "", 18, 44, 266, Ui.Body, Ui.Text);
        clickStats.Height = 110;
        Button(click, "Reset stats", false, 18, 176, 130, 36, () =>
        {
            if (MessageBox.Show(this, "Delete all stats? This can't be undone.", "Midnight", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            stats = new Stats();
            stats.Save();
            RefreshStats();
        });
    }

    void RefreshStats()
    {
        if (stats == null) return;
        var rows = stats.TimeRows(DateTime.Now);
        if (rows.Count > 8) rows = rows.Take(8).ToList();
        timeTable.SetRows(rows);
        moveTable.SetRows(stats.Moves.OrderByDescending(x => x.Value).Take(6).Select(x => new[] { x.Key, x.Value.ToString() }).ToList());
        clickStats.Text = "Average speed   " + (stats.CpsSamples == 0 ? "-" : (stats.CpsSum / stats.CpsSamples).ToString("0.0") + " CPS") +
            "\nTop speed          " + (stats.TopCps == 0 ? "-" : stats.TopCps + " CPS") +
            "\nTotal clicks        " + stats.Clicks.ToString("N0");
    }

    // ---------- Graphics page ----------
    FlowLayoutPanel gfxChips;
    Label gfxCount;

    void BuildGraphics()
    {
        var p = Page("\uE7F4", "Graphics", "Roblox's graphics flags: look better, or run faster. Applies the next time Roblox launches.");
        gfxCount = Put(p, new Label { ForeColor = Ui.Dim, BackColor = Ui.Bg, Font = Ui.Small, TextAlign = ContentAlignment.MiddleRight }, 560, 30, 120, 22);
        var on = Tog(S.GfxOn, v => { S.GfxOn = v; GraphicsChanged(); });
        Put(p, on, 748 - on.Width, 30, on.Width, on.Height);

        var cur = AddCard(p, "Current settings", 32, 104, 716, 96);
        gfxChips = Put(cur, new FlowLayoutPanel { BackColor = Ui.Card, WrapContents = true }, 18, 42, 680, 44);

        var gp = AddCard(p, "Graphics and performance", 32, 214, 716, 294);
        int w = (716 - 36 - 24) / 3;
        GfxChoice(gp, 18, 44, w, "MSAA (anti-aliasing)", "Lower = faster but jaggier edges.", GraphicsFlags.Msaa, S.Msaa, v => S.Msaa = v);
        GfxChoice(gp, 18 + w + 12, 44, w, "Texture quality", "Forces one texture detail level. Lowest = best performance.", GraphicsFlags.Texture, S.TextureQuality + 1, v => S.TextureQuality = v - 1);
        GfxChoice(gp, 18 + 2 * (w + 12), 44, w, "Rendering mode", "Graphics backend. Change only if you get glitches or crashes.", GraphicsFlags.Render, S.RenderMode, v => S.RenderMode = v);
        GfxChoice(gp, 18, 166, w, "Lighting technology", "Voxel is cheapest (best FPS); Future is prettiest.", GraphicsFlags.Light, S.Lighting, v => S.Lighting = v);
        var cell = Put(gp, new Card(null), 18 + w + 12, 166, w, 114);
        Txt(cell, "Render resolution", 14, 10, w - 28, Ui.Bold, Ui.Text);
        Txt(cell, "Blank = default. Lower = faster; 10 is very low.", 14, 32, w - 28, Ui.Small, Ui.Dim);
        var kpx = Put(cell, new FieldBox(false), 14, 72, w - 28, 32);
        kpx.Box.Text = S.RenderKPixels > 0 ? S.RenderKPixels.ToString() : "";
        kpx.Box.TextChanged += delegate
        {
            int v;
            string t = kpx.Box.Text.Trim();
            bool ok = t.Length == 0 || (int.TryParse(t, out v) && v > 0 && v <= 100000);
            kpx.BackColor = ok ? Ui.Field : Color.FromArgb(70, 30, 34);
            if (ok) { S.RenderKPixels = t.Length == 0 ? 0 : int.Parse(t); GraphicsChanged(); }
        };

        var strip = AddCard(p, "Strip visuals (max performance)", 32, 520, 716, 208);
        GfxToggle(strip, 18, 44, w, "Gray sky", "Replaces the skybox with flat gray.", S.GraySky, v => S.GraySky = v);
        GfxToggle(strip, 18 + w + 12, 44, w, "No grass", "Removes grass tufts.", S.NoGrass, v => S.NoGrass = v);
        GfxToggle(strip, 18 + 2 * (w + 12), 44, w, "Lowest FRM quality", "Lowest render quality.", S.LowFrm, v => S.LowFrm = v);
        GfxToggle(strip, 18, 124, w, "No shadows", "Turns shadows off.", S.NoShadows, v => S.NoShadows = v);
        GfxToggle(strip, 18 + w + 12, 124, w, "No post-processing", "No bloom or blur.", S.NoPostFx, v => S.NoPostFx = v);
        GraphicsChanged();
    }

    void GfxChoice(Card c, int x, int y, int w, string title, string desc, string[] options, int value, Action<int> set)
    {
        var cell = Put(c, new Card(null), x, y, w, 114);
        Txt(cell, title, 14, 10, w - 28, Ui.Bold, Ui.Text);
        Txt(cell, desc, 14, 32, w - 28, Ui.Small, Ui.Dim);
        var d = Put(cell, new Dropdown(options, value), 14, 72, w - 28, 32);
        d.Changed += delegate { set(d.Index); GraphicsChanged(); };
    }

    void GfxToggle(Card c, int x, int y, int w, string title, string desc, bool value, Action<bool> set)
    {
        var cell = Put(c, new Card(null), x, y, w, 72);
        var t = Tog(value, v => { set(v); GraphicsChanged(); });
        int textW = w - 28 - t.Width - 10;
        Txt(cell, title, 14, 10, textW, Ui.Bold, Ui.Text);
        Txt(cell, desc, 14, 32, textW, Ui.Small, Ui.Dim);
        Put(cell, t, w - 14 - t.Width, (72 - t.Height) / 2, t.Width, t.Height);
    }

    void GraphicsChanged()
    {
        if (gfxChips == null) return;
        int n = S.GfxOn ? GraphicsFlags.Build(S).Count : 0;
        gfxCount.Text = n + (n == 1 ? " flag" : " flags") + "   Enable";
        gfxChips.SuspendLayout();
        while (gfxChips.Controls.Count > 0) gfxChips.Controls[0].Dispose();
        var sum = GraphicsFlags.Summary(S);
        if (sum.Count == 0) gfxChips.Controls.Add(new Label { Text = "Everything is Roblox's default.", ForeColor = Ui.Dim, BackColor = Ui.Card, Font = Ui.Small, AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
        foreach (var x in sum)
        {
            var chip = new Pill(x[0] + "  " + x[1], S.GfxOn) { Radius = 14, Font = Ui.Small, Margin = new Padding(0, 0, 8, 6), Enabled = true };
            chip.Size = new Size(TextRenderer.MeasureText(chip.Text, Ui.Small).Width + 26, 28);
            gfxChips.Controls.Add(chip);
        }
        gfxChips.ResumeLayout();
    }

    // ---------- Avatar page: several hairs at once, using Roblox's own avatar editor (no login handed to Midnight) ----------
    FieldBox hairBox;
    TableView hairTable;
    Label hairInfo;
    readonly List<long> hairOk = new List<long>();

    void BuildAvatar()
    {
        var p = Page("\uE77B", "Avatar", "Wear more than one hair. Midnight never needs your Roblox login for this.");
        var c = AddCard(p, "Multiple hairs", 32, 104, 716, 430);
        Txt(c, "Paste hair links or IDs from the Roblox catalog, one per line. You need to own each hair.", 18, 40, 680, Ui.Small, Ui.Dim);
        hairBox = Put(c, new FieldBox(true), 18, 68, 300, 280);
        hairBox.Box.Text = (S.HairIds ?? "").Replace(",", Environment.NewLine);
        hairTable = Put(c, new TableView { Headers = new[] { "HAIR", "ID" }, Widths = new[] { 0.68f, 0.32f }, Empty = "Press Check hairs." }, 332, 68, 366, 280);
        Button(c, "Check hairs", false, 18, 362, 150, 40, CheckHairs);
        Button(c, "Copy IDs + open avatar editor", true, 180, 362, 270, 40, CopyHairs);
        hairInfo = Txt(c, "", 462, 366, 236, Ui.Small, Ui.Dim);
        hairInfo.Height = 40;

        var how = AddCard(p, "Then, on roblox.com", 32, 548, 716, 180);
        Txt(how, "1.  In the avatar editor, open Accessories, then Hair.\n" +
            "2.  Press Advanced (below the items), paste into the Hair box and save.\n" +
            "3.  Roblox decides how many it allows. Remove one if it refuses.\n\n" +
            "Why not equip them for you? That needs your Roblox login cookie, and that cookie is exactly what account thieves steal. Midnight never asks for it.",
            18, 42, 680, Ui.Small, Ui.Dim);
    }

    public static List<long> HairIdsFrom(string text)
    {
        var ids = new List<long>();
        foreach (Match m in Regex.Matches(text ?? "", @"(?:catalog/|^|[\s,])(\d{3,15})(?=$|[\s,/?])", RegexOptions.Multiline))
        {
            long id;
            if (long.TryParse(m.Groups[1].Value, out id) && !ids.Contains(id)) ids.Add(id);
            if (ids.Count == 20) break;
        }
        return ids;
    }

    void CheckHairs()
    {
        var ids = HairIdsFrom(hairBox.Box.Text);
        S.HairIds = string.Join(",", ids);
        if (ids.Count == 0) { hairInfo.Text = "No IDs found. Paste catalog links or numbers."; return; }
        hairTable.Empty = "Checking...";
        hairTable.SetRows(new List<string[]>());
        Background(() =>
        {
            var rows = new List<string[]>();
            var ok = new List<long>();
            foreach (var id in ids)
            {
                string name = "?", type = "couldn't check";
                try
                {
                    var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Installer.Http("https://economy.roblox.com/v2/assets/" + id + "/details", 8000));
                    name = (d["Name"] as string) ?? "?";
                    int t = Convert.ToInt32(d["AssetTypeId"]);
                    type = t == 41 ? "hair" : "not hair, skipped";
                    if (t == 41) ok.Add(id);
                }
                catch { }
                rows.Add(new[] { type == "hair" ? name : name + "  (" + type + ")", id.ToString() });
            }
            Post(() =>
            {
                hairOk.Clear();
                hairOk.AddRange(ok);
                hairTable.SetRows(rows);
                hairInfo.Text = ok.Count + " hair" + (ok.Count == 1 ? "" : "s") + " ready to copy.";
            });
        });
    }

    void CopyHairs()
    {
        if (hairOk.Count == 0) { CheckHairs(); hairInfo.Text = "Checking first; press Copy again when the list fills in."; return; }
        Clipboard.SetText(string.Join(",", hairOk));
        hairInfo.Text = "Copied " + hairOk.Count + " IDs. Paste them under Hair > Advanced.";
        Process.Start("https://www.roblox.com/my/avatar");
    }

    // ---------- Appearance: menu + overlay colours ----------
    static readonly string[] PresetNames = { "Purple", "Midnight", "Crimson", "Emerald", "Mono", "Light" };
    static readonly int[][] Presets = { // bg, panels, text, accent
        new[] { 0x0D0D11, 0x17171D, 0xEDEDF2, 0x8B5CF6 }, new[] { 0x0B1020, 0x131A2E, 0xE6ECFF, 0x3B82F6 },
        new[] { 0x120B0D, 0x1E1215, 0xF5E9EB, 0xE11D48 }, new[] { 0x0A120F, 0x111D18, 0xE6F5EE, 0x10B981 },
        new[] { 0x0E0E0E, 0x1A1A1A, 0xEEEEEE, 0xA3A3A3 }, new[] { 0xF3F3F6, 0xFFFFFF, 0x1C1C22, 0x7C3AED } };
    readonly List<Swatch> themeSwatches = new List<Swatch>();

    void BuildAppearance()
    {
        var p = Page("\uE790", "Appearance", "Colours for Midnight's menu and the timer overlay.");
        var pre = AddCard(p, "Presets", 32, 104, 716, 110);
        for (int i = 0; i < PresetNames.Length; i++)
        {
            int k = i;
            Button(pre, PresetNames[i], false, 18 + i * 114, 46, 104, 38, () => UsePreset(k));
            Put(pre, new Swatch(Color.FromArgb(255, Color.FromArgb(Presets[i][3]))) { Cursor = Cursors.Default }, 18 + i * 114 + 30, 88, 44, 8);
        }

        var menu = AddCard(p, "Menu", 32, 228, 350, 230);
        ThemeCell(menu, "Background", 18, 48, () => S.ThemeBg, v => S.ThemeBg = v);
        ThemeCell(menu, "Panels", 180, 48, () => S.ThemeCard, v => S.ThemeCard = v);
        ThemeCell(menu, "Text", 18, 96, () => S.ThemeText, v => S.ThemeText = v);
        ThemeCell(menu, "Accent", 180, 96, () => S.Accent, v => S.Accent = v);
        Txt(menu, "Accent colours buttons, switches, bars and highlights.", 18, 150, 314, Ui.Small, Ui.Dim);

        var ov = AddCard(p, "Timer overlay", 396, 228, 352, 230);
        ThemeCell(ov, "Background", 18, 48, () => S.OverlayBg, v => S.OverlayBg = v);
        ThemeCell(ov, "Text", 180, 48, () => S.OverlayText, v => S.OverlayText = v);
        ThemeCell(ov, "Bars", 18, 96, () => S.OverlayAccent == 0 ? S.Accent : S.OverlayAccent, v => S.OverlayAccent = v);
        Button(ov, "Bars = accent", false, 180, 92, 150, 34, () => { S.OverlayAccent = 0; ApplyTheme(); });
        Txt(ov, "The key display has its own colours on its page. Opacity and size are on the Timer overlay page.", 18, 150, 316, Ui.Small, Ui.Dim);
    }

    void ThemeCell(Card c, string label, int x, int y, Func<int> get, Action<int> set)
    {
        var sw = Put(c, new Swatch(Color.FromArgb(get())), x, y, 36, 26);
        sw.Tag = get;
        themeSwatches.Add(sw);
        Txt(c, label, x + 46, y + 3, 110, Ui.Body, Ui.Text);
        sw.Click += delegate
        {
            using (var d = new ColorDialog { Color = sw.Value, FullOpen = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                set(Color.FromArgb(255, d.Color).ToArgb());
                ApplyTheme();
            }
        };
    }

    public void UsePreset(int i)
    {
        var c = Presets[i];
        S.ThemeBg = Color.FromArgb(255, Color.FromArgb(c[0])).ToArgb();
        S.ThemeCard = Color.FromArgb(255, Color.FromArgb(c[1])).ToArgb();
        S.ThemeText = Color.FromArgb(255, Color.FromArgb(c[2])).ToArgb();
        S.Accent = Color.FromArgb(255, Color.FromArgb(c[3])).ToArgb();
        S.OverlayBg = Ui.Mix(Color.FromArgb(S.ThemeBg), Color.FromArgb(S.ThemeCard), 0.3f).ToArgb();
        S.OverlayText = S.ThemeText;
        S.OverlayAccent = 0;
        ApplyTheme();
    }

    // Re-colours everything that's already built: controls keep a copy of the colour they were made with.
    public void ApplyTheme()
    {
        var old = new[] { Ui.Bg, Ui.Side, Ui.Card, Ui.Border, Ui.Field, Ui.Text, Ui.Dim, Ui.Faint };
        Ui.SetTheme(Color.FromArgb(S.ThemeBg), Color.FromArgb(S.ThemeCard), Color.FromArgb(S.ThemeText));
        var now = new[] { Ui.Bg, Ui.Side, Ui.Card, Ui.Border, Ui.Field, Ui.Text, Ui.Dim, Ui.Faint };
        var map = new Dictionary<int, Color>();
        for (int i = 0; i < old.Length; i++) if (!map.ContainsKey(old[i].ToArgb())) map[old[i].ToArgb()] = now[i];
        Recolor(this, map);
        foreach (var sw in themeSwatches) { sw.Value = Color.FromArgb(((Func<int>)sw.Tag)()); sw.Invalidate(); }
        overlay.BackColor = Color.FromArgb(S.OverlayBg);
        overlay.Invalidate();
        SetAccent(Color.FromArgb(S.Accent));
        S.Save();
    }

    static void Recolor(Control c, Dictionary<int, Color> map)
    {
        Color n;
        if (map.TryGetValue(c.BackColor.ToArgb(), out n)) c.BackColor = n;
        if (map.TryGetValue(c.ForeColor.ToArgb(), out n)) c.ForeColor = n;
        foreach (Control child in c.Controls) Recolor(child, map);
    }

    // ---------- Launcher page extras ----------
    void BuildLauncherExtras(Panel p, int top, int height)
    {
        var d = AddCard(p, "Discord status", 396, top, 352, height);
        int y = 44;
        y = Row(d, y, "Show what I'm playing", "Game name, icon and time on your Discord profile.", Tog(S.DiscordOn, on => { S.DiscordOn = on; UpdateDiscord(true); }));
        y = Row(d, y, "Join button", "Friends can join your server.", Tog(S.DiscordJoin, on => { S.DiscordJoin = on; UpdateDiscord(true); }));
        var id = new FieldBox(false) { Size = new Size(170, 34) };
        id.Box.Text = S.DiscordAppId ?? "";
        id.Box.TextChanged += delegate { S.DiscordAppId = id.Box.Text.Trim(); UpdateDiscord(true); };
        y = Row(d, y, "Application ID", null, id);
        discordInfo = Txt(d, "Make a free app named \"Roblox\" at discord.com/developers, then paste its Application ID here.", 18, y - 8, 316, Ui.Small, Ui.Dim);
    }
}

// Start with Windows: a value in the current user's Run key, starting quietly in the tray.
static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Cmd { get { return "\"" + Application.ExecutablePath + "\" --tray"; } }

    public static bool Enabled()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k != null && k.GetValue("Midnight") != null;
    }

    public static void Set(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Key))
        {
            if (on) { if (k.GetValue("Midnight") as string != Cmd) k.SetValue("Midnight", Cmd); }
            else k.DeleteValue("Midnight", false);
        }
    }
}
