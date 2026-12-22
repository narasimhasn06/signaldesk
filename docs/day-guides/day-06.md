# SignalDesk — Day 6 guide: avatar studio (script to voice and face clips)

_Written 22 Dec 2026 · Phase 2 (the Short) · Plan reference: [Day 6 in the build plan](../plan/12-day-build-plan.md#day-6--avatar-studio-script-to-avatar-video)_

**Goal:** a pack's Short script becomes your cloned voice for every part, plus lip-synced face clips of you for the hook and the close. Every file is stored in R2 and every render's cost is recorded on the pack.

**Time:** about 45 minutes:

- **Sitting 1 (≈15 min):** Step 1 runs `day6-run.ps1`: build, migration, stack (now with ffmpeg), tests, web, and a presenter and pack check. Nothing is spent yet.
- **Sitting 2 (≈30 min):** Steps 2–7: lengthen the script, render it, listen, render Dhruvika, force a failure, commit and push. Then say "validate Day 6".

**Who does what**

- **Claude:** wrote the code, tests and script. Nothing was compiled on Claude's side, so Step 1's build is the first compile.
- **You:** run the script, approve the spend, listen to the result, commit and push.

> **Step 3 spends ElevenLabs credits.** A Narasimha SN render of a 140-word script costs about 900 credits of voice plus about 2,700 for 10 seconds of lip sync, so roughly 3,600 of the Starter plan's 30,000. Voice-only renders (Dhruvika, Kodu Labs) cost about 900.

---

## What changed from the plan

The plan was written for HeyGen. On Day 2 we moved to ElevenLabs and a **hybrid Short**, so Day 6 follows that decision:

| Plan | Day 6 as built | Why |
| --- | --- | --- |
| HeyGen avatar video of the whole script | ElevenLabs voice for hook, body and close; **Eleven Lipsync** re-mouths your recorded base clip for the hook and the close only | Your face only where it matters (first and last seconds); the body is voice over the visual cards on Day 7. About a tenth of the cost of a full avatar video |
| `avatar_id` in the brand profile | `base_clips` (the blue-shirt recordings in `.local\base-clips`) | Lip sync needs a real clip of you, not an avatar id |
| Dhruvika uses a stock avatar | **Dhruvika and Kodu Labs are voice only** (library voices: Raju for Dhruvika, the Hindi voice for Kodu Labs) | There is no licensed stock presenter video for a fictional brand. A stock face pretending to be "Dhruvika" would be misleading anyway |
| One `avatar.mp4` | `raw/{pack}/{render}/hook.mp3`, `body.mp3`, `close.mp3`, `*.timing.json`, `hook-face.mp4`, `close-face.mp4` | Day 7 needs each part and the word timings for captions |
| Webhook when deployed | Polling with back-off (5 s, ×1.5, at most 30 s, up to 20 minutes) | ElevenLabs' lip-sync jobs are polled; nothing to deploy |

Also fixed from Day 5:

- **Script length.** The writer now counts the script's words. Under 110 words, it asks Gemini again with the count and "each beat 30–40 words".
- **Published packs.** The Short script, YouTube and Instagram drafts stay editable after the LinkedIn post is published. The LinkedIn draft stays locked, and the pack stays **Published**.

## How it works

1. **Presenter settings** (Settings → **Presenter**, new): the ElevenLabs voice id, **voice only** or **lip sync**, the base clips, and pronunciations (`LLM=L L M`, `n8n=n eight n`, `.NET=dot net` and five more to start). The owner and editors can change them. Lip sync is not offered for fictional workspaces.
2. **Render** (Studio → **Video** card, owner only, after a confirm):
   - The script is split into **hook** (first paragraph), **body** and **close** (last paragraph).
   - Pronunciations are applied, then each part is spoken with timestamps.
   - For lip sync: Echo picks one base clip per pack (the same pack always gets the same clip), skips its first 3 seconds, and cuts two pieces with ffmpeg: one for the hook and one from the second half for the close, each 0.4 s longer than its audio. Each piece and its audio go to Eleven Lipsync.
   - Every file is uploaded to R2 (`signaldesk-media`) and played from `https://media-signaldesk.narasimhasn.com/raw/…`.
3. **Cost.** Each call adds a cost entry: characters for voice, seconds of video for lip sync, and an estimated dollar figure at the Starter rate. Echo also reads the account's credit counter before and after, and shows the **measured** credits next to the estimate.
4. **Failures.** A network error, a 429 or a 5xx gets one retry. After that, or straight away for a 4xx (a wrong voice id, for example), the render is **Failed** with the reason, the activity log records it, and Telegram gets a "⚠️ Render failed" message with the Studio link.
5. Renders run in a background worker inside the API. A render cut off by a restart starts again. The Studio card updates every 5 seconds while one is running.

---

## Sitting 1

### Step 1 — Run the Day 6 script (You, ≈15 min)

Start Docker Desktop, close VS Code (it locks a web package during `npm ci`), then from the repo root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day6-run.ps1
```

| Step | What it does |
| --- | --- |
| 0 | Checks `.env` (ElevenLabs and R2 keys are set, never printed) and lists the clips in `.local\base-clips` |
| 1–2 | Builds, then adds the migration `Day6Media`: `renders`, `media_assets`, `cost_entries`, and the presenter columns on `brand_profiles` |
| 3 | Rebuilds the stack. The API image now installs **ffmpeg**, and `.local\base-clips` is mounted read-only at `/data/base-clips`. Prints the ffmpeg version and how many clips the API sees (3) |
| 4–5 | All tests, then web lint and build |
| 6 | Shows the Narasimha SN presenter, and the newest pack's Short script with its word count and what a render would cost |

The image build downloads ffmpeg once (about 1–2 minutes). If step 1 fails to compile, paste the first red error into the chat.

**Paste step 6's output into the chat.** If the script is under 120 words (the Claude Sonnet/Opus 5.6 pack is 75), I'll write a 120–150-word version from that pack's sources only, for Step 2.

---

## Sitting 2

### Step 2 — Lengthen the script (You, ≈5 min)

1. `cd web; npm run dev`, open http://localhost:5176/studio, workspace **Narasimha SN**, the Claude pack.
2. **Short script** tab: paste the new script. Keep the blank lines between hook, beats and close, because Echo splits on them. **Save and re-check.**
3. The fact-check must stay green, and the pack stays **Published** (the LinkedIn post isn't touched).

### Step 3 — Render your Short (You, ≈10 min)

Either click **Render video** on the Studio's **Video** card and confirm, or run:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day6-run.ps1 -Render
```

The script repeats steps 0–6 (quick now), starts the render and prints each step: voice for hook, body and close, cutting the clips, lip sync for hook and close. Lip sync usually takes 1–3 minutes per clip. At the end it prints the files, the cost lines, and whether the public R2 URL answers.

### Step 4 — Listen and check (You, ≈5 min)

1. On the Studio's **Video** card:
   - Play the **hook** and **close** face clips. They should sound like you, and the mouth should match.
   - Play the **body** audio.
2. Listen for words the voice gets wrong. Add them in **Settings → Presenter → Pronunciations** as `WORD=how to say it`, save, and render again if needed.
3. Open one file's URL in a private browser window to confirm R2 serves it publicly.
4. Check the cost table: estimate, and the measured credits from your account.
5. Save a screenshot of the Video card as `.local\screenshots\day6-video-card.png`.

### Step 5 — Dhruvika, voice only (You, ≈3 min)

1. Switch to **Dhruvika AI Advisory**, then go to **Studio** and open a pack.
2. **Render video**. It finishes in under a minute with three audio files in the Raju voice and no face clips.
3. Settings → Presenter shows lip sync greyed out: "not for fictional workspaces".

### Step 6 — Force a failure (You, ≈3 min)

1. Still in Dhruvika: **Settings → Presenter**, change the voice id to `bad-voice-test` and save.
2. Render a pack. It ends **Failed** with ElevenLabs' "voice … not found" reason.
3. **Telegram** shows "⚠️ Render failed — Dhruvika AI Advisory" with the step, the reason and the Studio link.
4. Put the voice id back to `3gsg3cxXyFLcGIfNbM6C` and save.

### Step 7 — Commit and push (You)

```powershell
git add -A
git status          # check: no .env, nothing under .local (the base clips stay local)
git commit -m "Day 6: avatar studio (voice, lip sync, R2, costs)"
git push
```

When CI is green, say **"validate Day 6"**.

---

## API

| Endpoint | Who |
| --- | --- |
| `GET /api/workspaces/{slug}/packs/{id}/renders` | Members: the last 10 renders, their files and costs, the pack's total, and why rendering is off (if it is) |
| `POST …/packs/{id}/render` | Owner. Queues a render of the current script, or returns the one already running. 409 if the script has a claim without a source |
| `GET …/presenter` | Members |
| `PUT …/presenter` `{ voiceId, avatarEngine: VoiceOnly\|Lipsync, baseClips[], pronunciations[] }` | Owner and editor |

Settings in `appsettings.json` (section `Media`): `BaseClipsPath`, `WorkerEnabled`, `MaxLipsyncMinutes` (20). Rates (section `ElevenLabs`): `TtsCreditsPerCharacter` (1), `LipsyncCreditsPerSecond` (135, measured on Day 6), `UsdPerCredit` (0.000167, Starter: $5 for 30,000).

---

## Validate Day 6

- [x] Your hook and close play in the Studio page and sound like you (Steps 3–4)
- [x] Dhruvika renders in its own (library) voice, voice only (Step 5)
- [x] Files are visible in R2 at their public URLs (Step 4)
- [x] Cost entries are shown on the pack, estimated and measured (Step 4)
- [x] A forced failure produces a Telegram alert (Step 6)
- [x] Tests pass, CI green (Step 7)

### Day 6 status note

**Validated 22 Dec 2026 (18:35 IST).** CI #19 green on `bfb392a`.

- `day6-run.ps1`: build, migration `Day6Media`, ffmpeg 6.1.1 in the API image, 7 base clips mounted, **156/156 tests**, web OK.
- Narasimha SN, Claude Sonnet/Opus 5.6 pack, script v4 (133 words): hook face clip 5.7 s, body voice 45.2 s, close face clip 2.7 s, rendered in about 90 seconds. Voice and lip sync checked by ear and eye: both fine. Public R2 URL answered 200.
- Cost: estimated 3,054 credits, **measured 1,894**. Voice matches (about 1 credit per character); lip sync measured about 107–134 credits per second, so the rate was changed from 270 to 135.
- Dhruvika: voice-only render in the Raju voice, 769 credits, no face clips.
- Forced failure: voice id `bad-voice-test` → ElevenLabs HTTP 400 at "voice: hook", render Failed, Telegram alert received at 18:35. Voice id restored afterwards.
- Fixed while running: a raw-string brace error in the test fake; the ffmpeg check cut its pipe early (PowerShell reported a failure); `-SkipBuild` added so a render can run while `npm run dev` holds the web packages.
- Open: there is no single video yet (Day 7 joins the face clips, the body voice and the cards). Seven base clips are on disk but only base-01 to 03 are selected. The first render used the old 75-word script because the new one had been saved in Dhruvika's pack.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Step 1: C# compile error | Paste the first red error into the chat |
| Step 3: "0 clips mounted" | The clips must be in `.local\base-clips` next to `docker-compose.yml`. Then `docker compose up -d api` |
| Video card: "ELEVENLABS_API_KEY is not set" or "R2 is not set up" | Check `.env` names (`ELEVENLABS_API_KEY`, `R2_ACCOUNT_ID`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`, `R2_PUBLIC_BASE_URL`), then `docker compose up -d api` |
| Render fails at upload with HTTP 403 | The R2 token needs **Object Read & Write** on `signaldesk-media` |
| Render fails at "lip sync" with 401/403 | The ElevenLabs key needs the Lipsync permission (or the plan's lip-sync allowance is used up) |
| The R2 URL answers 404 in the browser | The custom domain `media-signaldesk.narasimhasn.com` must be connected to the bucket (Day 2) |
| "Base clip … is too short" | The clip must be longer than hook + close + about 5 s. Use a longer clip in Settings → Presenter |
| A render is stuck on "lip sync" | It gives up after 20 minutes and fails with the job id. `docker logs signaldesk-api-1 --tail 60` shows the polling |
