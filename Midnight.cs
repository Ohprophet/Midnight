// Midnight: Roblox launcher (downloads + updates Roblox, handles roblox:// links), multi-Roblox,
// FastFlags / FPS cap, screen-read cooldown overlay with voice, M1/M2 key display, auto clicker, tray icon.
// Build: build.bat (the C# compiler that ships with Windows; nothing to install). C# 5 only.
// Checks: Midnight.exe --selftest   |   --install (update Roblox)   |   --shots <dir> [sample.png] (render every page to PNGs)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Midnight")]
[assembly: System.Reflection.AssemblyDescription("Midnight - Roblox launcher with cooldown overlay, key display and auto clicker")]
[assembly: System.Reflection.AssemblyProduct("Midnight")]
[assembly: System.Reflection.AssemblyCompany("Ohprophet")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Ohprophet. Open source: github.com/Ohprophet/Midnight")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.1.0")]

// Where the game's cooldown list is, measured from the nearest corner of the Roblox window,
// so it follows the window when you move or resize it (Roblox UI sticks to its corners).
public class Area
{
    public string Name = "My game";
    public int X, Y, W, H;
    public bool Rel, Right, Bottom; // Rel: saved relative to the Roblox window (older screen-based areas need re-picking)
    // Per-game profile: the game it's linked to (switches automatically) and that game's own settings.
    public long UniverseId;
    public string GameName;
    public bool HasProfile, ClickHold;
    public int Cps, OverlayX, OverlayY, KeysX, KeysY;
    public string Keys;

    public bool Picked { get { return Rel && W >= 8 && H >= 8; } }

    public void SetFrom(Rectangle r, Rectangle window)
    {
        Rel = true;
        W = r.Width; H = r.Height;
        Right = r.Left + r.Width / 2 > window.Left + window.Width / 2;
        Bottom = r.Top + r.Height / 2 > window.Top + window.Height / 2;
        X = Right ? window.Right - r.Right : r.Left - window.Left;
        Y = Bottom ? window.Bottom - r.Bottom : r.Top - window.Top;
    }

    public Rectangle On(Rectangle window)
    {
        if (!Picked) return Rectangle.Empty;
        var r = new Rectangle(Right ? window.Right - X - W : window.Left + X, Bottom ? window.Bottom - Y - H : window.Top + Y, W, H);
        return Rectangle.Intersect(r, window); // never read outside the Roblox window
    }

    public string Describe()
    {
        if (W > 0 && !Rel) return "Pick the area again: it now follows the Roblox window.";
        if (!Picked) return "No area picked yet.";
        return (UniverseId > 0 ? "Auto-switches in " + (GameName ?? "its game") + ". " : "") + W + " x " + H + ", " + (Bottom ? "bottom" : "top") + "-" + (Right ? "right" : "left") + " of the Roblox window";
    }
}

public class Settings
{
    public bool MultiRoblox = true;
    public int FpsCap = 0;
    public string FastFlags = "{}";
    public List<Area> Areas = new List<Area>();
    public int ActiveArea = 0;
    public bool Overlay = true, Voice = true;
    public int OverlayLinger = 3, OverlayMax = 5; // seconds a ready move stays before fading out; most rows shown
    // Key display (its own overlay, like the video)
    public bool KeysOn = true, KeysCps = true, KeysRobloxOnly = true, KeysColumn = false;
    public string Keys = "M1 M2";
    public int KeysIdleHide = 10; // seconds with no presses before the key display fades out (0 = never)
    public int KeysX = 40, KeysY = 40, KeySize = 100, KeyRound = 30, KeySpacing = 8, KeyBorder = 1, KeyOpacity = 85, PressedOpacity = 100;
    public int KeyColor = Color.FromArgb(24, 24, 30).ToArgb(), PressedColor = Color.FromArgb(225, 29, 72).ToArgb(),
        KeyText = Color.FromArgb(240, 240, 245).ToArgb(), PressedText = Color.White.ToArgb(), KeyBorderColor = Color.FromArgb(139, 92, 246).ToArgb();
    public int VoiceVolume = 100, VoiceRate = 1;
    public int OverlayX = 60, OverlayY = 220, Opacity = 92, Scale = 100, Accent = Color.FromArgb(139, 92, 246).ToArgb();
    public bool ClickArmed = false, ClickHold = false, ClickRobloxOnly = true;
    public int Cps = 15;
    public string ClickKey = "F6";
    public string PrevRoblox, PrevRobloxPlayer;
    public bool WindowLabels = true, LowResource = false, MuteBackground = false;
    public string ShotKey = "F8", ClipKey = "F7";
    public bool AlertDrop = true, AutoRejoin = false, DiscordOn = false, DiscordJoin = true;
    public int RejoinDelay = 5;
    public string DiscordAppId = "";
    // The webhook URL lets anyone post to that channel, so it's stored encrypted for this Windows user only.
    public string WebhookEnc = "";
    [ScriptIgnore] public string Webhook { get { return Secret.Open(WebhookEnc); } set { WebhookEnc = Secret.Seal(value); } }
    // Graphics page (FastFlags Roblox allows). -1 / 0 = leave Roblox's default.
    public bool GfxOn = true, GraySky, NoGrass, LowFrm, NoShadows, NoPostFx;
    public int Msaa = 0, TextureQuality = -1, RenderMode = 0, Lighting = 0, RenderKPixels = 0;
    public string HairIds = "";
    public int ThemeBg = Color.FromArgb(13, 13, 17).ToArgb(), ThemeCard = Color.FromArgb(23, 23, 29).ToArgb(), ThemeText = Color.FromArgb(237, 237, 242).ToArgb();
    public int OverlayBg = Color.FromArgb(16, 16, 21).ToArgb(), OverlayText = Color.FromArgb(237, 237, 242).ToArgb(), OverlayAccent = 0; // 0 = same as the menu accent

    // The active game's profile keeps its own clicker, key display and overlay settings.
    public void SnapshotProfile()
    {
        var a = Current();
        a.HasProfile = true;
        a.Cps = Cps; a.ClickHold = ClickHold; a.Keys = Keys;
        a.OverlayX = OverlayX; a.OverlayY = OverlayY; a.KeysX = KeysX; a.KeysY = KeysY;
    }

    public void LoadProfile(Area a)
    {
        if (!a.HasProfile) return; // a new profile starts from the current settings
        Cps = a.Cps; ClickHold = a.ClickHold; Keys = a.Keys ?? Keys;
        OverlayX = a.OverlayX; OverlayY = a.OverlayY; KeysX = a.KeysX; KeysY = a.KeysY;
    }

    static string FilePath { get { return Path.Combine(App.Root, "settings.json"); } }

    public Area Current()
    {
        if (Areas.Count == 0) Areas.Add(new Area());
        if (ActiveArea < 0 || ActiveArea >= Areas.Count) ActiveArea = 0;
        return Areas[ActiveArea];
    }

    public static Settings Load()
    {
        if (File.Exists(FilePath))
            try { return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath)); } catch { }
        return new Settings();
    }

    [ScriptIgnore] string lastSaved;

    public void Save() // called on every page switch, so only touch the disk when something changed
    {
        SnapshotProfile();
        string json = new JavaScriptSerializer().Serialize(this);
        if (json == lastSaved) return;
        Directory.CreateDirectory(App.Root);
        File.WriteAllText(FilePath, json);
        lastSaved = json;
    }
}

public class LiveMove
{
    public string Name;
    public DateTime ReadyAt, Lo, LastSeen, Started; // the real "ready" moment is somewhere in [Lo, ReadyAt]
    public DateTime? Pending;                       // a reading that disagreed, kept until a second one confirms it
    public double Total;                            // full cooldown length, for the bar
    public bool Announced = true, Floor;            // Floor: this game rounds down (shows 0 before ready)
    public bool Used;                               // has had a cooldown at least once: a real move, not stray text
    public int ReadyVotes;
}

public class Reading
{
    public string Name;
    public double Seconds;
    public bool Timer, Exact; // Timer: a number was shown. Exact: it had decimals (12.4), not whole seconds (12)
}

// Turns the text read off the game's cooldown list into moves + seconds left.
static class Cooldowns
{
    // "Water Dragon 12", "Water Wave: 7.5s", "Dash (3)". OCR often reads 0 as O and 1 as l/I, so those are allowed in the number.
    static readonly Regex Tail = new Regex(@"^(?<name>.*?[A-Za-z].*?)[\s:|\-]+\(?(?<num>[0-9OoIl|]{1,3}(?:[.,][0-9OoIl]{1,2})?)\)?\s*(?<unit>[sS])?$");
    static readonly Regex Lone = new Regex(@"^\(?(?<num>[0-9OoIl|]{1,3}(?:[.,][0-9OoIl]{1,2})?)\)?\s*(?<unit>[sS])?$");

    public static List<Reading> Parse(IList<string> lines)
    {
        var result = new List<Reading>();
        bool lastWasName = false;
        foreach (var raw in lines)
        {
            string line = (raw ?? "").Trim();
            if (line.Length == 0) continue;
            var m = Tail.Match(line);
            double n;
            if (m.Success && Num(m.Groups["num"].Value, m.Groups["unit"].Success, out n))
            {
                string name = Clean(m.Groups["name"].Value);
                if (Letters(name) >= 3) { result.Add(Timed(name, n, m.Groups["num"].Value)); lastWasName = false; continue; }
            }
            var lone = Lone.Match(line);
            if (lastWasName && lone.Success && Num(lone.Groups["num"].Value, lone.Groups["unit"].Success, out n)) // number on the line under its name
            {
                result[result.Count - 1] = Timed(result[result.Count - 1].Name, n, lone.Groups["num"].Value);
                lastWasName = false;
                continue;
            }
            if (lone.Success) { lastWasName = false; continue; } // a stray number, not a move
            string only = Clean(line);
            lastWasName = Letters(only) >= 3 && !only.Any(char.IsDigit);
            if (lastWasName) result.Add(new Reading { Name = only }); // name with no timer = ready
        }
        return result;
    }

    static Reading Timed(string name, double seconds, string text)
    {
        return new Reading { Name = name, Seconds = seconds, Timer = true, Exact = text.IndexOfAny(new[] { '.', ',' }) >= 0 };
    }

    // unit: the token ended in "s". Then "IOS" is OCR for "10s" even with no real digit in it.
    // Without the "s" a real digit is required, so a name like "Fireball" never reads as 11.
    static bool Num(string s, bool unit, out double value)
    {
        value = 0;
        if (!unit && !s.Any(char.IsDigit)) return false;
        string t = s.Replace('O', '0').Replace('o', '0').Replace('I', '1').Replace('l', '1').Replace('|', '1').Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 600;
    }

    static string Clean(string s) { return Regex.Replace(Regex.Replace(s, @"[^A-Za-z0-9' ]", " "), @"\s+", " ").Trim(); }
    static int Letters(string s) { return s.Count(char.IsLetter); }
    static string Key(string s) { return new string(s.ToLowerInvariant().Where(char.IsLetter).ToArray()); }

    // Same move even when OCR misreads a letter or two ("Water Dragcn").
    public static bool Similar(string a, string b)
    {
        a = Key(a); b = Key(b);
        if (a == b) return true;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length] <= Math.Max(1, Math.Min(a.Length, b.Length) / 6);
    }

    // Games mostly show whole seconds, so one reading of "7" only says "between 6 and 7 seconds left".
    // Each reading narrows that window, and the moment the number ticks down pins it to within one read
    // (about a quarter second). Re-reading "7" never restarts the countdown, so the timer and bar stay smooth.
    public static void Apply(List<LiveMove> moves, List<Reading> read, DateTime t)
    {
        foreach (var r in read)
        {
            var mv = moves.FirstOrDefault(x => Similar(x.Name, r.Name));
            if (mv == null) { mv = new LiveMove { Name = r.Name, ReadyAt = t, Lo = t }; moves.Add(mv); }
            mv.LastSeen = t;

            if (!r.Timer || (r.Exact && r.Seconds <= 0))
            {
                if (mv.ReadyAt > t && ++mv.ReadyVotes >= 2) mv.ReadyAt = mv.Lo = t; // two reads in a row without a timer = ready
                continue;
            }
            mv.ReadyVotes = 0;
            double v = r.Seconds;
            if (!r.Exact && v == 0 && !mv.Floor)
            {
                mv.Floor = true; // it showed 0 while still cooling down: this game rounds down, so everything is 1 s later
                if (mv.ReadyAt > t.AddSeconds(-1.5)) { mv.Lo = mv.Lo.AddSeconds(1); mv.ReadyAt = mv.ReadyAt.AddSeconds(1); }
            }

            DateTime lo, hi;
            if (r.Exact) lo = hi = t.AddSeconds(v);
            else if (mv.Floor) { lo = t.AddSeconds(v); hi = t.AddSeconds(v + 1); }
            else { lo = t.AddSeconds(v - 1); hi = t.AddSeconds(v); } // most games round up

            bool active = mv.ReadyAt > t || (mv.Started != default(DateTime) && (t - mv.ReadyAt).TotalSeconds < 1.5 && v <= 2);
            if (!active)
            {
                mv.Lo = lo; mv.ReadyAt = hi; mv.Started = t; mv.Announced = false; mv.Pending = null; mv.Used = true; // cooldown just started
            }
            else if (lo > mv.ReadyAt.AddSeconds(1) || hi < mv.Lo.AddSeconds(-1))
            {
                // Doesn't fit what we know: probably a misread, unless the next reading says the same thing.
                if (mv.Pending.HasValue && Math.Abs((hi - mv.Pending.Value).TotalSeconds) < 1.2) { mv.Lo = lo; mv.ReadyAt = hi; mv.Pending = null; }
                else mv.Pending = hi;
            }
            else
            {
                mv.Pending = null;
                if (lo > mv.Lo) mv.Lo = lo;
                if (hi < mv.ReadyAt) mv.ReadyAt = hi;
                if (mv.Lo > mv.ReadyAt) { mv.Lo = lo; mv.ReadyAt = hi; } // drifted apart: trust the newest reading
            }
            mv.Total = Math.Max(mv.Total, (mv.ReadyAt - mv.Started).TotalSeconds);
        }
        moves.RemoveAll(x => x.ReadyAt <= t && (t - x.LastSeen).TotalSeconds > (x.Used ? 300 : 30)); // forget what's no longer on screen
    }
}

// Windows' built-in text recognition (the same OCR the Snipping Tool uses).
static class ScreenText
{
    static global::Windows.Media.Ocr.OcrEngine engine;
    static readonly object sync = new object();
    static Bitmap big;   // reused between reads: these are megabytes, and making new ones 4x a second churns memory
    static byte[] bytes;

    public static List<string> Read(Bitmap shot)
    {
        lock (sync)
        {
            if (engine == null) engine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) throw new Exception("Windows text recognition isn't installed. Add English in Settings > Time & Language > Language.");
            int k = shot.Height < 200 ? 3 : shot.Height < 600 ? 2 : 1; // small game text reads far better enlarged
            while (k > 1 && Math.Max(shot.Width, shot.Height) * k > 4000) k--;
            if (big == null || big.Width != shot.Width * k || big.Height != shot.Height * k)
            {
                if (big != null) big.Dispose();
                big = new Bitmap(shot.Width * k, shot.Height * k, PixelFormat.Format32bppArgb);
            }
            using (var g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(shot, 0, 0, big.Width, big.Height);
            }
            var data = big.LockBits(new Rectangle(0, 0, big.Width, big.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            if (bytes == null || bytes.Length != data.Stride * big.Height) bytes = new byte[data.Stride * big.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            big.UnlockBits(data);
            using (var sb = global::Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
                global::Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(bytes),
                global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, big.Width, big.Height))
            {
                var op = engine.RecognizeAsync(sb);
                while (op.Status == global::Windows.Foundation.AsyncStatus.Started) Thread.Sleep(2);
                if (op.Status != global::Windows.Foundation.AsyncStatus.Completed) throw new Exception("Text recognition failed.");
                return op.GetResults().Lines.Select(l => l.Text).ToList();
            }
        }
    }
}

static class Installer
{
    const string Cdn = "https://setup.rbxcdn.com/";
    const string VersionApi = "https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer";
    const string AppSettings = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<Settings>\r\n\t<ContentFolder>content</ContentFolder>\r\n\t<BaseUrl>http://www.roblox.com</BaseUrl>\r\n</Settings>\r\n";
    const string Marker = ".midnight";

    // Same package -> folder map Bloxstrap uses. ponytail: a brand-new Roblox package is skipped until it's added here.
    static readonly Dictionary<string, string> Map = new Dictionary<string, string>
    {
        { "RobloxApp.zip", "" }, { "Libraries.zip", "" }, { "redist.zip", "" }, { "WebView2.zip", "" },
        { "shaders.zip", @"shaders\" }, { "ssl.zip", @"ssl\" },
        { "content-avatar.zip", @"content\avatar\" }, { "content-configs.zip", @"content\configs\" },
        { "content-fonts.zip", @"content\fonts\" }, { "content-sky.zip", @"content\sky\" },
        { "content-sounds.zip", @"content\sounds\" }, { "content-textures2.zip", @"content\textures\" },
        { "content-models.zip", @"content\models\" },
        { "content-textures3.zip", @"PlatformContent\pc\textures\" }, { "content-terrain.zip", @"PlatformContent\pc\terrain\" },
        { "content-platform-fonts.zip", @"PlatformContent\pc\fonts\" },
        { "content-platform-dictionaries.zip", @"PlatformContent\pc\shared_compression_dictionaries\" },
        { "extracontent-luapackages.zip", @"ExtraContent\LuaPackages\" }, { "extracontent-translations.zip", @"ExtraContent\translations\" },
        { "extracontent-models.zip", @"ExtraContent\models\" }, { "extracontent-textures.zip", @"ExtraContent\textures\" },
        { "extracontent-places.zip", @"ExtraContent\places\" },
    };

    public static string VersionsDir { get { return Path.Combine(App.Root, "Versions"); } }

    // Manifest: "v0", then 4 lines per package: name, md5, packed size, unpacked size.
    public static List<string[]> ParseManifest(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        if (lines.Length == 0 || lines[0] != "v0") throw new Exception("Roblox changed its package list format; Midnight needs an update.");
        var list = new List<string[]>();
        for (int i = 1; i + 3 < lines.Length; i += 4) list.Add(new[] { lines[i], lines[i + 1], lines[i + 2] });
        return list;
    }

    public static string Installed()
    {
        if (!Directory.Exists(VersionsDir)) return null;
        return Directory.GetDirectories(VersionsDir).Where(d => File.Exists(Path.Combine(d, Marker)))
            .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d)).FirstOrDefault();
    }

    public static string Ensure(Action<string, int> progress, bool force)
    {
        using (var m = new Mutex(false, "Midnight_Install"))
        {
            try { m.WaitOne(); } catch (AbandonedMutexException) { }
            try { return EnsureLocked(progress, force); } finally { m.ReleaseMutex(); }
        }
    }

    static string EnsureLocked(Action<string, int> progress, bool force)
    {
        progress("Checking for Roblox updates", 0);
        string guid;
        try { guid = (string)((Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Http(VersionApi, 5000)))["clientVersionUpload"]; }
        catch (Exception e)
        {
            var have = Installed();
            if (have != null) { progress("Offline, using installed Roblox", 100); return have; }
            throw new Exception("Couldn't reach Roblox to download it: " + e.Message);
        }
        if (guid == null || !Regex.IsMatch(guid, "^version-[0-9a-f]{16}$")) throw new Exception("Roblox sent an unexpected version name.");
        string dir = Path.Combine(VersionsDir, guid);
        if (!force && File.Exists(Path.Combine(dir, Marker))) { progress("Roblox is up to date", 100); return dir; }

        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch { throw new Exception("Close every Roblox window first, then try again."); }

        var pkgs = ParseManifest(Http(Cdn + guid + "-rbxPkgManifest.txt", 30000)).Where(p => Map.ContainsKey(p[0])).ToList();
        long total = Math.Max(1, pkgs.Sum(p => long.Parse(p[2]))), got = 0;
        int shown = -1;
        string tmp = Path.Combine(App.Root, "Downloads");
        Directory.CreateDirectory(tmp);
        Action<long> add = n =>
        {
            int pct = (int)(Interlocked.Add(ref got, n) * 100 / total);
            if (Interlocked.Exchange(ref shown, pct) != pct) progress("Downloading Roblox", pct);
        };
        // Several packages at once: the CDN is fast per connection, so this is far quicker than one by one.
        try
        {
            Parallel.ForEach(pkgs, new ParallelOptions { MaxDegreeOfParallelism = 6 }, p =>
            {
                string zip = Path.Combine(tmp, p[1]);
                if (Download(Cdn + guid + "-" + p[0], zip, add) != p[1]) { File.Delete(zip); throw new Exception(p[0] + " downloaded corrupted. Press Play again."); }
                Extract(zip, Path.Combine(dir, Map[p[0]]));
                File.Delete(zip);
            });
        }
        catch (AggregateException e) { throw e.InnerExceptions[0]; }
        File.WriteAllText(Path.Combine(dir, "AppSettings.xml"), AppSettings);
        File.WriteAllText(Path.Combine(dir, Marker), guid);
        foreach (var old in Directory.GetDirectories(VersionsDir))
            if (!string.Equals(old, dir, StringComparison.OrdinalIgnoreCase)) try { Directory.Delete(old, true); } catch { }
        progress("Roblox is up to date", 100);
        return dir;
    }

    public static void ApplyFlags(string dir, Settings s)
    {
        var ser = new JavaScriptSerializer();
        var flags = new Dictionary<string, object>();
        if (s.GfxOn) foreach (var g in GraphicsFlags.Build(s)) flags[g.Key] = g.Value;
        string error;
        foreach (var f in ParseFlags(s.FastFlags, out error)) flags[f.Key] = f.Value; // your own flags win
        if (s.FpsCap > 0) flags["DFIntTaskSchedulerTargetFps"] = s.FpsCap;
        string cs = Path.Combine(dir, "ClientSettings");
        Directory.CreateDirectory(cs);
        File.WriteAllText(Path.Combine(cs, "ClientAppSettings.json"), ser.Serialize(flags));
    }

    public static void Run(string uri, Action<string, int> progress)
    {
        if (uri != null && !SafeUri(uri)) throw new Exception("That doesn't look like a Roblox link, so Midnight won't open it.");
        var s = Settings.Load();
        string dir = Ensure(progress, false);
        ApplyFlags(dir, s);
        try { ApplyMods(dir); } catch (Exception e) { progress("Mods skipped: " + e.Message, 100); }
        progress("Starting Roblox", 100);
        Process.Start(new ProcessStartInfo(Path.Combine(dir, "RobloxPlayerBeta.exe"), uri == null ? "" : "\"" + uri + "\"") { WorkingDirectory = dir, UseShellExecute = false });
    }

    // Links from websites reach us through the roblox:// handler. Only plain roblox / roblox-player links get through,
    // with no spaces or quotes that could sneak extra command-line options into Roblox.
    public static bool SafeUri(string uri)
    {
        return uri.Length < 8192 && Regex.IsMatch(uri, @"^roblox(-player)?:[A-Za-z0-9\-._~:/?#\[\]@!$&'()*+,;=%]*$") && uri.IndexOf('"') < 0;
    }

    // ---- mods: files in Mods\ are copied over Roblox's own on every launch; originals are kept to restore ----
    public const string OrigSuffix = ".midnight-orig";
    public static string ModsOverride; // self-test only
    public static string ModsDir { get { return ModsOverride ?? Path.Combine(App.Root, "Mods"); } }

    // Mods can only be assets in Roblox's content folders: never programs, DLLs or scripts,
    // so a mod pack from a stranger can't slip code into Roblox.
    static readonly string[] ModRoots = { @"content\", @"PlatformContent\", @"ExtraContent\" };
    static readonly HashSet<string> ModTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        ".ogg", ".mp3", ".wav", ".flac",                                  // sounds
        ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".dds", ".ktx", ".ktx2", // images
        ".ttf", ".otf", ".json",                                          // fonts + font family lists
        ".rbxm", ".rbxmx", ".mesh", ".obj", ".fbx" };                     // models

    public static bool ModAllowed(string relative)
    {
        relative = relative.Replace('/', '\\');
        if (relative.Contains("..") || Path.IsPathRooted(relative) || relative.Contains(":")) return false;
        return ModRoots.Any(r => relative.StartsWith(r, StringComparison.OrdinalIgnoreCase)) && ModTypes.Contains(Path.GetExtension(relative));
    }

    public static void ApplyMods(string dir)
    {
        string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\", mods = Path.GetFullPath(ModsDir).TrimEnd('\\') + "\\";
        if (Directory.Exists(mods))
            foreach (var f in Directory.GetFiles(mods, "*", SearchOption.AllDirectories))
            {
                if (!ModAllowed(f.Substring(mods.Length))) continue;
                var target = Path.GetFullPath(Path.Combine(root, f.Substring(mods.Length)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || target.EndsWith(OrigSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(target) && !File.Exists(target + OrigSuffix)) File.Copy(target, target + OrigSuffix);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(f, target, true);
            }
        foreach (var orig in Directory.GetFiles(root, "*" + OrigSuffix, SearchOption.AllDirectories)) // mod removed: put Roblox's file back
        {
            var target = orig.Substring(0, orig.Length - OrigSuffix.Length);
            string rel = target.Substring(root.Length);
            if (ModAllowed(rel) && File.Exists(Path.Combine(mods, rel))) continue; // still an allowed mod: keep it
            File.Copy(orig, target, true);
            File.Delete(orig);
        }
    }

    // Roblox Studio: Midnight opens the copy Roblox installs (Studio updates itself).
    public static string StudioExe()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\ROBLOX Corporation\Environments\roblox-studio"))
        {
            var exe = k == null ? null : k.GetValue("clientExe") as string;
            if (exe != null && File.Exists(exe) && Path.GetFileName(exe).Equals("RobloxStudioBeta.exe", StringComparison.OrdinalIgnoreCase)) return exe;
        }
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions");
        if (!Directory.Exists(root)) return null;
        return Directory.GetFiles(root, "RobloxStudioBeta.exe", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    public static string Http(string url, int timeoutMs)
    {
        using (var res = Get(url, timeoutMs))
        using (var r = new StreamReader(res.GetResponseStream()))
        {
            var buf = new char[4 << 20]; // nothing Midnight reads is anywhere near 4 MB
            int n = r.ReadBlock(buf, 0, buf.Length);
            if (n == buf.Length) throw new IOException("Response too large");
            return new string(buf, 0, n);
        }
    }

    // HTTPS only, even after redirects: Roblox's files are checked against a list that has to arrive untouched.
    static WebResponse Get(string url, int timeoutMs)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) throw new IOException("Only HTTPS is allowed");
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Timeout = req.ReadWriteTimeout = timeoutMs; // a slow network falls back to the installed Roblox instead of hanging
        req.UserAgent = "Midnight";
        var res = req.GetResponse();
        if (res.ResponseUri.Scheme != Uri.UriSchemeHttps) { res.Dispose(); throw new IOException("Redirected away from HTTPS"); }
        return res;
    }

    // Downloads to a file and returns its MD5, hashing while it downloads so the file is never read twice.
    static string Download(string url, string file, Action<long> progress)
    {
        for (int attempt = 1; ; attempt++)
        {
            long counted = 0;
            try
            {
                using (var md5 = MD5.Create())
                using (var res = Get(url, 30000))
                using (var src = res.GetResponseStream())
                using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 18))
                {
                    var buf = new byte[1 << 18];
                    long pending = 0;
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, n);
                        md5.TransformBlock(buf, 0, n, null, 0);
                        pending += n;
                        if (pending >= 1 << 20) { progress(pending); counted += pending; pending = 0; }
                    }
                    progress(pending);
                    counted += pending;
                    md5.TransformFinalBlock(buf, 0, 0);
                    return BitConverter.ToString(md5.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
            catch (Exception)
            {
                progress(-counted);
                if (attempt >= 3) throw;
                Thread.Sleep(1000 * attempt);
            }
        }
    }

    public static void Extract(string zip, string dest)
    {
        string root = Path.GetFullPath(dest);
        if (!root.EndsWith("\\")) root += "\\";
        using (var a = ZipFile.OpenRead(zip))
            foreach (var e in a.Entries)
            {
                string target = Path.GetFullPath(Path.Combine(root, e.FullName.Replace('/', '\\')));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the version folder
                if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                e.ExtractToFile(target, true);
            }
    }

    // ---- roblox:// link handling (what makes Midnight the launcher the website opens) ----
    static string Cmd { get { return "\"" + Application.ExecutablePath + "\" -player \"%1\""; } }

    static string GetCmd(string proto)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + proto + @"\shell\open\command"))
            return k == null ? null : k.GetValue("") as string;
    }

    static void SetCmd(string proto, string cmd)
    {
        if (cmd == null) { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + proto, false); return; }
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + proto))
        {
            k.SetValue("", "URL: Roblox Protocol");
            k.SetValue("URL Protocol", "");
            using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", cmd);
        }
    }

    // Custom FastFlags: only plain names with plain values (text, number, true/false), nothing nested.
    public static Dictionary<string, object> ParseFlags(string json, out string error)
    {
        error = null;
        var good = new Dictionary<string, object>();
        Dictionary<string, object> raw;
        try { raw = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(string.IsNullOrWhiteSpace(json) ? "{}" : json) ?? new Dictionary<string, object>(); }
        catch { error = "That isn't valid JSON, e.g. {\"FFlagName\": \"True\"}"; return good; }
        foreach (var f in raw)
        {
            bool scalar = f.Value is string || f.Value is bool || f.Value is int || f.Value is long || f.Value is decimal || f.Value is double;
            if (!Regex.IsMatch(f.Key, "^[A-Za-z][A-Za-z0-9_]{0,127}$") || !scalar || (f.Value is string && ((string)f.Value).Length > 512)) { error = "Skipped \"" + (f.Key.Length > 40 ? f.Key.Substring(0, 40) : f.Key) + "\": flags need a plain name and a plain value."; continue; }
            good[f.Key] = f.Value;
        }
        return good;
    }

    public static bool IsDefault() { return GetCmd("roblox-player") == Cmd; }

    // If the website opens an older copy (TreyStrap, or Midnight.exe somewhere it no longer is), point it here.
    public static void FixHandler()
    {
        try
        {
            foreach (var proto in new[] { "roblox", "roblox-player" })
            {
                var cmd = GetCmd(proto);
                if (cmd != null && cmd != Cmd && (cmd.IndexOf("\\TreyStrap.exe\"", StringComparison.OrdinalIgnoreCase) >= 0 || cmd.IndexOf("\\Midnight.exe\"", StringComparison.OrdinalIgnoreCase) >= 0))
                    SetCmd(proto, Cmd);
            }
        }
        catch { }
    }

    public static void MakeDefault(Settings s)
    {
        if (IsDefault()) return;
        s.PrevRoblox = GetCmd("roblox");
        s.PrevRobloxPlayer = GetCmd("roblox-player");
        SetCmd("roblox", Cmd);
        SetCmd("roblox-player", Cmd);
        s.Save();
    }

    public static void Restore(Settings s)
    {
        SetCmd("roblox", SafeCmd(s.PrevRoblox));
        SetCmd("roblox-player", SafeCmd(s.PrevRobloxPlayer));
    }

    // settings.json is just a file: only put back a launcher command that is "a real .exe" plus its arguments.
    public static string SafeCmd(string cmd)
    {
        if (cmd == null) return null;
        var m = Regex.Match(cmd, "^\"([^\"]+\\.exe)\"( [^\\r\\n]*)?$", RegexOptions.IgnoreCase);
        return m.Success && File.Exists(m.Groups[1].Value) ? cmd : null;
    }
}

static class Native
{
    public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint tid);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("kernel32.dll")] public static extern bool SetDefaultDllDirectories(int flags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);

    // The Roblox window's game area (no title bar or borders) in screen pixels.
    public static Rectangle ClientArea(IntPtr h)
    {
        RECT r;
        var p = new POINT();
        if (!GetClientRect(h, out r) || !ClientToScreen(h, ref p)) return Rectangle.Empty;
        return new Rectangle(p.x, p.y, r.R, r.B);
    }

    // Per-pixel transparent windows (the key display): see-through gaps and separate key / pressed opacity.
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
}

// ================= Look: dark cards + accent, like the app in the video =================
static class Ui
{
    public static Color Bg = Color.FromArgb(13, 13, 17), Side = Color.FromArgb(18, 18, 23), Card = Color.FromArgb(23, 23, 29),
        Border = Color.FromArgb(40, 40, 50), Field = Color.FromArgb(33, 33, 42), Text = Color.FromArgb(237, 237, 242),
        Dim = Color.FromArgb(158, 158, 175), Faint = Color.FromArgb(105, 105, 122);

    // Theme: background, panels and text are picked; the in-between shades are mixed from them.
    public static void SetTheme(Color bg, Color card, Color text)
    {
        Bg = bg; Card = card; Text = text;
        Side = Mix(bg, card, 0.5f);
        Field = Mix(card, text, 0.07f);
        Border = Mix(card, text, 0.12f);
        Faint = Mix(card, text, 0.42f);
        Dim = Mix(card, text, 0.65f);
    }
    public static Color Accent = Color.FromArgb(139, 92, 246);
    public static readonly Font Body = new Font("Segoe UI", 10f), Small = new Font("Segoe UI", 9.5f), Bold = new Font("Segoe UI Semibold", 10.5f),
        Title = new Font("Segoe UI Semibold", 20f), Big = new Font("Segoe UI Semibold", 26f), Glyph = new Font("Segoe MDL2 Assets", 11f),
        Mono = new Font("Consolas", 9.5f), Caps = new Font("Segoe UI Semibold", 8f), Stat = new Font("Segoe UI Semibold", 20f), Tip = new Font("Segoe UI Semibold", 14f);

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Fill(Graphics g, Color c, RectangleF r, float rad)
    {
        using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
    }

    public static Color Mix(Color a, Color b, float t)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    public static Graphics Begin(PaintEventArgs e, Control c)
    {
        e.Graphics.Clear(c.Parent != null ? c.Parent.BackColor : Bg);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        return e.Graphics;
    }
}

class Smooth : Control
{
    public Smooth()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
}

class Card : Panel
{
    readonly string title;
    public Card(string title)
    {
        this.title = title;
        BackColor = Ui.Card;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12))
        using (var fill = new SolidBrush(Ui.Card))
        using (var pen = new Pen(Ui.Border))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        if (!string.IsNullOrEmpty(title)) TextRenderer.DrawText(g, title, Ui.Bold, new Point(18, 14), Ui.Text);
    }
}

class Pill : Smooth
{
    public bool Primary;
    public float Radius = 10;
    bool hover;

    public Pill(string text, bool primary) { Text = text; Primary = primary; Font = Ui.Body; Cursor = Cursors.Hand; }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        Color c = Primary ? Ui.Accent : Ui.Field;
        if (hover && Enabled) c = Ui.Mix(c, Color.White, 0.12f);
        if (!Enabled) c = Ui.Mix(c, Ui.Card, 0.55f);
        Ui.Fill(g, c, new RectangleF(0, 0, Width - 1, Height - 1), Math.Min(Radius, Height / 2f));
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, !Enabled ? Ui.Faint : Primary ? Color.White : Ui.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

class NavItem : Smooth
{
    readonly string glyph;
    public bool Selected;
    bool hover;

    public NavItem(string glyph, string text) { this.glyph = glyph; Text = text; Font = Ui.Body; Cursor = Cursors.Hand; }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        if (Selected || hover) Ui.Fill(g, Selected ? Ui.Mix(Ui.Side, Ui.Accent, 0.24f) : Ui.Field, new RectangleF(0, 0, Width - 1, Height - 1), 9);
        var tf = TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
        TextRenderer.DrawText(g, glyph, Ui.Glyph, new Rectangle(14, 0, 24, Height), Selected ? Ui.Mix(Ui.Accent, Color.White, 0.35f) : Ui.Dim, tf);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(44, 0, Width - 48, Height), Selected || hover ? Ui.Text : Ui.Dim, tf);
    }
}

class Toggle : Smooth
{
    bool on;
    public event EventHandler Changed;

    public Toggle() { Size = new Size(44, 24); Cursor = Cursors.Hand; }

    public bool On
    {
        get { return on; }
        set { if (on == value) return; on = value; Invalidate(); if (Changed != null) Changed(this, EventArgs.Empty); }
    }

    public void SetSilently(bool value) { on = value; Invalidate(); }

    protected override void OnClick(EventArgs e) { On = !On; base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        Ui.Fill(g, on ? Ui.Accent : Ui.Field, new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f);
        float d = Height - 7;
        using (var knob = new SolidBrush(on ? Color.White : Ui.Dim)) g.FillEllipse(knob, on ? Width - d - 4 : 3, 3, d, d);
    }
}

class Slider : Smooth
{
    readonly int min, max;
    int val;
    public event EventHandler Changed;

    public Slider(int min, int max, int value) { this.min = min; this.max = max; val = Math.Max(min, Math.Min(max, value)); Height = 24; Cursor = Cursors.Hand; }

    public int Value
    {
        get { return val; }
        set
        {
            int v = Math.Max(min, Math.Min(max, value));
            if (v == val) return;
            val = v;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    void Seek(int x) { Value = min + (int)Math.Round((x - 8) / (double)Math.Max(1, Width - 16) * (max - min)); }
    protected override void OnMouseDown(MouseEventArgs e) { Seek(e.X); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Seek(e.X); base.OnMouseMove(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        float x = 8 + (val - min) / (float)Math.Max(1, max - min) * (Width - 16), mid = Height / 2f;
        Ui.Fill(g, Ui.Field, new RectangleF(8, mid - 2.5f, Width - 16, 5), 2.5f);
        Ui.Fill(g, Ui.Accent, new RectangleF(8, mid - 2.5f, x - 8, 5), 2.5f);
        using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, x - 8, mid - 8, 16, 16);
    }
}

class Bar : Smooth
{
    int value;
    public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        Ui.Fill(g, Ui.Field, new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f);
        if (value > 0) Ui.Fill(g, Ui.Accent, new RectangleF(0, 0, (Width - 1) * value / 100f, Height - 1), Height / 2f);
    }
}

class StatTile : Smooth
{
    readonly string title;
    string value = "-";
    public StatTile(string title) { this.title = title; }
    public string Value { get { return value; } set { if (this.value == value) return; this.value = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12))
        using (var fill = new SolidBrush(Ui.Card))
        using (var pen = new Pen(Ui.Border))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, title, Ui.Small, new Point(18, 14), Ui.Dim);
        TextRenderer.DrawText(g, value, Ui.Stat, new Point(16, 34), Ui.Text);
    }
}

// The live list of moves: name, time left (or READY) and a bar. Used on Overview and Moves.
class MovesView : Smooth
{
    readonly Func<List<LiveMove>> source;
    public string Empty = "";
    public MovesView(Func<List<LiveMove>> source) { this.source = source; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        var moves = source();
        if (moves.Count == 0)
        {
            TextRenderer.DrawText(g, Empty, Ui.Body, new Rectangle(0, 4, Width, Height), Ui.Dim, TextFormatFlags.WordBreak);
            return;
        }
        var now = DateTime.Now;
        int y = 2;
        foreach (var m in moves)
        {
            if (y + 40 > Height) break;
            double left = (m.ReadyAt - now).TotalSeconds;
            bool ready = left <= 0;
            TextRenderer.DrawText(g, m.Name, Ui.Bold, new Rectangle(0, y, Width - 130, 24), m.Used ? Ui.Text : Ui.Faint, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, !m.Used ? "not used yet" : ready ? "READY" : left.ToString("0.0") + "s", Ui.Bold, new Rectangle(Width - 130, y, 130, 24),
                !m.Used ? Ui.Faint : ready ? Ui.Accent : Ui.Dim, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            double frac = ready || m.Total <= 0 ? 1 : Math.Max(0, 1 - left / m.Total);
            Ui.Fill(g, Ui.Field, new RectangleF(0, y + 28, Width - 1, 6), 3);
            if (m.Used) Ui.Fill(g, ready ? Ui.Accent : Ui.Mix(Ui.Accent, Ui.Field, 0.45f), new RectangleF(0, y + 28, (float)((Width - 1) * frac), 6), 3);
            y += 46;
        }
    }
}

// A dark rounded text box.
class FieldBox : Panel
{
    public readonly TextBox Box;
    readonly bool multi;

    public FieldBox(bool multiline)
    {
        multi = multiline;
        BackColor = Ui.Field;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Ui.Field, ForeColor = Ui.Text, Font = Ui.Body, Multiline = multiline };
        Controls.Add(Box);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (multi) Box.SetBounds(10, 8, Width - 16, Height - 16);
        else Box.SetBounds(10, (Height - Box.PreferredHeight) / 2, Width - 20, Box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent != null ? Parent.BackColor : Ui.Card);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Ui.Fill(e.Graphics, Ui.Field, new RectangleF(0, 0, Width - 1, Height - 1), 8);
    }
}

// Full-screen dim layer: drag a box around the game's cooldown list.
class AreaPicker : Form
{
    public Rectangle Result;
    Point start;
    Rectangle sel;
    bool dragging;

    public AreaPicker(Rectangle window)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = window; // only the Roblox window can be picked
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Opacity = 0.5;
        Cursor = Cursors.Cross;
        DoubleBuffered = true;
        KeyPreview = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } }
    protected override void OnMouseDown(MouseEventArgs e) { start = e.Location; dragging = true; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!dragging) return;
        sel = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragging = false;
        if (sel.Width < 12 || sel.Height < 12) return;
        Result = new Rectangle(sel.X + Left, sel.Y + Top, sel.Width, sel.Height);
        DialogResult = DialogResult.OK;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var tip = "Drag a box around the cooldown list (move names and timers).  Esc to cancel";
        var size = TextRenderer.MeasureText(tip, Ui.Tip);
        TextRenderer.DrawText(g, tip, Ui.Tip, new Point(Math.Max(10, (Width - size.Width) / 2), 30), Color.White);
        using (var edge = new Pen(Ui.Accent, 4)) g.DrawRectangle(edge, 2, 2, Width - 4, Height - 4);
        if (sel.Width <= 0) return;
        using (var b = new SolidBrush(Color.FromArgb(120, 120, 135))) g.FillRectangle(b, sel);
        using (var p = new Pen(Ui.Accent, 3)) g.DrawRectangle(p, sel);
    }
}

class Overlay : Form
{
    readonly MainForm app;
    public bool Unlocked;
    public int RowsShown;
    Point grab;
    Font smallFont;

    public Overlay(MainForm a)
    {
        app = a;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(a.S.OverlayBg);
        DoubleBuffered = true;
        Location = new Point(a.S.OverlayX, a.S.OverlayY);
        Relayout();
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x20; return cp; } // toolwindow, no-activate, click-through
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { Native.SetWindowDisplayAffinity(Handle, 0x11); } catch { } // keep the overlay out of screen captures so Midnight never reads itself
    }

    float K { get { return app.S.Scale / 100f; } }

    public void Relayout()
    {
        Opacity = Math.Min(99, Math.Max(20, app.S.Opacity)) / 100.0; // <100% keeps it layered, which click-through needs
        float k = K;
        var old = Font;
        Font = new Font("Segoe UI Semibold", 9.5f * k);
        if (old != null && old != Control.DefaultFont) old.Dispose();
        if (smallFont != null) smallFont.Dispose();
        smallFont = new Font("Segoe UI", 8.5f * k); // made once per resize, not 20x a second while painting
        RowsShown = app.OverlayMoves().Count;
        int w = (int)(240 * k), h = (int)((14 + (Unlocked ? 22 : 0) + Math.Max(1, RowsShown) * 32) * k);
        ClientSize = new Size(w, h);
        var oldRegion = Region;
        using (var path = Ui.Round(new RectangleF(0, 0, w, h), 10 * k)) Region = new Region(path);
        if (oldRegion != null) oldRegion.Dispose();
        Invalidate();
    }

    public void SetUnlocked(bool on)
    {
        Unlocked = on;
        int ex = Native.GetWindowLong(Handle, -20);
        Native.SetWindowLong(Handle, -20, on ? ex & ~0x20 : ex | 0x20);
        if (!on) { app.S.OverlayX = Left; app.S.OverlayY = Top; }
        Relayout();
    }

    protected override void OnMouseDown(MouseEventArgs e) { grab = e.Location; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Unlocked && e.Button == MouseButtons.Left) Location = new Point(Cursor.Position.X - grab.X, Cursor.Position.Y - grab.Y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color oText = Color.FromArgb(app.S.OverlayText), oAccent = app.S.OverlayAccent == 0 ? Ui.Accent : Color.FromArgb(app.S.OverlayAccent),
            oDim = Ui.Mix(BackColor, oText, 0.62f), oField = Ui.Mix(BackColor, oText, 0.1f), oBorder = Ui.Mix(BackColor, oText, 0.16f);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = K;
        int w = ClientSize.Width;
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, w - 1.5f, ClientSize.Height - 1.5f), 10 * k))
        using (var pen = new Pen(Unlocked ? oAccent : oBorder, Unlocked ? 2 : 1)) g.DrawPath(pen, path);
        int pad = (int)(10 * k), y = (int)(8 * k);
        var small = smallFont;

        if (Unlocked) { TextRenderer.DrawText(g, "Drag me, then lock it in Midnight", small, new Point(pad, y), oAccent); y += (int)(22 * k); }

        var rows = app.OverlayMoves();
        if (rows.Count == 0)
        {
            TextRenderer.DrawText(g, "Waiting for cooldowns...", small, new Rectangle(pad, y, w - 2 * pad, (int)(26 * k)), oDim, TextFormatFlags.VerticalCenter);
            return;
        }
        var now = DateTime.Now;
        foreach (var m in rows)
        {
            double left = (m.ReadyAt - now).TotalSeconds;
            bool ready = left <= 0;
            // Ready moves fade out over their last second on the overlay, then drop off.
            float fade = ready ? (float)Math.Max(0, Math.Min(1, app.S.OverlayLinger + left)) : 1;
            Func<Color, Color> f = c => Ui.Mix(BackColor, c, fade);
            int rowH = (int)(18 * k);
            TextRenderer.DrawText(g, m.Name, Font, new Rectangle(pad, y, w - 2 * pad - (int)(56 * k), rowH), f(ready ? oText : oDim), TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, ready ? "READY" : left.ToString("0.0") + "s", Font, new Rectangle(w - pad - (int)(56 * k), y, (int)(56 * k), rowH),
                f(ready ? oAccent : oText), TextFormatFlags.Right);
            double frac = ready || m.Total <= 0 ? 1 : Math.Max(0, 1 - left / m.Total);
            Ui.Fill(g, f(oField), new RectangleF(pad, y + 21 * k, w - 2 * pad, 4 * k), 2 * k);
            Ui.Fill(g, f(ready ? oAccent : Ui.Mix(oAccent, oField, 0.4f)), new RectangleF(pad, y + 21 * k, (float)((w - 2 * pad) * frac), 4 * k), 2 * k);
            y += (int)(32 * k);
        }
    }
}

// ================= Key display (own overlay, like the video) =================
static class KeyArt
{
    static Font keyFont, cpsFont;
    static float keySize, cpsSize;
    public static readonly Graphics Measurer = Graphics.FromImage(new Bitmap(1, 1));

    public static List<string> Tokens(string keys)
    {
        return (keys ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Take(16).ToList();
    }

    static string Label(string t) { return t.Length == 1 ? t.ToUpperInvariant() : t; }

    static Font Cached(ref Font f, ref float size, float want)
    {
        if (f == null || Math.Abs(size - want) > 0.01f) { if (f != null) f.Dispose(); f = new Font("Segoe UI Semibold", want, GraphicsUnit.Pixel); size = want; }
        return f;
    }

    // Each key's box, plus the CPS pill under them, and the total size.
    public static List<RectangleF> Layout(Settings s, List<string> keys, out SizeF total, out RectangleF cpsBox)
    {
        float k = s.KeySize / 100f, size = 46 * k, gap = s.KeySpacing, x = 0, y = 0, maxW = 0, maxH = 0;
        var f = Cached(ref keyFont, ref keySize, 15 * k);
        var boxes = new List<RectangleF>();
        foreach (var t in keys)
        {
            float w = Math.Max(size, Measurer.MeasureString(Label(t), f).Width + 18 * k);
            var r = new RectangleF(x, y, w, size);
            boxes.Add(r);
            maxW = Math.Max(maxW, r.Right);
            maxH = Math.Max(maxH, r.Bottom);
            if (s.KeysColumn) y += size + gap; else x += w + gap;
        }
        cpsBox = RectangleF.Empty;
        if (s.KeysCps)
        {
            cpsBox = new RectangleF(0, maxH + (keys.Count > 0 ? gap : 0), Math.Max(maxW, 90 * k), 24 * k);
            maxW = Math.Max(maxW, cpsBox.Width);
            maxH = cpsBox.Bottom;
        }
        total = new SizeF(Math.Max(maxW, 1), Math.Max(maxH, 1));
        return boxes;
    }

    public static void Draw(Graphics g, Settings s, List<string> keys, List<RectangleF> boxes, RectangleF cpsBox, Func<string, bool> down, int cps, bool auto)
    {
        float k = s.KeySize / 100f;
        var f = Cached(ref keyFont, ref keySize, 15 * k);
        using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            for (int i = 0; i < keys.Count; i++)
            {
                bool d = down(keys[i]);
                int a = (int)(255 * (d ? s.PressedOpacity : s.KeyOpacity) / 100f);
                var r = boxes[i];
                var inner = RectangleF.Inflate(r, -s.KeyBorder / 2f, -s.KeyBorder / 2f);
                using (var path = Ui.Round(inner, Math.Min(inner.Width, inner.Height) / 2f * s.KeyRound / 100f))
                {
                    using (var b = new SolidBrush(Color.FromArgb(a, Color.FromArgb(d ? s.PressedColor : s.KeyColor)))) g.FillPath(b, path);
                    if (s.KeyBorder > 0)
                        using (var pen = new Pen(Color.FromArgb(Math.Max(a, 70), Color.FromArgb(s.KeyBorderColor)), s.KeyBorder)) g.DrawPath(pen, path);
                }
                using (var tb = new SolidBrush(Color.FromArgb(d ? s.PressedText : s.KeyText))) g.DrawString(Label(keys[i]), f, tb, r, center);
            }
            if (!cpsBox.IsEmpty)
            {
                Ui.Fill(g, Color.FromArgb((int)(255 * s.KeyOpacity / 100f), Color.FromArgb(s.KeyColor)), cpsBox, cpsBox.Height / 2 * s.KeyRound / 50f);
                using (var tb = new SolidBrush(Color.FromArgb(s.KeyText)))
                    g.DrawString(cps + " CPS" + (auto ? "  \u00B7  AUTO" : ""), Cached(ref cpsFont, ref cpsSize, 12 * k), tb, cpsBox, center);
            }
        }
    }
}

class KeyOverlay : Form
{
    readonly MainForm app;
    public bool Unlocked;
    string lastSig, keysFor;
    List<string> keys;

    public KeyOverlay(MainForm a)
    {
        app = a;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(a.S.KeysX, a.S.KeysY);
        Size = new Size(1, 1);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000 | 0x20; return cp; } // layered, toolwindow, no-activate, click-through
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { Native.SetWindowDisplayAffinity(Handle, 0x11); } catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84 && Unlocked) { m.Result = (IntPtr)2; return; } // unlocked: drag it from anywhere
        base.WndProc(ref m);
    }

    public List<string> KeyList()
    {
        if (keysFor != app.S.Keys) { keys = KeyArt.Tokens(app.S.Keys); keysFor = app.S.Keys; }
        return keys;
    }

    public void Dirty() { lastSig = null; }

    public void SetUnlocked(bool on)
    {
        Unlocked = on;
        int ex = Native.GetWindowLong(Handle, -20);
        Native.SetWindowLong(Handle, -20, on ? ex & ~0x20 : ex | 0x20);
        if (!on) { app.S.KeysX = Left; app.S.KeysY = Top; }
        Dirty();
        Render();
    }

    // Redraws only when something it shows actually changed (a key, the CPS number, auto clicking).
    public void Render()
    {
        if (!IsHandleCreated) return;
        var list = KeyList();
        var bits = new char[list.Count];
        for (int i = 0; i < bits.Length; i++) bits[i] = app.IsDown(list[i]) ? '1' : '0';
        // Idle: after KeysIdleHide seconds with no presses it fades out over half a second.
        double idle = app.KeysIdle();
        int hide = app.S.KeysIdleHide;
        byte alpha = (byte)(Unlocked || hide == 0 || idle <= hide ? 255 : Math.Max(0, 255 * (1 - (idle - hide) / 0.5)));
        string sig = new string(bits) + "|" + (app.S.KeysCps ? app.Cps() : -1) + "|" + app.Clicking + "|" + Unlocked + "|" + alpha;
        if (sig == lastSig) return;
        lastSig = sig;
        using (var bmp = Compose()) Push(bmp, alpha);
    }

    public Bitmap Compose()
    {
        var list = KeyList();
        SizeF total;
        RectangleF cpsBox;
        var boxes = KeyArt.Layout(app.S, list, out total, out cpsBox);
        int pad = Unlocked ? 8 : 2, top = Unlocked ? 22 : 0;
        int w = Math.Max((int)Math.Ceiling(total.Width) + pad * 2, Unlocked ? 130 : 1), h = (int)Math.Ceiling(total.Height) + pad * 2 + top;
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if (Unlocked)
            {
                Ui.Fill(g, Color.FromArgb(170, 12, 12, 16), new RectangleF(0, 0, w - 1, h - 1), 8);
                using (var pen = new Pen(Ui.Accent, 1.5f) { DashStyle = DashStyle.Dash }) g.DrawRectangle(pen, 1, 1, w - 3, h - 3);
                using (var b = new SolidBrush(Ui.Accent)) g.DrawString("Drag to move", Ui.Small, b, pad, 3);
            }
            g.TranslateTransform(pad, pad + top);
            KeyArt.Draw(g, app.S, list, boxes, cpsBox, app.IsDown, app.Cps(), app.Clicking);
        }
        return bmp;
    }

    void Push(Bitmap bmp, byte alpha)
    {
        IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen), hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(mem, hbmp);
        try
        {
            var size = new Native.SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new Native.POINT();
            var pos = new Native.POINT { x = Left, y = Top };
            var blend = new Native.BLEND { SourceConstantAlpha = alpha, AlphaFormat = 1 };
            Native.UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally
        {
            Native.SelectObject(mem, old);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(mem);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}

// Live preview on the Key display page: the same drawing on a dark card, reacting to your real presses.
class KeyPreview : Smooth
{
    readonly MainForm app;
    public KeyPreview(MainForm app) { this.app = app; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        using (var path = Ui.Round(new RectangleF(0, 0, Width - 1, Height - 1), 10))
        using (var bg = new LinearGradientBrush(ClientRectangle, Color.FromArgb(52, 32, 66), Color.FromArgb(20, 20, 26), 135f))
            g.FillPath(bg, path);
        var list = app.keyOverlay.KeyList();
        SizeF total;
        RectangleF cpsBox;
        var boxes = KeyArt.Layout(app.S, list, out total, out cpsBox);
        float sc = Math.Min(1f, Math.Min((Width - 24) / total.Width, (Height - 24) / total.Height));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform((Width - total.Width * sc) / 2, (Height - total.Height * sc) / 2);
        g.ScaleTransform(sc, sc);
        KeyArt.Draw(g, app.S, list, boxes, cpsBox, app.IsDown, app.Cps(), app.Clicking);
    }
}

class Swatch : Smooth
{
    public Color Value;
    public Swatch(Color c) { Value = c; Size = new Size(36, 26); Cursor = Cursors.Hand; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Begin(e, this);
        Ui.Fill(g, Value, new RectangleF(0, 0, Width - 1, Height - 1), 7);
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 7)) using (var pen = new Pen(Ui.Border)) g.DrawPath(pen, path);
    }
}

partial class MainForm : Form
{
    public Settings S;
    public readonly List<LiveMove> Moves = new List<LiveMove>();
    readonly List<LiveMove> overlayMoves = new List<LiveMove>();

    // What the timer overlay lists: moves you've used that are on cooldown or became ready in the last
    // few seconds (then they fade out), at most OverlayMax of them, the ones coming back soonest first.
    public List<LiveMove> OverlayMoves()
    {
        var now = DateTime.Now;
        overlayMoves.Clear();
        foreach (var m in Moves)
            if (m.Used && (now - m.ReadyAt).TotalSeconds < S.OverlayLinger) overlayMoves.Add(m);
        overlayMoves.Sort((a, b) => a.ReadyAt.CompareTo(b.ReadyAt));
        if (overlayMoves.Count > S.OverlayMax) overlayMoves.RemoveRange(S.OverlayMax, overlayMoves.Count - S.OverlayMax);
        return overlayMoves;
    }
    public bool M1, M2;
    volatile bool robloxFocused;
    IntPtr lastFg;
    readonly Queue<long> clicks = new Queue<long>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly HashSet<Keys> held = new HashSet<Keys>();
    Native.HookProc kbProc, mouseProc; // fields so the GC never collects the hook callbacks
    IntPtr kbHook, mouseHook;
    Mutex rbxMutex;
    EventWaitHandle rbxEvent;
    SpeechSynthesizer voice;
    public Overlay overlay;
    public KeyOverlay keyOverlay;
    KeyPreview keyPreview;
    Toggle keysToggle, overlayToggle, voiceToggle;
    Action renderKeys;
    long lastInput;
    readonly Dictionary<string, Keys> keyNames = new Dictionary<string, Keys>(StringComparer.OrdinalIgnoreCase);
    NotifyIcon tray;
    bool exiting, toldTray, startHidden, loadingGames;
    string pendingUri;
    System.Windows.Forms.Timer timer;
    DateTime nextStats;

    readonly object readLock = new object();
    Area readArea = new Area();
    IntPtr readWindow, robloxWindow;
    bool readWanted, previewWanted;
    Keys clickKey;
    readonly AutoResetEvent clickWake = new AutoResetEvent(false);
    volatile bool clicking;
    bool fineTimer;

    // Setting this wakes the click thread, so it sleeps instead of polling while idle.
    public bool Clicking
    {
        get { return clicking; }
        set { clicking = value; if (value) clickWake.Set(); }
    }

    readonly List<NavItem> nav = new List<NavItem>();
    readonly List<Panel> pages = new List<Panel>();
    Panel content, sidebar, areaPage, clickerPage;
    int navY;

    Label logo, versionLabel, statusLabel, sideStatus, clickStatus, areaInfo, rawText, parsedText, cpsBig;
    Bar progress;
    Pill playButton;
    Toggle multiToggle, defaultToggle;
    StatTile statWindows, statMoves, statClicker;
    MovesView liveView, movesView;
    PictureBox preview;
    FlowLayoutPanel gameChips;
    FieldBox gameName;

    readonly bool trayStart;

    public MainForm(string launchUri, bool preview, bool tray = false)
    {
        S = Settings.Load();
        trayStart = tray;
        clickKey = App.ParseKey(S.ClickKey);
        Ui.Accent = Color.FromArgb(S.Accent);
        Ui.SetTheme(Color.FromArgb(S.ThemeBg), Color.FromArgb(S.ThemeCard), Color.FromArgb(S.ThemeText));
        Text = "Midnight";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(1000, 750);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Bg;
        ForeColor = Ui.Text;
        Font = Ui.Body;
        Icon = MakeIcon(Ui.Accent);

        sidebar = new Panel { Dock = DockStyle.Left, Width = 220, BackColor = Ui.Side };
        content = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };
        Controls.Add(content);
        Controls.Add(sidebar);
        logo = Txt(sidebar, "Midnight", 22, 20, 190, new Font("Segoe UI Semibold", 17f), Ui.Accent);
        Txt(sidebar, "Roblox launcher", 24, 54, 190, Ui.Small, Ui.Dim);
        navY = 92;

        NavHeader("GENERAL");
        BuildOverview();
        BuildArea();
        BuildMoves();
        BuildVoice();
        BuildAppearance();
        NavHeader("TOOLS");
        BuildClicker();
        BuildKeys();
        BuildOverlay();
        BuildWindows();
        NavHeader("ROBLOX");
        BuildServers();
        BuildGraphics();
        BuildAvatar();
        BuildStats();
        BuildMods();
        BuildLauncher();
        sideStatus = Txt(sidebar, "", 24, navY + 10, 186, Ui.Small, Ui.Dim);
        sideStatus.Height = 64;
        ShowPage(0);

        overlay = new Overlay(this);
        keyOverlay = new KeyOverlay(this);
        renderKeys = UpdateKeys;
        RefreshGames();
        RefreshHome();
        if (!preview) StartServices(launchUri);
    }

    void StartServices(string launchUri)
    {
        try { voice = new SpeechSynthesizer(); } catch { voice = null; }

        kbProc = KeyboardHook;
        mouseProc = MouseHook;
        kbHook = Native.SetWindowsHookEx(13, kbProc, Native.GetModuleHandle(null), 0);
        mouseHook = Native.SetWindowsHookEx(14, mouseProc, Native.GetModuleHandle(null), 0);

        timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += delegate { Tick(); };
        timer.Start();

        if (S.MultiRoblox) multiToggle.SetSilently(TryMulti(false)); // keeps the setting on; retried once Roblox is closed

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Midnight", null, delegate { ShowFromTray(); });
        var playItem = new ToolStripMenuItem("Play Roblox", null, delegate { StartLaunch(null, false); });
        menu.Items.Add(playItem);
        menu.Items.Add("Roblox Studio", null, delegate { OpenStudio(); });
        menu.Opening += delegate { playItem.Text = RobloxCount() > 0 && rbxMutex != null ? "Open another Roblox" : "Play Roblox"; };
        var timerItem = new ToolStripMenuItem("Timer overlay") { CheckOnClick = true };
        var keysItem = new ToolStripMenuItem("Key display") { CheckOnClick = true };
        timerItem.CheckedChanged += delegate { if (S.Overlay == timerItem.Checked) return; S.Overlay = timerItem.Checked; overlayToggle.SetSilently(S.Overlay); S.Save(); };
        keysItem.CheckedChanged += delegate { if (S.KeysOn == keysItem.Checked) return; S.KeysOn = keysItem.Checked; keysToggle.SetSilently(S.KeysOn); S.Save(); };
        menu.Items.Add(timerItem);
        menu.Items.Add(keysItem);
        var voiceItem = new ToolStripMenuItem("Announcer") { CheckOnClick = true };
        voiceItem.CheckedChanged += delegate { if (S.Voice == voiceItem.Checked) return; S.Voice = voiceItem.Checked; voiceToggle.SetSilently(S.Voice); S.Save(); };
        menu.Items.Add(voiceItem);
        menu.Opening += delegate { voiceItem.Checked = S.Voice; };
        menu.Opening += delegate { timerItem.Checked = S.Overlay; keysItem.Checked = S.KeysOn; };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, delegate { exiting = true; Close(); });
        tray = new NotifyIcon { Icon = Icon, Text = "Midnight", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += delegate { ShowFromTray(); };
        ExtraTrayItems(menu, 3);
        StartExtras();

        pendingUri = launchUri;
        startHidden = launchUri != null || trayStart; // a roblox.com link, or Start with Windows: stay in the tray
        if (!IsHandleCreated) CreateHandle();

        // A second Midnight.exe (no link) signals this one to show itself instead of opening twice.
        var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Midnight_Show");
        Background(() => { while (showSignal.WaitOne()) Post(ShowFromTray); });
        Background(ClickLoop);
        Background(ReadLoop);

        FormClosing += (sender, e) =>
        {
            if (!exiting && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                Hide();
                S.Save();
                if (!toldTray) tray.ShowBalloonTip(3000, "Midnight is still running", "The overlay, auto clicker and multi-Roblox keep working. Right-click the tray icon to exit.", ToolTipIcon.Info);
                toldTray = true;
                return;
            }
            tray.Visible = false;
            if (overlay.Unlocked) overlay.SetUnlocked(false);
            if (keyOverlay.Unlocked) keyOverlay.SetUnlocked(false);
            S.Save();
            StopExtras();
            Native.UnhookWindowsHookEx(kbHook);
            Native.UnhookWindowsHookEx(mouseHook);
            ReleaseMulti();
        };
    }

    static void Background(ThreadStart work) { new Thread(work) { IsBackground = true }.Start(); }

    void Post(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } // app is closing
    }

    protected override void SetVisibleCore(bool value)
    {
        if (startHidden)
        {
            startHidden = false;
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            if (pendingUri != null) StartLaunch(pendingUri, false);
            return;
        }
        base.SetVisibleCore(value);
    }

    void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    static Icon MakeIcon(Color accent)
    {
        using (var bmp = IconImage(32, accent))
            return Icon.FromHandle(bmp.GetHicon()); // ponytail: the HICON is never freed; it's one icon for the app's lifetime
    }

    // The Midnight logo: accent rounded square with a white M. Used for the tray/window icon and Midnight.ico (the exe's icon).
    public static Bitmap IconImage(int size, Color accent)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            float k = size / 32f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            Ui.Fill(g, accent, new RectangleF(1 * k, 1 * k, 30 * k, 30 * k), 9 * k);
            using (var f = new Font("Segoe UI", 19 * k, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("M", f, Brushes.White, new RectangleF(0, 1 * k, size, size), center);
        }
        return bmp;
    }

    // Writes Midnight.ico (16-256 px, PNG inside) for build.bat to embed as the exe's icon.
    public static void SaveIco(string path)
    {
        var sizes = new[] { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = sizes.Select(sz => { using (var b = IconImage(sz, Color.FromArgb(139, 92, 246))) using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }).ToList();
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }
    }

    // ================= layout helpers =================
    static Label Txt(Control p, string text, int x, int y, int w, Font f, Color c)
    {
        int h = TextRenderer.MeasureText(string.IsNullOrEmpty(text) ? " " : text, f, new Size(w, 0), TextFormatFlags.WordBreak).Height;
        var l = new Label { Text = text, Font = f, ForeColor = c, BackColor = p.BackColor, AutoSize = false };
        l.SetBounds(x, y, w, h + 2);
        p.Controls.Add(l);
        return l;
    }

    static T Put<T>(Control p, T c, int x, int y, int w, int h) where T : Control
    {
        c.SetBounds(x, y, w, h);
        p.Controls.Add(c);
        return c;
    }

    static Pill Button(Control p, string text, bool primary, int x, int y, int w, int h, Action click)
    {
        var b = Put(p, new Pill(text, primary), x, y, w, h);
        b.Click += delegate { click(); };
        return b;
    }

    static Card AddCard(Control page, string title, int x, int y, int w, int h)
    {
        return Put(page, new Card(title), x, y, w, h);
    }

    // A settings row: bold title + grey description on the left, the control on the right.
    static int Row(Card c, int y, string title, string desc, Control right)
    {
        int textW = c.Width - 36 - (right != null ? right.Width + 24 : 0);
        var t = Txt(c, title, 18, y, textW, Ui.Bold, Ui.Text);
        int h = t.Height;
        if (desc != null) h += Txt(c, desc, 18, y + t.Height, textW, Ui.Small, Ui.Dim).Height;
        if (right != null)
        {
            right.Location = new Point(c.Width - 18 - right.Width, y + Math.Max(0, (h - right.Height) / 2));
            c.Controls.Add(right);
        }
        return y + h + 18;
    }

    static Toggle Tog(bool value, Action<bool> set)
    {
        var t = new Toggle();
        t.SetSilently(value);
        t.Changed += delegate { set(t.On); };
        return t;
    }

    static Control SliderBox(int min, int max, int value, Func<int, string> fmt, Action<int> set, int width = 300)
    {
        var box = new Panel { BackColor = Ui.Card, Size = new Size(width, 26) };
        var s = Put(box, new Slider(min, max, value), 0, 1, width - 64, 24);
        var l = Put(box, new Label { Text = fmt(value), ForeColor = Ui.Text, BackColor = Ui.Card, Font = Ui.Bold, TextAlign = ContentAlignment.MiddleRight }, width - 62, 0, 62, 26);
        s.Changed += delegate { l.Text = fmt(s.Value); set(s.Value); };
        return box;
    }

    Panel Page(string glyph, string title, string sub)
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Visible = false };
        content.Controls.Add(page);
        Txt(page, title, 30, 22, 720, Ui.Title, Ui.Text);
        Txt(page, sub, 33, 64, 720, Ui.Body, Ui.Dim);
        int index = pages.Count;
        pages.Add(page);
        var item = Put(sidebar, new NavItem(glyph, title), 12, navY, 196, 31);
        item.Click += delegate { ShowPage(index); };
        nav.Add(item);
        navY += 33;
        return page;
    }

    void NavHeader(string text)
    {
        Txt(sidebar, text, 26, navY + 6, 180, Ui.Caps, Ui.Faint);
        navY += 26;
    }

    public int PageCount { get { return pages.Count; } }

    public void ShowPage(int index)
    {
        S.Save();
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Visible = i == index;
            nav[i].Selected = i == index;
            nav[i].Invalidate();
        }
    }

    static void InvalidateAll(Control c)
    {
        c.Invalidate();
        foreach (Control child in c.Controls) InvalidateAll(child);
    }

    // ================= pages =================
    void BuildOverview()
    {
        var p = Page("\uE80F", "Overview", "Launch Roblox and keep an eye on your cooldowns.");
        var c = AddCard(p, "Roblox", 32, 104, 716, 172);
        versionLabel = Txt(c, "", 18, 40, 680, Ui.Small, Ui.Dim);
        playButton = Button(c, "\u25B6   Play Roblox", true, 18, 68, 220, 48, () => StartLaunch(null, false));
        playButton.Font = new Font("Segoe UI Semibold", 12f);
        Button(c, "Update / Repair", false, 250, 68, 160, 48, () => StartLaunch(null, true));
        Button(c, "Roblox Studio", false, 422, 68, 160, 48, OpenStudio);
        Button(c, "Rejoin", false, 594, 68, 104, 48, () => Rejoin(null));
        progress = Put(c, new Bar(), 18, 130, 680, 6);
        statusLabel = Txt(c, "", 18, 142, 680, Ui.Small, Ui.Dim);

        int tw = (716 - 24) / 3;
        statWindows = Put(p, new StatTile("Roblox windows"), 32, 290, tw, 84);
        statMoves = Put(p, new StatTile("Moves tracked"), 32 + tw + 12, 290, tw, 84);
        statClicker = Put(p, new StatTile("Auto clicker"), 32 + 2 * (tw + 12), 290, tw, 84);

        var live = AddCard(p, "Live cooldowns", 32, 388, 716, 252);
        liveView = Put(live, new MovesView(() => Moves) { Empty = "Nothing yet. Pick your Cooldown area, then play: moves show up here as soon as the game shows them." }, 18, 48, 680, 192);
    }

    void BuildArea()
    {
        areaPage = Page("\uE7A8", "Cooldown area", "Show Midnight where your game lists its cooldowns. It reads the names and timers from there.");
        var c = AddCard(areaPage, "Game", 32, 104, 430, 370);
        Txt(c, "Each game remembers its own area.", 18, 40, 390, Ui.Small, Ui.Dim);
        gameChips = Put(c, new FlowLayoutPanel { BackColor = Ui.Card, WrapContents = false }, 18, 66, 394, 36);
        Txt(c, "Name", 18, 118, 60, Ui.Bold, Ui.Text);
        gameName = Put(c, new FieldBox(false), 78, 110, 254, 36);
        Button(c, "Delete", false, 340, 110, 72, 36, () =>
        {
            if (S.Areas.Count > 1) S.Areas.RemoveAt(S.ActiveArea);
            else S.Areas[0] = new Area();
            S.ActiveArea = 0;
            S.LoadProfile(S.Areas[0]);
            ApplyProfileUi();
            Moves.Clear();
            RefreshGames();
        });
        preview = Put(c, new PictureBox { BackColor = Ui.Field, SizeMode = PictureBoxSizeMode.Zoom }, 18, 160, 394, 140);
        areaInfo = Txt(c, "", 18, 318, 250, Ui.Small, Ui.Dim);
        Button(c, "Select area", true, 282, 312, 130, 38, PickArea);

        gameName.Box.TextChanged += delegate
        {
            if (loadingGames) return;
            S.Current().Name = gameName.Box.Text;
            var chip = gameChips.Controls[S.ActiveArea];
            chip.Text = ChipName(S.Current());
            chip.Width = ChipWidth(chip.Text);
        };

        var how = AddCard(areaPage, "How it works", 474, 104, 274, 370);
        int y = 50;
        y = Step(how, "1", "Pick the spot", "Join your game, press Select area and drag a box around the cooldown list. Only the Roblox window is read.", y);
        y = Step(how, "2", "Check what it reads", "The boxes below should show your move names and timers.", y);
        Step(how, "3", "Play", "Cooldowns show on the overlay, and you hear when a move is ready.", y);

        var reads = AddCard(areaPage, "What Midnight reads", 32, 488, 716, 152);
        Txt(reads, "Text on screen", 18, 42, 330, Ui.Small, Ui.Dim);
        Txt(reads, "Moves found", 370, 42, 330, Ui.Small, Ui.Dim);
        rawText = Put(reads, new Label { Font = Ui.Mono, ForeColor = Ui.Text, BackColor = Ui.Card, AutoEllipsis = true }, 18, 64, 330, 78);
        parsedText = Put(reads, new Label { Font = Ui.Mono, ForeColor = Ui.Accent, BackColor = Ui.Card, AutoEllipsis = true }, 370, 64, 330, 78);
    }

    static int Step(Card c, string n, string title, string desc, int y)
    {
        var badge = Put(c, new Pill(n, true) { Radius = 13, Cursor = Cursors.Default, Font = Ui.Bold }, 18, y, 26, 26);
        badge.TabStop = false;
        var t = Txt(c, title, 56, y + 2, 200, Ui.Bold, Ui.Text);
        var d = Txt(c, desc, 56, t.Bottom, 200, Ui.Small, Ui.Dim);
        return d.Bottom + 20;
    }

    void BuildMoves()
    {
        var p = Page("\uE8FD", "Moves", "Moves read from your cooldown area. The list fills in by itself as you play.");
        var c = AddCard(p, "Detected moves", 32, 104, 716, 536);
        Button(c, "Clear list", false, 716 - 18 - 110, 12, 110, 32, () => Moves.Clear());
        movesView = Put(c, new MovesView(() => Moves) { Empty = "No moves yet. Pick your Cooldown area and play a little." }, 18, 58, 680, 464);
    }

    void BuildVoice()
    {
        var p = Page("\uE767", "Voice", "Hear when a move is ready, like \"Water Dragon ready\".");
        var c = AddCard(p, null, 32, 104, 716, 400);
        int y = 20;
        voiceToggle = Tog(S.Voice, on => S.Voice = on);
        y = Row(c, y, "Announce ready moves", "Says the move's name out loud when its cooldown ends. Also in the tray icon's menu.", voiceToggle);
        y = Row(c, y, "Volume", null, SliderBox(0, 100, S.VoiceVolume, v => v + "%", v => S.VoiceVolume = v));
        y = Row(c, y, "Speed", "Faster speech means you hear it sooner in a fight.", SliderBox(-5, 5, S.VoiceRate, v => (v > 0 ? "+" : "") + v, v => S.VoiceRate = v));
        y = Row(c, y, "Try it", "Plays a sample announcement.", new Pill("Test voice", false) { Size = new Size(130, 36) });
        c.Controls[c.Controls.Count - 1].Click += delegate { Say("Water Dragon ready"); };
        c.Height = y;
    }

    void BuildClicker()
    {
        clickerPage = Page("\uE962", "Auto clicker", "Clicks the left mouse button for you: with a hotkey, or while you hold Mouse 1.");
        var speed = AddCard(clickerPage, "Speed", 32, 104, 716, 146);
        cpsBig = Put(speed, new Label { Text = S.Cps.ToString(), Font = Ui.Big, ForeColor = Ui.Text, BackColor = Ui.Card, TextAlign = ContentAlignment.BottomLeft }, 16, 36, 76, 52);
        Txt(speed, "clicks per second", 92, 62, 200, Ui.Body, Ui.Dim);
        var cps = Put(speed, new Slider(1, 50, S.Cps), 18, 102, 680, 26);
        cps.Changed += delegate { S.Cps = cps.Value; cpsBig.Text = cps.Value.ToString(); };
        cpsSlider = cps;

        var ctl = AddCard(clickerPage, null, 32, 264, 716, 330);
        int y = 20;
        y = Row(ctl, y, "Enable auto clicker", "Nothing clicks until you press the hotkey (Toggle) or hold Mouse 1 (Hold M1).", Tog(S.ClickArmed, on => { S.ClickArmed = on; if (!on) Clicking = false; }));

        var key = new FieldBox(false) { Size = new Size(140, 36) };
        key.Box.Text = S.ClickKey;
        key.Box.ReadOnly = true;
        key.Box.BackColor = Ui.Field;
        key.Box.KeyDown += (s, e) => { S.ClickKey = e.KeyCode.ToString(); clickKey = e.KeyCode; key.Box.Text = S.ClickKey; e.SuppressKeyPress = true; };
        y = Row(ctl, y, "Hotkey", "For Toggle mode. Click the box, then press the key you want.", key);

        var seg = new Panel { BackColor = Ui.Card, Size = new Size(212, 36) };
        var toggleMode = Put(seg, new Pill("Toggle", !S.ClickHold), 0, 0, 102, 36);
        var holdMode = Put(seg, new Pill("Hold M1", S.ClickHold), 110, 0, 102, 36);
        Action<bool> setMode = hold => { S.ClickHold = hold; Clicking = false; toggleMode.Primary = !hold; holdMode.Primary = hold; toggleMode.Invalidate(); holdMode.Invalidate(); };
        setClickMode = setMode;
        toggleMode.Click += delegate { setMode(false); };
        holdMode.Click += delegate { setMode(true); };
        y = Row(ctl, y, "Mode", "Toggle: the hotkey starts and stops it. Hold M1: clicks while you hold the left mouse button.", seg);
        y = Row(ctl, y, "Only in Roblox", "Never clicks in other windows.", Tog(S.ClickRobloxOnly, on => S.ClickRobloxOnly = on));
        ctl.Height = y;
        clickStatus = Txt(clickerPage, "", 34, ctl.Bottom + 14, 700, Ui.Bold, Ui.Dim);
    }

    void BuildKeys()
    {
        var p = Page("\uE765", "Key display", "Shows the keys and mouse buttons you press, on top of your game.");
        var pv = AddCard(p, "Preview", 32, 104, 400, 160);
        keyPreview = Put(pv, new KeyPreview(this), 18, 44, 364, 100);

        var opts = AddCard(p, null, 32, 276, 400, 364);
        int y = 16;
        keysToggle = Tog(S.KeysOn, on => S.KeysOn = on);
        y = Row(opts, y, "Show key display", "Also in the tray icon's menu.", keysToggle);
        y = Row(opts, y, "Move key display", "Unlock, drag it anywhere, then lock it.", Tog(false, on => keyOverlay.SetUnlocked(on)));
        y = Row(opts, y, "Show clicks per second", null, Tog(S.KeysCps, on => { S.KeysCps = on; KeysRestyled(); }));
        y = Row(opts, y, "Only while Roblox is active", null, Tog(S.KeysRobloxOnly, on => S.KeysRobloxOnly = on));
        y = Row(opts, y, "Stack keys vertically", null, Tog(S.KeysColumn, on => { S.KeysColumn = on; KeysRestyled(); }));
        y = Row(opts, y, "Hide when idle", null, SliderBox(0, 60, S.KeysIdleHide, v => v == 0 ? "Never" : v + "s", v => S.KeysIdleHide = v, 200));
        var field = new FieldBox(false) { Size = new Size(150, 34) };
        field.Box.Text = S.Keys;
        keysField = field;
        field.Box.TextChanged += delegate { S.Keys = field.Box.Text; KeysRestyled(); };
        Row(opts, y, "Keys", "M1, M2, letters, Space, Shift...", field);

        var colours = AddCard(p, "Colours", 446, 104, 302, 166);
        ColourCell(colours, "Key", 18, 46, () => S.KeyColor, v => S.KeyColor = v);
        ColourCell(colours, "Pressed", 160, 46, () => S.PressedColor, v => S.PressedColor = v);
        ColourCell(colours, "Text", 18, 84, () => S.KeyText, v => S.KeyText = v);
        ColourCell(colours, "Pressed text", 160, 84, () => S.PressedText, v => S.PressedText = v);
        ColourCell(colours, "Border", 18, 122, () => S.KeyBorderColor, v => S.KeyBorderColor = v);

        var style = AddCard(p, "Style", 446, 282, 302, 358);
        y = 46;
        y = Tune(style, y, "Size", 60, 200, S.KeySize, v => v + "%", v => S.KeySize = v);
        y = Tune(style, y, "Roundness", 0, 100, S.KeyRound, v => v + "%", v => S.KeyRound = v);
        y = Tune(style, y, "Spacing", 0, 30, S.KeySpacing, v => v + " px", v => S.KeySpacing = v);
        y = Tune(style, y, "Border width", 0, 6, S.KeyBorder, v => v + " px", v => S.KeyBorder = v);
        y = Tune(style, y, "Key opacity", 0, 100, S.KeyOpacity, v => v + "%", v => S.KeyOpacity = v);
        Tune(style, y, "Pressed opacity", 0, 100, S.PressedOpacity, v => v + "%", v => S.PressedOpacity = v);
    }

    void KeysRestyled()
    {
        keyOverlay.Dirty();
        keyPreview.Invalidate();
    }

    void ColourCell(Card c, string label, int x, int y, Func<int> get, Action<int> set)
    {
        var sw = Put(c, new Swatch(Color.FromArgb(get())), x, y, 36, 26);
        Txt(c, label, x + 46, y + 3, 96, Ui.Body, Ui.Text);
        sw.Click += delegate
        {
            using (var d = new ColorDialog { Color = sw.Value, FullOpen = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                sw.Value = d.Color;
                sw.Invalidate();
                set(d.Color.ToArgb());
                KeysRestyled();
            }
        };
    }

    // Compact slider: label and value on one line, slider underneath.
    int Tune(Card c, int y, string label, int min, int max, int value, Func<int, string> fmt, Action<int> set)
    {
        Txt(c, label, 18, y, 180, Ui.Bold, Ui.Text);
        var shown = Put(c, new Label { Text = fmt(value), ForeColor = Ui.Dim, BackColor = Ui.Card, Font = Ui.Small, TextAlign = ContentAlignment.MiddleRight }, c.Width - 18 - 80, y, 80, 22);
        var s = Put(c, new Slider(min, max, value), 12, y + 22, c.Width - 24, 24);
        s.Changed += delegate { shown.Text = fmt(s.Value); set(s.Value); KeysRestyled(); };
        return y + 50;
    }

    void BuildOverlay()
    {
        var p = Page("\uE890", "Timer overlay", "The cooldown box that sits near your character. It only shows while Roblox is focused.");
        var c = AddCard(p, null, 32, 104, 716, 500);
        int y = 20;
        overlayToggle = Tog(S.Overlay, on => S.Overlay = on);
        y = Row(c, y, "Show overlay", "Cooldown timers on top of Roblox. Also in the tray menu.", overlayToggle);
        y = Row(c, y, "Hide ready moves after", "A move stays this long once it's ready, then fades away. Unused moves never show.",
            SliderBox(1, 120, S.OverlayLinger, v => v + "s", v => S.OverlayLinger = v));
        y = Row(c, y, "Max moves shown", "Keeps the overlay small. The ones coming back soonest go first.",
            SliderBox(1, 10, S.OverlayMax, v => v.ToString(), v => S.OverlayMax = v));
        y = Row(c, y, "Move overlay", "Unlock it, drag it where you want, then lock it again.", Tog(false, on => overlay.SetUnlocked(on)));
        y = Row(c, y, "Size", null, SliderBox(70, 160, S.Scale, v => v + "%", v => { S.Scale = v; overlay.Relayout(); }));
        y = Row(c, y, "Opacity", null, SliderBox(20, 99, S.Opacity, v => v + "%", v => { S.Opacity = v; overlay.Relayout(); }));
        var swatch = new Pill("", true) { Size = new Size(64, 32) };
        swatch.Click += delegate
        {
            using (var d = new ColorDialog { Color = Ui.Accent, FullOpen = true })
                if (d.ShowDialog(this) == DialogResult.OK) SetAccent(d.Color);
        };
        y = Row(c, y, "Colour", "Used for the overlay, buttons and highlights.", swatch);
        c.Height = y;
    }

    void BuildLauncher()
    {
        var p = Page("\uE768", "Launcher", "How Roblox opens and runs.");
        var c = AddCard(p, null, 32, 104, 350, 300);
        int y = 20;
        multiToggle = Tog(false, on =>
        {
            if (on && rbxMutex == null && !TryMulti(true)) { multiToggle.On = false; return; }
            if (!on) ReleaseMulti();
            S.MultiRoblox = on;
        });
        y = Row(c, y, "Multi-Roblox", "Keep every Roblox window open, for alts or playing two games at once.", multiToggle);
        defaultToggle = Tog(Installer.IsDefault(), on => { if (on) Installer.MakeDefault(S); else Installer.Restore(S); RefreshHome(); });
        y = Row(c, y, "Open website games with Midnight", "The Play button on roblox.com launches through Midnight, with your flags and multi-Roblox.", defaultToggle);
        var fps = new FieldBox(false) { Size = new Size(100, 36) };
        fps.Box.Text = S.FpsCap.ToString();
        y = Row(c, y, "FPS cap", "0 = Roblox default. Try your monitor's refresh rate, like 144.", fps);
        startupToggle = Tog(Startup.Enabled(), on => Startup.Set(on));
        y = Row(c, y, "Start with Windows", "Starts quietly in the tray, so everything is ready first.", startupToggle);
        c.Height = y;
        BuildLauncherExtras(p, 104, c.Height);

        var f = AddCard(p, "FastFlags", 32, Math.Max(c.Bottom, 404) + 14, 716, 730 - Math.Max(c.Bottom, 404) - 14);
        Txt(f, "Extra flags as JSON. Roblox only allows some flags; the rest are ignored. Applied on the next launch.", 18, 42, 680, Ui.Small, Ui.Dim);
        var json = Put(f, new FieldBox(true), 18, 68, 680, f.Height - 68 - 60);
        json.Box.Font = Ui.Mono;
        json.Box.Text = S.FastFlags;
        var saved = Txt(f, "", 142, f.Height - 44, 540, Ui.Small, Ui.Dim);
        Button(f, "Save", true, 18, f.Height - 50, 110, 36, () =>
        {
            int cap;
            if (!int.TryParse(fps.Box.Text.Trim(), out cap) || cap < 0 || cap > 1000) { saved.ForeColor = Color.IndianRed; saved.Text = "FPS cap must be a number from 0 to 1000."; return; }
            string bad;
            Installer.ParseFlags(json.Box.Text, out bad);
            if (bad != null) { saved.ForeColor = Color.IndianRed; saved.Text = bad; return; }
            S.FastFlags = json.Box.Text;
            S.FpsCap = cap;
            S.Save();
            saved.ForeColor = Ui.Dim;
            saved.Text = "Saved. Applies the next time Roblox launches.";
        });
    }

    void SetAccent(Color c)
    {
        S.Accent = c.ToArgb();
        Ui.Accent = c;
        logo.ForeColor = c;
        parsedText.ForeColor = c;
        InvalidateAll(this);
        overlay.Invalidate();
    }

    void OpenStudio()
    {
        var exe = Installer.StudioExe();
        if (exe == null)
        {
            if (MessageBox.Show(this, "Roblox Studio isn't installed. Open Roblox's download page?", "Midnight", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start("https://create.roblox.com/download");
            return;
        }
        Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
        statusLabel.Text = "Opening Roblox Studio";
    }

    void RefreshHome()
    {
        var dir = Installer.Installed();
        versionLabel.Text = dir == null ? "Roblox isn't installed in Midnight yet. Press Play to download it." : "Installed: " + Path.GetFileName(dir);
        defaultToggle.SetSilently(Installer.IsDefault());
    }

    void RefreshGames()
    {
        var cur = S.Current();
        loadingGames = true;
        gameChips.SuspendLayout();
        while (gameChips.Controls.Count > 0) gameChips.Controls[0].Dispose();
        for (int i = 0; i < S.Areas.Count; i++)
        {
            int index = i;
            var chip = new Pill(ChipName(S.Areas[i]), i == S.ActiveArea) { Radius = 17, Margin = new Padding(0, 0, 8, 0) };
            chip.Size = new Size(ChipWidth(chip.Text), 34);
            chip.Click += delegate { if (S.ActiveArea == index) return; S.SnapshotProfile(); S.ActiveArea = index; S.LoadProfile(S.Areas[index]); ApplyProfileUi(); Moves.Clear(); RefreshGames(); };
            gameChips.Controls.Add(chip);
        }
        var add = new Pill("+ New game", false) { Radius = 17, Size = new Size(108, 34), Margin = Padding.Empty };
        add.Click += delegate { S.SnapshotProfile(); S.Areas.Add(new Area { Name = "Game " + (S.Areas.Count + 1) }); S.ActiveArea = S.Areas.Count - 1; Moves.Clear(); RefreshGames(); };
        gameChips.Controls.Add(add);
        gameChips.ResumeLayout();
        gameName.Box.Text = cur.Name;
        loadingGames = false;
        areaInfo.Text = cur.Describe();
        lock (readLock) readArea = new Area { X = cur.X, Y = cur.Y, W = cur.W, H = cur.H, Rel = cur.Rel, Right = cur.Right, Bottom = cur.Bottom };
        if (preview.Image != null) { preview.Image.Dispose(); preview.Image = null; }
        rawText.Text = parsedText.Text = "";
    }

    static string ChipName(Area a) { return a.Name.Length == 0 ? "(no name)" : a.Name.Length > 14 ? a.Name.Substring(0, 13) + "..." : a.Name; }
    static int ChipWidth(string text) { return TextRenderer.MeasureText(text, Ui.Body).Width + 30; }

    IntPtr FindRoblox()
    {
        if (robloxWindow != IntPtr.Zero && Native.IsWindow(robloxWindow)) return robloxWindow;
        IntPtr found = IntPtr.Zero;
        foreach (var p in Process.GetProcessesByName("RobloxPlayerBeta"))
        {
            if (found == IntPtr.Zero) found = p.MainWindowHandle;
            p.Dispose();
        }
        return found;
    }

    void PickArea()
    {
        var h = FindRoblox();
        if (h == IntPtr.Zero)
        {
            MessageBox.Show(this, "Open Roblox and join your game first, then press Select area.", "Midnight", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Hide();
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9);
        Native.SetForegroundWindow(h);
        Thread.Sleep(350); // let Roblox come to the front
        var window = Native.ClientArea(h);
        if (window.Width > 0)
            using (var picker = new AreaPicker(window))
            {
                if (picker.ShowDialog() == DialogResult.OK)
                {
                    S.Current().SetFrom(picker.Result, window);
                    LinkAreaToGame(S.Current(), h); // this profile now switches in automatically for this game
                    Moves.Clear();
                    S.Save();
                }
            }
        ShowFromTray();
        RefreshGames();
    }

    // ================= screen reading =================
    void ReadLoop()
    {
        Bitmap shot = null;
        int[] pixels = null;
        long lastHash = 0;
        List<string> lastLines = null;
        while (true)
        {
            Area area;
            IntPtr wnd;
            bool want, wantPreview;
            lock (readLock) { area = readArea; wnd = readWindow; want = readWanted; wantPreview = previewWanted; }
            // Only ever reads inside the Roblox window, and only while Roblox is the window in front.
            var r = want && area.Picked && !Native.IsIconic(wnd) ? area.On(Native.ClientArea(wnd)) : Rectangle.Empty;
            if (r.Width < 8 || r.Height < 8) { Thread.Sleep(150); continue; }
            try
            {
                if (shot == null || shot.Width != r.Width || shot.Height != r.Height)
                {
                    if (shot != null) shot.Dispose();
                    shot = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
                    pixels = new int[r.Width * r.Height];
                    lastLines = null;
                }
                using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);

                // Same pixels as last time = same text: skip the OCR (most of the cost) and reuse the last result.
                var data = shot.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                shot.UnlockBits(data);
                long hash = unchecked((long)14695981039346656037UL);
                for (int i = 0; i < pixels.Length; i++) hash = unchecked((hash ^ pixels[i]) * 1099511628211L);
                var lines = hash == lastHash && lastLines != null ? lastLines : ScreenText.Read(shot);
                lastHash = hash;
                lastLines = lines;

                var copy = wantPreview ? (Bitmap)shot.Clone() : null;
                var t = DateTime.Now;
                Post(() => OnRead(copy, lines, t));
            }
            catch (Exception e)
            {
                string msg = e.Message;
                Post(() => { rawText.Text = "Can't read the screen: " + msg; });
                Thread.Sleep(2000);
            }
            Thread.Sleep(220);
        }
    }

    public void OnRead(Bitmap shot, List<string> lines, DateTime t)
    {
        var parsed = Cooldowns.Parse(lines);
        Cooldowns.Apply(Moves, parsed, t);
        if (stats != null) foreach (var m in Moves) if (m.Started == t) stats.CountMove(m.Name);
        if (shot == null) return;
        if (!areaPage.Visible) { shot.Dispose(); return; }
        var old = preview.Image;
        preview.Image = shot;
        if (old != null) old.Dispose();
        rawText.Text = lines.Count == 0 ? "(no text found)" : string.Join("\n", lines);
        parsedText.Text = parsed.Count == 0 ? "(no moves found)" : string.Join("\n", parsed.Select(x => x.Timer ? x.Name + "  " + x.Seconds.ToString("0.#") + "s" : x.Name + "  ready"));
    }

    // ================= launching =================
    int RobloxCount()
    {
        var procs = Process.GetProcessesByName("RobloxPlayerBeta");
        foreach (var p in procs) p.Dispose();
        return procs.Length;
    }

    void StartLaunch(string uri, bool repair)
    {
        if (!repair)
        {
            if (S.MultiRoblox && rbxMutex == null) multiToggle.SetSilently(TryMulti(false)); // keeps the setting on; retried once Roblox is closed // works once every Roblox window is closed
            if (rbxMutex == null && RobloxCount() > 0 && Visible &&
                MessageBox.Show(this, "Roblox is already open and Multi-Roblox isn't holding its lock, so opening another Roblox will close the one that's open.\n\n" +
                    "To keep both: close Roblox, make sure Multi-Roblox is on (Launcher page), then open them from Midnight.\n\nOpen anyway?",
                    "Midnight", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        }
        playButton.Enabled = false;
        S.Save();
        Background(() =>
        {
            Action<string, int> report = (msg, pct) => Post(() => { statusLabel.Text = msg; progress.Value = pct; });
            try
            {
                if (repair) Installer.Ensure(report, true);
                if (!repair || uri != null) Installer.Run(uri, report);
            }
            catch (Exception e)
            {
                report("Error: " + e.Message, 0);
                Post(() => { if (!Visible && tray != null) tray.ShowBalloonTip(5000, "Midnight couldn't start Roblox", e.Message, ToolTipIcon.Error); });
            }
            Post(() => { playButton.Enabled = true; RefreshHome(); });
        });
    }

    // ================= multi-Roblox: hold Roblox's single-instance lock so it never closes other windows =================
    bool TryMulti(bool warn)
    {
        bool created;
        var m = new Mutex(true, "ROBLOX_singletonMutex", out created);
        if (!created)
        {
            m.Dispose();
            if (warn) MessageBox.Show(this, "Roblox is already open. Close every Roblox window, then turn Multi-Roblox on again.", "Midnight", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else statusLabel.Text = "Multi-Roblox is off because Roblox was already open. Close Roblox, then turn it on in Launcher.";
            return false;
        }
        rbxMutex = m;
        rbxEvent = new EventWaitHandle(false, EventResetMode.ManualReset, "ROBLOX_singletonEvent");
        return true;
    }

    void ReleaseMulti()
    {
        if (rbxMutex != null) { rbxMutex.ReleaseMutex(); rbxMutex.Dispose(); rbxMutex = null; }
        if (rbxEvent != null) { rbxEvent.Dispose(); rbxEvent = null; }
    }

    // ================= input =================
    IntPtr KeyboardHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var k = (Keys)Marshal.ReadInt32(l);
            int msg = w.ToInt32();
            if ((Marshal.ReadInt32(l, 8) & 0x10) != 0) return Native.CallNextHookEx(kbHook, code, w, l); // injected (e.g. our Game Bar shortcut)
            if (msg == 0x100 || msg == 0x104) { if (held.Add(k)) { OnKeyDown(k); ExtraKey(k); KeysChanged(); } }
            else if (msg == 0x101 || msg == 0x105) { if (held.Remove(k)) KeysChanged(); }
        }
        return Native.CallNextHookEx(kbHook, code, w, l);
    }

    // Runs inside the system-wide keyboard hook: keep it tiny, or every keypress in Windows lags.
    void OnKeyDown(Keys k)
    {
        if (!S.ClickArmed || S.ClickHold || k != clickKey) return; // the hotkey is for Toggle mode
        if (ActiveForm == this && clickerPage.Visible) return;      // you're choosing the hotkey, not using it
        Clicking = !Clicking;
    }

    IntPtr MouseHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            // Clicks the auto clicker sends are marked "injected". They count toward CPS, but only your
            // real finger on the button decides M1 held / released, so its own clicks can't stop the hold.
            bool real = (Marshal.ReadInt32(l, 12) & 1) == 0;
            switch (w.ToInt32())
            {
                case 0x201:
                    CountClick();
                    if (!real) break;
                    M1 = true;
                    if (S.ClickArmed && S.ClickHold) Clicking = true;
                    KeysChanged();
                    break;
                case 0x202:
                    if (!real) break;
                    M1 = false;
                    if (S.ClickHold) Clicking = false;
                    KeysChanged();
                    break;
                case 0x204: if (real) { M2 = true; KeysChanged(); } CountClick(); break;
                case 0x205: if (real) { M2 = false; KeysChanged(); } break;
            }
        }
        return Native.CallNextHookEx(mouseHook, code, w, l);
    }

    // Called from the input hooks on every real press / release: marks activity and queues a redraw
    // (queued, so the hook itself returns instantly).
    void KeysChanged()
    {
        lastInput = clock.ElapsedMilliseconds;
        if (keyOverlay != null && S.KeysOn) BeginInvoke(renderKeys);
    }

    public double KeysIdle() { return Clicking ? 0 : (clock.ElapsedMilliseconds - lastInput) / 1000.0; }

    void UpdateKeys()
    {
        bool idleGone = S.KeysIdleHide > 0 && KeysIdle() > S.KeysIdleHide + 0.5;
        bool show = keyOverlay.Unlocked || (S.KeysOn && (!S.KeysRobloxOnly || robloxFocused) && !idleGone);
        if (show != keyOverlay.Visible) { keyOverlay.Visible = show; keyOverlay.Dirty(); }
        if (show) keyOverlay.Render(); // cheap: it skips drawing unless something changed
    }

    public bool IsDown(string token)
    {
        if (token.Equals("M1", StringComparison.OrdinalIgnoreCase)) return M1;
        if (token.Equals("M2", StringComparison.OrdinalIgnoreCase)) return M2;
        switch (token.ToLowerInvariant())
        {
            case "shift": return held.Contains(Keys.LShiftKey) || held.Contains(Keys.RShiftKey);
            case "ctrl": return held.Contains(Keys.LControlKey) || held.Contains(Keys.RControlKey);
            case "alt": return held.Contains(Keys.LMenu) || held.Contains(Keys.RMenu);
        }
        Keys k;
        if (!keyNames.TryGetValue(token, out k)) keyNames[token] = k = App.ParseKey(token);
        return k != Keys.None && held.Contains(k);
    }

    void CountClick()
    {
        if (stats != null) stats.Clicks++;
        clicks.Enqueue(clock.ElapsedMilliseconds);
        Cps(); // trims old clicks, so the queue never grows while the overlay is hidden
    }

    public int Cps()
    {
        long cutoff = clock.ElapsedMilliseconds - 1000;
        while (clicks.Count > 0 && clicks.Peek() < cutoff) clicks.Dequeue();
        return clicks.Count;
    }

    void ClickLoop()
    {
        var sw = Stopwatch.StartNew();
        double next = 0;
        while (true)
        {
            bool go = clicking && S.ClickArmed;
            if (!go || (S.ClickRobloxOnly && !robloxFocused))
            {
                FineTimer(false);
                if (go) Thread.Sleep(50);  // armed but Roblox isn't in front: check again shortly
                else clickWake.WaitOne();  // fully idle: sleep until the hotkey is pressed
                next = sw.Elapsed.TotalMilliseconds;
                continue;
            }
            FineTimer(true);
            Native.mouse_event(0x02, 0, 0, 0, UIntPtr.Zero); // left down
            Native.mouse_event(0x04, 0, 0, 0, UIntPtr.Zero); // left up
            double interval = 1000.0 / Math.Max(1, S.Cps);
            next += interval;
            double wait = next - sw.Elapsed.TotalMilliseconds;
            if (wait < -interval) next = sw.Elapsed.TotalMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);
        }
    }

    // 1 ms timer precision only while clicking; leaving it on costs the whole PC power and CPU.
    void FineTimer(bool on)
    {
        if (on == fineTimer) return;
        fineTimer = on;
        if (on) Native.timeBeginPeriod(1); else Native.timeEndPeriod(1);
    }

    void Say(string text)
    {
        if (voice == null) return;
        try
        {
            voice.Volume = Math.Max(0, Math.Min(100, S.VoiceVolume));
            voice.Rate = Math.Max(-10, Math.Min(10, S.VoiceRate));
            voice.SpeakAsync(text);
        }
        catch { }
    }

    // ================= 20x a second: focus, voice, overlay, stats =================
    void Tick()
    {
        var fg = Native.GetForegroundWindow();
        if (fg != lastFg)
        {
            lastFg = fg;
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            try { using (var proc = Process.GetProcessById((int)pid)) robloxFocused = proc.ProcessName == "RobloxPlayerBeta"; }
            catch { robloxFocused = false; }
        }
        if (robloxFocused) robloxWindow = fg;
        lock (readLock) { readWanted = robloxFocused; readWindow = robloxFocused ? fg : IntPtr.Zero; previewWanted = areaPage.Visible; }

        var now = DateTime.Now;
        TickExtras(now, fg);
        foreach (var m in Moves)
            if (!m.Announced && now >= m.ReadyAt)
            {
                m.Announced = true;
                if (S.Voice) Say(m.Name + " ready");
            }

        int rowCount = OverlayMoves().Count;
        bool show = overlay.Unlocked || (S.Overlay && robloxFocused && rowCount > 0); // nothing on cooldown = nothing in the way
        if (show != overlay.Visible) overlay.Visible = show;
        if (show)
        {
            if (overlay.RowsShown != rowCount) overlay.Relayout();
            overlay.Invalidate();
        }

        if (Visible)
        {
            if (liveView.Parent.Parent.Visible) liveView.Invalidate();
            if (movesView.Parent.Parent.Visible) movesView.Invalidate();
            clickStatus.Text = !S.ClickArmed ? "Auto clicker is off." : Clicking ? "Clicking at " + S.Cps + " CPS"
                : S.ClickHold ? "Ready. Hold the left mouse button in game." : "Ready. Press " + S.ClickKey + " in game.";
            clickStatus.ForeColor = Clicking ? Ui.Accent : Ui.Dim;
        }

        UpdateKeys();
        bool keysShow = keyOverlay.Visible;
        if (Visible && keyPreview.Parent.Parent.Visible) keyPreview.Invalidate();

        // Fast while something is on screen; slower when Midnight sits in the tray and the overlays are hidden.
        int want = Visible || show || keysShow ? 50 : 150;
        if (timer.Interval != want) timer.Interval = want;

        if (Visible && now >= nextStats) // listing processes is the priciest thing here, so only for the open window
        {
            nextStats = now.AddSeconds(2);
            int open = RobloxCount();
            if (open == 0 && S.MultiRoblox && rbxMutex == null) multiToggle.SetSilently(TryMulti(false)); // keeps the setting on; retried once Roblox is closed
            if (playButton.Enabled) playButton.Text = open > 0 && rbxMutex != null ? "+   Open another Roblox" : "\u25B6   Play Roblox";
            statWindows.Value = open.ToString();
            statMoves.Value = Moves.Count.ToString();
            statClicker.Value = !S.ClickArmed ? "Off" : Clicking ? S.Cps + " CPS" : "Ready";
            sideStatus.Text = "\u25CF  " + open + " Roblox open\n\u25CF  Multi-Roblox " + (rbxMutex != null ? "on" : "off") +
                "\n\u25CF  " + (!S.Current().Picked ? "No cooldown area" : robloxFocused ? "Reading " + S.Current().Name : "Waiting for Roblox");
        }
    }
}

class LaunchForm : Form
{
    public LaunchForm(string uri)
    {
        Text = "Midnight - starting Roblox";
        ClientSize = new Size(380, 90);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Bg;
        ForeColor = Ui.Text;
        Font = Ui.Body;
        var label = new Label { Text = "Starting Roblox...", Bounds = new Rectangle(20, 16, 340, 24) };
        var bar = new Bar { Bounds = new Rectangle(20, 52, 340, 6) };
        Controls.Add(label);
        Controls.Add(bar);
        Shown += delegate
        {
            new Thread(() =>
            {
                try { Installer.Run(uri, (m, p) => BeginInvoke(new Action(() => { label.Text = m; bar.Value = p; }))); }
                catch (Exception e) { Invoke(new Action(() => MessageBox.Show(this, e.Message, "Midnight", MessageBoxButtons.OK, MessageBoxIcon.Error))); }
                BeginInvoke(new Action(Close));
            }) { IsBackground = true }.Start();
        };
    }
}

static class App
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midnight");

    public static Keys ParseKey(string s)
    {
        s = (s ?? "").Trim();
        if (s.Length == 1 && char.IsDigit(s[0])) s = "D" + s;
        if (s.Length == 0 || char.IsDigit(s[0])) return Keys.None;
        Keys k;
        return Enum.TryParse(s, true, out k) && Enum.IsDefined(typeof(Keys), k) ? k : Keys.None;
    }

    [STAThread]
    // TreyStrap was renamed to Midnight: bring its settings, stats, mods and installed Roblox along, once.
    static void MoveFromOldName()
    {
        try
        {
            string old = Path.Combine(Path.GetDirectoryName(Root), "TreyStrap");
            if (Directory.Exists(old) && !Directory.Exists(Root)) Directory.Move(old, Root);
            if (Directory.Exists(Installer.VersionsDir))
                foreach (var d in Directory.GetDirectories(Installer.VersionsDir))
                {
                    string was = Path.Combine(d, ".treystrap"), now = Path.Combine(d, ".midnight");
                    if (File.Exists(was) && !File.Exists(now)) File.Move(was, now);
                }
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                if (k != null && k.GetValue("TreyStrap") != null) { k.DeleteValue("TreyStrap", false); Startup.Set(true); }
        }
        catch { } // still works, it just starts fresh
        Installer.FixHandler();
    }

    static int Main(string[] args)
    {
        try { Native.SetDefaultDllDirectories(0x800); } catch { } // load Windows DLLs from System32 only, never from the download folder
        Native.SetProcessDPIAware(); // so screen coordinates match what OCR captures
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
        ServicePointManager.DefaultConnectionLimit = 16; // .NET allows only 2 per host by default, which would serialize the parallel download
        MoveFromOldName();
        string uri = null;
        bool tray = false;
        if (args.Length > 0)
        {
            if (args[0] == "--selftest") return SelfTest();
            if (args[0] == "--make-icon" && args.Length > 1) { MainForm.SaveIco(args[1]); return 0; }
            if (args[0] == "--shots" && args.Length > 1) { Shots(args[1], args.Length > 2 ? args[2] : null); return 0; }
            if (args[0] == "--install")
            {
                try { Installer.Ensure((m, p) => Console.WriteLine(p + "% " + m), false); Console.WriteLine("OK " + Installer.Installed()); return 0; }
                catch (Exception e) { Console.WriteLine("FAIL " + e.Message); return 1; }
            }
            if (args[0] == "--tray") tray = true;
            else if (args[0] == "-player" && args.Length > 1) uri = args[1];
            else if (args[0].StartsWith("roblox", StringComparison.OrdinalIgnoreCase)) uri = args[0];
        }

        Application.EnableVisualStyles();
        bool first;
        using (new Mutex(true, "Midnight_App", out first))
        {
            if (first) { Application.Run(new MainForm(uri, false, tray)); return 0; }
            if (uri != null) { Application.Run(new LaunchForm(uri)); return 0; } // the running one keeps the overlay + multi-Roblox
            EventWaitHandle show;
            if (EventWaitHandle.TryOpenExisting("Midnight_Show", out show)) using (show) show.Set(); // bring the running one out of the tray
        }
        return 0;
    }

    // Renders every page (and the overlay) to PNGs without touching the real screen. Optional sample image runs real OCR.
    static void Shots(string dir, string sample)
    {
        Application.EnableVisualStyles();
        Directory.CreateDirectory(dir);
        var f = new MainForm(null, true) { StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000), ShowInTaskbar = false };
        f.Show();
        var now = DateTime.Now;
        if (sample != null)
        {
            f.ShowPage(1);
            var bmp = new Bitmap(sample);
            f.OnRead(new Bitmap(bmp), ScreenText.Read(bmp), now);
            f.OnRead(new Bitmap(bmp), ScreenText.Read(bmp), now);
        }
        else
        {
            f.Moves.Add(new LiveMove { Used = true, Name = "Water Dragon", Total = 12, ReadyAt = now.AddSeconds(7.4) });
            f.Moves.Add(new LiveMove { Used = true, Name = "Water Wave", Total = 8, ReadyAt = now });
            f.Moves.Add(new LiveMove { Used = true, Name = "Explosion", Total = 15, ReadyAt = now.AddSeconds(11.2) });
        }
        f.M1 = true;
        for (int i = 0; i < f.PageCount; i++)
        {
            if (sample == null || i != 1) f.ShowPage(i); else f.ShowPage(1);
            Application.DoEvents();
            using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(Path.Combine(dir, "page" + i + ".png")); }
        }
        f.UsePreset(5); // Light theme, to check it reads well
        foreach (int i in new[] { 0, 4, 8 })
        {
            f.ShowPage(i);
            Application.DoEvents();
            using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(Path.Combine(dir, "light" + i + ".png")); }
        }
        f.UsePreset(0);
        f.overlay.Relayout();
        f.overlay.Location = new Point(-5000, -4000);
        f.overlay.Show();
        Application.DoEvents();
        using (var b = new Bitmap(f.overlay.Width, f.overlay.Height)) { f.overlay.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(dir, "overlay.png")); }
        using (var kb = f.keyOverlay.Compose()) kb.Save(Path.Combine(dir, "keys.png"));
        Console.WriteLine("moves: " + string.Join(" | ", f.Moves.Select(m => m.Name + " " + Math.Round(Math.Max(0, (m.ReadyAt - now).TotalSeconds), 1))));
        f.Dispose();
    }

    static int SelfTest()
    {
        var fails = new List<string>();
        Action<bool, string> check = (ok, what) => { if (!ok) fails.Add(what); };

        var p = Installer.ParseManifest("v0\r\nRobloxApp.zip\r\nabc\r\n10\r\n20\r\nssl.zip\r\ndef\r\n5\r\n6\r\n");
        check(p.Count == 2 && p[1][0] == "ssl.zip" && p[1][1] == "def" && p[1][2] == "5", "manifest parse");

        check(ParseKey("z") == Keys.Z && ParseKey("1") == Keys.D1 && ParseKey("F6") == Keys.F6, "key parse");
        check(ParseKey("nope") == Keys.None && ParseKey("") == Keys.None && ParseKey("12") == Keys.None, "bad keys rejected");

        // cooldown text parsing
        var r = Cooldowns.Parse(new[] { "Water Dragon 12", "Water Wave: 7.5s", "Explosion", "Fireball", "Dash (3)", "Heal l2", "Ice Spike", "9", "!!", "" });
        Func<string, double> sec = name => r.Where(x => x.Name == name).Select(x => x.Seconds).DefaultIfEmpty(-1).First();
        check(r.First(x => x.Name == "Water Wave").Exact && !r.First(x => x.Name == "Water Dragon").Exact, "decimals vs whole seconds");
        check(sec("Water Dragon") == 12 && sec("Water Wave") == 7.5 && sec("Dash") == 3, "timers read");
        check(sec("Explosion") == 0 && sec("Fireball") == 0, "names without timers are ready (Fireball isn't 11)");
        check(sec("Heal") == 12, "OCR l read as 1");
        check(sec("Ice Spike") == 9, "timer on the line under its name");
        check(r.Count == 7, "junk lines ignored (got " + r.Count + ")");
        var shot = Cooldowns.Parse(new[] { "Loaded", "Lightning Ripple IOS", "Lightning Ripple", "Phoenix Flower", "IOS", "Twin Flame Dragons IIS", "Kunai Throw", "Fireball" });
        Func<string, double> shotSec = name => shot.Where(x => x.Name == name).Select(x => x.Timer ? x.Seconds : 0).DefaultIfEmpty(-1).First();
        check(shotSec("Lightning Ripple") == 10 && shotSec("Twin Flame Dragons") == 11, "OCR'd IOS/IIS read as 10s/11s");
        check(shotSec("Phoenix Flower") == 10, "IOS on the line under the name");
        check(shotSec("Fireball") == 0 && shotSec("Kunai Throw") == 0 && !shot.Any(x => x.Name.EndsWith("IOS") || x.Name == "IOS"), "no fake IOS moves");
        var seen = new List<LiveMove>();
        Cooldowns.Apply(seen, shot, new DateTime(2026, 1, 1));
        check(!seen.First(x => x.Name == "Loaded").Used && seen.First(x => x.Name == "Phoenix Flower").Used, "stray text isn't a used move");
        Cooldowns.Apply(seen, Cooldowns.Parse(new[] { "Phoenix Flower 3" }), new DateTime(2026, 1, 1).AddSeconds(31));
        check(!seen.Any(x => x.Name == "Loaded") && seen.Any(x => x.Name == "Phoenix Flower"), "stray text forgotten after 30 s, used moves kept");
        // game detection from real Roblox log lines
        var gs = new GameSession();
        var t1 = new DateTime(2026, 12, 20, 7, 54, 50);
        check(RobloxLogs.Feed(gs, "[FLog::Output] ! Joining game 'ab780d31-d77e-4467-81da-d8b7209ad6d6' place 5571328985 at 10.204.7.167", t1) == null && gs.InGame, "log: joining");
        RobloxLogs.Feed(gs, "[FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:5571328985, join_time:0.47, universeid:1946714362, referral_page:Home", t1);
        check(RobloxLogs.Feed(gs, "[FLog::Network] serverId: 128.116.127.33|55745", t1) == "joined" && gs.UniverseId == 1946714362 && gs.PlaceId == 5571328985 && gs.JobId.StartsWith("ab780d31"), "log: joined");
        RobloxLogs.Feed(gs, "[FLog::Network] Time to disconnect replication data: 0.359000", t1);
        check(gs.DropAt.HasValue, "log: disconnect pending");
        RobloxLogs.Feed(gs, "[FLog::Output] ! Joining game 'a3f9a5f1-2832-497a-b6cf-36f8b40ef4c0' place 10266164381 at 10.8.1.73", t1);
        check(!gs.DropAt.HasValue && gs.PlaceId == 10266164381, "log: teleport isn't a disconnect");
        RobloxLogs.Feed(gs, "[FLog::Network] serverId: 128.116.95.33|55755", t1);
        check(RobloxLogs.Feed(gs, "[FLog::SingleSurfaceApp] leaveUGCGameInternal", t1) == "left" && !gs.InGame, "log: left on purpose");

        // links + safety
        check(Links.FromPaste("https://www.roblox.com/games/123/Name?privateServerLinkCode=abc_DEF-9") == "roblox://experiences/start?placeId=123&linkCode=abc_DEF-9", "private server link");
        check(Links.FromPaste("https://www.roblox.com/share?code=XyZ123&type=Server") == "roblox://navigation/share_links?code=XyZ123&type=Server", "share link");
        check(Links.FromPaste("https://www.roblox.com/games/123") == "roblox://experiences/start?placeId=123", "game link");
        check(Links.FromPaste("https://example.com/games/123") == null && Links.FromPaste("https://www.roblox.com/games/1?privateServerLinkCode=a\"b") == null, "bad links refused");
        check(Links.Join(5, "not-a-guid") == "roblox://experiences/start?placeId=5", "bad server id dropped");
        check(Links.PlaceFrom("https://www.roblox.com/games/5571328985/Bloodlines") == 5571328985 && Links.PlaceFrom("42") == 42, "place from link");
        check(Installer.SafeUri("roblox-player:1+launchmode:play+gameinfo:ABC+placelauncherurl:https%3A%2F%2Fx") && Installer.SafeUri("roblox://experiences/start?placeId=1"), "real launch links allowed");
        check(!Installer.SafeUri("roblox-player:1\" --opt x") && !Installer.SafeUri("roblox-player:1 -x") && !Installer.SafeUri("http://x") && !Installer.SafeUri("roblox:a\nb"), "injected launch links refused");
        check(MainForm.ValidWebhook("https://discord.com/api/webhooks/123/abc-DEF_9") && !MainForm.ValidWebhook("https://example.com/api/webhooks/1/a") && !MainForm.ValidWebhook("https://discord.com/api/webhooks/1/a?x=1"), "webhook check");

        // per-game profiles
        var ps = new Settings();
        ps.Cps = 20; ps.Keys = "M1";
        ps.SnapshotProfile();
        ps.Areas.Add(new Area { Name = "B" });
        ps.ActiveArea = 1;
        ps.LoadProfile(ps.Areas[1]);
        check(ps.Cps == 20, "new profile keeps current settings");
        ps.Cps = 7;
        ps.SnapshotProfile();
        ps.ActiveArea = 0;
        ps.LoadProfile(ps.Areas[0]);
        check(ps.Cps == 20 && ps.Keys == "M1", "profile switch restores its settings");

        // stats
        var st = new Stats();
        var day = new DateTime(2026, 12, 20, 12, 0, 0);
        st.AddTime(1, "Game A", 3600, day);
        st.AddTime(1, "Game A", 60, day.AddDays(-3));
        st.AddTime(2, "Game B", 30, day.AddDays(-10));
        var tr = st.TimeRows(day);
        check(tr.Count == 2 && tr[0][0] == "Game A" && tr[0][1] == "1h 0m" && tr[0][2] == "1h 1m" && tr[1][3] == "30s" && tr[1][2] == "-", "stats rows");

        // mods: applied over Roblox's files, originals restored when the mod is removed
        string mroot = Path.Combine(Path.GetTempPath(), "ts_mods_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(mroot, @"content\sounds"));
        File.WriteAllText(Path.Combine(mroot, @"content\sounds\ouch.ogg"), "original");
        Installer.ModsOverride = mroot + "_mods";
        string modFile = Path.Combine(Installer.ModsDir, @"content\sounds\ouch.ogg");
        {
            Directory.CreateDirectory(Path.GetDirectoryName(modFile));
            File.WriteAllText(modFile, "mod");
            Installer.ApplyMods(mroot);
            check(File.ReadAllText(Path.Combine(mroot, @"content\sounds\ouch.ogg")) == "mod", "mod applied");
            File.Delete(modFile);
            Installer.ApplyMods(mroot);
            check(File.ReadAllText(Path.Combine(mroot, @"content\sounds\ouch.ogg")) == "original" && !File.Exists(Path.Combine(mroot, @"content\sounds\ouch.ogg" + Installer.OrigSuffix)), "mod removed, original back");
        }
        // blocked: programs, DLLs, scripts, anything outside the content folders
        Directory.CreateDirectory(Path.Combine(mroot, "x"));
        File.WriteAllText(Path.Combine(mroot, "RobloxPlayerBeta.exe"), "real");
        File.WriteAllText(Path.Combine(Installer.ModsDir, "RobloxPlayerBeta.exe"), "modded");
        Directory.CreateDirectory(Path.Combine(Installer.ModsDir, @"content\scripts"));
        File.WriteAllText(Path.Combine(Installer.ModsDir, @"content\scripts\x.lua"), "modded");
        File.WriteAllText(Path.Combine(Installer.ModsDir, @"content\sounds\x.dll"), "modded");
        Installer.ApplyMods(mroot);
        check(File.ReadAllText(Path.Combine(mroot, "RobloxPlayerBeta.exe")) == "real" && !File.Exists(Path.Combine(mroot, @"content\scripts\x.lua")) && !File.Exists(Path.Combine(mroot, @"content\sounds\x.dll")), "unsafe mods blocked");
        check(Installer.ModAllowed(@"content\sounds\ouch.ogg") && Installer.ModAllowed("PlatformContent/pc/textures/a.png") && !Installer.ModAllowed(@"content\..\RobloxPlayerBeta.exe") && !Installer.ModAllowed(@"ExtraContent\LuaPackages\a.lua") && !Installer.ModAllowed("a.png"), "mod rules");
        // a blocked file that was applied by an older version gets Roblox's original back
        File.WriteAllText(Path.Combine(mroot, "RobloxPlayerBeta.exe" + Installer.OrigSuffix), "real");
        File.WriteAllText(Path.Combine(mroot, "RobloxPlayerBeta.exe"), "modded");
        Installer.ApplyMods(mroot);
        check(File.ReadAllText(Path.Combine(mroot, "RobloxPlayerBeta.exe")) == "real", "old unsafe mod undone");

        Directory.Delete(mroot, true);
        Directory.Delete(Installer.ModsOverride, true);
        Installer.ModsOverride = null;

        // System32-only DLL loading must not break the voice or the screen reader
        try { using (var v = new SpeechSynthesizer()) check(v.GetInstalledVoices().Count > 0, "voice engine loads"); } catch (Exception e) { check(false, "voice engine: " + e.Message); }
        try { using (var bmp = new Bitmap(200, 60)) { using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.White); g.DrawString("Dash 5", new Font("Segoe UI", 20), Brushes.Black, 4, 8); } check(ScreenText.Read(bmp).Any(l => l.Contains("Dash")), "screen reader works"); } }
        catch (Exception e) { check(false, "screen reader: " + e.Message); }

        // graphics flags
        var gfx = new Settings { Msaa = 3, TextureQuality = 0, RenderMode = 3, Lighting = 1, RenderKPixels = 10, GraySky = true, NoGrass = true };
        var gf = GraphicsFlags.Build(gfx);
        check(gf["FIntDebugForceMSAASamples"] == "4" && gf["DFIntTextureQualityOverride"] == "0" && gf["FFlagDebugGraphicsPreferVulkan"] == "True"
            && gf["DFFlagDebugRenderForceTechnologyVoxel"] == "True" && gf["DFIntDebugDynamicRenderKiloPixels"] == "10" && gf["FFlagDebugSkyGray"] == "True" && gf["FIntFRMMaxGrassDistance"] == "0", "graphics flags");
        check(GraphicsFlags.Build(new Settings()).Count == 0 && GraphicsFlags.Build(new Settings { Msaa = 99, Lighting = -5 }).Count == 0, "graphics defaults + bad values");
        string ferr;
        var pf = Installer.ParseFlags("{\"FFlagGood\":\"True\",\"DFIntNum\":5,\"Bad Name\":1,\"FFlagNested\":{\"a\":1}}", out ferr);
        check(pf.Count == 2 && pf.ContainsKey("FFlagGood") && ferr != null, "custom flags: plain only");
        Installer.ParseFlags("{not json", out ferr);
        check(ferr != null, "custom flags: bad JSON");

        // restore only real launchers
        string sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        check(Installer.SafeCmd("\"" + sys + "\" -player \"%1\"") != null && Installer.SafeCmd("notepad x") == null && Installer.SafeCmd("\"C:\\nope\\x.exe\" %1") == null, "launcher restore check");

        // webhook encrypted at rest
        var ws = new Settings { Webhook = "https://discord.com/api/webhooks/1/secret" };
        string wjson = new JavaScriptSerializer().Serialize(ws);
        check(ws.Webhook == "https://discord.com/api/webhooks/1/secret" && !wjson.Contains("secret") && wjson.Contains("WebhookEnc"), "webhook encrypted");
        check(new JavaScriptSerializer().Deserialize<Settings>(wjson).Webhook == "https://discord.com/api/webhooks/1/secret", "webhook round trip");

        // hair links
        var hairs = MainForm.HairIdsFrom("https://www.roblox.com/catalog/62724852/Chestnut-Bun\n12345678\nhttps://www.roblox.com/catalog/62724852/again, 99999999 junk");
        check(hairs.Count == 3 && hairs[0] == 62724852 && hairs[1] == 12345678 && hairs[2] == 99999999, "hair links");

        check(KeyArt.Tokens("M1 M2, W  Space").Count == 4, "key list parse");
        check(Cooldowns.Similar("Water Dragon", "Water Dragcn") && !Cooldowns.Similar("Water Dragon", "Water Wave"), "fuzzy names");

        // cooldown tracking across reads
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var moves = new List<LiveMove>();
        Cooldowns.Apply(moves, Cooldowns.Parse(new[] { "Water Dragon" }), t0);
        check(moves.Count == 1 && moves[0].Announced, "new ready move is quiet");
        Func<double, string, bool> at = (secs, line) => { Cooldowns.Apply(moves, Cooldowns.Parse(new[] { line }), t0.AddSeconds(secs)); return true; };
        Func<string, LiveMove> mv = name => moves.First(x => Cooldowns.Similar(x.Name, name));
        at(1, "Water Dragon 12");
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(13) && !mv("Water Dragon").Announced && mv("Water Dragon").Total == 12, "cooldown starts");
        at(1.25, "Water Dragon 12"); at(1.5, "Water Dragon 12");
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(13), "re-reading the same number doesn't restart the timer");
        at(4, "Water Dragcn 9");
        check(moves.Count == 1 && mv("Water Dragon").ReadyAt == t0.AddSeconds(13), "misread name merges");
        at(4.5, "Water Dragon 8");
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(12.5), "number ticking down pins the real time");
        at(5, "Water Dragon 98");
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(12.5), "one wild misread ignored");
        at(5.25, "Water Dragon 7");
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(12.25) && !mv("Water Dragon").Pending.HasValue, "back on track");
        at(6, "Water Dragon"); 
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(12.25), "one missed timer doesn't end it");
        at(6.25, "Water Dragon");
        check(mv("Water Dragon").ReadyAt == t0.AddSeconds(6.25), "two reads without timer = ready");
        at(10, "Dash 2"); at(11.5, "Dash 0");
        check(mv("Dash").Floor && mv("Dash").ReadyAt == t0.AddSeconds(12.5), "game that shows 0 is learned as rounding down");
        at(20, "Heal 30"); at(21, "Heal 5"); at(21.25, "Heal 5");
        check(mv("Heal").ReadyAt == t0.AddSeconds(26.25), "a real change is accepted once it repeats");
        at(30, "Water Wave 7.5");
        check(mv("Water Wave").ReadyAt == t0.AddSeconds(37.5), "decimal timers used exactly");

        var area = new Area();
        area.SetFrom(new Rectangle(1700, 800, 200, 150), new Rectangle(0, 0, 1920, 1000));
        check(area.Right && area.Bottom && area.On(new Rectangle(100, 50, 1280, 720)) == new Rectangle(1160, 570, 200, 150), "area follows the Roblox window corner");
        check(area.On(new Rectangle(0, 0, 150, 100)) == new Rectangle(0, 0, 130, 50), "area is clipped to the Roblox window");
        check(!new Area { W = 300, H = 200 }.Picked, "old screen-based areas need re-picking");

        var s = new Settings();
        s.Areas.Add(new Area { Name = "Elemental", X = 1500, Y = 700, W = 300, H = 200 });
        s.Cps = 33;
        var ser = new JavaScriptSerializer();
        var t = ser.Deserialize<Settings>(ser.Serialize(s));
        check(t.Areas.Count == 1 && t.Areas[0].Name == "Elemental" && t.Areas[0].W == 300 && t.Cps == 33, "settings round trip");
        var old = ser.Deserialize<Settings>("{\"Moves\":[{\"Name\":\"x\",\"Key\":\"Z\",\"Cooldown\":3}],\"Cps\":20}");
        check(old.Cps == 20 && old.Current() != null, "old settings file still loads");

        // zip extraction stays inside the target folder
        string tmp = Path.Combine(Path.GetTempPath(), "midnight_selftest");
        try { Directory.Delete(tmp, true); } catch { }
        Directory.CreateDirectory(tmp);
        string zip = Path.Combine(tmp, "t.zip");
        using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(a.CreateEntry(@"sub\ok.txt").Open())) w.Write("ok");
            using (var w = new StreamWriter(a.CreateEntry("../outside.txt").Open())) w.Write("bad");
        }
        Installer.Extract(zip, Path.Combine(tmp, "out"));
        check(File.Exists(Path.Combine(tmp, @"out\sub\ok.txt")), "zip extract");
        check(!File.Exists(Path.Combine(tmp, "outside.txt")), "zip path traversal blocked");

        Console.WriteLine(fails.Count == 0 ? "selftest PASS" : "selftest FAIL: " + string.Join(", ", fails));
        return fails.Count;
    }
}
