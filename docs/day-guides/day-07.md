# SignalDesk — Day 7 guide: the finished Short (cards, captions, music)

_Written 22 Dec 2026 · Phase 2 (the Short) · Plan reference: [Day 7 in the build plan](../plan/12-day-build-plan.md#day-7--split-screen-composer-and-captions)_

**Goal:** Day 6's voice and face clips become one finished 1080×1920 Short with headline cards, word-timed captions, an intro and end card, a music bed under the voice, and loudness at −14 LUFS. Re-composing changes the cards without a new ElevenLabs charge. Kodu Labs gets a Hindi Short.

**Time:** about 40 minutes:

- **Sitting 1 (≈20 min):** Step 1 adds music (optional). Step 2 runs `day7-run.ps1`: build, migration, stack (now with Noto fonts), tests, web, then the Narasimha SN Short from Day 6's render. No credits are spent.
- **Sitting 2 (≈20 min):** Steps 3–6: watch it on a phone, change a headline and re-compose, make Kodu Labs' Hindi Short and a Dhruvika Short, commit and push. Then say "validate Day 7".

**Who does what**

- **Claude:** wrote the composer, tests and script. The ffmpeg commands were tried on the same ffmpeg version as your API image (6.1.1), with test clips. The C# hasn't been compiled yet: Step 2's build is the first compile.
- **You:** add music, run the script, watch the Shorts, commit and push.

---

## What the Short looks like

| Time | On screen | Sound |
| --- | --- | --- |
| 0–1.5 s | **Intro card:** "AI NEWS · 22 DEC" and the topic title | Music |
| Hook | **Your face** (lip-synced clip) with the workspace bar on top. Voice-only workspaces: the hook's words on a card | Voice + music |
| Body | **One headline card per beat** (the script's paragraphs): beat number, the on-screen headline, the beat's key figure (2x, $20, 40%), the sources at the bottom | Voice + music |
| Close | Your face again (or a card) | Voice + music |
| Last 3 s | **Subscribe end screen** (as on the Day 2 reel): the SignalDesk mark, the workspace's title and line ("Daily AI signals · for developers & builders"), a red **SUBSCRIBE** button and the channel handles (YouTube @narasimha-automation, Instagram @narasimha.automation). Fictional workspaces show no real handles | Music |

- **Captions:** word by word, at most 4 words at a time, white with the word being spoken in the workspace colour, in the lower third.
- **Colours:** Narasimha SN teal, Dhruvika purple, Kodu Labs orange (Settings → Presenter → Accent colour).
- **End screen:** title, line and handles are in Settings → Presenter → End screen. The background (mark and button) is `assets/brand/end-screen.png`, drawn by `scripts/draw-end-screen.py`.
- **Sound:** the voice is levelled to −14 LUFS (YouTube's and Instagram's level) and the music separately to 15 LU below it; the music also dips about 6 dB more while someone speaks (ducking), and fades in and out. Levelling the two separately matters: music tracks are mastered much louder than speech.
- **Files:** `final/{pack}/{short}/short.mp4` (H.264 + AAC, 30 fps) and `thumbnail.png` (the intro card) in R2.

## How it works

1. **Automatic after a render.** When a render is ready, Echo queues the Short. The worker:
   - downloads the render's files from R2;
   - draws the cards with ffmpeg (Noto Sans; Noto Sans Devanagari or Kannada for Hindi or Kannada words);
   - times the captions from ElevenLabs' character timings;
   - encodes once (about 25–40 seconds for a 55-second Short).
2. **Captions show what you wrote, not the pronunciation fixes.** "LLMs" is spoken as "L L Ms" but captioned as "LLMs", timed to the three spoken pieces.
3. **Beats.** Each paragraph of the body is one beat, and the cards change where its first word is spoken. The headlines are the script's **on-screen headlines**, in order. A beat without a headline shows its first words.
4. **Re-compose** (Studio, owner or editor) puts the Short together again from the latest ready render, with the **current** headlines. No ElevenLabs call. If you changed the spoken script after the render, the Studio says the voice is from the older version: render again for new words.
5. **Hindi and Kannada.** The language is set **per workspace** (Settings → Presenter → **Short language**), not per render: each brand speaks to one audience, and the voice must speak that language. Kodu Labs is set to Hindi; switch it to Kannada there (with a Kannada voice id) to get Kannada Shorts. For a workspace whose Short language is Hindi or Kannada:
   - the render first translates the script with Gemini (names and model versions stay in Latin letters);
   - the voice reads the translation, and the captions show it;
   - the cards stay in English, except the voice-only hook and close cards, which show the translated words.
6. **Failures** are marked **Failed** with the reason, logged with the ffmpeg command, and sent to Telegram ("⚠️ Short failed").

| Changed from the plan | Why |
| --- | --- |
| Cards drawn with ffmpeg's text filter, not ImageSharp | One tool for the whole video, and no extra library or licence terms to track |
| Noto fonts from the image (`fonts-noto-core`) instead of a font file in `assets/fonts` | One package covers Latin, Devanagari and Kannada, for both cards and captions |
| Split-screen only where there is a face: face clips for hook and close, full cards for the body | Day 6's hybrid Short has no face video for the body |
| Beat timing from ElevenLabs' character timings | They come with every render; no transcription call needed |
| Music from `.local\music` (your own tracks) | No licensed music is in the repo; an empty folder gives a Short without music |

---

## Sitting 1

### Step 1 — Add music (You, ≈5 min, optional)

Put 2–5 royalty-free `.mp3` tracks you're licensed to use in `.local\music`, for example calm electronic or "corporate" tracks from the **YouTube Audio Library** that don't need attribution. Echo picks one per pack, so a pack always gets the same track. With an empty folder, Shorts have no music.

### Step 2 — Run the Day 7 script (You, ≈15 min)

Stop the web dev server (Ctrl+C), then:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day7-run.ps1
```

| Step | What it does |
| --- | --- |
| 0 | Checks `.env`, the base clips and the music folder (it creates `.local\music` and `.local\shorts`) |
| 1–2 | Build, then the migrations `Day7Compose` (the `compositions` table, `short_language` and `accent_color`) and `Day7EndScreen` (end screen title, line and handles) |
| 3 | Rebuilds the API image (adds Noto fonts: about a minute more), checks ffmpeg and the fonts |
| 4–5 | Tests, web lint and build |
| 6 | The presenter (now with language and colour) and the newest pack |
| 8 | Composes the Short from the last ready render, waits, prints the URLs and **saves it to `.local\shorts\{pack}.mp4`** |

Add `-Render` to render the voice and face again first (about 1,900 credits). Add `-SkipBuild` to skip steps 1–5 while `npm run dev` is running.

---

## Sitting 2

### Step 3 — Watch it (You, ≈5 min)

1. Open the saved MP4, and also the Studio page (**Video** card → **Finished Short**). Better still, send the file to your phone.
2. Check:
   - **1080×1920**, about **55–60 s**;
   - captions in sync with your voice, at most 2 lines, readable on a phone;
   - the cards change at each beat;
   - the music sits under the voice.
3. Save a phone screenshot as `.local\screenshots\day7-short.png`.

### Step 4 — Change a headline and re-compose (You, ≈3 min)

1. Studio → **Short script** tab → **On-screen headlines**: change one line, then **Save and re-check**.
2. Video card → **Re-compose**. A new Short is ready in under a minute with the new card. Check that the ElevenLabs credit counter didn't move.

### Step 5 — Kodu Labs in Hindi, and Dhruvika (You, ≈10 min)

1. Switch to **Kodu Labs** and check **Settings → Presenter**: Short language **Hindi**, voice `CN3wrf4wja2qO5yPhs0E`, voice only.
2. Studio → pick a pack (or pick a topic and wait for its pack) → **Render video**, about 800 credits. The render translates the script first. The Short follows by itself: Hindi voice and Hindi captions, English cards.
3. **Dhruvika:** click **Compose the Short** on its Claude pack (the button says Re-compose once a Short exists). It uses the last *ready* render, the voice-only one from Day 6, even though the newest render is the forced failure. The result has purple cards and no face.

### Step 6 — Commit and push (You)

```powershell
git add -A
git status          # check: no .env, nothing under .local (music and Shorts stay local)
git commit -m "Day 7: finished Short (cards, captions, music, loudness)"
git push
```

When CI is green, say **"validate Day 7"** and share the Short (or a screenshot).

---

## API

| Endpoint | Who |
| --- | --- |
| `GET …/packs/{id}/renders` | Members. Now also lists the pack's Shorts (`compositions`) and whether you can re-compose |
| `POST …/packs/{id}/compose` | Owner and editor. A new Short from the latest ready render. 409 if there's no ready render |
| `PUT …/presenter` | Also takes `shortLanguage` (`en`, `hi`, `kn`) and `accentColor` (`#RRGGBB`) |

Settings (section `Media`): `MusicPath` (`/data/music`), `MusicDb` (−15: how far the music sits under the voice), and the font files.

---

## Validate Day 7

- [x] The finished Short is 1080×1920, 45–60 s, captions in sync (Step 3); music bed ready but no tracks added yet
- [x] Headline cards change on each beat and are readable on a phone (Step 3)
- [x] Re-compose changes the cards without a new ElevenLabs charge (Step 4)
- [x] A Kodu Labs Hindi Short renders (Step 5)
- [x] Tests pass, CI green (Step 6)

### Day 7 status note

**Validated 22 Dec 2026 (20:00 IST).** CI #21 green on `6bb64f7`.

- `day7-run.ps1`: migrations `Day7Compose` and `Day7EndScreen`, API image with ffmpeg 6.1.1 and Noto fonts, **167/167 tests**, web OK.
- Narasimha SN Short (Claude Sonnet/Opus 5.6): 1080×1920, 30 fps, **58.5 s**, 5 MB, encoded in 13–14 s, −14.9 LUFS. Intro card, lip-synced hook and close with the teal bar, three headline cards, word-highlighted captions, and the subscribe end screen (Daily AI signals, SUBSCRIBE, YouTube @narasimha-automation, Instagram @narasimha.automation).
- Re-compose: new Shorts in under a minute; the pack's ElevenLabs total stayed at 4,863 estimated credits.
- Dhruvika: Short composed from the Day 6 voice-only render (59.7 s, purple cards).
- Kodu Labs: Hindi render (Gemini translation, Hindi voice and captions, 754 credits) and a 64.6 s Short.
- Fixed while running:
  - the Hindi text upload failed on its `charset` content type;
  - Hindi hook and close cards showed □□□ for Latin names (now drawn through libass);
  - the top bar over the face clips was invisible (`drawbox` needed `replace=1`), and the date on it was faint;
  - the end screen was missing (added from the Day 2 reel's design);
  - a failed render stayed on top in the Studio after a newer Short;
  - the "Queued" message stayed after the Short was ready.
- Open:
  - no music tracks yet (`.local\music` is empty);
  - the Hindi card fix was checked by test and with ffmpeg, not yet on a re-composed Kodu Labs Short;
  - beat cards stay in English for Hindi Shorts (translate the headlines too if wanted);
  - the writer's headlines can read oddly ("Same Pricing Limits"): edit them before composing;
  - loudness lands at about −15 LUFS (single-pass loudnorm).
- 22 Dec, 20:45: the music was too loud with YouTube Audio Library tracks (mastered at −7 to −10 LUFS). Voice and music are now levelled separately, the music sits 15 LU under the voice and ducks under speech (CI #23, `d5dae48`); checked by ear.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Step 2: C# compile error | Paste the first red error into the chat |
| Step 3: "Noto fonts are missing" | The image didn't rebuild: `docker compose build --no-cache api`, then `docker compose up -d api` |
| Short **Failed** at "encoding" | The reason shows on the card, and the full ffmpeg command is in the activity log (`compose.failed`). Paste both into the chat |
| Captions are boxes (□□□) for Hindi | The fonts didn't install: see "Noto fonts are missing" |
| Kodu Labs: "Shorts in Hindi or Kannada need GEMINI_API_KEY" | Set `GEMINI_API_KEY` in `.env`, then `docker compose up -d api` |
| No music in the Short | Put `.mp3` files in `.local\music`, then Re-compose |
