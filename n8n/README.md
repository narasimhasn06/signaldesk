# n8n workflows

Imported into the local n8n (http://localhost:5682) by `scripts/day3-run.ps1`.

| File | What it does |
| --- | --- |
| `echo-morning-shift.json` | Every day at 06:30 IST: `POST http://api:8080/api/shifts/start` with the `X-Echo-Key` header. Retries once after 5 s. |
| `echo-error-handler.json` | Runs when the morning shift fails: emails the owner through Mailpit and messages the owner on Telegram. |

The script creates the three credentials from `.env` (they never sit in this folder): **Echo shift key** (Header Auth, `ECHO_SHIFT_KEY`), **Echo Telegram bot** (`TELEGRAM_BOT_TOKEN`) and **Mailpit (local)** (SMTP `mailpit:1025`, no login). The Telegram chat id placeholder in the error handler is filled from `TELEGRAM_OWNER_CHAT_ID` at import time.

After an import, open **Echo morning shift** in n8n and press **Publish** (or switch it to active) so the schedule runs.
