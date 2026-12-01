// Tokenmeter: widget de escritorio que mide el uso de tokens de tus cuentas de IA
// leyendo los registros locales de cada herramienta. Sin claves API y sin red.
//
// Fuentes:
//   Claude Code  -> ~/.claude/projects/**/*.jsonl          (uso exacto por mensaje)
//   Codex        -> ~/.codex/sessions|archived_sessions/**   (uso acumulado por sesión, cuenta y límites 5 h / semana)
//   Antigravity  -> ~/.gemini/antigravity*/conversations/*.db (uso por respuesta del modelo, SQLite)
//
// Cuentas: Codex guarda la cuenta en cada sesión. Claude Code y Antigravity no, así que Tokenmeter
// anota qué cuenta tiene la sesión iniciada en cada momento y asigna cada mensaje por su hora.
//
// Lectura incremental con estado en %LOCALAPPDATA%\Tokenmeter\cache.bin.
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
            string dump = null, snap = null, lang = null; bool noCache = false, demo = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--dump" && i + 1 < args.Length) dump = args[++i];
                else if (args[i] == "--snapshot" && i + 1 < args.Length) snap = args[++i];
                else if (args[i] == "--lang" && i + 1 < args.Length) lang = args[++i];
                else if (args[i] == "--nocache") noCache = true;
                else if (args[i] == "--demo") demo = true;
            }
            Config cfg = Config.Load();
            if (lang != null) cfg.Language = lang;
            L.Spanish = cfg.Language == "es" || (cfg.Language != "en" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es");

            if (dump != null || snap != null)
            {
                Engine eng = new Engine(cfg, !noCache && !demo, !demo);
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
                Application.Run(new Widget(cfg, new Engine(cfg, true, true), false));
            }
            return 0;
        }
    }

    static class L
    {
        public static bool Spanish = true;
        public static string T(string es, string en) { return Spanish ? es : en; }
    }

    // ---------------------------------------------------------------- configuración
    class AccountCfg
    {
        public string Type = "", Id = "", Name = "", Email = "";
        public bool Hidden, History;
        public long DailyLimit, Limit5h, LimitWeek;
    }

    class Config
    {
        public readonly object Sync = new object();
        public string FilePath;
        public string ClaudeDir, CodexDir, GeminiDir, AntigravityAppDir, Language = "auto";
        public string ClaudeExe = "", CodexExe = "", AntigravityExe = "";   // vacío = buscar en las rutas habituales
        public int Days = 30, RefreshSeconds = 30, X = int.MinValue, Y = int.MinValue;
        public bool TopMost, Exact, ShowClaude = true, ShowCodex = true, ShowAntigravity = true;
        public double Opacity = 0.97;
        public List<AccountCfg> Accounts = new List<AccountCfg>();

        public static Config Load()
        {
            Config c = new Config();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            c.ClaudeDir = Path.Combine(home, ".claude");
            c.CodexDir = Path.Combine(home, ".codex");
            c.GeminiDir = Path.Combine(home, ".gemini");
            c.AntigravityAppDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Antigravity");
            string env = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (!string.IsNullOrEmpty(env)) c.ClaudeDir = env;
            env = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (!string.IsNullOrEmpty(env)) c.CodexDir = env;

            c.FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tokenmeter.ini");
            if (!File.Exists(c.FilePath)) { c.Save(); return c; }
            AccountCfg acc = null;
            foreach (string raw in File.ReadAllLines(c.FilePath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[')
                {
                    string sec = line.Trim('[', ']', ' ').ToLowerInvariant();
                    if (sec == "cuenta" || sec == "account") { acc = new AccountCfg(); c.Accounts.Add(acc); }
                    else acc = null;
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                if (acc != null)
                {
                    switch (k)
                    {
                        case "tipo": case "type": acc.Type = v.ToLowerInvariant(); break;
                        case "id": acc.Id = v; break;
                        case "nombre": case "name": acc.Name = v; break;
                        case "correo": case "email": acc.Email = v; break;
                        case "oculta": case "hidden": acc.Hidden = ParseBool(v); break;
                        case "historial": case "history": acc.History = ParseBool(v); break;
                        case "limitediario": case "dailylimit": acc.DailyLimit = ParseLong(v); break;
                        case "limite5h": case "limit5h": acc.Limit5h = ParseLong(v); break;
                        case "limitesemanal": case "weeklylimit": acc.LimitWeek = ParseLong(v); break;
                    }
                    continue;
                }
                v = Environment.ExpandEnvironmentVariables(v);
                switch (k)
                {
                    case "claudedir": if (v.Length > 0) c.ClaudeDir = v; break;
                    case "codexdir": if (v.Length > 0) c.CodexDir = v; break;
                    case "geminidir": if (v.Length > 0) c.GeminiDir = v; break;
                    case "antigravityappdir": if (v.Length > 0) c.AntigravityAppDir = v; break;
                    case "claudeexe": c.ClaudeExe = v; break;
                    case "codexexe": c.CodexExe = v; break;
                    case "antigravityexe": c.AntigravityExe = v; break;
                    case "language": c.Language = v.ToLowerInvariant(); break;
                    case "days": c.Days = Clamp(ParseInt(v, 30), 7, 365); break;
                    case "refreshseconds": c.RefreshSeconds = Clamp(ParseInt(v, 30), 5, 3600); break;
                    case "x": c.X = ParseInt(v, int.MinValue); break;
                    case "y": c.Y = ParseInt(v, int.MinValue); break;
                    case "topmost": c.TopMost = ParseBool(v); break;
                    case "exact": c.Exact = ParseBool(v); break;
                    case "showclaude": c.ShowClaude = ParseBool(v); break;
                    case "showcodex": c.ShowCodex = ParseBool(v); break;
                    case "showantigravity": c.ShowAntigravity = ParseBool(v); break;
                    case "opacity":
                        double o;
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out o))
                            c.Opacity = Math.Max(0.3, Math.Min(1.0, o));
                        break;
                }
            }
            return c;
        }

        public AccountCfg Find(string type, string id)
        {
            foreach (AccountCfg a in Accounts)
                if (a.Type == type && string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) return a;
            return null;
        }

        public void Save()
        {
            lock (Sync)
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Tokenmeter: configuración / settings");
                sb.AppendLine("# Carpetas de datos (vacío = la ruta por defecto)");
                sb.AppendLine("ClaudeDir=" + Clean(ClaudeDir));
                sb.AppendLine("CodexDir=" + Clean(CodexDir));
                sb.AppendLine("GeminiDir=" + Clean(GeminiDir));
                sb.AppendLine("AntigravityAppDir=" + Clean(AntigravityAppDir));
                sb.AppendLine("# Programas para el botón «Iniciar sesión» (vacío = buscarlos solo; únicamente archivos .exe)");
                sb.AppendLine("ClaudeExe=" + Clean(ClaudeExe));
                sb.AppendLine("CodexExe=" + Clean(CodexExe));
                sb.AppendLine("AntigravityExe=" + Clean(AntigravityExe));
                sb.AppendLine("# Idioma: auto | es | en");
                sb.AppendLine("Language=" + Language);
                sb.AppendLine("# Días de historial (7-365) y segundos entre lecturas");
                sb.AppendLine("Days=" + Days);
                sb.AppendLine("RefreshSeconds=" + RefreshSeconds);
                sb.AppendLine("ShowClaude=" + B(ShowClaude));
                sb.AppendLine("ShowCodex=" + B(ShowCodex));
                sb.AppendLine("ShowAntigravity=" + B(ShowAntigravity));
                sb.AppendLine("TopMost=" + B(TopMost));
                sb.AppendLine("Exact=" + B(Exact));
                sb.AppendLine("Opacity=" + Opacity.ToString("0.00", CultureInfo.InvariantCulture));
                sb.AppendLine("# Posición (se guarda sola al arrastrar)");
                sb.AppendLine("X=" + (X == int.MinValue ? "" : X.ToString(CultureInfo.InvariantCulture)));
                sb.AppendLine("Y=" + (Y == int.MinValue ? "" : Y.ToString(CultureInfo.InvariantCulture)));
                sb.AppendLine();
                sb.AppendLine("# ---------------------------------------------------------------- cuentas / accounts");
                sb.AppendLine("# Tokenmeter añade aquí cada cuenta que detecta. Cambia «Nombre» a tu gusto.");
                sb.AppendLine("#   Tipo         claude | codex | antigravity");
                sb.AppendLine("#   Id           correo (Claude, Antigravity) o id de cuenta (Codex). No lo cambies.");
                sb.AppendLine("#   Oculta=si    no mostrarla");
                sb.AppendLine("#   Historial=si asignarle el uso anterior a que Tokenmeter empezara a seguir las cuentas");
                sb.AppendLine("#   Limite5h / LimiteSemanal  tokens de tu plan en 5 h / 7 días para los medidores");
                sb.AppendLine("#                (0 = comparar con tu récord). En Codex se usan los % reales del plan.");
                sb.AppendLine("#   LimiteDiario tokens/día (0 = comparar con tu récord)");
                foreach (AccountCfg a in Accounts)
                {
                    sb.AppendLine();
                    sb.AppendLine("[Cuenta]");
                    sb.AppendLine("Tipo=" + Clean(a.Type));
                    sb.AppendLine("Id=" + Clean(a.Id));
                    sb.AppendLine("Nombre=" + Clean(a.Name));
                    if (a.Email.Length > 0) sb.AppendLine("Correo=" + Clean(a.Email));
                    sb.AppendLine("Oculta=" + (a.Hidden ? "si" : "no"));
                    sb.AppendLine("Historial=" + (a.History ? "si" : "no"));
                    sb.AppendLine("Limite5h=" + a.Limit5h);
                    sb.AppendLine("LimiteSemanal=" + a.LimitWeek);
                    sb.AppendLine("LimiteDiario=" + a.DailyLimit);
                }
                try { File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false)); } catch { }
            }
        }

        static string B(bool b) { return b ? "true" : "false"; }
        // Quita saltos de línea y otros caracteres de control: un valor no puede crear líneas nuevas en el .ini.
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder r = new StringBuilder(s.Length);
            foreach (char c in s) if (c >= ' ' && c != (char)127) r.Append(c);
            return r.ToString();
        }
        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
        static int ParseInt(string s, int def) { int v; return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def; }
        static long ParseLong(string s) { long v; return long.TryParse(s.Replace("_", "").Replace(".", "").Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? Math.Max(0, v) : 0; }
        static bool ParseBool(string s) { s = s.ToLowerInvariant(); return s == "true" || s == "1" || s == "yes" || s == "si" || s == "sí"; }
    }

    // ---------------------------------------------------------------- modelo de datos
    enum Kind { Claude = 0, Codex = 1, Antigravity = 2 }

    class Tot
    {
        public long In, CR, CW, Out;   // entrada nueva, caché leída, caché escrita, salida
        public long Total { get { return In + CR + CW + Out; } }
        public void Add(Tot t) { In += t.In; CR += t.CR; CW += t.CW; Out += t.Out; }
    }

    class Limit { public double Pct; public int WindowMin; public long ResetsAt; }

    class FileState
    {
        public long Offset;                       // JSONL: bytes procesados. SQLite: último idx de paso leído
        public long LIn, LCached, LCW, LOut;      // Codex: último acumulado del archivo
        public string Model;                      // Codex: modelo activo
        public string Acct;                       // Codex: cuenta de la sesión
        public long Sig;                          // SQLite: firma (fecha y tamaño) de .db y .db-wal
        public void Reset() { Offset = 0; LIn = LCached = LCW = LOut = 0; Model = null; }
    }

    class Switch { public long From; public string Acct; }

    class AcctData
    {
        public Dictionary<int, Dictionary<string, Tot>> Days = new Dictionary<int, Dictionary<string, Tot>>();
        public long LimTs; public Limit Primary, Secondary; public string Plan; public long LastEvent;

        public Dictionary<int, long> Mins = new Dictionary<int, long>();   // minuto unix -> tokens (ventanas de 5 h)

        const long MAX_EVENT = 10000000000000L;   // 10 billones: ningún evento real se acerca

        public void Add(int day, string model, long i, long cr, long cw, long o, long unix)
        {
            if (i < 0 || cr < 0 || cw < 0 || o < 0 || i + cr + cw + o > MAX_EVENT) return;   // datos imposibles: se ignoran
            int mk = (int)(unix / 60);
            long cur; Mins.TryGetValue(mk, out cur); Mins[mk] = cur + i + cr + cw + o;
            Dictionary<string, Tot> m;
            if (!Days.TryGetValue(day, out m)) { m = new Dictionary<string, Tot>(); Days[day] = m; }
            Tot t;
            if (!m.TryGetValue(model, out t)) { t = new Tot(); m[model] = t; }
            t.In += i; t.CR += cr; t.CW += cw; t.Out += o;
        }
    }

    class Provider
    {
        public Kind Kind; public string Name, Type; public string[] Roots;
        public Dictionary<string, FileState> Files = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, AcctData> Accts = new Dictionary<string, AcctData>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<long, int> Seen = new Dictionary<long, int>();       // hash del evento -> día
        public List<Switch> Timeline = new List<Switch>();                     // cuenta activa a lo largo del tiempo
        public long LastObs;
        public Dictionary<string, string> Emails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<long, string> Models = new Dictionary<long, string>();
        public string ActiveAcct;                                              // última cuenta activa vista
        public long ActiveFileTicks;

        public AcctData Acct(string key)
        {
            if (key == null) key = "";
            AcctData a;
            if (!Accts.TryGetValue(key, out a)) { a = new AcctData(); Accts[key] = a; }
            return a;
        }

        public string AccountAt(long unix)
        {
            string a = "";
            foreach (Switch s in Timeline) { if (s.From <= unix) a = s.Acct; else break; }
            return a;
        }

        public bool Available()
        {
            foreach (string r in Roots) if (Directory.Exists(r)) return true;
            return false;
        }
    }

    // vista inmutable que dibuja el widget
    class AcctView
    {
        public bool Active; public string Email;   // cuenta con la sesión iniciada; correo para el inicio de sesión
        public Kind Kind; public string Key, Name; public bool Unassigned;
        public Tot Today = new Tot(); public long D7, D30, Max30, DailyLimit;
        public long[] Spark = new long[14];
        public long Block, BlockEnd, Rec5h, RecWeek, Limit5h, LimitWeek;   // ventana de 5 h actual y récords
        public string TopModel; public Limit Primary, Secondary; public string Plan; public long LastEvent;
    }

    class GroupView { public Kind Kind; public string Name; public List<AcctView> Rows = new List<AcctView>(); public long Today; }

    class View { public List<GroupView> Groups = new List<GroupView>(); public DateTime Updated; public long Today; }

    // ---------------------------------------------------------------- motor de lectura
    class Engine
    {
        readonly Config cfg; readonly bool useCache, trackAccounts;
        public readonly List<Provider> Providers = new List<Provider>();
        public volatile View Current;
        public volatile string Progress;
        byte[] buf = new byte[1 << 16];
        byte[] line = new byte[1 << 16];
        int lineLen;
        byte[] blob = new byte[1 << 14];
        readonly string cachePath;
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static readonly byte[] M_ROLE_ASSISTANT = Ascii("\"role\":\"assistant\"");
        static readonly byte[] M_TOKEN_COUNT = Ascii("\"token_count\"");
        static readonly byte[] M_TURN_CONTEXT = Ascii("\"turn_context\"");
        static readonly byte[] M_SESSION_META = Ascii("\"session_meta\"");
        const int PREFIX = 512;
        const int MAX_LINE = 32 << 20;      // líneas mayores (anómalas) se ignoran
        const int MAX_SHARED = 32 << 20;    // tope para los archivos de cuenta
        int maxDay;                         // se ignoran fechas futuras

        public Engine(Config cfg, bool useCache, bool trackAccounts)
        {
            this.cfg = cfg; this.useCache = useCache; this.trackAccounts = trackAccounts;
            cachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tokenmeter", "cache.bin");
            if (cfg.ShowClaude)
                Providers.Add(new Provider { Kind = Kind.Claude, Name = "Claude Code", Type = "claude", Roots = new[] { Path.Combine(cfg.ClaudeDir, "projects") } });
            if (cfg.ShowCodex)
                Providers.Add(new Provider { Kind = Kind.Codex, Name = "ChatGPT · Codex", Type = "codex",
                    Roots = new[] { Path.Combine(cfg.CodexDir, "sessions"), Path.Combine(cfg.CodexDir, "archived_sessions") } });
            if (cfg.ShowAntigravity)
                Providers.Add(new Provider { Kind = Kind.Antigravity, Name = "Antigravity", Type = "antigravity",
                    Roots = new[] { Path.Combine(cfg.GeminiDir, "antigravity", "conversations"), Path.Combine(cfg.GeminiDir, "antigravity-cli", "conversations") } });
            if (useCache) LoadCache();
            BuildView();
        }

        public static int DayKey(DateTime d) { return d.Year * 10000 + d.Month * 100 + d.Day; }
        public static long ToUnix(DateTime utc) { return (long)(utc - Epoch).TotalSeconds; }

        public void Scan()
        {
            DateTime now = DateTime.Now;
            long nowUnix = ToUnix(DateTime.UtcNow);
            int cutoffDay = DayKey(now.Date.AddDays(-(cfg.Days - 1)));
            maxDay = DayKey(now.Date.AddDays(1));
            DateTime cutoffUtc = now.Date.AddDays(-(cfg.Days - 1)).ToUniversalTime();
            bool changed = false;
            foreach (Provider p in Providers)
            {
                if (trackAccounts) changed |= ObserveAccount(p, nowUnix);
                if (p.Kind == Kind.Antigravity) changed |= ScanSqlite(p, cutoffDay, cutoffUtc);
                else changed |= ScanJsonl(p, cutoffDay, cutoffUtc);
                changed |= Prune(p, cutoffDay);
            }
            if (trackAccounts) changed |= MergeAccounts();
            if (line.Length > (1 << 18)) line = new byte[1 << 16];
            if (blob.Length > (1 << 18)) blob = new byte[1 << 14];
            Progress = null;
            BuildView();
            if (changed && useCache) SaveCache();
        }

        // ------------------------------------------------------------ cuentas activas
        bool ObserveAccount(Provider p, long now)
        {
            string acct = null; long hint = 0;
            try
            {
                if (p.Kind == Kind.Claude) acct = ReadClaudeAccount(p, out hint);
                else if (p.Kind == Kind.Codex) ReadCodexAuth(p);
                else acct = ReadAntigravityAccount(p);
            }
            catch { }
            if (p.Kind == Kind.Codex || string.IsNullOrEmpty(acct)) return false;
            string cur = p.Timeline.Count > 0 ? p.Timeline[p.Timeline.Count - 1].Acct : null;
            bool changed = false;
            if (cur == null || !string.Equals(cur, acct, StringComparison.OrdinalIgnoreCase))
            {
                long from = now;
                if (cur != null && hint > p.LastObs && hint <= now) from = hint;   // hora real del cambio si se conoce
                p.Timeline.Add(new Switch { From = from, Acct = acct });
                changed = true;
            }
            p.LastObs = now;
            return changed;
        }

        static byte[] ReadShared(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > MAX_SHARED) throw new IOException("file too large");
                int len = (int)fs.Length;
                byte[] b = new byte[len + 1];   // último byte = 0 (centinela)
                int off = 0, n;
                while (off < len && (n = fs.Read(b, off, len - off)) > 0) off += n;
                return b;
            }
        }

        bool Unchanged(Provider p, string path)
        {
            long t = File.GetLastWriteTimeUtc(path).Ticks;
            if (t == p.ActiveFileTicks && p.ActiveAcct != null) return true;
            p.ActiveFileTicks = t;
            return false;
        }

        // La cuenta está en ~/.claude.json (o en CLAUDE_CONFIG_DIR\.claude.json). Dentro de ~/.claude
        // puede haber otro .claude.json sin la cuenta: se usa el primero que tenga "oauthAccount".
        string claudeJson;
        string ClaudeJsonPath()
        {
            if (claudeJson != null && File.Exists(claudeJson)) return claudeJson;
            string dir = cfg.ClaudeDir.TrimEnd('\\', '/');
            string parent = Path.GetDirectoryName(dir);
            List<string> c = new List<string>();
            if (parent != null && Path.GetFileName(dir).Equals(".claude", StringComparison.OrdinalIgnoreCase)) c.Add(Path.Combine(parent, ".claude.json"));
            c.Add(Path.Combine(dir, ".claude.json"));
            if (parent != null) c.Add(Path.Combine(parent, ".claude.json"));
            foreach (string f in c)
            {
                try
                {
                    if (File.Exists(f) && Encoding.UTF8.GetString(ReadShared(f)).Contains("\"oauthAccount\"")) { claudeJson = f; return f; }
                }
                catch { }
            }
            return null;
        }

        string ReadClaudeAccount(Provider p, out long hint)
        {
            hint = 0;
            string path = ClaudeJsonPath();
            if (path == null) return null;
            if (Unchanged(p, path)) return p.ActiveAcct;
            byte[] b = ReadShared(path);
            Json j = new Json(b, b.Length - 1);
            int root = j.Ws(0);
            int oa = j.Keys(root, K_OAUTH)[0];
            if (oa < 0 || b[oa] != '{') return null;
            int[] k = j.Keys(oa, K_OAUTH_FIELDS);       // emailAddress, profileFetchedAt
            string email = j.Str(k[0]);
            if (string.IsNullOrEmpty(email)) return null;
            hint = j.Long(k[1]) / 1000;
            p.ActiveAcct = email;
            return email;
        }

        string ReadAntigravityAccount(Provider p)
        {
            string path = Path.Combine(cfg.AntigravityAppDir, "app_storage.json");
            if (!File.Exists(path)) return null;
            if (Unchanged(p, path)) return p.ActiveAcct;
            byte[] b = ReadShared(path);
            Json j = new Json(b, b.Length - 1);
            string email = j.Str(j.Keys(j.Ws(0), K_AGY_LOGIN)[0]);
            if (string.IsNullOrEmpty(email)) return null;
            p.ActiveAcct = email;
            return email;
        }

        // auth.json de Codex: solo se leen el id de cuenta y el correo del id_token (nunca se guardan tokens).
        void ReadCodexAuth(Provider p)
        {
            string path = Path.Combine(cfg.CodexDir, "auth.json");
            if (!File.Exists(path) || Unchanged(p, path)) return;
            byte[] b = ReadShared(path);
            Json j = new Json(b, b.Length - 1);
            int tok = j.Keys(j.Ws(0), K_TOKENS)[0];
            if (tok < 0 || b[tok] != '{') return;
            int[] k = j.Keys(tok, K_TOKEN_FIELDS);      // account_id, id_token
            string id = j.Str(k[0]), idt = j.Str(k[1]);
            if (string.IsNullOrEmpty(id)) return;
            p.ActiveAcct = id;
            if (string.IsNullOrEmpty(idt)) return;
            string[] parts = idt.Split('.');
            if (parts.Length < 2) return;
            string s = parts[1].Replace('-', '+').Replace('_', '/');
            while (s.Length % 4 != 0) s += "=";
            byte[] raw = Convert.FromBase64String(s);
            byte[] payload = new byte[raw.Length + 1];
            Buffer.BlockCopy(raw, 0, payload, 0, raw.Length);
            Json pj = new Json(payload, raw.Length);
            string email = pj.Str(pj.Keys(pj.Ws(0), K_EMAIL)[0]);
            if (!string.IsNullOrEmpty(email)) p.Emails[id] = email;
        }

        // Añade a la configuración las cuentas nuevas que aparecen en los datos.
        bool MergeAccounts()
        {
            bool dirty = false;
            lock (cfg.Sync)
            {
                foreach (Provider p in Providers)
                {
                    List<string> keys = new List<string>();
                    foreach (string k in p.Accts.Keys) if (k.Length > 0) keys.Add(k);
                    foreach (Switch s in p.Timeline) if (!keys.Contains(s.Acct)) keys.Add(s.Acct);
                    if (p.Kind == Kind.Codex && !string.IsNullOrEmpty(p.ActiveAcct) && !keys.Contains(p.ActiveAcct)) keys.Add(p.ActiveAcct);
                    foreach (string k in keys)
                    {
                        string email;
                        p.Emails.TryGetValue(k, out email);
                        if (p.Kind != Kind.Codex) email = k;
                        AccountCfg a = cfg.Find(p.Type, k);
                        if (a == null)
                        {
                            a = new AccountCfg { Type = p.Type, Id = k, Email = email ?? "" };
                            a.Name = DefaultName(p, k, email);
                            cfg.Accounts.Add(a);
                            dirty = true;
                        }
                        else if (p.Kind == Kind.Codex && a.Email.Length == 0 && !string.IsNullOrEmpty(email))
                        {
                            if (a.Name == DefaultName(p, k, null)) a.Name = email;
                            a.Email = email;
                            dirty = true;
                        }
                    }
                }
            }
            if (dirty) cfg.Save();
            return false;
        }

        static string DefaultName(Provider p, string key, string email)
        {
            if (!string.IsNullOrEmpty(email)) return email;
            if (p.Kind == Kind.Codex) return "ChatGPT " + (key.Length > 8 ? key.Substring(0, 8) : key);
            return key;
        }

        // ------------------------------------------------------------ JSONL (Claude Code, Codex)
        bool ScanJsonl(Provider p, int cutoffDay, DateTime cutoffUtc)
        {
            bool changed = false;
            List<FileInfo> todo = new List<FileInfo>();
            foreach (string root in p.Roots)
                if (Directory.Exists(root)) Walk(new DirectoryInfo(LongPath(root)), "*.jsonl", cutoffUtc, todo);
            changed |= DropMissing(p, todo);

            long totalBytes = 0, doneBytes = 0;
            foreach (FileInfo fi in todo)
            {
                FileState st;
                if (p.Files.TryGetValue(fi.FullName, out st)) totalBytes += Math.Max(0, fi.Length - st.Offset);
                else totalBytes += fi.Length;
            }
            foreach (FileInfo fi in todo)
            {
                long len = fi.Length;
                FileState st;
                if (!p.Files.TryGetValue(fi.FullName, out st)) { st = new FileState(); p.Files[fi.FullName] = st; changed = true; }
                if (len < st.Offset || st.Offset < 0) st.Reset();
                if (len == st.Offset) continue;
                long before = st.Offset;
                try { ReadFile(p, fi.FullName, st, cutoffDay); } catch (Exception) { }   // un archivo con problemas no detiene el resto
                doneBytes += Math.Max(0, st.Offset - before);
                if (st.Offset != before) changed = true;
                if (totalBytes > (64L << 20)) Progress = p.Name + " " + (int)(100.0 * doneBytes / totalBytes) + "%";
            }
            return changed;
        }

        static bool DropMissing(Provider p, List<FileInfo> todo)
        {
            HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileInfo fi in todo) present.Add(fi.FullName);
            List<string> gone = new List<string>();
            foreach (string k in p.Files.Keys) if (!present.Contains(k)) gone.Add(k);
            foreach (string k in gone) p.Files.Remove(k);
            return gone.Count > 0;
        }

        static void Walk(DirectoryInfo dir, string pattern, DateTime cutoffUtc, List<FileInfo> todo)
        {
            try
            {
                foreach (FileInfo fi in dir.EnumerateFiles(pattern))
                {
                    try { if (fi.LastWriteTimeUtc >= cutoffUtc) todo.Add(fi); } catch { }
                }
            }
            catch { }
            try { foreach (DirectoryInfo d in dir.EnumerateDirectories()) Walk(d, pattern, cutoffUtc, todo); }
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

        bool Prune(Provider p, int cutoffDay)
        {
            bool any = false;
            foreach (AcctData a in p.Accts.Values)
            {
                List<int> old = new List<int>();
                foreach (int d in a.Days.Keys) if (d < cutoffDay) old.Add(d);
                foreach (int d in old) a.Days.Remove(d);
                any |= old.Count > 0;
                int minCut = (int)(ToUnix(DateTime.UtcNow) / 60) - cfg.Days * 1440;
                List<int> oldM = new List<int>();
                foreach (int mk in a.Mins.Keys) if (mk < minCut) oldM.Add(mk);
                foreach (int mk in oldM) a.Mins.Remove(mk);
            }
            List<long> oldSeen = new List<long>();
            foreach (KeyValuePair<long, int> kv in p.Seen) if (kv.Value < cutoffDay) oldSeen.Add(kv.Key);
            foreach (long h in oldSeen) p.Seen.Remove(h);
            return any || oldSeen.Count > 0;
        }

        void ReadFile(Provider p, string path, FileState st, int cutoffDay)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                fs.Position = st.Offset;
                long pos = st.Offset, lineBytes = 0;
                bool skip = false;
                lineLen = 0;
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    int i = 0;
                    while (i < n)
                    {
                        int nl = i;
                        while (nl < n && buf[nl] != 10) nl++;
                        int take = nl - i;
                        lineBytes += take;
                        if (!skip)
                        {
                            if (lineLen + (long)take > MAX_LINE) { skip = true; lineLen = 0; }
                            else
                            {
                                Append(buf, i, take);
                                if (lineLen >= PREFIX && !Wanted(p)) { skip = true; lineLen = 0; }
                            }
                        }
                        if (nl == n) break;
                        if (!skip && lineLen > 0 && Wanted(p)) ProcessLine(p, st, cutoffDay);
                        pos += lineBytes + 1;
                        lineBytes = 0; lineLen = 0; skip = false;
                        i = nl + 1;
                    }
                }
                st.Offset = pos;
            }
        }

        void Append(byte[] src, int off, int count)
        {
            if (count <= 0) return;
            if (lineLen + count + 1 > line.Length)              // +1: byte centinela tras la línea
            {
                int size = line.Length;
                while (size < lineLen + count + 1) size *= 2;
                byte[] nb = new byte[size];
                Buffer.BlockCopy(line, 0, nb, 0, lineLen);
                line = nb;
            }
            Buffer.BlockCopy(src, off, line, lineLen, count);
            lineLen += count;
        }

        bool Wanted(Provider p)
        {
            int lim = Math.Min(lineLen, PREFIX);
            if (p.Kind == Kind.Codex)
                return IndexOf(line, lim, M_TOKEN_COUNT) >= 0 || IndexOf(line, lim, M_TURN_CONTEXT) >= 0 || IndexOf(line, lim, M_SESSION_META) >= 0;
            return IndexOf(line, lim, M_ROLE_ASSISTANT) >= 0;
        }

        void ProcessLine(Provider p, FileState st, int cutoffDay)
        {
            line[lineLen] = 0;   // centinela: un índice igual a lineLen nunca sale del búfer
            Json j = new Json(line, lineLen);
            int root = j.Ws(0);
            if (root >= lineLen || line[root] != '{') return;
            if (p.Kind == Kind.Codex) ProcessCodex(p, st, j, root, cutoffDay);
            else ProcessClaude(p, j, root, cutoffDay);
        }

        // Claude Code: varias líneas comparten message.id + requestId con el mismo uso; se cuenta una vez.
        void ProcessClaude(Provider p, Json j, int root, int cutoffDay)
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
            if (day < cutoffDay || day > maxDay) return;
            long h = (m[0] >= 0 && r[2] >= 0) ? j.Hash(m[0], r[2]) : j.Hash(r[3], u);
            if (p.Seen.ContainsKey(h)) return;
            p.Seen[h] = day;
            long unix = ToUnix(utc);
            AcctData a = p.Acct(p.AccountAt(unix));
            a.Add(day, model, inp, cr, cw, outp, unix);
            if (unix > a.LastEvent) a.LastEvent = unix;
        }

        // Codex: token_count trae el acumulado de la sesión; se suma la diferencia con el anterior.
        // Las sesiones bifurcadas repiten eventos del padre: se detectan por hash y no se cuentan.
        void ProcessCodex(Provider p, FileState st, Json j, int root, int cutoffDay)
        {
            int[] r = j.Keys(root, K_CODEX_ROOT);        // timestamp, type, payload
            int pl = r[2];
            if (pl < 0 || line[pl] != '{') return;
            if (j.IsStr(r[1], "session_meta"))
            {
                string acct = j.Str(j.Keys(pl, K_CODEX_META)[0]);
                if (!string.IsNullOrEmpty(acct) && st.Acct == null) st.Acct = acct;
                return;
            }
            int[] pk = j.Keys(pl, K_CODEX_PAYLOAD);      // type, info, rate_limits, model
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
            AcctData a = p.Acct(st.Acct ?? "");

            int rl = pk[2];
            if (rl >= 0 && line[rl] == '{')
            {
                int[] lk = j.Keys(rl, K_CODEX_LIMITS);   // limit_id, primary, secondary, plan_type
                string id = j.Str(lk[0]);
                if ((id == null || id == "codex") && unix >= a.LimTs)
                {
                    a.LimTs = unix;
                    a.Primary = ReadLimit(j, lk[1]);
                    a.Secondary = ReadLimit(j, lk[2]);
                    string plan = j.Str(lk[3]);
                    if (plan != null) a.Plan = plan;
                }
            }

            int info = pk[1];
            if (info < 0 || line[info] != '{') return;
            int tu = j.Keys(info, K_CODEX_INFO)[0];
            if (tu < 0 || line[tu] != '{') return;
            int[] t = j.Keys(tu, K_CODEX_USAGE);
            long cin = j.Long(t[0]), cca = j.Long(t[1]), ccw = j.Long(t[2]), cout = j.Long(t[3]);
            long dIn, dCa, dCw, dOut;
            if (cin + cout < st.LIn + st.LOut || cin < st.LIn || cout < st.LOut)
            { dIn = cin; dCa = cca; dCw = ccw; dOut = cout; }
            else
            { dIn = cin - st.LIn; dCa = cca - st.LCached; dCw = ccw - st.LCW; dOut = cout - st.LOut; }
            st.LIn = cin; st.LCached = cca; st.LCW = ccw; st.LOut = cout;
            if (dIn + dOut <= 0) return;
            int day = DayKey(utc.ToLocalTime());
            if (day < cutoffDay || day > maxDay) return;
            long h = j.Hash(r[0], tu);
            if (p.Seen.ContainsKey(h)) return;
            p.Seen[h] = day;
            if (dCa < 0) dCa = 0;
            if (dCw < 0) dCw = 0;
            long fresh = dIn - dCa - dCw;                // input_tokens incluye la caché
            if (fresh < 0) fresh = 0;
            a.Add(day, st.Model ?? "codex", fresh, dCa, dCw, dOut, unix);
            if (unix > a.LastEvent) a.LastEvent = unix;
        }

        static Limit ReadLimit(Json j, int at)
        {
            if (at < 0 || j.B[at] != '{') return null;
            int[] k = j.Keys(at, K_LIMIT);
            if (k[0] < 0) return null;
            return new Limit { Pct = j.Dbl(k[0]), WindowMin = (int)j.Long(k[1]), ResetsAt = j.Long(k[2]) };
        }

        // ------------------------------------------------------------ SQLite (Antigravity)
        // Cada paso con uso del modelo guarda en metadata (protobuf): 1.1 = fecha (s), 9 = uso
        // (1 modelo, 2 entrada, 3 salida, 5 caché leída, 7 id de respuesta).
        bool ScanSqlite(Provider p, int cutoffDay, DateTime cutoffUtc)
        {
            bool changed = false;
            List<FileInfo> todo = new List<FileInfo>();
            foreach (string root in p.Roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (FileInfo fi in new DirectoryInfo(root).EnumerateFiles("*.db"))
                    {
                        try
                        {
                            FileInfo wal = new FileInfo(fi.FullName + "-wal");
                            DateTime newest = fi.LastWriteTimeUtc;
                            if (wal.Exists && wal.LastWriteTimeUtc > newest) newest = wal.LastWriteTimeUtc;
                            if (newest >= cutoffUtc) todo.Add(fi);
                        }
                        catch { }
                    }
                }
                catch { }
            }
            changed |= DropMissing(p, todo);
            int done = 0;
            foreach (FileInfo fi in todo)
            {
                done++;
                FileState st;
                if (!p.Files.TryGetValue(fi.FullName, out st)) { st = new FileState { Offset = -1 }; p.Files[fi.FullName] = st; changed = true; }
                long sig;
                try
                {
                    FileInfo wal = new FileInfo(fi.FullName + "-wal");
                    sig = fi.LastWriteTimeUtc.Ticks ^ fi.Length * 7919;
                    if (wal.Exists) sig ^= wal.LastWriteTimeUtc.Ticks * 31 + wal.Length;
                }
                catch { continue; }
                if (sig == st.Sig) continue;
                try
                {
                    if (ReadAgDb(p, fi.FullName, st, cutoffDay)) { st.Sig = sig; changed = true; }
                }
                catch { }
                if (todo.Count > 20) Progress = p.Name + " " + (100 * done / todo.Count) + "%";
            }
            return changed;
        }

        bool ReadAgDb(Provider p, string path, FileState st, int cutoffDay)
        {
            using (SqliteDb db = SqliteDb.OpenReadOnly(path))
            {
                if (db == null) return false;
                long from = st.Offset < 0 ? -1 : st.Offset - 64;     // se repasan los últimos pasos por si se completaron después
                long max = st.Offset;
                bool ok = db.Query("SELECT idx, metadata FROM steps WHERE idx > ?1 ORDER BY idx", from, ref blob,
                    delegate (long idx, int len)
                    {
                        if (idx > max) max = idx;
                        Pb m = new Pb(blob, 0, len);
                        Pb u, t;
                        if (!m.Sub(9, out u) || !m.Sub(1, out t)) return;
                        long secs = t.Long(1);
                        if (secs <= 0) return;
                        long inp = u.Long(2), outp = u.Long(3), cr = u.Long(5);
                        if (inp + outp + cr == 0) return;
                        DateTime utc = Epoch.AddSeconds(secs);
                        int day = DayKey(utc.ToLocalTime());
                        if (day < cutoffDay || day > maxDay) return;
                        Pb rid;
                        long h = u.Sub(7, out rid) ? rid.Hash() : Json.HashStr(path + "#" + idx);
                        if (p.Seen.ContainsKey(h)) return;
                        p.Seen[h] = day;
                        AcctData a = p.Acct(p.AccountAt(secs));
                        a.Add(day, AgModel(p, db, u.Long(1)), inp, cr, 0, outp, secs);
                        if (secs > a.LastEvent) a.LastEvent = secs;
                    });
                if (!ok) return false;
                st.Offset = max;
                return true;
            }
        }

        // Nombre del modelo a partir de su número interno (se busca una vez en gen_metadata).
        string AgModel(Provider p, SqliteDb db, long code)
        {
            string name;
            if (p.Models.TryGetValue(code, out name)) return name.Length > 0 ? name : "antigravity";
            p.Models[code] = "";
            byte[] g = blob;
            byte[] tmp = new byte[1 << 16];
            db.Query("SELECT data FROM gen_metadata ORDER BY idx DESC LIMIT 1", -1, ref tmp, delegate (long unused, int len)
            {
                Pb top = new Pb(tmp, 0, len), one;
                if (!top.Sub(1, out one)) return;
                long c = one.Long(3);
                string n = one.Str(19);
                if (c > 0 && !string.IsNullOrEmpty(n)) p.Models[c] = n;
            }, true);
            blob = g;
            return p.Models.TryGetValue(code, out name) && name.Length > 0 ? name : "antigravity";
        }

        // ------------------------------------------------------------ utilidades
        static readonly byte[][] K_CLAUDE_ROOT = Keys("type", "message", "requestId", "timestamp");
        static readonly byte[][] K_CLAUDE_MSG = Keys("id", "model", "usage");
        static readonly byte[][] K_CLAUDE_USAGE = Keys("input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens", "output_tokens");
        static readonly byte[][] K_CODEX_ROOT = Keys("timestamp", "type", "payload");
        static readonly byte[][] K_CODEX_META = Keys("creator_account_id");
        static readonly byte[][] K_CODEX_PAYLOAD = Keys("type", "info", "rate_limits", "model");
        static readonly byte[][] K_CODEX_LIMITS = Keys("limit_id", "primary", "secondary", "plan_type");
        static readonly byte[][] K_CODEX_INFO = Keys("total_token_usage");
        static readonly byte[][] K_CODEX_USAGE = Keys("input_tokens", "cached_input_tokens", "cache_write_input_tokens", "output_tokens");
        static readonly byte[][] K_LIMIT = Keys("used_percent", "window_minutes", "resets_at");
        static readonly byte[][] K_OAUTH = Keys("oauthAccount");
        static readonly byte[][] K_OAUTH_FIELDS = Keys("emailAddress", "profileFetchedAt");
        static readonly byte[][] K_AGY_LOGIN = Keys("agy.onboarding.lastLoginUsername");
        static readonly byte[][] K_TOKENS = Keys("tokens");
        static readonly byte[][] K_TOKEN_FIELDS = Keys("account_id", "id_token");
        static readonly byte[][] K_EMAIL = Keys("email");

        static byte[][] Keys(params string[] k)
        {
            byte[][] r = new byte[k.Length][];
            for (int i = 0; i < k.Length; i++) r[i] = Ascii(k[i]);
            return r;
        }
        static byte[] Ascii(string s) { return Encoding.ASCII.GetBytes(s); }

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
            View v = new View { Updated = DateTime.Now };
            lock (cfg.Sync)
            {
                foreach (Provider p in Providers)
                {
                    if (!p.Available()) continue;
                    GroupView g = new GroupView { Kind = p.Kind, Name = p.Name };
                    List<AccountCfg> all = new List<AccountCfg>();
                    foreach (AccountCfg a in cfg.Accounts) if (a.Type == p.Type) all.Add(a);
                    AcctData unassigned;
                    p.Accts.TryGetValue("", out unassigned);
                    AccountCfg claimer = null;
                    foreach (AccountCfg a in all) if (a.History) { claimer = a; break; }
                    if (claimer == null && all.Count == 1) claimer = all[0];

                    foreach (AccountCfg a in all)
                    {
                        if (a.Hidden) continue;
                        List<AcctData> parts = new List<AcctData>();
                        AcctData d;
                        if (p.Accts.TryGetValue(a.Id, out d)) parts.Add(d);
                        if (a == claimer && unassigned != null) parts.Add(unassigned);
                        AcctView av = MakeView(p, parts, a.Id, a.Name.Length > 0 ? a.Name : a.Id);
                        av.DailyLimit = a.DailyLimit; av.Limit5h = a.Limit5h; av.LimitWeek = a.LimitWeek;
                        av.Active = !string.IsNullOrEmpty(p.ActiveAcct) && string.Equals(p.ActiveAcct, a.Id, StringComparison.OrdinalIgnoreCase);
                        av.Email = p.Kind == Kind.Codex ? a.Email : a.Id;
                        g.Rows.Add(av);
                    }
                    if (unassigned != null && claimer == null && HasData(unassigned))
                    {
                        AcctView av = MakeView(p, new List<AcctData> { unassigned }, "", all.Count == 0 ? p.Name : L.T("Sin asignar", "Unassigned"));
                        av.Unassigned = all.Count > 0;
                        g.Rows.Add(av);
                    }
                    foreach (AcctView r in g.Rows) g.Today += r.Today.Total;
                    v.Today += g.Today;
                    if (g.Rows.Count > 0) v.Groups.Add(g);
                }
            }
            Current = v;
        }

        static bool HasData(AcctData a)
        {
            foreach (Dictionary<string, Tot> m in a.Days.Values) foreach (Tot t in m.Values) if (t.Total > 0) return true;
            return false;
        }

        AcctView MakeView(Provider p, List<AcctData> parts, string key, string name)
        {
            AcctView v = new AcctView { Kind = p.Kind, Key = (int)p.Kind + "|" + key, Name = name };
            DateTime today = DateTime.Now.Date;
            Dictionary<string, long> models = new Dictionary<string, long>();
            foreach (AcctData a in parts)
            {
                if (a.LimTs > 0 && (v.Primary == null || a.LimTs > 0)) { v.Primary = a.Primary; v.Secondary = a.Secondary; v.Plan = a.Plan; }
                if (a.LastEvent > v.LastEvent) v.LastEvent = a.LastEvent;
            }
            long[] perDay = new long[cfg.Days];
            for (int d = 0; d < cfg.Days; d++)
            {
                int key2 = DayKey(today.AddDays(-d));
                foreach (AcctData a in parts)
                {
                    Dictionary<string, Tot> m;
                    if (!a.Days.TryGetValue(key2, out m)) continue;
                    foreach (KeyValuePair<string, Tot> kv in m)
                    {
                        perDay[d] += kv.Value.Total;
                        if (d == 0)
                        {
                            v.Today.Add(kv.Value);
                            long cur; models.TryGetValue(kv.Key, out cur); models[kv.Key] = cur + kv.Value.Total;
                        }
                    }
                }
                if (d < 7) v.D7 += perDay[d];
                v.D30 += perDay[d];
                if (perDay[d] > v.Max30) v.Max30 = perDay[d];
                if (d < 14) v.Spark[13 - d] = perDay[d];
            }
            for (int d = 0; d + 7 <= cfg.Days; d++)
            {
                long w = 0;
                for (int x = d; x < d + 7; x++) w += perDay[x];
                if (w > v.RecWeek) v.RecWeek = w;
            }
            Blocks(parts, v);
            long best = -1;
            foreach (KeyValuePair<string, long> kv in models) if (kv.Value > best) { best = kv.Value; v.TopModel = kv.Key; }
            return v;
        }

        // Ventanas de 5 h como las del plan: empiezan con el primer mensaje tras terminar la anterior.
        static void Blocks(List<AcctData> parts, AcctView v)
        {
            List<int> keys = new List<int>();
            Dictionary<int, long> sum = new Dictionary<int, long>();
            foreach (AcctData a in parts)
                foreach (KeyValuePair<int, long> kv in a.Mins)
                {
                    long cur;
                    if (!sum.TryGetValue(kv.Key, out cur)) keys.Add(kv.Key);
                    sum[kv.Key] = cur + kv.Value;
                }
            keys.Sort();
            long start = -1, end = -1, tot = 0;
            foreach (int mk in keys)
            {
                long t = (long)mk * 60;
                if (start < 0 || t >= end)
                {
                    if (tot > v.Rec5h) v.Rec5h = tot;
                    start = t; end = t + 5 * 3600; tot = 0;
                }
                tot += sum[mk];
            }
            if (tot > v.Rec5h) v.Rec5h = tot;
            if (end > ToUnix(DateTime.UtcNow)) { v.Block = tot; v.BlockEnd = end; }
        }

        public string Dump()
        {
            StringBuilder sb = new StringBuilder();
            foreach (Provider p in Providers)
            {
                sb.AppendLine("# " + p.Name + " files=" + p.Files.Count + " events=" + p.Seen.Count + " switches=" + p.Timeline.Count);
                List<string> accts = new List<string>(p.Accts.Keys); accts.Sort(StringComparer.Ordinal);
                foreach (string acct in accts)
                {
                    AcctData a = p.Accts[acct];
                    List<int> days = new List<int>(a.Days.Keys); days.Sort();
                    foreach (int d in days)
                    {
                        List<string> models = new List<string>(a.Days[d].Keys); models.Sort(StringComparer.Ordinal);
                        foreach (string mdl in models)
                        {
                            Tot t = a.Days[d][mdl];
                            sb.AppendLine(p.Type + "\t" + (acct.Length > 0 ? acct : "-") + "\t" + d + "\t" + mdl + "\t" + t.In + "\t" + t.CR + "\t" + t.CW + "\t" + t.Out + "\t" + t.Total);
                        }
                    }
                    AcctView bv = new AcctView();
                    Blocks(new List<AcctData> { a }, bv);
                    sb.AppendLine("block5h\t" + (acct.Length > 0 ? acct : "-") + "\t" + bv.Block + "\t" + bv.BlockEnd + "\t" + bv.Rec5h);
                    if (a.Primary != null) sb.AppendLine("limit5h\t" + acct + "\t" + a.Primary.Pct.ToString(CultureInfo.InvariantCulture) + "\t" + a.Primary.ResetsAt);
                    if (a.Secondary != null) sb.AppendLine("limitWeek\t" + acct + "\t" + a.Secondary.Pct.ToString(CultureInfo.InvariantCulture) + "\t" + a.Secondary.ResetsAt);
                }
            }
            return sb.ToString();
        }

        // Datos inventados para capturas (--snapshot x.png --demo).
        public void LoadDemo()
        {
            long now = ToUnix(DateTime.UtcNow);
            View v = new View { Updated = DateTime.Now };
            GroupView c = new GroupView { Kind = Kind.Claude, Name = "Claude Code" };
            c.Rows.Add(Demo(Kind.Claude, "Personal", "claude-sonnet-4-5", 101400000, 912400000, 214000000, now - 30, null, null, 1));
            c.Rows.Add(Demo(Kind.Claude, L.T("Trabajo", "Work"), "claude-opus-4-1", 38200000, 455000000, 120000000, now - 7200, null, null, 2));
            GroupView x = new GroupView { Kind = Kind.Codex, Name = "ChatGPT · Codex" };
            x.Rows.Add(Demo(Kind.Codex, "ChatGPT Plus", "gpt-5-codex", 15400000, 241000000, 61000000, now - 1500,
                new Limit { Pct = 42, ResetsAt = now + 7980 }, new Limit { Pct = 18, ResetsAt = now + 357000 }, 3));
            x.Rows.Add(Demo(Kind.Codex, "ChatGPT Pro", "gpt-5", 4100000, 96000000, 30000000, now - 86000,
                new Limit { Pct = 0, ResetsAt = now - 10 }, new Limit { Pct = 63, ResetsAt = now + 192000 }, 4));
            GroupView a = new GroupView { Kind = Kind.Antigravity, Name = "Antigravity" };
            a.Rows.Add(Demo(Kind.Antigravity, "Personal", "gemini-3-pro", 22800000, 188000000, 52000000, now - 600, null, null, 5));
            a.Rows.Add(Demo(Kind.Antigravity, "Estudio", "gemini-3-flash", 0, 34000000, 18000000, now - 300000, null, null, 6));
            foreach (GroupView g in new[] { c, x, a })
            {
                foreach (AcctView r in g.Rows) g.Today += r.Today.Total;
                v.Today += g.Today;
                v.Groups.Add(g);
            }
            Current = v;
        }

        static AcctView Demo(Kind k, string name, string model, long today, long d7, long max, long last, Limit p1, Limit p2, int seed)
        {
            AcctView v = new AcctView { Kind = k, Key = (int)k + "|" + name, Name = name, TopModel = model, D7 = d7, D30 = d7 * 4 + max, Max30 = max, LastEvent = last, Primary = p1, Secondary = p2, Plan = k == Kind.Codex ? (name.EndsWith("Pro") ? "pro" : "plus") : null };
            v.Today = new Tot { In = today / 60, CR = today * 9 / 10, CW = today / 40, Out = today - today / 60 - today * 9 / 10 - today / 40 };
            Random rnd = new Random(seed);
            for (int i = 0; i < 13; i++) v.Spark[i] = rnd.Next(4) == 0 ? 0 : (long)(max * (0.15 + 0.85 * rnd.NextDouble()));
            v.Spark[13] = today;
            v.Rec5h = max * 2 / 3; v.Block = today / 2; v.BlockEnd = ToUnix(DateTime.UtcNow) + 3600 + seed * 1700; v.RecWeek = d7 * 4 / 3;
            return v;
        }

        // ------------------------------------------------------------ caché en disco
        const int CACHE_VERSION = 3;

        string Signature()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(cfg.Days);
            foreach (Provider p in Providers) { sb.Append('|').Append(p.Type); foreach (string r in p.Roots) sb.Append(';').Append(r.ToLowerInvariant()); }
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
                    foreach (Provider p in Providers)
                    {
                        w.Write(p.Files.Count);
                        foreach (KeyValuePair<string, FileState> kv in p.Files)
                        {
                            FileState f = kv.Value;
                            w.Write(kv.Key); w.Write(f.Offset); w.Write(f.LIn); w.Write(f.LCached); w.Write(f.LCW); w.Write(f.LOut);
                            w.Write(f.Model ?? ""); w.Write(f.Acct ?? ""); w.Write(f.Sig);
                        }
                        w.Write(p.Accts.Count);
                        foreach (KeyValuePair<string, AcctData> ka in p.Accts)
                        {
                            AcctData a = ka.Value;
                            w.Write(ka.Key);
                            w.Write(a.Days.Count);
                            foreach (KeyValuePair<int, Dictionary<string, Tot>> d in a.Days)
                            {
                                w.Write(d.Key); w.Write(d.Value.Count);
                                foreach (KeyValuePair<string, Tot> m in d.Value)
                                { w.Write(m.Key); w.Write(m.Value.In); w.Write(m.Value.CR); w.Write(m.Value.CW); w.Write(m.Value.Out); }
                            }
                            w.Write(a.LastEvent); w.Write(a.LimTs); w.Write(a.Plan ?? "");
                            w.Write(a.Mins.Count);
                            foreach (KeyValuePair<int, long> kv in a.Mins) { w.Write(kv.Key); w.Write(kv.Value); }
                            WriteLimit(w, a.Primary); WriteLimit(w, a.Secondary);
                        }
                        w.Write(p.Seen.Count);
                        foreach (KeyValuePair<long, int> kv in p.Seen) { w.Write(kv.Key); w.Write(kv.Value); }
                        w.Write(p.Timeline.Count);
                        foreach (Switch s in p.Timeline) { w.Write(s.From); w.Write(s.Acct); }
                        w.Write(p.LastObs);
                        w.Write(p.Emails.Count);
                        foreach (KeyValuePair<string, string> kv in p.Emails) { w.Write(kv.Key); w.Write(kv.Value); }
                        w.Write(p.Models.Count);
                        foreach (KeyValuePair<long, string> kv in p.Models) { w.Write(kv.Key); w.Write(kv.Value); }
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
        static string NullIfEmpty(string s) { return s.Length > 0 ? s : null; }

        void LoadCache()
        {
            if (!File.Exists(cachePath)) return;
            try
            {
                using (BinaryReader r = new BinaryReader(File.OpenRead(cachePath), Encoding.UTF8))
                {
                    if (r.ReadInt32() != CACHE_VERSION || r.ReadString() != Signature()) return;
                    foreach (Provider p in Providers)
                    {
                        int n = r.ReadInt32();
                        for (int i = 0; i < n; i++)
                        {
                            string k = r.ReadString();
                            FileState f = new FileState { Offset = r.ReadInt64(), LIn = r.ReadInt64(), LCached = r.ReadInt64(), LCW = r.ReadInt64(), LOut = r.ReadInt64() };
                            f.Model = NullIfEmpty(r.ReadString()); f.Acct = NullIfEmpty(r.ReadString()); f.Sig = r.ReadInt64();
                            p.Files[k] = f;
                        }
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++)
                        {
                            AcctData a = p.Acct(r.ReadString());
                            int nd = r.ReadInt32();
                            for (int x = 0; x < nd; x++)
                            {
                                int day = r.ReadInt32(); int c = r.ReadInt32();
                                Dictionary<string, Tot> m = new Dictionary<string, Tot>();
                                for (int y = 0; y < c; y++)
                                    m[r.ReadString()] = new Tot { In = r.ReadInt64(), CR = r.ReadInt64(), CW = r.ReadInt64(), Out = r.ReadInt64() };
                                a.Days[day] = m;
                            }
                            a.LastEvent = r.ReadInt64(); a.LimTs = r.ReadInt64(); a.Plan = NullIfEmpty(r.ReadString());
                            int nm = r.ReadInt32();
                            for (int x = 0; x < nm; x++) { int mk = r.ReadInt32(); a.Mins[mk] = r.ReadInt64(); }
                            a.Primary = ReadLimit(r); a.Secondary = ReadLimit(r);
                        }
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++) { long h = r.ReadInt64(); p.Seen[h] = r.ReadInt32(); }
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++) p.Timeline.Add(new Switch { From = r.ReadInt64(), Acct = r.ReadString() });
                        p.LastObs = r.ReadInt64();
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++) { string k = r.ReadString(); p.Emails[k] = r.ReadString(); }
                        n = r.ReadInt32();
                        for (int i = 0; i < n; i++) { long k = r.ReadInt64(); p.Models[k] = r.ReadString(); }
                    }
                }
            }
            catch
            {
                foreach (Provider p in Providers)
                { p.Files.Clear(); p.Accts.Clear(); p.Seen.Clear(); p.Timeline.Clear(); p.LastObs = 0; p.Emails.Clear(); p.Models.Clear(); }
            }
        }
    }

    // ---------------------------------------------------------------- lector protobuf mínimo
    struct Pb
    {
        public readonly byte[] B; readonly int start, end;
        public Pb(byte[] b, int s, int e) { B = b; start = s; end = e; }

        static bool Varint(byte[] b, ref int i, int end, out ulong v)
        {
            v = 0; int shift = 0;
            while (i < end && shift < 64)
            {
                byte x = b[i++];
                v |= (ulong)(x & 0x7f) << shift;
                if (x < 0x80) return true;
                shift += 7;
            }
            return false;
        }

        bool Field(int fn, out ulong val, out Pb sub)
        {
            val = 0; sub = default(Pb);
            int i = start;
            while (i < end)
            {
                ulong key;
                if (!Varint(B, ref i, end, out key)) return false;
                int f = (int)(key >> 3), wt = (int)(key & 7);
                if (f == 0) return false;
                switch (wt)
                {
                    case 0:
                        ulong v;
                        if (!Varint(B, ref i, end, out v)) return false;
                        if (f == fn) { val = v; return true; }
                        break;
                    case 1: i += 8; break;
                    case 5: i += 4; break;
                    case 2:
                        ulong l;
                        if (!Varint(B, ref i, end, out l) || l > (ulong)(end - i)) return false;
                        if (f == fn) { sub = new Pb(B, i, i + (int)l); return true; }
                        i += (int)l;
                        break;
                    default: return false;
                }
            }
            return false;
        }

        public long Long(int fn) { ulong v; Pb s; return Field(fn, out v, out s) && s.B == null ? (long)v : 0; }
        public bool Sub(int fn, out Pb s) { ulong v; return Field(fn, out v, out s) && s.B != null; }
        public string Str(int fn)
        {
            Pb s;
            if (!Sub(fn, out s)) return null;
            return Encoding.UTF8.GetString(B, s.start, s.end - s.start);
        }
        public long Hash()
        {
            ulong h = 14695981039346656037UL;
            for (int i = start; i < end; i++) { h ^= B[i]; h *= 1099511628211UL; }
            return (long)h;
        }
    }

    // ---------------------------------------------------------------- lector JSON mínimo
    // Recorre bytes sin crear objetos: salta valores y extrae solo los campos pedidos.
    struct Json
    {
        public readonly byte[] B; readonly int n;
        public Json(byte[] b, int len) { B = b; n = len; }

        public int Ws(int i)
        {
            while (i < n) { byte c = B[i]; if (c != ' ' && c != '\t' && c != '\r' && c != '\n' && c != 0xEF && c != 0xBB && c != 0xBF) break; i++; }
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

        public int[] Keys(int obj, byte[][] keys)
        {
            int[] res = new int[keys.Length];
            for (int k = 0; k < res.Length; k++) res[k] = -1;
            if (obj < 0 || obj >= n || B[obj] != '{') return res;
            int i = obj + 1, found = 0;
            while (i < n)
            {
                i = Ws(i);
                if (i >= n || B[i] == '}' || B[i] != '"') break;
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
            if (at < 0 || at >= n || B[at] != '"') return null;
            int e = SkipStr(at);
            return Encoding.UTF8.GetString(B, at + 1, Math.Max(0, e - at - 2));
        }

        public long Long(int at)
        {
            if (at < 0) return 0;
            long v = 0; int i = at;
            while (i < n && B[i] >= '0' && B[i] <= '9')
            {
                if (i - at >= 15) return 0;      // más de 15 dígitos: valor inválido (evita desbordamiento)
                v = v * 10 + (B[i] - '0'); i++;
            }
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
        public static long HashStr(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in s) { h ^= c; h *= 1099511628211UL; }
            return (long)h;
        }
    }

    // ---------------------------------------------------------------- inicio de sesión
    // El botón «Iniciar sesión» abre el inicio de sesión OFICIAL de cada herramienta, que se completa en el
    // navegador. Medidas de seguridad:
    //   - Se ejecuta el .exe directamente (sin cmd ni PowerShell): ningún texto se interpreta como comando.
    //   - Argumentos fijos; el único dato variable (el correo) se valida con un patrón estricto.
    //   - Solo se aceptan rutas absolutas a archivos .exe (rutas conocidas, PATH absoluto o la del .ini).
    //   - Tokenmeter no lee la salida del programa ni ve, guarda o transmite contraseñas o tokens.
    static class Login
    {
        static readonly System.Text.RegularExpressions.Regex SafeEmail = new System.Text.RegularExpressions.Regex(
            @"\A[A-Za-z0-9][A-Za-z0-9._%+\-]{0,63}@[A-Za-z0-9][A-Za-z0-9.\-]{0,189}\.[A-Za-z]{2,24}\z");   // \z: sin saltos de línea finales

        public static bool IsSafeEmail(string e) { return !string.IsNullOrEmpty(e) && e.Length <= 254 && SafeEmail.IsMatch(e); }

        // Devuelve la ruta completa si f es exactamente el programa esperado en un disco local; si no, null.
        static string Check(string f, string exeName)
        {
            if (string.IsNullOrEmpty(f)) return null;
            try
            {
                f = f.Trim();
                // Solo "X:\..." en un disco local: nada de rutas de red (\\servidor), relativas o "C:archivo".
                if (f.Length < 4 || !char.IsLetter(f[0]) || f[1] != ':' || (f[2] != '\\' && f[2] != '/')) return null;
                if (f.IndexOf(':', 2) >= 0) return null;                    // sin flujos alternativos (a.txt:x.exe)
                string full = Path.GetFullPath(f);
                if (!string.Equals(Path.GetFileName(full), exeName, StringComparison.OrdinalIgnoreCase)) return null;
                if (new DriveInfo(full.Substring(0, 1)).DriveType != DriveType.Fixed) return null;
                return File.Exists(full) ? full : null;
            }
            catch { return null; }
        }

        public static string FindExe(string configured, string exeName, params string[] known)
        {
            if (!string.IsNullOrEmpty(configured)) return Check(configured, exeName);   // la ruta del .ini manda
            foreach (string k in known) { string f = Check(k, exeName); if (f != null) return f; }
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string raw in path.Split(';'))
            {
                string dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try { string f = Check(Path.Combine(dir, exeName), exeName); if (f != null) return f; } catch { }
            }
            return null;
        }

        public static string Exe(Kind k, Config c)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (k == Kind.Claude) return FindExe(c.ClaudeExe, "claude.exe", Path.Combine(home, ".local", "bin", "claude.exe"));
            if (k == Kind.Codex) return FindExe(c.CodexExe, "codex.exe", Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"));
            return FindExe(c.AntigravityExe, "Antigravity.exe", Path.Combine(local, "Programs", "antigravity", "Antigravity.exe"));
        }

        public static Process Start(Kind k, string email, Config c, out string error)
        {
            error = null;
            string exe = Exe(k, c);
            if (exe == null)
            {
                string tool = k == Kind.Claude ? "claude.exe" : k == Kind.Codex ? "codex.exe" : "Antigravity.exe";
                error = L.T("No encontré " + tool + ". Indica su ruta en tokenmeter.ini (Configurar cuentas…).",
                            "Couldn't find " + tool + ". Set its path in tokenmeter.ini (Configure accounts…).");
                return null;
            }
            string args = "";
            if (k == Kind.Claude) { args = "auth login"; if (IsSafeEmail(email)) args += " --email=" + email; }
            else if (k == Kind.Codex) args = "login";
            ProcessStartInfo psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,      // sin shell
                CreateNoWindow = false,       // la herramienta muestra su propia ventana
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            return Process.Start(psi);
        }
    }

    // ---------------------------------------------------------------- widget
    class Widget : Form
    {
        static readonly Color BG = Color.FromArgb(17, 19, 24);
        static readonly Color CARD = Color.FromArgb(27, 30, 37);
        static readonly Color CARD_HOVER = Color.FromArgb(32, 36, 44);
        static readonly Color EDGE = Color.FromArgb(40, 44, 54);
        static readonly Color TRACK = Color.FromArgb(44, 48, 59);
        static readonly Color TEXT = Color.FromArgb(232, 234, 240);
        static readonly Color MUTED = Color.FromArgb(138, 144, 160);
        static readonly Color FAINT = Color.FromArgb(95, 100, 115);
        static readonly Color WARN = Color.FromArgb(240, 180, 60);
        static readonly Color DANGER = Color.FromArgb(235, 87, 87);

        static Color Accent(Kind k)
        {
            if (k == Kind.Codex) return Color.FromArgb(76, 194, 160);
            if (k == Kind.Antigravity) return Color.FromArgb(110, 140, 255);
            return Color.FromArgb(217, 119, 87);
        }

        const int W = 340, HEADER = 36, GROUP_H = 20, ROW_H = 56, CARD_H = 176, GAP = 6, PAD = 10;

        readonly Config cfg; readonly Engine eng; readonly bool snapshot;
        readonly Font fTitle = new Font("Segoe UI Semibold", 10f);
        readonly Font fName = new Font("Segoe UI Semibold", 9.5f);
        readonly Font fHeader = new Font("Segoe UI Semibold", 8.5f);
        readonly Font fSmall = new Font("Segoe UI", 7.5f);
        readonly Font fSmallB = new Font("Segoe UI Semibold", 7.5f);
        readonly Font fTiny = new Font("Segoe UI", 6.75f);
        readonly Font fVal = new Font("Segoe UI", 9f);
        readonly Font fRowVal = new Font("Segoe UI Semibold", 13f);
        readonly Font fRowValExact = new Font("Segoe UI Semibold", 10f);
        readonly Font fBig = new Font("Segoe UI Semibold", 17f);
        readonly Font fBigExact = new Font("Segoe UI Semibold", 12.5f);
        readonly Font fPct = new Font("Segoe UI Semibold", 11f);
        readonly Font fRingPct = new Font("Segoe UI Semibold", 7.5f);
        readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");
        readonly StringFormat ellipsis = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };

        System.Windows.Forms.Timer ui;
        System.Threading.Timer scanTimer;
        int scanning, firstDone, rescan;
        DateTime lastPaint;
        Point downAt, formAt; bool down, moved;
        string expanded, hover;
        string note; DateTime noteUntil;        // aviso temporal en la cabecera
        DateTime fastUntil = DateTime.MinValue; // tras pulsar «Iniciar sesión» se vigila más a menudo
        class Hit { public Rectangle R; public Kind Kind; public string Email; }
        readonly List<Hit> hits = new List<Hit>();
        ToolStripMenuItem miExact, miTop, miStart;

        class Item { public bool Header; public Rectangle R; public GroupView G; public AcctView A; }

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

        List<Item> BuildLayout(View v, out int height)
        {
            List<Item> items = new List<Item>();
            int y = HEADER;
            if (v != null)
                foreach (GroupView g in v.Groups)
                {
                    items.Add(new Item { Header = true, G = g, R = new Rectangle(PAD, y, W - 2 * PAD, GROUP_H) });
                    y += GROUP_H;
                    foreach (AcctView a in g.Rows)
                    {
                        int h = a.Key == expanded ? CARD_H : ROW_H;
                        items.Add(new Item { G = g, A = a, R = new Rectangle(PAD, y, W - 2 * PAD, h) });
                        y += h + GAP;
                    }
                    y += 4;
                }
            if (items.Count == 0) y += 40;
            height = y + PAD - GAP;
            return items;
        }

        int ComputeHeight() { int h; BuildLayout(eng.Current, out h); return h; }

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
            m.Items.Add(L.T("Configurar cuentas…", "Configure accounts…"), null, delegate { OpenSettings(); });
            m.Items.Add(L.T("Salir", "Exit"), null, delegate { Close(); });
            ContextMenuStrip = m;
        }

        // Abre el .ini en el Bloc de notas y aplica los cambios al cerrarlo.
        void OpenSettings()
        {
            try
            {
                cfg.Save();
                string np = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                if (!File.Exists(np)) np = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
                Process pr = Process.Start(new ProcessStartInfo(np, "\"" + cfg.FilePath + "\"") { UseShellExecute = false });
                if (pr == null) return;
                pr.EnableRaisingEvents = true;
                pr.Exited += delegate
                {
                    try { BeginInvoke(new Action(ReloadAccounts)); } catch { }
                };
            }
            catch { }
        }

        void ReloadAccounts()
        {
            Config fresh = Config.Load();
            lock (cfg.Sync) { cfg.Accounts = fresh.Accounts; cfg.Exact = fresh.Exact; cfg.Opacity = fresh.Opacity; }
            Opacity = cfg.Opacity;
            ThreadPool.QueueUserWorkItem(ScanTick);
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
            // Si ya hay una lectura en curso, se pide otra al terminar (no se pierde la posterior al inicio de sesión).
            if (Interlocked.Exchange(ref scanning, 1) == 1) { Interlocked.Exchange(ref rescan, 1); return; }
            try
            {
                do { Interlocked.Exchange(ref rescan, 0); eng.Scan(); }
                while (Interlocked.CompareExchange(ref rescan, 0, 0) == 1);
            }
            catch { }
            finally { Interlocked.Exchange(ref scanning, 0); }
            try { BeginInvoke(new Action(AfterScan)); } catch { }
        }

        void AfterScan()
        {
            if (fastUntil != DateTime.MinValue && DateTime.Now > fastUntil)
            {
                fastUntil = DateTime.MinValue;
                SetTimer(cfg.RefreshSeconds * 1000, cfg.RefreshSeconds * 1000);
            }
            Relayout();
            if (Interlocked.Exchange(ref firstDone, 1) == 0)
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true);
            }
        }

        void Relayout()
        {
            int h = ComputeHeight();
            if (ClientSize.Height != h) ClientSize = new Size(W, h);
            Invalidate();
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
            if (!down)
            {
                string over = null; int h;
                foreach (Item it in BuildLayout(eng.Current, out h))
                    if (!it.Header && it.R.Contains(e.Location)) { over = it.A.Key; break; }
                bool onButton = false;
                foreach (Hit ht in hits) if (ht.R.Contains(e.Location)) onButton = true;
                Cursor = onButton ? Cursors.Hand : Cursors.Default;
                if (over != hover) { hover = over; Invalidate(); }
                return;
            }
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
            if (moved) { cfg.X = Left; cfg.Y = Top; cfg.Save(); return; }
            if (e.Button != MouseButtons.Left) return;
            foreach (Hit ht in hits)
                if (ht.R.Contains(e.Location)) { StartLogin(ht); return; }
            int h;
            foreach (Item it in BuildLayout(eng.Current, out h))
                if (!it.Header && it.R.Contains(e.Location))
                {
                    expanded = expanded == it.A.Key ? null : it.A.Key;
                    Relayout();
                    return;
                }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != null) { hover = null; Invalidate(); }
        }

        void StartLogin(Hit h)
        {
            // Un solo inicio de sesión a la vez; Antigravity, como mucho un intento cada 5 s.
            if (loginBusy) { ShowNote(L.T("Ya hay un inicio de sesión abierto", "A sign-in is already open"), 8); return; }
            if (h.Kind == Kind.Antigravity && (DateTime.Now - lastAgLaunch).TotalSeconds < 5) return;

            string err = null; Process pr = null;
            try { pr = Login.Start(h.Kind, h.Email, cfg, out err); }
            catch (Exception ex) { err = ex.Message; }
            if (pr == null)
            {
                MessageBox.Show(this, err ?? L.T("No se pudo abrir el inicio de sesión.", "Couldn't open the sign-in."), "Tokenmeter", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            fastUntil = DateTime.Now.AddMinutes(3);
            SetTimer(1500, 3000);
            if (h.Kind == Kind.Antigravity)
            {
                lastAgLaunch = DateTime.Now;
                pr.Dispose();
                ShowNote(L.T("Cambia de cuenta en Antigravity", "Switch account in Antigravity"), 120);
                return;
            }
            loginBusy = true;
            ShowNote(L.T("Completa el inicio en el navegador", "Finish signing in in your browser"), 180);
            pr.EnableRaisingEvents = true;
            pr.Exited += delegate
            {
                int code = -1;
                try { code = pr.ExitCode; } catch { }
                try { pr.Dispose(); } catch { }
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke(new Action(delegate
                    {
                        loginBusy = false;
                        ShowNote(code == 0 ? L.T("Sesión iniciada", "Signed in") : L.T("El inicio de sesión no terminó", "Sign-in didn't finish"), 20);
                        ThreadPool.QueueUserWorkItem(ScanTick);
                    }));
                }
                catch { }
            };
        }

        bool loginBusy;
        DateTime lastAgLaunch = DateTime.MinValue;

        // Cambia la frecuencia de lectura sin fallar si el temporizador ya se liberó al cerrar.
        void SetTimer(int due, int period)
        {
            System.Threading.Timer t = scanTimer;
            if (t == null) return;
            try { t.Change(due, period); } catch (ObjectDisposedException) { }
        }

        void ShowNote(string text, int seconds)
        {
            note = text; noteUntil = DateTime.Now.AddSeconds(seconds);
            Invalidate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            System.Threading.Timer t = scanTimer;
            scanTimer = null;
            if (t != null) t.Dispose();
            base.OnFormClosed(e);
        }

        public void SaveSnapshot(string path)
        {
            View v = eng.Current;
            if (v != null && v.Groups.Count > 0 && v.Groups[0].Rows.Count > 0) expanded = v.Groups[0].Rows[0].Key;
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
            Txt(g, "TOKENMETER", fHeader, MUTED, PAD + 4, 11);
            string status;
            string prog = eng.Progress;
            if (prog != null) status = L.T("Leyendo ", "Reading ") + prog;
            else if (v == null) status = "";
            else status = L.T("hoy ", "today ") + NumShort(v.Today) + "  ·  " + v.Updated.ToString("HH:mm");
            if (note != null && DateTime.Now < noteUntil) status = note;
            hits.Clear();
            TextRight(g, status, fSmall, MUTED, W - PAD - 6, 13);

            int total;
            List<Item> items = BuildLayout(v, out total);
            if (items.Count == 0)
                Txt(g, L.T("No se encontraron registros de Claude Code, Codex ni Antigravity.", "No Claude Code, Codex or Antigravity logs found."), fSmall, MUTED, PAD + 4, HEADER + 10);
            foreach (Item it in items)
            {
                if (it.Header) DrawGroup(g, it.G, it.R);
                else if (it.A.Key == expanded) DrawCard(g, it.A, it.R);
                else DrawRow(g, it.A, it.R);
            }
        }

        void DrawGroup(Graphics g, GroupView gv, Rectangle r)
        {
            Color accent = Accent(gv.Kind);
            Txt(g, gv.Name.ToUpperInvariant(), fSmallB, accent, r.X + 4, r.Y + 3);
            if (snapshot) { if (gv.Rows.Count > 1) TextRight(g, L.T("hoy ", "today ") + NumShort(gv.Today), fSmall, FAINT, r.Right - 4, r.Y + 3); return; }
            string add = L.T("+ cuenta", "+ account");
            SizeF sz = g.MeasureString(add, fSmallB);
            Rectangle btn = new Rectangle((int)(r.Right - sz.Width - 2), r.Y + 1, (int)sz.Width + 2, 16);
            Txt(g, add, fSmallB, Color.FromArgb(200, accent), btn.X + 2, r.Y + 3);
            hits.Add(new Hit { R = btn, Kind = gv.Kind, Email = null });
            if (gv.Rows.Count > 1) TextRight(g, L.T("hoy ", "today ") + NumShort(gv.Today), fSmall, FAINT, btn.X - 8, r.Y + 3);
        }

        void DrawRow(Graphics g, AcctView a, Rectangle r)
        {
            Color accent = Accent(a.Kind);
            using (GraphicsPath gp = Round(r, 9))
            using (SolidBrush b = new SolidBrush(CARD)) g.FillPath(b, gp);
            using (SolidBrush b = new SolidBrush(a.Unassigned ? Color.FromArgb(90, accent) : accent))
            using (GraphicsPath gp = Round(new RectangleF(r.X + 5, r.Y + 12, 3, r.Height - 24), 1.5f))
                g.FillPath(b, gp);

            int nameW = 132;
            using (SolidBrush b = new SolidBrush(a.Unassigned ? MUTED : TEXT))
                g.DrawString(a.Name, fName, b, new RectangleF(r.X + 14, r.Y + 8, nameW, 20), ellipsis);
            string sub = a.Unassigned ? L.T("historial anterior", "earlier history") : ShortModel(a.TopModel);
            string seen = LastSeenShort(a.LastEvent);
            if (seen.Length > 0) sub = sub.Length > 0 ? sub + " · " + seen : seen;
            if (a.Active) sub = L.T("● activa", "● active") + (sub.Length > 0 ? " · " + sub : "");
            if (!snapshot && !a.Active && !a.Unassigned && hover == a.Key)
                LoginButton(g, a, new Rectangle(r.X + 13, r.Y + 29, 96, 18));
            else
                using (SolidBrush b = new SolidBrush(a.Active ? accent : MUTED))
                    g.DrawString(sub, fSmall, b, new RectangleF(r.X + 15, r.Y + 31, nameW, 16), ellipsis);

            long now = Engine.ToUnix(DateTime.UtcNow);
            int rs = 34, ry = r.Y + 4;
            if (a.Kind == Kind.Codex && !a.Unassigned)
            {
                MiniLimit(g, a.Primary, r.X + 150, ry, rs, "5 h", now);
                MiniLimit(g, a.Secondary, r.X + 192, ry, rs, L.T("sem.", "week"), now);
            }
            else
            {
                MiniRing(g, Pct5h(a), r.X + 150, ry, rs, "5 h", accent, a.Limit5h > 0);
                MiniRing(g, PctWeek(a), r.X + 192, ry, rs, L.T("sem.", "week"), accent, a.LimitWeek > 0);
            }

            Font vf = cfg.Exact ? fRowValExact : fRowVal;
            TextRight(g, Num(a.Today.Total), vf, a.Today.Total > 0 ? TEXT : FAINT, r.Right - 10, cfg.Exact ? r.Y + 9 : r.Y + 6);
            TextRight(g, "7 d  " + NumShort(a.D7), fSmall, MUTED, r.Right - 10, r.Y + 32);
        }

        void LoginButton(Graphics g, AcctView a, Rectangle b)
        {
            Color accent = Accent(a.Kind);
            using (GraphicsPath gp = Round(b, 9))
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(40, accent))) g.FillPath(fill, gp);
                using (Pen pen = new Pen(Color.FromArgb(160, accent))) g.DrawPath(pen, gp);
            }
            Center(g, L.T("Iniciar sesión", "Sign in"), fSmallB, TEXT, b.X + b.Width / 2f, b.Y + 2);
            hits.Add(new Hit { R = b, Kind = a.Kind, Email = a.Email });
        }

        void MiniRing(Graphics g, double pct, int x, int y, int size, string label, Color accent, bool warn)
        {
            Gauge(g, x, y, size, pct, accent, warn, 3.5f);
            Center(g, Pct(pct), fRingPct, TEXT, x + size / 2f, y + size / 2f - 7);
            Center(g, label, fTiny, FAINT, x + size / 2f, y + size + 1);
        }

        // % de la ventana de 5 h y de la semana: sobre tu límite si lo configuras, si no sobre tu récord.
        static double Pct5h(AcctView a)
        {
            long lim = a.Limit5h > 0 ? a.Limit5h : a.Rec5h;
            return lim > 0 ? 100.0 * a.Block / lim : 0;
        }
        static double PctWeek(AcctView a)
        {
            long lim = a.LimitWeek > 0 ? a.LimitWeek : a.RecWeek;
            return lim > 0 ? 100.0 * a.D7 / lim : 0;
        }

        void MiniLimit(Graphics g, Limit l, int x, int y, int size, string label, long now)
        {
            double pct = 0; string txt = "–";
            if (l != null)
            {
                pct = (l.ResetsAt > 0 && l.ResetsAt <= now) ? 0 : l.Pct;
                txt = Pct(pct);
            }
            Gauge(g, x, y, size, pct, Accent(Kind.Codex), true, 3.5f);
            Center(g, txt, fRingPct, TEXT, x + size / 2f, y + size / 2f - 7);
            Center(g, label, fTiny, FAINT, x + size / 2f, y + size + 1);
        }

        void DrawCard(Graphics g, AcctView s, Rectangle r)
        {
            Color accent = Accent(s.Kind);
            using (GraphicsPath gp = Round(r, 10))
            using (SolidBrush b = new SolidBrush(CARD_HOVER)) g.FillPath(b, gp);

            using (SolidBrush b = new SolidBrush(accent)) g.FillEllipse(b, r.X + 14, r.Y + 15, 8, 8);
            using (SolidBrush b = new SolidBrush(TEXT))
                g.DrawString(s.Name, fTitle, b, new RectangleF(r.X + 27, r.Y + 8, 170, 22), ellipsis);
            string sub = ShortModel(s.TopModel);
            if (s.Kind == Kind.Codex && !string.IsNullOrEmpty(s.Plan)) sub = PlanName(s.Plan) + (sub.Length > 0 ? " · " + sub : "");
            if (s.Active) TextRight(g, L.T("● activa", "● active") + (sub.Length > 0 ? " · " + sub : ""), fSmall, accent, r.Right - 12, r.Y + 12);
            else if (!snapshot && !s.Unassigned) LoginButton(g, s, new Rectangle(r.Right - 108, r.Y + 9, 96, 18));
            else TextRight(g, sub, fSmall, MUTED, r.Right - 12, r.Y + 12);

            int gy = r.Y + 38, gs = 64;
            int g1 = r.X + 12, g2 = r.X + 12 + gs + 10;
            long now = Engine.ToUnix(DateTime.UtcNow);
            if (s.Kind == Kind.Codex && !s.Unassigned)
            {
                DrawLimit(g, s.Primary, g1, gy, gs, "5 h", now);
                DrawLimit(g, s.Secondary, g2, gy, gs, L.T("semana", "week"), now);
            }
            else
            {
                double p5 = Pct5h(s), pw = PctWeek(s);
                Gauge(g, g1, gy, gs, p5, accent, s.Limit5h > 0, 6f);
                Center(g, Pct(p5), fPct, TEXT, g1 + gs / 2, gy + gs / 2 - 10);
                Center(g, "5 h", fSmall, MUTED, g1 + gs / 2, gy + gs - 14);
                Center(g, s.BlockEnd > now ? L.T("en ", "in ") + Compact(s.BlockEnd - now) : L.T("sin ventana", "no window"), fSmall, MUTED, g1 + gs / 2, gy + gs + 2);

                Gauge(g, g2, gy, gs, pw, accent, s.LimitWeek > 0, 6f);
                Center(g, Pct(pw), fPct, TEXT, g2 + gs / 2, gy + gs / 2 - 10);
                Center(g, L.T("semana", "week"), fSmall, MUTED, g2 + gs / 2, gy + gs - 14);
                Center(g, L.T("7 días", "7 days"), fSmall, MUTED, g2 + gs / 2, gy + gs + 2);

                string basis = (s.Limit5h > 0 || s.LimitWeek > 0) ? L.T("% de tu límite", "% of your limit") : L.T("% de tu récord", "% of your record");
                Txt(g, basis + L.T(" · ventana 5 h: ", " · 5 h window: ") + NumShort(s.Block), fTiny, FAINT, g1 + 2, gy + gs + 17);
            }

            int sx = r.X + 166, sr = r.Right - 12;
            Txt(g, L.T("HOY", "TODAY"), fSmallB, MUTED, sx, gy - 6);
            Font big = cfg.Exact ? fBigExact : fBig;
            Txt(g, Num(s.Today.Total), big, TEXT, sx - 2, cfg.Exact ? gy + 7 : gy + 3);
            int ly = gy + 34;
            Row(g, L.T("7 días", "7 days"), Num(s.D7), sx, sr, ly);
            Row(g, L.T("30 días", "30 days"), Num(s.D30), sx, sr, ly + 15);
            Row(g, L.T("ent. / salida", "in / out"), NumShort(s.Today.In) + " / " + NumShort(s.Today.Out), sx, sr, ly + 30);
            long inTot = s.Today.In + s.Today.CR + s.Today.CW;
            string cache = NumShort(s.Today.CR) + (inTot > 0 ? " · " + Pct(100.0 * s.Today.CR / inTot) : "");
            Row(g, L.T("caché", "cache"), cache, sx, sr, ly + 45);

            int by = r.Bottom - 40, bh = 18, bx = r.X + 14, bw = r.Width - 28;
            long max = 1; foreach (long x in s.Spark) if (x > max) max = x;
            float slot = bw / 14f, barW = slot - 4;
            for (int i = 0; i < 14; i++)
            {
                float hh = s.Spark[i] == 0 ? 2f : Math.Max(2f, (float)(bh * (double)s.Spark[i] / max));
                Color c = i == 13 ? accent : Color.FromArgb(s.Spark[i] == 0 ? 50 : 110, accent);
                using (SolidBrush b = new SolidBrush(c))
                using (GraphicsPath gp = Round(new RectangleF(bx + i * slot + 2, by + bh - hh, barW, hh), 2))
                    g.FillPath(b, gp);
            }
            Txt(g, L.T("últimos 14 días", "last 14 days"), fSmall, FAINT, bx - 1, r.Bottom - 19);
            TextRight(g, LastSeen(s.LastEvent), fSmall, FAINT, r.Right - 12, r.Bottom - 19);
        }

        void DrawLimit(Graphics g, Limit l, int x, int y, int size, string label, long now)
        {
            double pct = 0; string sub = L.T("sin datos", "no data");
            if (l != null)
            {
                if (l.ResetsAt > 0 && l.ResetsAt <= now) { pct = 0; sub = L.T("reiniciado", "reset"); }
                else { pct = l.Pct; sub = l.ResetsAt > 0 ? L.T("en ", "in ") + Compact(l.ResetsAt - now) : ""; }
            }
            Gauge(g, x, y, size, pct, Accent(Kind.Codex), true, 6f);
            Center(g, Pct(pct), fPct, TEXT, x + size / 2, y + size / 2 - 10);
            Center(g, label, fSmall, MUTED, x + size / 2, y + size - 14);
            Center(g, sub, fSmall, MUTED, x + size / 2, y + size + 2);
        }

        void Gauge(Graphics g, float x, float y, float size, double pct, Color accent, bool warnColors, float width)
        {
            float inset = width / 2 + 1;
            RectangleF rc = new RectangleF(x + inset, y + inset, size - 2 * inset, size - 2 * inset);
            using (Pen p = new Pen(TRACK, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(p, rc, 135, 270);
            double v = Math.Max(0, Math.Min(100, pct));
            if (v <= 0) return;
            Color c = accent;
            if (warnColors) { if (pct >= 90) c = DANGER; else if (pct >= 75) c = WARN; }
            using (Pen p = new Pen(c, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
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

        static string Pct(double p)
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

        static string LastSeenShort(long unix)
        {
            if (unix <= 0) return "";
            long ago = Engine.ToUnix(DateTime.UtcNow) - unix;
            if (ago < 120) return L.T("ahora", "now");
            string t = ago < 3600 ? (ago / 60) + " min" : ago < 86400 ? (ago / 3600) + " h" : (ago / 86400) + " d";
            return L.T("hace ", "") + t + L.T("", " ago");
        }

        static string ShortModel(string m)
        {
            if (string.IsNullOrEmpty(m)) return "";
            if (m.StartsWith("claude-")) m = m.Substring(7);
            int at = m.IndexOf('[');
            if (at > 0) m = m.Substring(0, at);
            if (m.Length > 9 && m[m.Length - 9] == '-')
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
