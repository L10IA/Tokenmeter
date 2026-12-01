# Security policy / Política de seguridad

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Report them privately through GitHub's
[private vulnerability reporting](../../security/advisories/new) for this repository.
Include the version (commit), what you found and how to reproduce it. You will get an answer within 7 days.

Para informar de un problema de seguridad, **no abras una incidencia pública**: usa el aviso privado de
vulnerabilidades de GitHub (enlace de arriba).

## What Tokenmeter touches

Tokenmeter is designed to be safe to run on a personal machine:

- **No network.** It never opens a connection. Everything is read from local files.
- **Read-only access to the tools' data.** JSONL logs are opened read-only. Antigravity's SQLite databases are opened with `SQLITE_OPEN_READONLY` through Windows' own `winsqlite3.dll`, loaded from System32 only.
- **Credential files are read only for account identification.** From `~/.codex/auth.json` it keeps only the account id and the e-mail claim from the `id_token`. From `~/.claude.json` and Antigravity's `app_storage.json`, it keeps only the signed-in e-mail. Tokens, passwords, prompts and replies are never stored or shown.
- **What it writes:**
  - `tokenmeter.ini` next to the executable: settings, plus account names, ids and e-mails.
  - `%LOCALAPPDATA%\Tokenmeter\cache.bin`: token counts, file offsets, and account ids and e-mails.
  - An `HKCU\...\Run` value, only if you enable *Start with Windows*.

  Delete the first two files to remove all local state.

## Supported versions

Only the latest commit on `main` receives fixes.
