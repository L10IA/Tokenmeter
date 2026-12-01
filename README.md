<img src="docs/icon.png" width="96" align="right" alt="">

# Tokenmeter

**A tiny Windows desktop widget that shows exactly how many tokens you spend in Claude Code and Codex, read straight from their local logs.**
No API keys, no network, ~20 MB of RAM.

[Español más abajo](#español)

![Tokenmeter](docs/screenshot.png)

## What it shows

| Card | Gauges | Numbers |
|---|---|---|
| **Claude Code** | Today vs. your busiest day (or your own daily limit) · cache hit rate | Today, 7 days, 30 days · input / output · cache read / write · 14-day bars · top model |
| **Codex** | % used of the **5-hour** and **weekly** plan limits, with time until reset | Today, 7 days, 30 days · input / output · cache · 14-day bars · plan and model |

Click the widget to switch between short numbers (`101 M`) and exact ones (`100,690,000`).

## Why it is accurate

Tokenmeter reads the same JSONL files that the tools write, so its numbers are the token counts the API returned:

- **Claude Code** (`~/.claude/projects/**/*.jsonl`, subagents included): one entry per API message. Claude Code writes several lines per message with the same `message.id` + `requestId`, so each one is counted once, including across resumed sessions.
- **Codex** (`~/.codex/sessions` and `archived_sessions`): `token_count` events carry the running total for the session. Tokenmeter adds the difference from the previous event. Forked sessions that replay parent events are detected and skipped. Plan limits come from the newest `rate_limits` snapshot.
- Days use your local time zone. Paths longer than 260 characters are supported.

I checked it against an independent Python script that uses a full JSON parser: every (day, model) total over 30 days matched to the token.

## Light on resources

- A single native .NET Framework executable (already part of Windows), built with the `csc` compiler that ships with Windows. Nothing to install.
- Incremental reading: each file is read once, then only new bytes. State is cached in `%LOCALAPPDATA%\Tokenmeter\cache.bin`, so later starts take under a second.
- Lines are scanned as bytes with a zero-allocation JSON walker. Irrelevant lines are never loaded into memory.
- Typical use: about 11–21 MB private RAM and about 0.3 % CPU on a 30-second refresh.

## Build and run

Requirements: Windows 10/11 with .NET Framework 4.7.2+ (already part of Windows).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Shortcut
.\Tokenmeter.exe
```

`-Shortcut` also puts a Tokenmeter shortcut on your desktop (leave it out if you don't want one).

- **Drag** to move it (the position is saved).
- **Click** to toggle exact numbers.
- **Right-click** for: refresh now, exact numbers, always on top, start with Windows, settings, exit.

The first run reads up to 30 days of logs, which takes about 10 s per few GB. After that it updates in milliseconds.

## Settings (`tokenmeter.ini`, next to the exe)

| Key | Default | Meaning |
|---|---|---|
| `ClaudeDir` / `CodexDir` | `%USERPROFILE%\.claude` / `.codex` | Data folders (`CLAUDE_CONFIG_DIR` / `CODEX_HOME` are honoured) |
| `Language` | `auto` | `es`, `en` or `auto` |
| `Days` | `30` | History window (7–365) |
| `RefreshSeconds` | `30` | Seconds between reads |
| `ClaudeDailyLimit` / `CodexDailyLimit` | `0` | Your own daily token budget for the "today" gauge (`0` = compare with your record day) |
| `ShowClaude` / `ShowCodex` | `true` | Show or hide each card |
| `TopMost`, `Exact`, `Opacity`, `X`, `Y` | | Window options |

## Command line

```powershell
Tokenmeter.exe --dump usage.tsv              # per-day, per-model totals (tab-separated)
Tokenmeter.exe --nocache --dump usage.tsv    # same, ignoring the cache
Tokenmeter.exe --snapshot shot.png [--demo] [--lang en]
```

## Limitations

- Claude subscription limits (5 h / weekly %) are not written to Claude Code's logs, so the Claude card shows tokens only.
- Only Claude Code and Codex are supported for now.

## Privacy

Tokenmeter only reads local files and never opens a network connection. It does not read prompts or replies; it reads only token counts, model names, timestamps and limit percentages.

---

## Español

**Widget de escritorio para Windows que muestra con exactitud cuántos tokens gastas en Claude Code y Codex, leyendo sus registros locales.**
Sin claves API, sin red y con unos 20 MB de RAM.

![Tokenmeter](docs/screenshot-es.png)

### Qué muestra

- **Claude Code**: medidor de *hoy frente a tu récord* (o tu propio límite diario) y *aciertos de caché*. Muestra tokens de hoy, 7 y 30 días, entrada/salida, caché, barras de 14 días y el modelo principal.
- **Codex**: porcentaje usado de los límites de **5 horas** y **semanal** de tu plan, con el tiempo hasta el reinicio. Además, las mismas cifras de tokens.
- Un clic alterna entre cifras cortas (`101 M`) y exactas (`100.690.000`). Con clic derecho se abre el menú.

### Precisión

Cuenta cada mensaje de Claude Code una sola vez (por `message.id` + `requestId`). En Codex suma las diferencias entre los acumulados de cada sesión y descarta los eventos repetidos de las sesiones bifurcadas. Lo comparé con un script independiente en Python: los totales por día y por modelo de 30 días coinciden token a token.

### Compilar y usar

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Shortcut
.\Tokenmeter.exe
```

`-Shortcut` crea además un acceso directo en el escritorio. Arrástralo para moverlo. La configuración está en `tokenmeter.ini`, junto al exe (ver la tabla de arriba). Para que arranque con Windows, usa el menú del clic derecho.

## License

MIT. See [LICENSE](LICENSE).
