<img src="docs/icon.png" width="96" align="right" alt="">

# Tokenmeter

**A tiny Windows desktop widget that shows exactly how many tokens each of your AI accounts uses: Claude Code, ChatGPT/Codex and Antigravity. It reads them from each tool's local logs.**
No API keys, no network, ~15 MB of RAM.

[Español más abajo](#español)

![Tokenmeter](docs/screenshot.png)

## What it shows

One row per account, grouped by tool. Click a row to expand it.

| Tool | 5-hour and weekly gauges | Numbers |
|---|---|---|
| **ChatGPT · Codex** | The **real** % of your plan's 5-hour and weekly limits, with time until reset (from Codex's own `rate_limits`) | Today, 7 and 30 days · input / output · cache · 14-day bars · plan and model |
| **Claude Code** | Tokens in your current **5-hour window**, with time until it ends, and in the last 7 days. Shown as a % of your own limit if you set one, or of your busiest window/week | Same, plus cache hit rate |
| **Antigravity** | Same as Claude Code | Same |

The header shows today's total across all accounts. Use *Exact numbers* in the right-click menu to switch between `101 M` and `100,690,000`.

## Accounts

Tokenmeter finds your accounts and adds them to `tokenmeter.ini`. Edit `Nombre` (name) to label them:

```ini
[Cuenta]
Tipo=codex                 ; claude | codex | antigravity
Id=0a1b2c3d-…              ; e-mail (Claude, Antigravity) or account id (Codex). Don't change it.
Nombre=ChatGPT work
Oculta=no                  ; si = hide this account
Historial=no               ; si = give this account the usage from before tracking started
Limite5h=0                 ; your plan's tokens per 5 h (0 = compare with your record)
LimiteSemanal=0            ; your plan's tokens per week (0 = compare with your record)
```

How usage is split when you use several accounts in the same app:

- **Codex** records the account in every session, so the split is exact, history included. Each account also gets its own plan limits.
- **Claude Code** and **Antigravity** do not record the account. Tokenmeter watches which account is signed in (`~/.claude.json` and Antigravity's `app_storage.json`) and assigns each message by its time. This works from the moment Tokenmeter starts tracking, so keep it running (*Start with Windows*). Earlier usage shows as *Unassigned*, unless you have a single account or set `Historial=si` on one.

Right-click → *Configure accounts…* opens the file and applies your changes when you close it.

### Signing in and switching accounts

The account currently signed in to each tool is marked **● active**. Hover over any other account and click **Sign in**, or use **+ account** next to a tool's name:

| Tool | What the button starts |
|---|---|
| Claude Code | `claude.exe auth login --email=<that account>` (the e-mail is pre-filled) |
| ChatGPT · Codex | `codex.exe login` |
| Antigravity | the Antigravity app, where you switch account from your profile menu |

You finish signing in on the service's own page in your browser. Tokenmeter then checks every few seconds and marks the new active account. Signing in replaces the session the tool had before, the same as running the command yourself.

Tokenmeter never sees your password or tokens: it starts the official program directly, without a shell, with fixed arguments and a strictly validated e-mail, and it does not read the program's output. Executables are taken only from local disks and must be exactly `claude.exe`, `codex.exe` or `Antigravity.exe`. Set `ClaudeExe`, `CodexExe` or `AntigravityExe` in the ini if they are installed somewhere unusual.

## Why it is accurate

- **Claude Code** (`~/.claude/projects/**/*.jsonl`, subagents included): one entry per API message. Claude Code writes several lines per message with the same `message.id` + `requestId`, so each one is counted once.
- **Codex** (`~/.codex/sessions`, `archived_sessions`): `token_count` events carry the session's running total. Tokenmeter adds the difference from the previous event. Forked sessions that replay their parent's events are detected and skipped.
- **Antigravity** (`~/.gemini/antigravity*/conversations/*.db`): every model step stores its own usage (input, output, cache read), timestamp and response id. Tokenmeter reads it read-only through Windows' built-in `winsqlite3.dll`.
- **5-hour windows** start with the first message after the previous window ends and last 5 hours, like the plans' own windows. Usage is tracked to the minute.
- Days use your local time zone. Paths longer than 260 characters are supported.

All of this was checked against an independent Python script using full JSON and SQLite parsers. Every (account, day, model) total over 30 days, and every 5-hour window, matched to the token.

## Light on resources

- One small native executable for .NET Framework (part of Windows), built with the `csc` compiler that ships with Windows. Nothing to install.
- Incremental reading: each file is read once, then only new bytes or rows. State is cached in `%LOCALAPPDATA%\Tokenmeter\cache.bin`, so later starts take under a second.
- A zero-allocation JSON/protobuf walker; irrelevant data is never loaded.
- Typical use: about 13–21 MB of private RAM and about 0.3 % CPU on a 30-second refresh.

## Build and run

Requirements: Windows 10/11 with .NET Framework 4.7.2+ (already part of Windows).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Shortcut
.\Tokenmeter.exe
```

`build.ps1` only compiles the two files in `src/`, draws the icon and writes `Tokenmeter.exe.config`; read it before running it. `-ExecutionPolicy Bypass` applies to that single command only. `-Shortcut` also puts a shortcut on your desktop. Drag the widget to move it. Click a row to expand it. Right-click for the menu: refresh, exact numbers, always on top, start with Windows, configure accounts, exit.

## Settings (`tokenmeter.ini`, next to the exe)

| Key | Default | Meaning |
|---|---|---|
| `ClaudeDir` / `CodexDir` / `GeminiDir` | `%USERPROFILE%\.claude` / `.codex` / `.gemini` | Data folders (`CLAUDE_CONFIG_DIR` / `CODEX_HOME` are honoured) |
| `AntigravityAppDir` | `%APPDATA%\Antigravity` | Where Antigravity keeps the signed-in account |
| `ClaudeExe` / `CodexExe` / `AntigravityExe` | (auto) | Programs started by **Sign in**: local `.exe` with that exact name |
| `Language` | `auto` | `es`, `en` or `auto` |
| `Days` | `30` | History window (7–365) |
| `RefreshSeconds` | `30` | Seconds between reads |
| `ShowClaude` / `ShowCodex` / `ShowAntigravity` | `true` | Show or hide each tool |
| `TopMost`, `Exact`, `Opacity`, `X`, `Y` | | Window options |

## Command line

```powershell
Tokenmeter.exe --dump usage.tsv              # totals per tool, account, day and model, plus 5-hour windows
Tokenmeter.exe --nocache --dump usage.tsv    # same, ignoring the cache
Tokenmeter.exe --snapshot shot.png [--demo] [--lang en]
```

## Limitations

- Claude and Antigravity do not store their plan-limit %, so their gauges compare against your own record or the limit you configure.
- Grok and other chat apps are not supported: they don't keep token counts on your computer.

## Privacy

Tokenmeter only reads local files and never opens a network connection. It reads token counts, model names, timestamps and limit percentages. To tell accounts apart it reads only the signed-in e-mail or account id from the tools' settings: for Codex, the account id and the e-mail inside `auth.json`'s `id_token`. It never reads or stores passwords or tokens, prompts or replies.

---

## Español

**Widget de escritorio para Windows que muestra con exactitud cuántos tokens gasta cada una de tus cuentas de IA (Claude Code, ChatGPT/Codex y Antigravity), leyendo los registros locales de cada herramienta.**
Sin claves API, sin red y con unos 15 MB de RAM.

![Tokenmeter](docs/screenshot-es.png)

### Qué muestra

- Una fila por cuenta, agrupadas por herramienta. Un clic despliega el detalle.
- **ChatGPT · Codex:** el % **real** de los límites de 5 horas y semanal de tu plan, con el tiempo hasta el reinicio.
- **Claude Code y Antigravity:** los tokens de tu **ventana de 5 horas** actual (con lo que le falta para terminar) y de los últimos 7 días. El % se calcula sobre el límite que configures o, si no pones ninguno, sobre tu récord.
- Tokens de hoy, 7 y 30 días, entrada/salida, caché, barras de 14 días y modelo principal.

### Cuentas

Tokenmeter detecta tus cuentas y las añade a `tokenmeter.ini`: solo tienes que cambiarles el `Nombre`. Ver el ejemplo de arriba. Si quieres que el % de 5 h y semana sea sobre el límite de tu plan, pon `Limite5h` y `LimiteSemanal` en tokens.

- **Codex** guarda la cuenta en cada sesión, así que el reparto es exacto, incluido el historial.
- **Claude Code** y **Antigravity** no la guardan. Tokenmeter anota qué cuenta tiene la sesión iniciada y asigna cada mensaje por su hora. Funciona desde que Tokenmeter empieza a seguir las cuentas, así que conviene activar *Iniciar con Windows*. El uso anterior aparece como *Sin asignar*, salvo que tengas una sola cuenta o pongas `Historial=si` en una.

Clic derecho → *Configurar cuentas…* abre el archivo y aplica los cambios al cerrarlo.

**Iniciar sesión y cambiar de cuenta.** La cuenta con la sesión iniciada en cada herramienta aparece como **● activa**. Pasa el ratón por otra cuenta y pulsa **Iniciar sesión**, o usa **+ cuenta** junto al nombre de la herramienta. Se abre el inicio de sesión oficial:

- Claude Code: `claude auth login`, con el correo ya rellenado.
- Codex: `codex login`.
- Antigravity: se abre la app, donde cambias de cuenta desde tu perfil.

Terminas en la página del servicio, en tu navegador, y Tokenmeter detecta la nueva cuenta activa en unos segundos. Tokenmeter nunca ve tu contraseña ni tus tokens: lanza el programa oficial sin shell, con argumentos fijos y el correo validado, y no lee su salida.

### Precisión

Lo comparé con un script independiente en Python: los totales de 30 días por cuenta, día y modelo coinciden token a token, y también cada ventana de 5 horas.

### Compilar y usar

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Shortcut
.\Tokenmeter.exe
```

`build.ps1` solo compila los dos archivos de `src/`, dibuja el icono y escribe `Tokenmeter.exe.config`; léelo antes de ejecutarlo. `-ExecutionPolicy Bypass` afecta solo a ese comando. `-Shortcut` crea además un acceso directo en el escritorio. Arrastra el widget para moverlo.

## Security

See [SECURITY.md](SECURITY.md) for what Tokenmeter reads and writes, and how to report a vulnerability.

## License

MIT. See [LICENSE](LICENSE).
