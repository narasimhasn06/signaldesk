# SignalDesk — outside accounts and keys

_Written 17 Dec 2026 (Day 2). Keep this file current whenever a key is created, moved or rotated._

Every secret lives in **`.env`** (never committed) and in your **password manager**. This file holds only names, places and ids that are not secret. The API reads the keys through Docker Compose (`GEMINI_API_KEY` → `Ai__Gemini__ApiKey`, and so on) into typed settings in `src/SignalDesk.Infrastructure/Integrations/IntegrationOptions.cs`.

**Check what the API sees:** sign in as the owner and open `GET /api/integrations/status`, or run `scripts\day2-check.ps1 -Only keys`. It lists each service as configured or the `.env` names still missing — never a value.

## Services

| Service | `.env` names | Where it is made | Where to rotate | Cost |
| --- | --- | --- | --- | --- |
| Gemini | `AI_PROVIDER`, `GEMINI_API_KEY`, `GEMINI_MODEL` | Google AI Studio → API keys → key `signaldesk` | AI Studio → API keys → delete and create a new one | Paid tier on (needed for Search grounding on Gemini 3); budget alert set in Google Cloud Billing |
| ElevenLabs | `ELEVENLABS_API_KEY` | elevenlabs.io → Developers → API keys → key `signaldesk` | Same page → delete + new key | Existing Starter plan (monthly credits); voice and lip sync both use them. Cost per test (21 Dec 2026): **4,172 credits** = ~120 TTS chars + Eleven Lipsync on a 15 s clip (~270 credits per second of **video**, billed on video length, not speech length) |
| Telegram | `TELEGRAM_BOT_TOKEN`, `TELEGRAM_OWNER_CHAT_ID` | @BotFather → `/newbot` | @BotFather → `/revoke` | Free |
| LinkedIn | `LINKEDIN_CLIENT_ID`, `LINKEDIN_CLIENT_SECRET` | linkedin.com/developers → app **SignalDesk** → Auth | Auth tab → generate a new client secret | Free |
| YouTube | `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` | Google Cloud project **SignalDesk** → Google Auth Platform → Clients | Clients → the client → add secret, then disable the old one | Free (10,000 quota units a day) |
| Instagram | `INSTAGRAM_APP_ID`, `INSTAGRAM_APP_SECRET` | developers.facebook.com → app **SignalDesk** → Instagram → API setup with Instagram login → Business login settings | App settings → Basic → reset the app secret (check the Instagram app secret too) | Free |
| Cloudflare R2 | `R2_ACCOUNT_ID`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`, `R2_BUCKET`, `R2_PUBLIC_BASE_URL` | Cloudflare → R2 → bucket `signaldesk-media`; R2 → Manage API tokens | Manage API tokens → roll or delete and recreate | Free tier (10 GB stored, no egress fees) |

### Redirect URLs registered with each provider

| Provider | Local (now) | Deployed (Day 10) |
| --- | --- | --- |
| LinkedIn | `http://localhost:8092/api/channels/linkedin/callback` | `https://api.signaldesk.narasimhasn.com/api/channels/linkedin/callback` |
| Google / YouTube | `http://localhost:8092/api/channels/youtube/callback` | `https://api.signaldesk.narasimhasn.com/api/channels/youtube/callback` |
| Instagram | — (Meta accepts https only) | `https://api.signaldesk.narasimhasn.com/api/channels/instagram/callback` |

## Ids to note (not secret)

Fill these in as you go on Day 2.

| What | Value |
| --- | --- |
| Gemini billing | Google Cloud project **SignalDesk AI** (`gen-lang-client-0492617618`), billing account **My Billing Account 1** (`0187E8-B103C1-58DC78`), Cloud **Prepay**, ₹1,000 added 21 Dec 2026, auto-reload **off** (spend can't exceed the prepaid balance; credits expire 1 year after purchase). Old account `01B1A8-66EBD4-BC8692` (n8n project) is closed — don't use |
| Gemini model in use | `gemini-3.5-flash-lite` (2.5 models closed to new keys, 21 Dec 2026; Search grounding needs billing on) |
| Google AI Studio project | SignalDesk AI (`gen-lang-client-0492617618`), key `signaldesk` |
| ElevenLabs voice clone `Narasimha (SignalDesk) v3` — voice id | `99S8Az8ZETlmuUpFeDdW` (chosen 21 Dec 2026; from base-03 cleaned sample `.local/voice-samples/voice-sample-v3-base03-clean.mp3`. Earlier v2 `EKDCbY6P0c7Ru4uvugYj` not used) |
| ElevenLabs voice for Dhruvika AI Advisory — voice id | `3gsg3cxXyFLcGIfNbM6C` — Raju, Authentic and Relatable (English, Indian accent, narration) |
| ElevenLabs voices for Kodu Labs | Hindi: `CN3wrf4wja2qO5yPhs0E` — Viraj, Dramatic, Powerful and Epic (narration) · Kannada: `dpt1m3zwZwMGSVaWVR5I` — Sushant R, Bold & Energetic Anchor (conversational). Kannada OK: yes (native Kannada voice) |
| ElevenLabs voice collection | **NM-Collections** holds the three presenter voices above (chosen 21 Dec 2026) |
| Base clips in `.local\base-clips\` — count and lengths | 9 originals, 1080×1920 30 fps. Use: base-01 (68 s), 02 (103 s), 03 (105 s) blue shirt; base-07 (107 s) white polo; base-06, 08 after trimming. Skip: 05, 09. Test cut: `.local\test-clips\base-02-15s.mp4` |
| Credits used by the Day 2 lip-sync test (10 s line) | |
| Telegram bot username | @… |
| LinkedIn Page used for the app | |
| Google Cloud project id | |
| YouTube channel used for testing | @narasimha-automation |
| Instagram account (Professional) / IG user id | |
| Meta app id (not the Instagram app id) | |
| R2 public URL | `https://media-signaldesk.narasimhasn.com` |

## Rotating a key

1. Create the new key at the place in the table above.
2. Put it in `.env` and the password manager.
3. `docker compose up -d api` (the API reads `.env` again when the container is recreated).
4. Run `scripts\day2-check.ps1 -Only <service>`.
5. Delete or disable the old key.

If a key was ever pushed to GitHub: rotate it first, then tell Claude so the history can be cleaned. gitleaks (CI job `secrets`) should stop this before it happens.

## Known limits that shape later days

- **YouTube:** YouTube's help says videos uploaded by an API project it has not audited are locked as **private** (no appeal). In practice (23–29 Dec 2026) uploads from this project, also timed ones, went public, so the audit request was withdrawn and SignalDesk no longer asks for it. If a video that should be public stays private, Echo says so on Telegram; then publish it in YouTube Studio, or upload by hand and paste the link.
- **Google OAuth in Testing:** refresh tokens of a Testing-status app expire after 7 days; reconnect weekly until the app is published.
- **LinkedIn member token:** about 60 days; Day 5 adds an expiry warning.
- **Instagram:** the video must be at a public URL when published (R2 provides it); publishing has a daily limit per account. A label for AI-made content can be set at publish time (`is_ai_generated`).
- **ElevenLabs:** Eleven Lipsync (`eleven_lipsync_v1`) takes a **video** plus new audio — not a photo — and the audio can't be longer than the video, so base clips must outlast the longest script. A workspace runs 2 lip-sync jobs at a time. ElevenLabs Avatars has no API yet, so it is not used.


## ElevenLabs cost model (measured 21 Dec 2026)

- Lip sync ≈ **270 credits per second of video** sent (billed on the clip's length, not the audio's). Text to speech ≈ 1 credit per character on `eleven_multilingual_v2`.
- Always trim the base clip to the length of the speech before lip-syncing.
- Full 60 s talking-head Short ≈ 17,000 credits → Starter (30k/month) ≈ 1–2 Shorts a month.
- Hybrid Short (lip-synced face only for the ~10 s hook + ~5 s close, cloned voice over visuals in between) ≈ 4,000 lip sync + ~900 TTS ≈ **5,000 credits** → Starter ≈ 6 a month, Creator (121k) ≈ 24 a month.

## LinkedIn (set up 21 Dec 2026)

- Company Page **SignalDesk** (Software Development, 0–1), logo = `docs/brand/echo-avatar.png`; you are admin.
- Developer app **SignalDesk**, app id `264669903`, Client ID `869hwf5wo8pvon`, verified with the Page 21 Dec 2026.
- Products added: Share on LinkedIn (Default Tier), Sign In with LinkedIn using OpenID Connect (Standard Tier).
- Redirect URL: `http://localhost:8092/api/channels/linkedin/callback` (add the deployed one on Day 10). Access token lifetime 2 months.
- Day 5: SignalDesk asks for `openid profile w_member_social` and posts as the member (`urn:li:person:…`) through the Posts API (`LINKEDIN_API_VERSION`, default `202605`). The member token is stored encrypted in `channel_connections` (Data Protection key ring in the `data_protection_keys` table), never in `.env`. Reconnect from Settings → Channels when it expires; Settings warns 7 days before.

## YouTube (checked 21 Dec 2026)

- Channel **Narasimha Murthy SN | Automation & AI** (@narasimha-automation), channel id `UC27B6XiB-UJDrnsj5LfRp4g`.
- Owner (Settings → Permissions): Google account **narasimha.automation@outlook.com**. Use this account for the Google Cloud project **SignalDesk**, as its OAuth test user, and for the Day 9 YouTube sign-in.
- Google Cloud project **SignalDesk**: project ID `signaldesk-518411`, project number `110497707711` (owner narasimha.automation@outlook.com). Separate from the Gemini project SignalDesk AI.
- Day 9: YouTube Data API v3 enabled (22 Dec). Google Auth Platform: Audience **Testing**, test user narasimha.automation@outlook.com; scopes `youtube.upload`, `youtube.readonly` and `youtube` (the last one only to add uploads to the chosen playlist and set thumbnails); Web client redirect `http://localhost:8092/api/channels/youtube/callback` (Day 10 adds the production one). SignalDesk stores the **refresh token** encrypted in `channel_connections` with the channel id and name; Disconnect revokes it at Google. Optional `.env`: `YOUTUBE_AUDITED` (false), `YOUTUBE_REFRESH_TOKEN_DAYS` (7 while in Testing; 0 once published), `YOUTUBE_MAX_UPLOADS_PER_DAY` (3).

## Instagram / Meta (21 Dec 2026)

- Instagram account **@narasimha.automation** (Creator), separate from YesterOops.
- Meta app **SignalDesk**, app id `1872281273894545`, use case Instagram API, connected to business portfolio **Narasimhasn** (Development mode).
- Meta changed the flow: "API setup with Instagram login" is no longer offered to new apps; the app uses **API setup with Unified login** (Facebook Login for Business configuration).
- Login configuration **Instagram API (unified login)**, configuration id `1472219468431041`, Instagram Login Compatible, **system-user access token, never expires**. Template also lists ads/messages/comments permissions; SignalDesk only uses profile + content publish.
- Redirect URL registered: `https://api.signaldesk.narasimhasn.com/api/channels/instagram/callback`.
- Instagram account added under step 2 (Generate access tokens): **@narasimha.automation**, IG user id `17841410735826409`; Instagram Tester role accepted 21 Dec 2026 (shows as "SignalDesk-IG" in Instagram → Apps and websites). Webhooks off (not needed).
- Token check 21 Dec 2026 19:04: token belongs to **SignalDesk System User** (id `122105384013584958`); reads @narasimha.automation by id; publishing limit 0 of 100 posts per 24 h. Token in `.env` (`INSTAGRAM_ACCESS_TOKEN`) + password manager.

## Day 3: Echo shift key

| Name | What it is | Where it lives | Rotate |
| --- | --- | --- | --- |
| `ECHO_SHIFT_KEY` | Shared key n8n sends in the `X-Echo-Key` header to `POST /api/shifts/start` (64 hex characters, made by `scripts/day3-run.ps1` if empty) | `.env`, the n8n credential **Echo shift key**, your password manager | Delete the value in `.env`, run `day3-run.ps1 -SkipLive` (makes a new one and re-imports the n8n credential), then `docker compose up -d api` |
