// Tokenmeter: widget de escritorio que mide el uso de tokens de tus herramientas de IA
// leyendo sus registros locales. Sin claves API y sin red: solo lee archivos de tu equipo.
//
// Fuentes:
//   Claude Code  -> %USERPROFILE%\.claude\projects\**\*.jsonl   (uso exacto por mensaje)
//   Codex        -> %USERPROFILE%\.codex\sessions|archived_sessions\**\*.jsonl
//                   (uso acumulado por sesión + % de los límites de 5 h y semanal)
//
// Lectura incremental: cada archivo se lee una sola vez; luego solo los bytes nuevos.
// El estado se guarda en %LOCALAPPDATA%\Tokenmeter\cache.bin para arrancar al instante.
//
// Compilar: build.ps1 (usa el csc de .NET Framework que ya trae Windows).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Tokenmeter
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string dump = null, snap = null; bool noCache = false, demo = false; string lang = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--dump" && i + 1 < args.Length) dump = args[++i];
                else if (args[i] == "--snapshot" && i + 1 < args.Length) snap = args[++i];
                else if (args[i] == "--nocache") noCache = true;
                else if (args[i] == "--demo") demo = true;
                else if (args[i] == "--lang" && i + 1 < args.Length) lang = args[++i];
            }
            Config cfg = Config.Load();
            if (lang != null) cfg.Language = lang;
            L.Spanish = cfg.Language == "es" || (cfg.Language != "en" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es");

            if (dump != null || snap != null)
            {
                Engine eng = new Engine(cfg, !noCache && !demo);
                if (demo) eng.LoadDemo(); else eng.Scan();
                if (dump != null) File.WriteAllText(dump, eng.Dump(), new UTF8Encoding(false));
                if (snap != null)
                {
                    using (Widget w = new Widget(cfg, eng, true)) w.SaveSnapshot(snap);
                }
                return 0;
            }

            bool created;
            using (Mutex m = new Mutex(true, "Local\\Tokenmeter", out created))
            {
                if (!created) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Widget(cfg, new Engine(cfg, true), false));
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------- textos
    static class L
    {
        public static bool Spanish = true;
        public static string T(string es, string en) { return Spanish ? es : en; }
    }

    // ---------------------------------------------------------------- configuración
    class Config
    {
        public string FilePath;
        public string ClaudeDir, CodexDir, Language = "auto";
        public int Days = 30, RefreshSeconds = 30, X = int.MinValue, Y = int.MinValue;
        public bool TopMost, Exact, ShowClaude = true, ShowCodex = true;
        public long ClaudeDailyLimit, CodexDailyLimit;
        public double Opacity = 0.97;

        public static Config Load()
        {
            Config c = new Config();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            c.ClaudeDir = Path.Combine(home, ".claude");
            c.CodexDir = Path.Combine(home, ".codex");
            string env = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (!string.IsNullOrEmpty(env)) c.ClaudeDir = env;
            env = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (!string.IsNullOrEmpty(env)) c.CodexDir = env;

            c.FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tokenmeter.ini");
            if (!File.Exists(c.FilePath)) { c.Save(); return c; }
            foreach (string raw in File.ReadAllLines(c.FilePath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = Environment.ExpandEnvironmentVariables(line.Substring(eq + 1).Trim());
                switch (k)
                {
                    case "claudedir": if (v.Length > 0) c.ClaudeDir = v; break;
                    case "codexdir": if (v.Length > 0) c.CodexDir = v; break;
                    case "language": c.Language = v.ToLowerInvariant(); break;
                    case "days": c.Days = Clamp(ParseInt(v, 30), 7, 365); break;
                    case "refreshseconds": c.RefreshSeconds = Clamp(ParseInt(v, 30), 5, 3600); break;
                    case "x": c.X = ParseInt(v, int.MinValue); break;
                    case "y": c.Y = ParseInt(v, int.MinValue); break;
                    case "topmost": c.TopMost = ParseBool(v); break;
                    case "exact": c.Exact = ParseBool(v); break;
                    case "showclaude": c.ShowClaude = ParseBool(v); break;
                    case "showcodex": c.ShowCodex = ParseBool(v); break;
                    case "claudedailylimit": c.ClaudeDailyLimit = ParseLong(v); break;
                    case "codexdailylimit": c.CodexDailyLimit = ParseLong(v); break;
                    case "opacity":
                        double o;
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out o))
                            c.Opacity = Math.Max(0.3, Math.Min(1.0, o));
                        break;
                }
            }
            return c;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Tokenmeter: configuración / settings");
            sb.AppendLine("# Carpetas de datos (por defecto %USERPROFILE%\\.claude y %USERPROFILE%\\.codex)");
            sb.AppendLine("ClaudeDir=" + ClaudeDir);
            sb.AppendLine("CodexDir=" + CodexDir);
            sb.AppendLine("# Idioma: auto | es | en");
            sb.AppendLine("Language=" + Language);
            sb.AppendLine("# Días de historial (7-365) y segundos entre lecturas");
            sb.AppendLine("Days=" + Days);
            sb.AppendLine("RefreshSeconds=" + RefreshSeconds);
            sb.AppendLine("# Límite diario de tokens propio para el medidor «Hoy» (0 = comparar con tu récord)");
            sb.AppendLine("ClaudeDailyLimit=" + ClaudeDailyLimit);
            sb.AppendLine("CodexDailyLimit=" + CodexDailyLimit);
            sb.AppendLine("ShowClaude=" + (ShowClaude ? "true" : "false"));
            sb.AppendLine("ShowCodex=" + (ShowCodex ? "true" : "false"));
            sb.AppendLine("TopMost=" + (TopMost ? "true" : "false"));
            sb.AppendLine("Exact=" + (Exact ? "true" : "false"));
            sb.AppendLine("Opacity=" + Opacity.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("# Posición (se guarda sola al arrastrar)");
            sb.AppendLine("X=" + (X == int.MinValue ? "" : X.ToString(CultureInfo.InvariantCulture)));
            sb.AppendLine("Y=" + (Y == int.MinValue ? "" : Y.ToString(CultureInfo.InvariantCulture)));
            try { File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false)); } catch { }
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
        static int ParseInt(string s, int def) { int v; return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def; }
        static long ParseLong(string s) { long v; return long.TryParse(s.Replace("_", "").Replace(".", "").Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? Math.Max(0, v) : 0; }
        static bool ParseBool(string s) { s = s.ToLowerInvariant(); return s == "true" || s == "1" || s == "yes" || s == "si" || s == "sí"; }
    }

    // ---------------------------------------------------------------- modelo de datos
    class Tot
    {
        public long In, CR, CW, Out;   // entrada nueva, caché leída, caché escrita, salida
        public long Total { get { return In + CR + CW + Out; } }
        public void Add(Tot t) { In += t.In; CR += t.CR; CW += t.CW; Out += t.Out; }
    }

    class FileState
    {
        public long Offset;                       // bytes ya procesados (hasta el último salto de línea)
        public long LIn, LCached, LCW, LOut;      // Codex: último acumulado visto en este archivo
        public string Model;                      // Codex: modelo activo del archivo
        public void Reset() { Offset = 0; LIn = LCached = LCW = LOut = 0; Model = null; }
    }

    class Limit
    {
        public double Pct; public int WindowMin; public long ResetsAt;
    }

    class Source
    {
        public string Name; public bool IsCodex; public string[] Roots; public long DailyLimit;
        public Dictionary<string, FileState> Files = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, Dictionary<string, Tot>> Days = new Dictionary<int, Dictionary<string, Tot>>();
        public Dictionary<long, int> Seen = new Dictionary<long, int>();   // hash del evento -> día
        public long LimTs; public Limit Primary, Secondary; public string Plan;
        public long LastEvent;                                              // unix s del último uso

        public void AddUsage(int day, string model, long i, long cr, long cw, long o)
        {
            Dictionary<string, Tot> m;
            if (!Days.TryGetValue(day, out m)) { m = new Dictionary<string, Tot>(); Days[day] = m; }
            Tot t;
            if (!m.TryGetValue(model, out t)) { t = new Tot(); m[model] = t; }
            t.In += i; t.CR += cr; t.CW += cw; t.Out += o;
        }
        public bool Available()
        {
            foreach (string r in Roots) if (Directory.Exists(r)) return true;
            return false;
        }
    }

    class SrcView
    {
        public string Name; public bool IsCodex; public bool Available;
        public Tot Today = new Tot(); public long D7, D30, Max30, DailyLimit;
        public long[] Spark = new long[14];
        public string TopModel; public Limit Primary, Secondary; public string Plan; public long LastEvent;
    }

    class View
    {
        public SrcView[] Sources; public DateTime Updated;
    }

    // ---------------------------------------------------------------- motor de lectura
    class Engine
    {
        readonly Config cfg; readonly bool useCache;
        public readonly List<Source> Sources = new List<Source>();
        public volatile View Current;
        public volatile string Progress;          // texto mientras se hace la primera lectura
        byte[] buf = new byte[1 << 16];
        byte[] line = new byte[1 << 16];
        int lineLen;
        readonly string cachePath;

        static readonly byte[] M_ROLE_ASSISTANT = Ascii("\"role\":\"assistant\"");
        static readonly byte[] M_TOKEN_COUNT = Ascii("\"token_count\"");
        static readonly byte[] M_TURN_CONTEXT = Ascii("\"turn_context\"");
        const int PREFIX = 512;   // los marcadores aparecen siempre al principio de la línea

        public Engine(Config cfg, bool useCache)
        {
            this.cfg = cfg; this.useCache = useCache;
            cachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tokenmeter", "cache.bin");
            if (cfg.ShowClaude)
                Sources.Add(new Source { Name = "Claude Code", Roots = new[] { Path.Combine(cfg.ClaudeDir, "projects") }, DailyLimit = cfg.ClaudeDailyLimit });
            if (cfg.ShowCodex)
                Sources.Add(new Source { Name = "Codex", IsCodex = true, DailyLimit = cfg.CodexDailyLimit,
                    Roots = new[] { Path.Combine(cfg.CodexDir, "sessions"), Path.Combine(cfg.CodexDir, "archived_sessions") } });
            if (useCache) LoadCache();
            BuildView();
        }

        public static int DayKey(DateTime d) { return d.Year * 10000 + d.Month * 100 + d.Day; }

        public void Scan()
        {
            DateTime now = DateTime.Now;
            int cutoffDay = DayKey(now.Date.AddDays(-(cfg.Days - 1)));
            DateTime cutoffUtc = now.Date.AddDays(-(cfg.Days - 1)).ToUniversalTime();
            bool changed = false;
            foreach (Source s in Sources) changed |= ScanSource(s, cutoffDay, cutoffUtc);
            foreach (Source s in Sources) changed |= Prune(s, cutoffDay);
            if (line.Length > (1 << 18)) line = new byte[1 << 16];   // no retener búferes grandes
            Progress = null;
            BuildView();
            if (changed && useCache) SaveCache();
        }

        bool ScanSource(Source s, int cutoffDay, DateTime cutoffUtc)
        {
            bool changed = false;
            List<FileInfo> todo = new List<FileInfo>();
            HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in s.Roots)
                if (Directory.Exists(root)) Walk(new DirectoryInfo(LongPath(root)), cutoffUtc, todo);
            foreach (FileInfo fi in todo) present.Add(fi.FullName);
            List<string> gone = new List<string>();
            foreach (string k in s.Files.Keys) if (!present.Contains(k)) gone.Add(k);
            foreach (string k in gone) { s.Files.Remove(k); changed = true; }

            long totalBytes = 0, doneBytes = 0;
            foreach (FileInfo fi in todo)
            {
                FileState st; long len;
                try { len = fi.Length; } catch { continue; }
                if (s.Files.TryGetValue(fi.FullName, out st)) totalBytes += Math.Max(0, len - st.Offset);
                else totalBytes += len;
            }
            foreach (FileInfo fi in todo)
            {
                long len;
                try { len = fi.Length; } catch { continue; }
                FileState st;
                if (!s.Files.TryGetValue(fi.FullName, out st)) { st = new FileState(); s.Files[fi.FullName] = st; changed = true; }
                if (len < st.Offset) st.Reset();          // archivo reescrito: se vuelve a leer
                if (len == st.Offset) continue;
                long before = st.Offset;
                try { ReadFile(s, fi.FullName, st, cutoffDay); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                doneBytes += Math.Max(0, st.Offset - before);
                if (st.Offset != before) changed = true;
                if (totalBytes > (64L << 20))
                    Progress = s.Name + " " + (int)(100.0 * doneBytes / totalBytes) + "%";
            }
            return changed;
        }

        // Recorre carpeta por carpeta: un error en una no detiene el resto.
        static void Walk(DirectoryInfo dir, DateTime cutoffUtc, List<FileInfo> todo)
        {
            try
            {
                foreach (FileInfo fi in dir.EnumerateFiles("*.jsonl"))
                {
                    try { if (fi.LastWriteTimeUtc >= cutoffUtc) todo.Add(fi); } catch { }
                }
            }
            catch { }
            try { foreach (DirectoryInfo d in dir.EnumerateDirectories()) Walk(d, cutoffUtc, todo); }
            catch { }
        }

        // Prefijo \\?\ para admitir rutas de más de 260 caracteres (habituales en ~/.claude/projects).
        static string LongPath(string p)
        {
            p = Path.GetFullPath(p);
            if (p.StartsWith(@"\\?\")) return p;
            if (p.StartsWith(@"\\")) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        bool Prune(Source s, int cutoffDay)
        {
            List<int> oldDays = new List<int>();
            foreach (int d in s.Days.Keys) if (d < cutoffDay) oldDays.Add(d);
            foreach (int d in oldDays) s.Days.Remove(d);
            List<long> oldSeen = new List<long>();
            foreach (KeyValuePair<long, int> kv in s.Seen) if (kv.Value < cutoffDay) oldSeen.Add(kv.Key);
            foreach (long h in oldSeen) s.Seen.Remove(h);
            return oldDays.Count > 0 || oldSeen.Count > 0;
        }

        void ReadFile(Source s, string path, FileState st, int cutoffDay)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                fs.Position = st.Offset;
                long pos = st.Offset;     // inicio de la línea en curso
                long lineBytes = 0;       // longitud real de la línea en curso
                bool skip = false;        // la línea no interesa: no se guarda en memoria
                lineLen = 0;
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    int i = 0;
                    while (i < n)
                    {
                        int nl = i;
                        while (nl < n && buf[nl] != 10) nl++;
                        int end = nl;
                        if (nl == n) nl = -1;
                        int take = end - i;
                        lineBytes += take;
                        if (!skip)
                        {
                            Append(buf, i, take);
                            if (lineLen >= PREFIX && !Wanted(s)) { skip = true; lineLen = 0; }
                        }
                        if (nl < 0) break;
                        if (!skip && lineLen > 0 && Wanted(s)) ProcessLine(s, st, cutoffDay);
                        pos += lineBytes + 1;
                        lineBytes = 0; lineLen = 0; skip = false;
                        i = nl + 1;
                    }
                }
                st.Offset = pos;          // una línea a medio escribir se leerá la próxima vez
            }
        }

        void Append(byte[] src, int off, int count)
        {
            if (count <= 0) return;
            if (lineLen + count > line.Length)
            {
                int size = line.Length;
                while (size < lineLen + count) size *= 2;
                byte[] nb = new byte[size];
                Buffer.BlockCopy(line, 0, nb, 0, lineLen);
                line = nb;
            }
            Buffer.BlockCopy(src, off, line, lineLen, count);
            lineLen += count;
        }

        bool Wanted(Source s)
        {
            int lim = Math.Min(lineLen, PREFIX);
            if (s.IsCodex) return IndexOf(line, lim, M_TOKEN_COUNT) >= 0 || IndexOf(line, lim, M_TURN_CONTEXT) >= 0;
            return IndexOf(line, lim, M_ROLE_ASSISTANT) >= 0;
        }

        void ProcessLine(Source s, FileState st, int cutoffDay)
        {
            Json j = new Json(line, lineLen);
            int root = j.Ws(0);
            if (root >= lineLen || line[root] != '{') return;
            if (s.IsCodex) ProcessCodex(s, st, j, root, cutoffDay);
            else ProcessClaude(s, j, root, cutoffDay);
        }

        // Claude Code: una línea por bloque de contenido; varias líneas comparten el mismo
        // message.id + requestId con el mismo uso. Se cuenta cada mensaje una sola vez.
        void ProcessClaude(Source s, Json j, int root, int cutoffDay)
        {
            int[] r = j.Keys(root, K_CLAUDE_ROOT);       // type, message, requestId, timestamp
            if (!j.IsStr(r[0], "assistant")) return;
            int msg = r[1];
            if (msg < 0 || line[msg] != '{') return;
            int[] m = j.Keys(msg, K_CLAUDE_MSG);         // id, model, usage
            int u = m[2];
            if (u < 0 || line[u] != '{') return;
            string model = j.Str(m[1]);
            if (model == null || model == "<synthetic>") return;
            int[] us = j.Keys(u, K_CLAUDE_USAGE);
            long inp = j.Long(us[0]), cw = j.Long(us[1]), cr = j.Long(us[2]), outp = j.Long(us[3]);
            if (inp + cw + cr + outp == 0) return;
            DateTime utc;
            if (!j.Time(r[3], out utc)) return;
            int day = DayKey(utc.ToLocalTime());
            if (day < cutoffDay) return;
            long h;
            if (m[0] >= 0 && r[2] >= 0) h = j.Hash(m[0], r[2]);
            else h = j.Hash(r[3], u);
            if (s.Seen.ContainsKey(h)) return;
            s.Seen[h] = day;
            s.AddUsage(day, model, inp, cr, cw, outp);
            long unix = ToUnix(utc);
            if (unix > s.LastEvent) s.LastEvent = unix;
        }

        // Codex: token_count trae el acumulado de la sesión; se suma la diferencia con el anterior.
        // Las sesiones bifurcadas repiten eventos del padre: se detectan por hash y no se cuentan.
        void ProcessCodex(Source s, FileState st, Json j, int root, int cutoffDay)
        {
            int[] r = j.Keys(root, K_CODEX_ROOT);        // timestamp, type, payload
            int p = r[2];
            if (p < 0 || line[p] != '{') return;
            int[] pk = j.Keys(p, K_CODEX_PAYLOAD);       // type, info, rate_limits, model
            if (j.IsStr(r[1], "turn_context"))
            {
                string mdl = j.Str(pk[3]);
                if (!string.IsNullOrEmpty(mdl)) st.Model = mdl;
                return;
            }
            if (!j.IsStr(pk[0], "token_count")) return;
            DateTime utc;
            if (!j.Time(r[0], out utc)) return;
            long unix = ToUnix(utc);

            int rl = pk[2];
            if (rl >= 0 && line[rl] == '{')
            {
                int[] lk = j.Keys(rl, K_CODEX_LIMITS);   // limit_id, primary, secondary, plan_type
                string id = j.Str(lk[0]);
                if ((id == null || id == "codex") && unix >= s.LimTs)
                {
                    s.LimTs = unix;
                    s.Primary = ReadLimit(j, lk[1]);
                    s.Secondary = ReadLimit(j, lk[2]);
                    string plan = j.Str(lk[3]);
                    if (plan != null) s.Plan = plan;
                }
            }

            int info = pk[1];
            if (info < 0 || line[info] != '{') return;
            int tu = j.Keys(info, K_CODEX_INFO)[0];      // total_token_usage
            if (tu < 0 || line[tu] != '{') return;
            int[] t = j.Keys(tu, K_CODEX_USAGE);         // input, cached, cache_write, output
            long cin = j.Long(t[0]), cca = j.Long(t[1]), ccw = j.Long(t[2]), cout = j.Long(t[3]);
            long dIn, dCa, dCw, dOut;
            if (cin + cout < st.LIn + st.LOut || cin < st.LIn || cout < st.LOut)
            { dIn = cin; dCa = cca; dCw = ccw; dOut = cout; }          // el contador se reinició
            else
            { dIn = cin - st.LIn; dCa = cca - st.LCached; dCw = ccw - st.LCW; dOut = cout - st.LOut; }
            st.LIn = cin; st.LCached = cca; st.LCW = ccw; st.LOut = cout;
            if (dIn + dOut <= 0) return;
            int day = DayKey(utc.ToLocalTime());
            if (day < cutoffDay) return;
            long h = j.Hash(r[0], tu);
            if (s.Seen.ContainsKey(h)) return;
            s.Seen[h] = day;
            if (dCa < 0) dCa = 0; if (dCw < 0) dCw = 0;
            long fresh = dIn - dCa - dCw;                // input_tokens incluye la caché
            if (fresh < 0) fresh = 0;
            s.AddUsage(day, st.Model ?? "codex", fresh, dCa, dCw, dOut);
            if (unix > s.LastEvent) s.LastEvent = unix;
        }

        static Limit ReadLimit(Json j, int at)
        {
            if (at < 0 || j.B[at] != '{') return null;
            int[] k = j.Keys(at, K_LIMIT);               // used_percent, window_minutes, resets_at
            if (k[0] < 0) return null;
            return new Limit { Pct = j.Dbl(k[0]), WindowMin = (int)j.Long(k[1]), ResetsAt = j.Long(k[2]) };
        }

        static readonly byte[][] K_CLAUDE_ROOT = Keys("type", "message", "requestId", "timestamp");
        static readonly byte[][] K_CLAUDE_MSG = Keys("id", "model", "usage");
        static readonly byte[][] K_CLAUDE_USAGE = Keys("input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens", "output_tokens");
        static readonly byte[][] K_CODEX_ROOT = Keys("timestamp", "type", "payload");
        static readonly byte[][] K_CODEX_PAYLOAD = Keys("type", "info", "rate_limits", "model");
        static readonly byte[][] K_CODEX_LIMITS = Keys("limit_id", "primary", "secondary", "plan_type");
        static readonly byte[][] K_CODEX_INFO = Keys("total_token_usage");
        static readonly byte[][] K_CODEX_USAGE = Keys("input_tokens", "cached_input_tokens", "cache_write_input_tokens", "output_tokens");
        static readonly byte[][] K_LIMIT = Keys("used_percent", "window_minutes", "resets_at");

        static byte[][] Keys(params string[] k)
        {
            byte[][] r = new byte[k.Length][];
            for (int i = 0; i < k.Length; i++) r[i] = Ascii(k[i]);
            return r;
        }
        static byte[] Ascii(string s) { return Encoding.ASCII.GetBytes(s); }
        public static long ToUnix(DateTime utc) { return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        static int IndexOf(byte[] hay, int len, byte[] needle)
        {
            int last = len - needle.Length;
            byte first = needle[0];
            for (int i = 0; i <= last; i++)
            {
                if (hay[i] != first) continue;
                int k = 1;
                while (k < needle.Length && hay[i + k] == needle[k]) k++;
                if (k == needle.Length) return i;
            }
            return -1;
        }

        // ------------------------------------------------------------ vista
        void BuildView()
        {
            DateTime today = DateTime.Now.Date;
            List<SrcView> list = new List<SrcView>();
            foreach (Source s in Sources)
            {
                SrcView v = new SrcView { Name = s.Name, IsCodex = s.IsCodex, Available = s.Available(),
                    Primary = s.Primary, Secondary = s.Secondary, Plan = s.Plan, LastEvent = s.LastEvent, DailyLimit = s.DailyLimit };
                for (int d = 0; d < cfg.Days; d++)
                {
                    Dictionary<string, Tot> m;
                    if (!s.Days.TryGetValue(DayKey(today.AddDays(-d)), out m)) continue;
                    long total = 0;
                    foreach (Tot t in m.Values) total += t.Total;
                    if (d == 0)
                    {
                        long best = -1;
                        foreach (KeyValuePair<string, Tot> kv in m)
                        {
                            v.Today.Add(kv.Value);
                            if (kv.Value.Total > best) { best = kv.Value.Total; v.TopModel = kv.Key; }
                        }
                    }
                    if (d < 7) v.D7 += total;
                    v.D30 += total;
                    if (total > v.Max30) v.Max30 = total;
                    if (d < 14) v.Spark[13 - d] = total;
                }
                list.Add(v);
            }
            Current = new View { Sources = list.ToArray(), Updated = DateTime.Now };
        }

        // Datos inventados para capturas de pantalla (--snapshot x.png --demo).
        public void LoadDemo()
        {
            long now = ToUnix(DateTime.UtcNow);
            SrcView c = new SrcView { Name = "Claude Code", Available = true, TopModel = "claude-sonnet-4-5",
                D7 = 912400000, D30 = 3184000000, Max30 = 214000000, LastEvent = now - 30 };
            c.Today = new Tot { In = 1840, CR = 96200000, CW = 4100000, Out = 388000 };
            c.Spark = new long[] { 120000000, 64000000, 0, 151000000, 98000000, 214000000, 133000000, 40000000, 0, 87000000, 176000000, 122000000, 159000000, 100690000 };
            SrcView x = new SrcView { Name = "Codex", IsCodex = true, Available = true, Plan = "plus", TopModel = "gpt-5-codex",
                D7 = 241000000, D30 = 802000000, Max30 = 61000000, LastEvent = now - 1500,
                Primary = new Limit { Pct = 42, WindowMin = 300, ResetsAt = now + 7980 },
                Secondary = new Limit { Pct = 18, WindowMin = 10080, ResetsAt = now + 357000 } };
            x.Today = new Tot { In = 512000, CR = 14800000, Out = 96000 };
            x.Spark = new long[] { 22000000, 31000000, 9000000, 0, 45000000, 61000000, 38000000, 27000000, 0, 18000000, 52000000, 41000000, 33000000, 15408000 };
            Current = new View { Sources = new[] { c, x }, Updated = DateTime.Now };
        }

        public string Dump()
        {
            StringBuilder sb = new StringBuilder();
            foreach (Source s in Sources)
            {
                sb.AppendLine("# " + s.Name + " files=" + s.Files.Count + " events=" + s.Seen.Count);
                List<int> days = new List<int>(s.Days.Keys); days.Sort();
                foreach (int d in days)
                {
                    List<string> models = new List<string>(s.Days[d].Keys); models.Sort(StringComparer.Ordinal);
                    foreach (string mdl in models)
                    {
                        Tot t = s.Days[d][mdl];
                        sb.AppendLine(d + "\t" + mdl + "\t" + t.In + "\t" + t.CR + "\t" + t.CW + "\t" + t.Out + "\t" + t.Total);
                    }
                }
                if (s.Primary != null) sb.AppendLine("limit5h\t" + s.Primary.Pct.ToString(CultureInfo.InvariantCulture) + "\t" + s.Primary.ResetsAt);
                if (s.Secondary != null) sb.AppendLine("limitWeek\t" + s.Secondary.Pct.ToString(CultureInfo.InvariantCulture) + "\t" + s.Secondary.ResetsAt);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------ caché en disco
        const int CACHE_VERSION = 1;

        string Signature()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(cfg.Days);
            foreach (Source s in Sources) { sb.Append('|').Append(s.Name); foreach (string r in s.Roots) sb.Append(';').Append(r.ToLowerInvariant()); }
            return sb.ToString();
        }

        void SaveCache()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
                string tmp = cachePath + ".tmp";
                using (BinaryWriter w = new BinaryWriter(File.Create(tmp), Encoding.UTF8))
                {
                    w.Write(CACHE_VERSION); w.Write(Signature());
                    foreach (Source s in Sources)
                    {
                        w.Write(s.Files.Count);
                        foreach (KeyValuePair<string, FileState> kv in s.Files)
                        {
                            FileState f = kv.Value;
                            w.Write(kv.Key); w.Write(f.Offset); w.Write(f.LIn); w.Write(f.LCached); w.Write(f.LCW); w.Write(f.LOut); w.Write(f.Model ?? "");
                        }
                        w.Write(s.Days.Count);
                        foreach (KeyValuePair<int, Dictionary<string, Tot>> d in s.Days)
                        {
                            w.Write(d.Key); w.Write(d.Value.Count);
                            foreach (KeyValuePair<string, Tot> m in d.Value)
                            { w.Write(m.Key); w.Write(m.Value.In); w.Write(m.Value.CR); w.Write(m.Value.CW); w.Write(m.Value.Out); }
                        }
                        w.Write(s.Seen.Count);
                        foreach (KeyValuePair<long, int> kv in s.Seen) { w.Write(kv.Key); w.Write(kv.Value); }
                        w.Write(s.LastEvent); w.Write(s.LimTs); w.Write(s.Plan ?? "");
                        WriteLimit(w, s.Primary); WriteLimit(w, s.Secondary);
                    }
                }
                if (File.Exists(cachePath)) File.Replace(tmp, cachePath, null);
                else File.Move(tmp, cachePath);
            }
            catch { }
        }

        static void WriteLimit(BinaryWriter w, Limit l)
        {
            w.Write(l != null);
            if (l != null) { w.Write(l.Pct); w.Write(l.WindowMin); w.Write(l.ResetsAt); }
        }
        static Limit ReadLimit(BinaryReader r)
        {
            if (!r.ReadBoolean()) return null;
            return new Limit { Pct = r.ReadDouble(), WindowMin = r.ReadInt32(), ResetsAt = r.ReadInt64() };
        }

        void LoadCache()
        {
            if (!File.Exists(cachePath)) return;
            try
            {
                using (BinaryReader r = new BinaryReader(File.OpenRead(cachePath), Encoding.UTF8))
                {
                    if (r.ReadInt32() != CACHE_VERSION || r.ReadString() != Signature()) return;
                    foreach (Source s in Sources)
                    {
                        int n = r.ReadInt32();
                        for (int i = 0; i < n; i++)
                        {
                            string k = r.ReadString();
                            FileState f = new FileState { Offset = r.ReadInt64(), LIn = r.ReadInt64(), LCached = r.ReadInt64(), LCW = r.ReadInt64(), LOut = r.ReadInt64() };
                            string mdl = r.ReadString(); f.Model = mdl.Length > 0 ? mdl : null;
                            s.Files[k] = f;
                        }
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++)
                        {
                            int day = r.ReadInt32(); int c = r.ReadInt32();
                            Dictionary<string, Tot> m = new Dictionary<string, Tot>();
                            for (int x = 0; x < c; x++)
                                m[r.ReadString()] = new Tot { In = r.ReadInt64(), CR = r.ReadInt64(), CW = r.ReadInt64(), Out = r.ReadInt64() };
                            s.Days[day] = m;
                        }
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++) { long h = r.ReadInt64(); s.Seen[h] = r.ReadInt32(); }
                        s.LastEvent = r.ReadInt64(); s.LimTs = r.ReadInt64();
                        string plan = r.ReadString(); s.Plan = plan.Length > 0 ? plan : null;
                        s.Primary = ReadLimit(r); s.Secondary = ReadLimit(r);
                    }
                }
            }
            catch
            {
                foreach (Source s in Sources) { s.Files.Clear(); s.Days.Clear(); s.Seen.Clear(); s.Primary = s.Secondary = null; s.LimTs = 0; s.LastEvent = 0; }
            }
        }
    }

    // ---------------------------------------------------------------- lector JSON mínimo
    // Recorre la línea en bytes sin crear objetos: solo salta valores y extrae los campos pedidos.
    struct Json
    {
        public readonly byte[] B; readonly int n;
        public Json(byte[] b, int len) { B = b; n = len; }

        public int Ws(int i)
        {
            while (i < n) { byte c = B[i]; if (c != ' ' && c != '\t' && c != '\r' && c != '\n') break; i++; }
            return i;
        }

        int SkipStr(int i)
        {
            i++;
            while (i < n) { byte c = B[i]; if (c == '\\') { i += 2; continue; } if (c == '"') return i + 1; i++; }
            return n;
        }

        int SkipVal(int i)
        {
            if (i >= n) return n;
            byte c = B[i];
            if (c == '"') return SkipStr(i);
            if (c == '{' || c == '[')
            {
                int depth = 0;
                while (i < n)
                {
                    c = B[i];
                    if (c == '"') { i = SkipStr(i); continue; }
                    if (c == '{' || c == '[') depth++;
                    else if (c == '}' || c == ']') { depth--; if (depth == 0) return i + 1; }
                    i++;
                }
                return n;
            }
            while (i < n) { c = B[i]; if (c == ',' || c == '}' || c == ']' || c == ' ' || c == '\r' || c == '\n' || c == '\t') break; i++; }
            return i;
        }

        // Devuelve, para cada clave pedida, la posición del inicio de su valor en este objeto (o -1).
        public int[] Keys(int obj, byte[][] keys)
        {
            int[] res = new int[keys.Length];
            for (int k = 0; k < res.Length; k++) res[k] = -1;
            if (obj < 0 || obj >= n || B[obj] != '{') return res;
            int i = obj + 1, found = 0;
            while (i < n)
            {
                i = Ws(i);
                if (i >= n || B[i] == '}') break;
                if (B[i] != '"') break;
                int ks = i + 1;
                i = SkipStr(i);
                int ke = i - 1;
                i = Ws(i);
                if (i >= n || B[i] != ':') break;
                i = Ws(i + 1);
                for (int k = 0; k < keys.Length; k++)
                {
                    if (res[k] >= 0) continue;
                    byte[] key = keys[k];
                    if (ke - ks != key.Length) continue;
                    int x = 0;
                    while (x < key.Length && B[ks + x] == key[x]) x++;
                    if (x == key.Length) { res[k] = i; found++; break; }
                }
                if (found == keys.Length) break;
                i = SkipVal(i);
                i = Ws(i);
                if (i < n && B[i] == ',') i++;
            }
            return res;
        }

        public bool IsStr(int at, string v)
        {
            if (at < 0 || B[at] != '"') return false;
            if (at + v.Length + 1 >= n || B[at + v.Length + 1] != '"') return false;
            for (int k = 0; k < v.Length; k++) if (B[at + 1 + k] != v[k]) return false;
            return true;
        }

        public string Str(int at)
        {
            if (at < 0 || B[at] != '"') return null;
            int e = SkipStr(at);
            return Encoding.UTF8.GetString(B, at + 1, Math.Max(0, e - at - 2));
        }

        public long Long(int at)
        {
            if (at < 0) return 0;
            long v = 0; int i = at;
            while (i < n && B[i] >= '0' && B[i] <= '9') { v = v * 10 + (B[i] - '0'); i++; }
            return v;
        }

        public double Dbl(int at)
        {
            if (at < 0) return 0;
            int e = SkipVal(at);
            double d;
            double.TryParse(Encoding.ASCII.GetString(B, at, e - at), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
            return d;
        }

        // "2026-12-01T18:11:20.187Z"
        public bool Time(int at, out DateTime utc)
        {
            utc = DateTime.MinValue;
            if (at < 0 || at + 20 > n || B[at] != '"') return false;
            int p = at + 1;
            try
            {
                int y = D(p, 4), mo = D(p + 5, 2), d = D(p + 8, 2), h = D(p + 11, 2), mi = D(p + 14, 2), s = D(p + 17, 2);
                int ms = 0;
                if (p + 19 < n && B[p + 19] == '.') { int k = p + 20, digits = 0; while (k < n && B[k] >= '0' && B[k] <= '9') { if (digits < 3) ms = ms * 10 + (B[k] - '0'); digits++; k++; } while (digits < 3) { ms *= 10; digits++; } }
                utc = new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Utc);
                return true;
            }
            catch { return false; }
        }
        int D(int p, int len) { int v = 0; for (int i = 0; i < len; i++) { int c = B[p + i] - '0'; if (c < 0 || c > 9) throw new FormatException(); v = v * 10 + c; } return v; }

        // FNV-1a de 64 bits sobre dos valores JSON en bruto.
        public long Hash(int a, int b)
        {
            ulong h = 14695981039346656037UL;
            h = Mix(h, a); h ^= 0xFF; h *= 1099511628211UL; h = Mix(h, b);
            return (long)h;
        }
        ulong Mix(ulong h, int at)
        {
            if (at < 0) return h;
            int e = SkipVal(at);
            for (int i = at; i < e; i++) { h ^= B[i]; h *= 1099511628211UL; }
            return h;
        }
    }

    // ---------------------------------------------------------------- widget
    class Widget : Form
    {
        static readonly Color BG = Color.FromArgb(17, 19, 24);
        static readonly Color CARD = Color.FromArgb(27, 30, 37);
        static readonly Color EDGE = Color.FromArgb(40, 44, 54);
        static readonly Color TRACK = Color.FromArgb(44, 48, 59);
        static readonly Color TEXT = Color.FromArgb(232, 234, 240);
        static readonly Color MUTED = Color.FromArgb(138, 144, 160);
        static readonly Color WARN = Color.FromArgb(240, 180, 60);
        static readonly Color DANGER = Color.FromArgb(235, 87, 87);
        static readonly Color C_CLAUDE = Color.FromArgb(217, 119, 87);
        static readonly Color C_CODEX = Color.FromArgb(76, 194, 160);

        const int W = 340, HEADER = 34, CARD_H = 176, GAP = 8, PAD = 10;

        readonly Config cfg; readonly Engine eng; readonly bool snapshot;
        readonly Font fTitle = new Font("Segoe UI Semibold", 10f);
        readonly Font fHeader = new Font("Segoe UI Semibold", 8.5f);
        readonly Font fSmall = new Font("Segoe UI", 7.5f);
        readonly Font fSmallB = new Font("Segoe UI Semibold", 7.5f);
        readonly Font fVal = new Font("Segoe UI", 9f);
        readonly Font fBig = new Font("Segoe UI Semibold", 17f);
        readonly Font fBigExact = new Font("Segoe UI Semibold", 12.5f);
        readonly Font fPct = new Font("Segoe UI Semibold", 11f);
        readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");

        System.Windows.Forms.Timer ui;
        System.Threading.Timer scanTimer;
        int scanning, firstDone;
        DateTime lastPaint;
        Point downAt, formAt; bool down, moved;
        ToolStripMenuItem miExact, miTop, miStart;

        public Widget(Config cfg, Engine eng, bool snapshot)
        {
            this.cfg = cfg; this.eng = eng; this.snapshot = snapshot;
            Text = "Tokenmeter";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = BG;
            TopMost = cfg.TopMost;
            Opacity = cfg.Opacity;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            ClientSize = new Size(W, ComputeHeight());
            PlaceWindow();
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (snapshot) return;

            BuildMenu();
            ui = new System.Windows.Forms.Timer { Interval = 1000 };
            ui.Tick += delegate
            {
                bool busy = scanning == 1 && eng.Progress != null;
                if (busy || (DateTime.Now - lastPaint).TotalSeconds >= 30) Invalidate();
            };
            ui.Start();
            scanTimer = new System.Threading.Timer(ScanTick, null, 300, cfg.RefreshSeconds * 1000);
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }   // WS_EX_TOOLWINDOW: fuera de Alt+Tab
        }

        int ComputeHeight()
        {
            int n = 0;
            View v = eng.Current;
            if (v != null) foreach (SrcView s in v.Sources) if (s.Available) n++;
            if (n == 0) n = 1;
            return HEADER + n * (CARD_H + GAP) + PAD - GAP + 2;
        }

        void PlaceWindow()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Point p = new Point(wa.Right - Width - 24, wa.Top + 24);
            if (cfg.X != int.MinValue && cfg.Y != int.MinValue)
            {
                Point want = new Point(cfg.X, cfg.Y);
                foreach (Screen s in Screen.AllScreens)
                    if (s.WorkingArea.IntersectsWith(new Rectangle(want, new Size(60, 40)))) { p = want; break; }
            }
            Location = p;
        }

        void BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add(L.T("Actualizar ahora", "Refresh now"), null, delegate { ThreadPool.QueueUserWorkItem(ScanTick); });
            miExact = new ToolStripMenuItem(L.T("Números exactos", "Exact numbers"), null, delegate { cfg.Exact = !cfg.Exact; miExact.Checked = cfg.Exact; cfg.Save(); Invalidate(); });
            miExact.Checked = cfg.Exact;
            miTop = new ToolStripMenuItem(L.T("Siempre encima", "Always on top"), null, delegate { cfg.TopMost = !cfg.TopMost; TopMost = cfg.TopMost; miTop.Checked = cfg.TopMost; cfg.Save(); });
            miTop.Checked = cfg.TopMost;
            miStart = new ToolStripMenuItem(L.T("Iniciar con Windows", "Start with Windows"), null, delegate { SetStartup(!miStart.Checked); miStart.Checked = IsStartup(); });
            miStart.Checked = IsStartup();
            m.Items.Add(miExact); m.Items.Add(miTop); m.Items.Add(miStart);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(L.T("Abrir configuración", "Open settings"), null, delegate { try { Process.Start("notepad.exe", "\"" + cfg.FilePath + "\""); } catch { } });
            m.Items.Add(L.T("Salir", "Exit"), null, delegate { Close(); });
            ContextMenuStrip = m;
        }

        const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static bool IsStartup()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY)) return k != null && k.GetValue("Tokenmeter") != null; }
            catch { return false; }
        }
        static void SetStartup(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY, true))
                {
                    if (k == null) return;
                    if (on) k.SetValue("Tokenmeter", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("Tokenmeter", false);
                }
            }
            catch { }
        }

        void ScanTick(object state)
        {
            if (Interlocked.Exchange(ref scanning, 1) == 1) return;
            try { eng.Scan(); }
            catch { }
            finally { Interlocked.Exchange(ref scanning, 0); }
            try { BeginInvoke(new Action(AfterScan)); } catch { }
        }

        void AfterScan()
        {
            int h = ComputeHeight();
            if (ClientSize.Height != h) ClientSize = new Size(W, h);
            Invalidate();
            if (Interlocked.Exchange(ref firstDone, 1) == 0)
            {
                // Tras la primera lectura se devuelve la memoria temporal al sistema.
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            using (GraphicsPath gp = Round(new Rectangle(0, 0, Width, Height), 14)) Region = new Region(gp);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            down = true; moved = false; downAt = Cursor.Position; formAt = Location;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!down) return;
            Point c = Cursor.Position;
            if (!moved && Math.Abs(c.X - downAt.X) + Math.Abs(c.Y - downAt.Y) < 4) return;
            moved = true;
            Location = new Point(formAt.X + c.X - downAt.X, formAt.Y + c.Y - downAt.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!down) return;
            down = false;
            if (moved) { cfg.X = Left; cfg.Y = Top; cfg.Save(); }
            else if (e.Button == MouseButtons.Left) { cfg.Exact = !cfg.Exact; if (miExact != null) miExact.Checked = cfg.Exact; cfg.Save(); Invalidate(); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (scanTimer != null) scanTimer.Dispose();
            base.OnFormClosed(e);
        }

        public void SaveSnapshot(string path)
        {
            ClientSize = new Size(W, ComputeHeight());
            using (Bitmap bmp = new Bitmap(W, ClientSize.Height))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Render(g);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics); lastPaint = DateTime.Now; }

        // ------------------------------------------------------------ dibujo
        void Render(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            int h = ClientSize.Height;
            g.Clear(BG);
            using (GraphicsPath gp = Round(new Rectangle(0, 0, W - 1, h - 1), 14))
            using (Pen p = new Pen(EDGE)) g.DrawPath(p, gp);

            View v = eng.Current;
            Txt(g, "TOKENMETER", fHeader, MUTED, PAD + 4, 10);
            string status;
            string prog = eng.Progress;
            if (prog != null) status = L.T("Leyendo ", "Reading ") + prog;
            else if (v == null) status = "";
            else status = L.T("Actualizado ", "Updated ") + v.Updated.ToString("HH:mm");
            TextRight(g, status, fSmall, MUTED, W - PAD - 6, 12);

            int y = HEADER;
            bool any = false;
            if (v != null)
                foreach (SrcView s in v.Sources)
                {
                    if (!s.Available) continue;
                    DrawCard(g, s, new Rectangle(PAD, y, W - 2 * PAD, CARD_H));
                    y += CARD_H + GAP; any = true;
                }
            if (!any)
                Txt(g, L.T("No se encontraron registros de Claude Code ni de Codex.", "No Claude Code or Codex logs found."), fSmall, MUTED, PAD + 4, HEADER + 10);
        }

        void DrawCard(Graphics g, SrcView s, Rectangle r)
        {
            Color accent = s.IsCodex ? C_CODEX : C_CLAUDE;
            using (GraphicsPath gp = Round(r, 10))
            using (SolidBrush b = new SolidBrush(CARD)) g.FillPath(b, gp);

            using (SolidBrush b = new SolidBrush(accent)) g.FillEllipse(b, r.X + 14, r.Y + 15, 8, 8);
            Txt(g, s.Name, fTitle, TEXT, r.X + 27, r.Y + 8);
            string sub = s.IsCodex ? PlanName(s.Plan) : ShortModel(s.TopModel);
            if (s.IsCodex && s.TopModel != null) sub = (sub.Length > 0 ? sub + " · " : "") + ShortModel(s.TopModel);
            TextRight(g, sub, fSmall, MUTED, r.Right - 12, r.Y + 12);

            int gy = r.Y + 38, gs = 64;
            int g1 = r.X + 12, g2 = r.X + 12 + gs + 10;
            long now = Engine.ToUnix(DateTime.UtcNow);
            if (s.IsCodex)
            {
                DrawLimit(g, s.Primary, g1, gy, gs, L.T("5 h", "5 h"), now);
                DrawLimit(g, s.Secondary, g2, gy, gs, L.T("semana", "week"), now);
            }
            else
            {
                long lim = s.DailyLimit > 0 ? s.DailyLimit : s.Max30;
                double pct = lim > 0 ? 100.0 * s.Today.Total / lim : 0;
                Gauge(g, g1, gy, gs, pct, accent, s.DailyLimit > 0);
                Center(g, Pct(pct), fPct, TEXT, g1 + gs / 2, gy + gs / 2 - 10);
                Center(g, L.T("hoy", "today"), fSmall, MUTED, g1 + gs / 2, gy + gs - 14);
                Center(g, s.DailyLimit > 0 ? L.T("de tu límite", "of your limit") : L.T("de tu récord", "of your record"), fSmall, MUTED, g1 + gs / 2, gy + gs + 2);

                long inTotal = s.Today.In + s.Today.CR + s.Today.CW;
                double hit = inTotal > 0 ? 100.0 * s.Today.CR / inTotal : 0;
                Gauge(g, g2, gy, gs, hit, accent, false);
                Center(g, Pct(hit), fPct, TEXT, g2 + gs / 2, gy + gs / 2 - 10);
                Center(g, L.T("caché", "cache"), fSmall, MUTED, g2 + gs / 2, gy + gs - 14);
                Center(g, L.T("aciertos hoy", "hit rate today"), fSmall, MUTED, g2 + gs / 2, gy + gs + 2);
            }

            // columna de cifras
            int sx = r.X + 166, sr = r.Right - 12;
            Txt(g, L.T("HOY", "TODAY"), fSmallB, MUTED, sx, gy - 6);
            Font big = cfg.Exact ? fBigExact : fBig;
            Txt(g, Num(s.Today.Total), big, TEXT, sx - 2, cfg.Exact ? gy + 7 : gy + 3);
            int ly = gy + 34;
            Row(g, L.T("7 días", "7 days"), Num(s.D7), sx, sr, ly);
            Row(g, L.T("30 días", "30 days"), Num(s.D30), sx, sr, ly + 15);
            Row(g, L.T("entrada / salida", "input / output"), NumShort(s.Today.In) + " / " + NumShort(s.Today.Out), sx, sr, ly + 30);
            string cache = s.Today.CW > 0 ? NumShort(s.Today.CR) + " / " + NumShort(s.Today.CW) : NumShort(s.Today.CR);
            Row(g, L.T("caché", "cache"), cache, sx, sr, ly + 45);

            // barras de 14 días
            int by = r.Bottom - 40, bh = 18, bx = r.X + 14, bw = r.Width - 28;
            long max = 1; foreach (long x in s.Spark) if (x > max) max = x;
            float slot = bw / 14f, barW = slot - 4;
            for (int i = 0; i < 14; i++)
            {
                float hh = Math.Max(2f, (float)(bh * (double)s.Spark[i] / max));
                if (s.Spark[i] == 0) hh = 2f;
                Color c = i == 13 ? accent : Color.FromArgb(s.Spark[i] == 0 ? 50 : 110, accent);
                using (SolidBrush b = new SolidBrush(c))
                using (GraphicsPath gp = Round(new RectangleF(bx + i * slot + 2, by + bh - hh, barW, hh), 2))
                    g.FillPath(b, gp);
            }
            Txt(g, L.T("últimos 14 días", "last 14 days"), fSmall, Color.FromArgb(95, 100, 115), bx - 1, r.Bottom - 19);
            TextRight(g, LastSeen(s.LastEvent), fSmall, Color.FromArgb(95, 100, 115), r.Right - 12, r.Bottom - 19);
        }

        void DrawLimit(Graphics g, Limit l, int x, int y, int size, string label, long now)
        {
            double pct = 0; string sub = L.T("sin datos", "no data");
            if (l != null)
            {
                if (l.ResetsAt > 0 && l.ResetsAt <= now) { pct = 0; sub = L.T("reiniciado", "reset"); }
                else { pct = l.Pct; sub = l.ResetsAt > 0 ? L.T("en ", "in ") + Compact(l.ResetsAt - now) : ""; }
            }
            Gauge(g, x, y, size, pct, C_CODEX, true);
            Center(g, Pct(pct), fPct, TEXT, x + size / 2, y + size / 2 - 10);
            Center(g, label, fSmall, MUTED, x + size / 2, y + size - 14);
            Center(g, sub, fSmall, MUTED, x + size / 2, y + size + 2);
        }

        void Gauge(Graphics g, int x, int y, int size, double pct, Color accent, bool warnColors)
        {
            RectangleF rc = new RectangleF(x + 4, y + 4, size - 8, size - 8);
            using (Pen p = new Pen(TRACK, 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(p, rc, 135, 270);
            double v = Math.Max(0, Math.Min(100, pct));
            if (v <= 0) return;
            Color c = accent;
            if (warnColors) { if (pct >= 90) c = DANGER; else if (pct >= 75) c = WARN; }
            using (Pen p = new Pen(c, 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(p, rc, 135, (float)Math.Max(1.5, 270 * v / 100));
        }

        void Row(Graphics g, string label, string value, int x, int right, int y)
        {
            Txt(g, label, fSmall, MUTED, x, y + 1);
            TextRight(g, value, fVal, TEXT, right, y - 1);
        }

        // ------------------------------------------------------------ formato
        string Num(long v)
        {
            if (cfg.Exact) return v.ToString("#,0", L.Spanish ? es : CultureInfo.InvariantCulture);
            return NumShort(v);
        }

        string NumShort(long v)
        {
            CultureInfo c = L.Spanish ? es : CultureInfo.InvariantCulture;
            if (cfg.Exact) return v.ToString("#,0", c);
            double d = v;
            if (v < 1000) return v.ToString(c);
            if (v < 1000000) return (d / 1e3).ToString(d < 1e4 ? "0.0" : "0", c) + " k";
            if (v < 1000000000) return (d / 1e6).ToString(d < 1e8 ? "0.0" : "0", c) + " M";
            return (d / 1e9).ToString(d < 1e11 ? "0.00" : "0.0", c) + (L.Spanish ? " mil M" : " B");
        }

        string Pct(double p)
        {
            if (p > 0 && p < 1) return "<1%";
            return Math.Round(p).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        static string Span(long secs)
        {
            if (secs < 0) secs = 0;
            long d = secs / 86400, h = (secs % 86400) / 3600, m = (secs % 3600) / 60;
            if (d > 0) return d + " d " + h + " h";
            if (h > 0) return h + " h " + m + " min";
            return Math.Max(1, m) + " min";
        }

        static string Compact(long secs)
        {
            if (secs < 0) secs = 0;
            long d = secs / 86400, h = (secs % 86400) / 3600, m = (secs % 3600) / 60;
            if (d > 0) return d + "d " + h + "h";
            if (h > 0) return h + "h " + m + "m";
            return Math.Max(1, m) + " min";
        }

        static string LastSeen(long unix)
        {
            if (unix <= 0) return "";
            long ago = Engine.ToUnix(DateTime.UtcNow) - unix;
            if (ago < 120) return L.T("en uso ahora", "active now");
            return L.T("último uso hace ", "last used ") + Span(ago) + L.T("", " ago");
        }

        static string ShortModel(string m)
        {
            if (string.IsNullOrEmpty(m)) return "";
            if (m.StartsWith("claude-")) m = m.Substring(7);
            int at = m.IndexOf('[');
            if (at > 0) m = m.Substring(0, at);
            if (m.Length > 8 && char.IsDigit(m[m.Length - 1]) && m[m.Length - 9] == '-')
            {
                bool date = true;
                for (int i = m.Length - 8; i < m.Length; i++) if (!char.IsDigit(m[i])) date = false;
                if (date) m = m.Substring(0, m.Length - 9);
            }
            return m;
        }

        static string PlanName(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            return char.ToUpperInvariant(p[0]) + p.Substring(1);
        }

        // ------------------------------------------------------------ utilidades de dibujo
        static void Txt(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using (SolidBrush b = new SolidBrush(c)) g.DrawString(s, f, b, x, y);
        }
        static void TextRight(Graphics g, string s, Font f, Color c, float right, float y)
        {
            if (string.IsNullOrEmpty(s)) return;
            SizeF sz = g.MeasureString(s, f);
            Txt(g, s, f, c, right - sz.Width + 3, y);
        }
        static void Center(Graphics g, string s, Font f, Color c, float cx, float y)
        {
            if (string.IsNullOrEmpty(s)) return;
            SizeF sz = g.MeasureString(s, f);
            Txt(g, s, f, c, cx - sz.Width / 2, y);
        }
        static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath gp = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { gp.AddRectangle(r); return gp; }
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }
    }
}
