# SignalDesk — Day 2 guide: accounts and sandboxes

_Written 17 Dec 2026 · Phase 0 (Foundation) · Plan reference: [Day 2 in the build plan](../plan/12-day-build-plan.md#day-2--accounts-and-sandboxes)_

**Goal:** every outside account exists, its keys sit in `.env`, and one test call per service succeeds. Your voice clone and base clips come first, because every later video step uses them. _Updated 19 Dec 2026: the avatar route changed from HeyGen to ElevenLabs (cloned voice + Eleven Lipsync on clips you record once)._

**Time:** about 3–4 hours of clicking, best in three sittings:

- **Sitting 1 (≈75 min):** Step 1 record base clips + ElevenLabs voice clone, Step 2 Gemini, Step 3 Telegram
- **Sitting 2 (≈90 min):** Steps 4–8 — ElevenLabs API + lip-sync test, LinkedIn, Google/YouTube, Instagram, R2
- **Sitting 3 (≈30 min):** Step 10 build, tests, commit, push — then "validate Day 2"

**Who does what**

- **You** — create the accounts, paste keys into `.env` and the password manager, run the scripts, commit and push.
- **Claude** — Step 9 is already written (typed settings, status endpoint, check script, `docs/setup-accounts.md`). Claude can also click through any of the web steps with you in the built-in browser; you type every password and code yourself.

**Ground rules for keys**

- A key goes in two places only: `.env` and your password manager. Never in chat, never in a committed file.
- If a value contains `#` or a space, wrap it in single quotes: `KEY='abc#123'`.
- After changing `.env`, recreate the API so it reads the new values: `docker compose up -d api`.

---

## What changed from the plan (checked against the providers today)

| Plan said | Now | Why |
| --- | --- | --- |
| Instagram via a Facebook Page and `instagram_basic` / `instagram_content_publish`; `META_APP_ID/SECRET` | **Instagram API with Instagram Login** — no Facebook Page; permissions `instagram_business_basic` + `instagram_business_content_publish`; `.env` names `INSTAGRAM_APP_ID/SECRET` | Meta's comparison shows the Instagram-login setup does not need a Facebook Page, and both setups can publish content. Simpler for a solo account. |
| Local Instagram redirect | Instagram gets the **deployed** redirect only; today's test uses a token generated in the App Dashboard | Meta accepts https redirect URLs only; the local API is http. |
| YouTube upload on Day 9 goes public | **Uploads stay private until YouTube audits the project** — nothing to do today, decision before Day 9 | Google's docs say uploads from unverified API projects created after 28 July 2020 are restricted to private, and YouTube Help says such locked videos can't be appealed. |
| Gemini key works on the free tier | **Turn billing on** for the key's project and set a budget alert; model `gemini-2.5-flash` by default | Search grounding is not available to free-tier keys on Gemini 3 models; the paid tier includes a monthly free grounding allowance (5,000 prompts) that SignalDesk will stay far below. |
| HeyGen digital twin + HeyGen API (Creator plan + API wallet) | **ElevenLabs** (your existing Starter plan): instant voice clone of you + **Eleven Lipsync** re-mouths 3–4 base clips you record once; no HeyGen | Decided 19 Dec 2026: no new subscription, fully automatable (`POST /v1/lipsync`, then poll `GET /v1/lipsync/{id}`), and it is real footage of you. Lip sync takes video input only and the audio can't be longer than the video, so base clips must be longer than the longest script (60 s). ElevenLabs Avatars has no API yet. |
| R2 domain `media.signaldesk.narasimhasn.com` | **`media-signaldesk.narasimhasn.com`** (one level under your domain) | Cloudflare's free certificate covers one level of subdomain; keeping to one level avoids any certificate problem for the media URL that Instagram must fetch. |

---

## Sitting 1

### Step 1 — Record your base clips and clone your voice (You, start first)

**1a. Record 3–4 base clips on your phone** (≈30 min)

These clips are reused for every Short: ElevenLabs re-mouths them to each new script, so record them well once.

| Setting | Do this |
| --- | --- |
| Length | **70–90 seconds each** (longer than the 60-second scripts; the audio can't be longer than the video) |
| Format | Phone **vertical (9:16)**, 1080p, 30 fps, on a tripod or propped steady |
| Framing | Chest-up, eyes in the top third, phone at eye level, about an arm and a half away |
| Light | Facing a window or a soft lamp; no strong light behind you |
| Background | Plain and tidy; the same spot is fine, change your shirt between clips for variety |
| What to say | Anything natural, e.g. explain one of your projects. Clear normal pace, mouth visible, look into the lens |
| Avoid | Hands in front of your mouth, turning your head away, walking, cuts, music, a noisy room |
| Start and end | 2 seconds of a calm, closed-mouth smile at the start and end (clean loop points) |

Copy the clips to the laptop into `signaldesk\.local\base-clips\` as `base-01.mp4` … `base-04.mp4` (`.local` is git-ignored, so they never reach GitHub).

**1b. Clone your voice in ElevenLabs** (≈15 min)

1. Sign in to **elevenlabs.io** with the account that holds your Starter subscription.
2. **Voices → Create a voice → Instant Voice Clone**.
3. Upload **1–2 minutes of clean speech** — the easiest source is one base clip (upload the MP4 or its audio). One speaker, no music, no echo.
4. Name it `Narasimha (SignalDesk)`, confirm it is your own voice and you have the right to clone it, and save.
5. Play a test sentence in the preview. If it sounds off, add a second clean clip and save again.

✅ Done when: 3–4 base clips are in `.local\base-clips\` and `Narasimha (SignalDesk)` appears under **My voices**.

### Step 2 — Gemini (You)

1. Open **aistudio.google.com** → **Get API key** → **Create API key**. Name it `signaldesk`; create it in a new Google Cloud project named **SignalDesk AI** (or pick an existing project you keep for SignalDesk).
> **Update 21 Dec 2026 (14:50):** billing **is needed after all** — Google closed `gemini-2.5-flash` and `gemini-2.5-flash-lite` to new API keys, and Search grounding on Gemini 3 models is paid-tier only. SignalDesk now uses `gemini-3.5-flash-lite`; do steps 2–3 below. The earlier note is kept for the record: ~~billing is optional for now~~.
>
> Earlier note: A Google AI Pro subscription does not cover API keys (separate billing), but `gemini-2.5-flash` includes Google Search grounding on the free tier (500 requests/day), far more than SignalDesk needs. Skip steps 2–3 and come back to them only if we move to a Gemini 3 model or hit free-tier limits. Note: on the free tier, Google may use prompts to improve its products; SignalDesk only sends public news, so that is acceptable for now.

2. **Turn billing on** for that project (AI Studio shows "Set up billing" next to the key, or the project's plan as Free/Paid). This moves the key to the paid tier, which Search grounding needs.
3. In **console.cloud.google.com → Billing → Budgets & alerts**, create a budget for that project — e.g. **₹500 a month**, alerts at 50% / 90% / 100% to your email. SignalDesk makes a handful of grounded calls a day, so real spend should be near zero.
4. Add to `.env`:

   ```
   AI_PROVIDER=gemini
   GEMINI_API_KEY=<the key>
   GEMINI_MODEL=gemini-3.5-flash-lite
   ```

5. Test (from the repo root):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1 -Only gemini
   ```

   It asks Gemini for last week's AI releases **with Google Search on** and prints the answer plus its source links.

✅ Done when: `1. Gemini grounded search  OK  gemini-2.5-flash, N sources` with N ≥ 1.

> If it fails with 429 / "RESOURCE_EXHAUSTED" right after setting up billing, wait a few minutes and run again — the tier change can lag.

### Step 3 — Telegram bot (You)

1. In Telegram, open **@BotFather** → `/newbot` → name **Echo (SignalDesk)** → username e.g. `signaldesk_echo_bot` (must end in `bot`).
2. Copy the token into `.env` → `TELEGRAM_BOT_TOKEN=...`.
3. Open your new bot (`t.me/<username>`) → **Start** → send `hi`.
4. Run `.\scripts\day2-check.ps1 -Only telegram`. The first run prints your **chat id** and stops — copy it into `TELEGRAM_OWNER_CHAT_ID=`.
5. Run it again. Echo sends you a hello message.
6. Optional in BotFather: `/setdescription` ("Echo — SignalDesk's AI news employee") and `/setuserpic`.

✅ Done when: the hello message arrives in Telegram.

---

## Sitting 2

### Step 4 — ElevenLabs API key, presenter voices and the lip-sync test (You)

1. **elevenlabs.io → Developers → API keys → Create key**, name it `signaldesk`. Allow Text to Speech, Voices (read) and Lipsync, or leave it unrestricted for now → `.env` → `ELEVENLABS_API_KEY=...`.
2. Check the key and find your clone's voice id:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1 -Only elevenlabs -ListVoices
   ```

   It prints your plan, credits used, and your own voices with their ids.
3. Pick two **library voices** for the fictional presenters (Voices → Explore → add to My voices so the list shows them):
   - **Dhruvika AI Advisory** — a professional, consultancy-style voice, English (Indian or neutral accent).
   - **Kodu Labs** — a younger, developer-style voice; try a Hindi and a Kannada line in the preview (Day 7 makes Hindi/Kannada Shorts). If Kannada sounds wrong, note it; Day 7 can fall back to Hindi.

   Write all three voice ids into `docs/setup-accounts.md` → _Ids to note_. (The fictional presenters' faces are AI-generated base clips made on Day 6.)
4. Run the real test — your cloned voice reads a 10-second line, then Eleven Lipsync re-mouths base clip 1 to it:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1 -Only elevenlabs -VoiceId <your clone's id> -BaseClip .local\base-clips\base-01.mp4
   ```

   It saves `.local\day2-voice-test.mp3` and `.local\day2-lipsync-test.mp4`, and prints **how many credits the test used**. Play the MP4: lips match the words and the voice sounds like you. The test video is as long as the base clip; only the first 10 seconds have the new words.
5. Note the credits figure in `docs/setup-accounts.md`. Multiply by about 6 for a 60-second Short — that tells us whether Starter covers 3–4 Shorts a week or the plan needs a bump.

✅ Done when: the lip-synced test plays with your voice, the three voice ids are noted, and the credit cost per test is written down.

### Step 5 — LinkedIn developer app (You)

1. A developer app must belong to a **LinkedIn Page**. Create one: LinkedIn → **For Business → Create a Company Page** → name **SignalDesk**, website `https://narasimhasn.com`, industry "Software Development", logo (any square logo for now). You are its admin.
2. Go to **linkedin.com/developers/apps/new** → App name **SignalDesk** → LinkedIn Page **SignalDesk** → privacy policy URL `https://narasimhasn.com` (a proper privacy page comes before launch) → logo → accept the terms → **Create app**.
3. **Settings** tab → **Verify** the app with the Page (open the verification link as the Page admin).
4. **Products** tab → **Request access** to **Share on LinkedIn** and **Sign In with LinkedIn using OpenID Connect** (both self-serve; they appear as "Added" at once).
5. **Auth** tab:
   - Add the redirect URL `http://localhost:8092/api/channels/linkedin/callback`
   - Check the scopes listed: `openid`, `profile`, `email`, `w_member_social`
   - Copy **Client ID** and **Primary Client Secret** → `.env` → `LINKEDIN_CLIENT_ID=`, `LINKEDIN_CLIENT_SECRET=`

✅ Done when: both products show "Added", the redirect URL is saved and the two keys are in `.env`.

### Step 6 — Google Cloud / YouTube (You)

Use the **Google account that owns the @narasimha-automation channel**.

1. **console.cloud.google.com** → project picker → **New project** → name **SignalDesk** → Create. (Keep it separate from the Gemini project.)
2. **APIs & Services → Library** → search **YouTube Data API v3** → **Enable**.
3. **Google Auth Platform** (the OAuth consent screen) → **Get started**:
   - Branding: app name **SignalDesk**, support email = your Google account, developer contact email the same
   - Audience: **External**, leave it in **Testing**, add **test users**: the Google account of the YouTube channel
   - Data access → **Add or remove scopes** → `.../auth/youtube.upload` and `.../auth/youtube.readonly` → Save
4. **Clients → Create client** → type **Web application** → name **SignalDesk local** → Authorized redirect URI `http://localhost:8092/api/channels/youtube/callback` → Create.
5. Copy **Client ID** and **Client secret** at once (Google may show the secret only now) → `.env` → `GOOGLE_CLIENT_ID=`, `GOOGLE_CLIENT_SECRET=`. Note the project id in `setup-accounts.md`.

✅ Done when: the API is enabled, the consent screen is in Testing with your test user, and the client keys are in `.env`.

> **Know this before Day 9:** YouTube locks uploads from an unaudited API project as **private**, with no appeal. Testing mode also expires refresh tokens after 7 days. Nothing to do today — we decide on Day 8/9 whether to file the YouTube API audit (needs a privacy policy page and the working app) or keep API uploads as private drafts.

### Step 7 — Instagram (You)

> **Update 21 Dec 2026:** Meta no longer offers "API setup with Instagram login" to new apps. What actually worked: use case Instagram API → **API setup with Unified login** → connect business portfolio **Narasimhasn** → create the login configuration from the template (system-user token, never expires) → register the redirect URL → add **Instagram Tester** `narasimha.automation` in App roles → accept in Instagram → add the Instagram account to the portfolio in Business Suite → **Generate token**. `.env` now takes `INSTAGRAM_ACCESS_TOKEN` and `INSTAGRAM_USER_ID` instead of an Instagram app id/secret. Steps 2–3 below are kept for the record.

1. **Instagram account:** create the new technical/freelance account (matching @narasimha-automation, if the handle is free). In the Instagram app: **Settings → Account type and tools → Switch to professional account → Creator** (Business also works). Add a profile photo and bio. No Facebook Page needed.
2. **developers.facebook.com** → sign in with your Facebook account → **My Apps → Create app**:
   - App name **SignalDesk**, contact email `narasimha.automation@outlook.com`
   - Use case: **Manage messaging & content on Instagram**
   - Business portfolio: skip / "I don't want to connect a business portfolio yet"
   - Create the app (it starts in **Development** mode, which is all we need: it works for accounts that have a role on the app)
3. In the app: **Instagram → API setup with Instagram login**:
   - **1. Add required permissions:** make sure `instagram_business_basic` and `instagram_business_content_publish` are listed
   - **2. Generate access tokens → Add account** → log in with the **new Instagram account** → allow. (If asked to accept a tester invite, do it in Instagram under Settings → Apps and websites → Tester invites.) Then **Generate token** and copy it — you'll paste it into the check script in a moment; don't save it in `.env`.
   - **3. Set up Instagram business login → Business login settings:** add the OAuth redirect URI `https://api.signaldesk.narasimhasn.com/api/channels/instagram/callback` (used from Day 10). Copy the **Instagram app ID** and **Instagram app secret** → `.env` → `INSTAGRAM_APP_ID=`, `INSTAGRAM_APP_SECRET=`. These are not the Meta app id/secret shown under App settings → Basic.
4. Test: `.\scripts\day2-check.ps1 -Only instagram` → paste the token when asked (input is hidden) → it prints your **IG user id** and username. Note both, and the Meta app id, in `setup-accounts.md`.

✅ Done when: the script shows your Instagram account as `BUSINESS`/`MEDIA_CREATOR` with its user id, and the Instagram app id/secret are in `.env`.

### Step 8 — Cloudflare R2 (You)

1. Cloudflare dashboard → **R2 Object Storage**. If it is your first R2 use, enable R2 (asks for a payment method; the free tier covers SignalDesk).
2. **Create bucket** → name `signaldesk-media` → location Automatic → Standard → Create.
3. Bucket → **Settings → Custom Domains → Connect domain** → `media-signaldesk.narasimhasn.com` → Cloudflare adds the DNS record → wait until the domain shows **Active** (a few minutes). Leave the **r2.dev** public URL **disabled**.
4. R2 overview → **Manage API tokens → Create Account API token** (or User API token):
   - Name `signaldesk-media-rw`, permission **Object Read & Write**, **Apply to specific buckets only → `signaldesk-media`**, TTL forever
   - Create → copy **Access Key ID** and **Secret Access Key** (shown once) and your **Account ID**
5. `.env`:

   ```
   R2_ACCOUNT_ID=<account id>
   R2_ACCESS_KEY_ID=<access key id>
   R2_SECRET_ACCESS_KEY=<secret access key>
   R2_BUCKET=signaldesk-media
   R2_PUBLIC_BASE_URL=https://media-signaldesk.narasimhasn.com
   ```

6. Test (Docker Desktop running — the script uses the `amazon/aws-cli` image, pulled on first use):

   ```powershell
   .\scripts\day2-check.ps1 -Only r2
   ```

   It uploads `test/day2-check.txt` and reads it back from the public URL.

✅ Done when: `5. R2 upload + public read  OK  readable at https://media-signaldesk.narasimhasn.com/test/day2-check.txt`.

---

## Step 9 — Claude's part (done)

Written into the repo on 17 Dec 2026:

| File | What it does |
| --- | --- |
| `src/SignalDesk.Infrastructure/Integrations/IntegrationOptions.cs` | Typed settings: `AiOptions` (+ `GeminiOptions`), `ElevenLabsOptions`, `TelegramOptions`, `LinkedInOptions`, `YouTubeOptions`, `InstagramOptions`, `R2Options` with the redirect URLs above as defaults |
| `src/SignalDesk.Infrastructure/Integrations/IntegrationStatus.cs` | Works out, per service, "configured" or the `.env` names still missing — never a value |
| `DependencyInjection.cs` → `AddSignalDeskIntegrations` | Binds all of the above; nothing is required at start-up, a missing key only switches that feature off |
| `src/SignalDesk.Api/Endpoints/IntegrationEndpoints.cs` | `GET /api/integrations/status` — owners only (demo viewer gets 403) |
| `docker-compose.yml` | Passes the Day 2 `.env` names into the API container |
| `.env.example` | The Day 2 section with every new name |
| `tests/SignalDesk.Tests/IntegrationTests.cs` | 7 tests: missing-key rules, unknown provider, defaults, 401 / 403, and that the endpoint never echoes a key |
| `scripts/day2-check.ps1` | The test calls used in Steps 2–8 |
| `docs/setup-accounts.md` | What each key is, where it is made and rotated, ids to note, known limits |
| `.gitignore`, `.dockerignore`, `.gitleaks.toml` | `.local/` (script output) ignored; the fake test key allow-listed |

The C# was not compiled on Claude's side (no .NET SDK there), so Step 10's build may need a small fix — paste any red error into the chat.

---

## Sitting 3

### Step 10 — Build, tests, full check, commit, push (You)

1. Run the Day 1 script — it rebuilds, recreates the stack with the new settings and runs all tests:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\day1-run.ps1
   ```

   Expect **48 tests** passing (40 from Day 1 + 8 new).
2. Full Day 2 check (paste the Instagram token again or press Enter to skip it):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1
   ```

   Section 6 signs in as the owner and shows what the running API sees — all seven services should say **configured**.
3. Make sure no secret is about to be committed:

   ```powershell
   git status --short          # .env and .local\ must NOT appear
   git diff --stat
   ```

4. Commit and push:

   ```powershell
   git add -A
   git commit -m "Day 2: integration settings, status endpoint, account setup docs and check script"
   git push
   ```

5. On GitHub → **Actions**: wait for CI (api, web, stack, secrets) to go green.

### Step 11 — Close the day

Say **"validate Day 2"**. Claude goes through the list below with you, ticks it here and writes the Day 2 status note into [`../status.md`](../status.md).

---

## Validate Day 2

_Validated 21 Dec 2026 (20:05 IST)._

- [x] Gemini grounded test call returns sources — `gemini-3.5-flash-lite`, 3–4 sources
- [x] Base clips recorded and saved in `.local\base-clips\` — 9 originals at 1080×1920; use 01/02/03 (blue) and 07 (white), 06/08 after trimming
- [x] Voice clone `Narasimha (SignalDesk) v3` made; presenter voices chosen (Raju for Dhruvika; Viraj Hindi + Sushant R Kannada for Kodu Labs); four voice ids noted
- [x] Lip-sync test plays (your voice, lips in sync); 4,172 credits for a 15 s clip noted → hybrid Shorts on Starter
- [x] Telegram hello message received (@signaldesk_echo_bot)
- [x] LinkedIn, Google and Meta (Instagram) apps created with their redirect URLs set
- [x] Instagram account's IG user id noted (17841410735826409); publishing allowed
- [x] R2 test upload readable at its public URL
- [x] `/api/integrations/status` shows all seven services configured
- [x] Tests pass (48), CI #10 green, no secrets in git (gitleaks green after the false-positive fix)
- [x] New keys saved in the browser password manager (15 entries, incl. `N8N_ENCRYPTION_KEY` and seed passwords); import CSV deleted

### Day 2 status note

- **Done:** all seven outside services work end to end; Day 2 code (typed settings, `/api/integrations/status`, check script) built first time; 48/48 tests; CI green on `3fdde85`.
- **Changed from the plan:** HeyGen → ElevenLabs voice clone + Eleven Lipsync; Gemini 2.5 models closed to new keys → `gemini-3.5-flash-lite` with prepay billing (₹1,000, auto-reload off); Instagram-login route closed to new apps → **Unified login** with a never-expiring system-user token (`INSTAGRAM_ACCESS_TOKEN` + `INSTAGRAM_USER_ID`), business portfolio Narasimhasn; YouTube project owned by narasimha.automation@outlook.com (the channel owner).
- **Decided:** hybrid Shorts (face for hook + close only, ~5,000 credits each) on the ElevenLabs Starter plan.
- **Carried forward:** YouTube API audit decision before Day 9 (uploads stay private until audited; Testing-mode refresh tokens expire after 7 days); add the deployed LinkedIn/YouTube redirect URLs on Day 10; optional Google budget alert.

## Troubleshooting

| Problem | Fix |
| --- | --- |
| `running scripts is disabled on this system` | Run it as shown: `powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1` |
| Gemini: 429 / "RESOURCE_EXHAUSTED" or no sources | Billing not active on the key's project yet, or the tier change hasn't reached the key — check AI Studio shows the project as Paid, wait a few minutes, retry. On the free tier keep `GEMINI_MODEL=gemini-2.5-flash` |
| Gemini: 404 model not found | The model id in `GEMINI_MODEL` is wrong — copy the exact id from AI Studio's model picker |
| ElevenLabs: 401 | Key copied with a space, or created in another ElevenLabs account than the one holding your Starter plan |
| ElevenLabs: lip sync fails with an audio-length error | The base clip is shorter than the audio — use a clip of 70 s or more |
| ElevenLabs: 403 on lipsync or text-to-speech | The key's permissions don't include that endpoint — edit the key or make an unrestricted one |
| ElevenLabs: "quota exceeded" / not enough credits | Starter's monthly credits are used up — wait for the reset or bump the plan; note the cost per test first |
| Telegram: "no messages yet" | Open the bot, press **Start**, send any text, run again |
| Telegram: 401 Unauthorized | Token incomplete — copy the whole `123456:ABC...` string from BotFather |
| LinkedIn: products tab asks for verification | Finish Step 5.3 (verify the app with the Page) first |
| Google: "Access blocked: SignalDesk has not completed the Google verification process" later on | The signing-in account is not in **Test users** — add it under Google Auth Platform → Audience |
| Instagram: "Insufficient developer role" or the account can't be added | Accept the tester invite in Instagram (Settings → Apps and websites → Tester invites), and make sure the account is Professional, not Personal |
| R2: `docker: command not found` / daemon error | Start Docker Desktop and wait for "Engine running" |
| R2: `AccessDenied` on upload | The token isn't scoped to `signaldesk-media` or lacks Object Read & Write — recreate it |
| R2: upload OK but the public read fails | The custom domain isn't **Active** yet (wait), or `R2_PUBLIC_BASE_URL` doesn't match it exactly |
| Section 6 says SKIP | The API wasn't recreated after editing `.env` — `docker compose up -d --build api`, then run again |
| Tests fail to compile | Paste the first red error into the chat — the Day 2 C# was written without a compiler |

## Get ready for Day 3

Day 3 builds the **news radar**: RSS feeds and a Gemini grounded search collect the last 48 hours of AI news every morning at 06:30 IST. Nothing to prepare except a working Gemini key and n8n login (from Day 1). If you have favourite AI news sources, list them — they go into each workspace's source list.
