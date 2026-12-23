# SignalDesk — Day 9 guide: YouTube Shorts publishing

_Written 23 Dec 2026 · Phase 2 (the Short) · Plan reference: [Day 9 in the build plan](../plan/12-day-build-plan.md#day-9--youtube-shorts-publishing)_

**Goal:** an approved Short goes to @narasimha-automation with its title, description, tags and the AI label, the link is saved in `publications`, and Telegram confirms it.

**Time:** about 45 minutes:

- **Sitting 1 (≈20 min):** Step 1 checks the Google Cloud sign-in setup; Step 2 runs `day9-run.ps1`.
- **Sitting 2 (≈25 min):** Steps 3–6: connect YouTube, upload the approved Short, check it in YouTube Studio, publish it by hand, commit and push. Then say "validate Day 9".

**Who does what**

- **Claude:** wrote the code, tests, migration and script. This time the C# was compiled and all 188 tests were run before handover (Postgres and the .NET 10 SDK in Claude's workspace), and the web app type-checks, lints and builds.
- **You:** the Google Cloud settings, the run, the YouTube steps, commit and push.

---

## The private-first rule (and what actually happened)

YouTube's help pages say videos uploaded through an API project that hasn't passed Google's **YouTube API audit** are locked as **private** and can't be appealed. So SignalDesk uploads as private and plans for that:

1. **Upload to YouTube** runs the whole pipeline: the Short lands on your channel as *Private* with title, description, tags, AI label, thumbnail and playlist, and the link is saved.
2. **Publish** it in YouTube Studio (Visibility → Public), then **Check status on YouTube** in the Studio. On 23 Dec 2026 YouTube allowed this for the first upload.
3. **If YouTube has locked it**, upload the MP4 by hand (Download MP4; title, description and tags from the YouTube tab), paste the new link in **Save link**, and **Apply thumbnail and playlist**.
4. The **audit form** goes in after Day 10, when the privacy policy, terms and app are live at `signaldesk.narasimhasn.com`. Once it passes, set `YOUTUBE_AUDITED=true` and uploads can be public or scheduled straight from SignalDesk.

---

## What's new

| Where | What it does |
| --- | --- |
| **Settings → Channels** | A **YouTube** row next to LinkedIn: Connect YouTube (Google sign-in), Reconnect, Disconnect (also revokes the token at Google). Notes: uploads go up private (YouTube may lock them until the audit); the Google sign-in lasts 7 days while the Google app is in Testing; at most 3 API uploads in any 24 hours |
| **Studio → top card** | Under "Short (YouTube and Instagram)", once the Short is approved: a **YouTube** row. Privacy (private, unlisted, public), **Upload to YouTube** with a confirm, then the link, YouTube Studio link, **Check status on YouTube**, and **Save link** for a hand upload. "N of 3 uploads left today" |
| **What's sent** | Title (≤ 100 characters, no `<` `>`), description with the sources and `#Shorts`, tags (≤ 500 characters in all), category Science & Technology, the workspace's language, **altered or synthetic content: yes**, not made for kids. Then the Short's **thumbnail** in the channel's format (your face from the hook clip, yellow label pill, three-line headline with the middle line big and yellow, teal pill, the mark; words by Gemini from the YouTube title and script, numbers only from them) and, if one is chosen, the **playlist** |
| **Settings → Channels → YouTube** | **Playlist for Shorts**: pick one of the channel's playlists; every upload is added to it |
| **Studio → YouTube row** | "Thumbnail: set · Playlist: …" and **Apply thumbnail and playlist**, which makes a fresh thumbnail and sends it (and adds the playlist if missing), also for a video uploaded before or by hand. The video card's **Thumbnail ↗** shows it |
| **Telegram** | "▶️ Short uploaded to YouTube" with the link, or "⚠️ YouTube upload failed" with Google's reason |
| **Public pages** | `/privacy` and `/terms`, linked from the sign-in page and the sidebar. They name the two YouTube permissions, link the YouTube Terms of Service and Google Privacy Policy, and say how to revoke access: what the audit asks for |

**Guard rails**

- Owner only (connect, upload, save a link). Editors and viewers see the state.
- Fictional and drafts-only (L1) workspaces never connect and never upload.
- One YouTube video per pack: Upload is gone once a video is recorded. A pasted link replaces a locked copy in the Studio view.
- The upload uses exactly the approved Short (the composition the approval names), read from R2.
- Quota: 3 API uploads per workspace in any rolling 24 hours (hand uploads don't count). Change it with `YOUTUBE_MAX_UPLOADS_PER_DAY`.
- Scheduling is hidden until `YOUTUBE_AUDITED=true` (a locked video never goes public, so a publish time would never take effect).

---

## Sitting 1

### Step 1 — Google Cloud: the sign-in screen and the client (You, ≈10 min)

Sign in to [Google Cloud](https://console.cloud.google.com) as **narasimha.automation@outlook.com**, project **SignalDesk** (`signaldesk-518411`). The YouTube Data API v3 is already enabled. Open **Google Auth Platform** and check four pages:

1. **Branding:** app name **SignalDesk**, user support email and developer contact **narasimha.automation@outlook.com**. Leave the home page, privacy and terms links empty for now (they need the live site, Day 10).
2. **Audience:** user type **External**, status **Testing**. Under **Test users**, add **narasimha.automation@outlook.com** if it isn't there.
3. **Data access:** **Add or remove scopes** → add `.../auth/youtube.upload`, `.../auth/youtube.readonly` and `.../auth/youtube` ("Manage your YouTube account": needed to add uploads to a playlist) → Update → Save.
4. **Clients:** open the Web client whose ID is `GOOGLE_CLIENT_ID` in `.env`. Under **Authorized redirect URIs** there must be exactly:

   ```
   http://localhost:8092/api/channels/youtube/callback
   ```

   Add it if it's missing and **Save** (it can take a few minutes to apply).

`.env` already has `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET`; nothing else is needed there. Optional lines (defaults shown) are in `.env.example`: `YOUTUBE_AUDITED=false`, `YOUTUBE_REFRESH_TOKEN_DAYS=7`, `YOUTUBE_MAX_UPLOADS_PER_DAY=3`.

### Step 2 — Run the Day 9 script (You, ≈10 min)

Stop the web dev server (Ctrl+C), then:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day9-run.ps1
```

| Step | What it does |
| --- | --- |
| 0–1 | Checks `.env` (now also the Google keys), then builds |
| 2 | Migrations `Day9YouTube` and `Day9YouTubeExtras` (already in the repo): new columns on `publications` (`composition_id`, `privacy`, `scheduled_at`, `checked_at`, `thumbnail_set`, `playlist_id`) and the chosen playlist on `content_settings` |
| 3–5 | Stack, tests (188), web |
| 6 | Prints whether YouTube is connected, and the newest pack's Short and YouTube state. Nothing is uploaded |

---

## Sitting 2

`cd web; npm run dev`, sign in as the owner, workspace **Narasimha SN**.

### Step 3 — Connect YouTube (≈3 min)

1. **Settings → Channels → Connect YouTube.**
2. Google: pick **narasimha.automation@outlook.com** (the channel owner). You'll see *"Google hasn't verified this app"*: that's expected in Testing. Click **Continue**.
3. Tick all three permissions (**Manage your YouTube videos** is the upload one, **Manage your YouTube account** the playlist one) → **Continue**.
4. Under the YouTube row, pick **Playlist for Shorts** (create one in YouTube Studio first if you like, then reload Settings).
5. Back in Settings: **Connected as Narasimha Murthy SN | Automation & AI (@narasimha-automation)**, valid for 7 days.

If it says the upload permission wasn't granted, connect again and tick it.

### Step 4 — Upload the approved Short (≈5 min)

1. **Studio** → the **Claude Sonnet 5.6** pack. Its Short was approved on Day 8, so the YouTube row says **Ready to upload** and **3 of 3 uploads left today**.
2. Keep **Private** → **Upload to YouTube** → confirm. It takes 10–40 seconds.
3. The row turns to **On YouTube · private** with the link and **YouTube Studio ↗**. Telegram gets "▶️ Short uploaded to YouTube".

### Step 5 — Check it in YouTube Studio, then publish (≈10 min)

1. Open **YouTube Studio ↗**. Check:
   - **Visibility:** Private;
   - **Title, description** (with the source links and `#Shorts`) and **Tags** (Show more);
   - **Altered content: Yes** (the AI label).
2. Visibility → **Public** → Save, then **Check status on YouTube** in the Studio (the row shows *public*). Only if YouTube refuses (locked), publish by hand:
   1. In SignalDesk, **Download MP4** in the video card.
   2. YouTube Studio → **Create → Upload videos** → the MP4. Paste the title, description and tags from the Studio's **YouTube** tab. **Altered content: Yes.** Not made for kids. Visibility **Public** → Publish.
   3. Copy the new video's link (Share → Copy link).
3. In SignalDesk, paste it in **Save link** under the YouTube row. The row shows **On YouTube · public · by hand**; **Check status on YouTube** reads it back as public.
4. After a hand upload, delete the private copy in YouTube Studio so it doesn't clutter the channel.

### Step 6 — Commit and push

```powershell
git add -A
git status          # no .env, nothing under .local
git commit -m "Day 9: YouTube Shorts publishing (connect, upload, AI label, quota guard, hand-upload link)"
git push
```

When CI is green, say **"validate Day 9"**.

---

## API

| Endpoint | Who |
| --- | --- |
| `POST …/channels/youtube/connect` → `{ url }` (Google sign-in) | Owner |
| `GET /api/channels/youtube/callback` (Google sends the browser here) | Anyone with a valid signed state |
| `DELETE …/channels/youtube` (also revokes at Google) | Owner |
| `POST …/packs/{id}/youtube` `{ privacy, publishAt }` | Owner |
| `POST …/packs/{id}/youtube/manual` `{ url }` (a hand upload) | Owner |
| `POST …/packs/{id}/youtube/refresh` (reads privacy back, 1 quota unit) | Owner and editor |
| `POST …/packs/{id}/youtube/extras` (thumbnail + playlist for the recorded video) | Owner |
| `GET …/channels/youtube/playlists`, `PUT …/channels/youtube/playlist` `{ playlistId }` | Owner |

Quota: each upload uses one of the project's 100 daily `videos.insert` calls (uploads have their own bucket); connecting and status checks use a few of the 10,000 daily units. SignalDesk's own limit of 3 a day per workspace keeps a mistake from flooding the channel.

---

## Validate Day 9

- [x] YouTube connected; the token is stored encrypted (Step 3, and the tests)
- [x] One approved Short uploaded to @narasimha-automation (private), with the AI label visible in YouTube Studio (Steps 4–5)
- [x] Title, description links and tags correct (Step 5)
- [x] Made public; the link saved in `publications` (Step 5)
- [x] Telegram confirmation received (Step 4)
- [x] Tests pass, CI green (Step 6)

### Day 9 status note

**Validated 23 Dec 2026 (19:50 IST)** — `edfa850`, CI #26 green; 193/193 tests (also run by Claude before handover), web lint and build clean.

- Google Cloud: Testing, test user, scopes `youtube.upload`, `youtube.readonly`, `youtube`; redirect `http://localhost:8092/api/channels/youtube/callback`.
- Connected as Narasimha Murthy SN | Automation & AI (@narasimha-automation), 7-day sign-in.
- First upload (`nneeHHxSfc4`) checked title, description with sources and `#Shorts`, tags, Science & Technology, English, not for kids, AI use: Yes; Telegram confirmed. It was deleted to retest, and Check status freed the pack.
- Second upload (`WMDF…`): thumbnail in the channel format by Gemini ("ANTHROPIC · SONNET 5.6 / Same price, DOUBLED usage limits / What it means for developers") and playlist "AI Signals: AI News in 60 Seconds"; switched to **public** in YouTube Studio, which YouTube allowed although the project isn't audited yet.
- Added during the day: thumbnail in the channel format (face, label pill, three-line headline, teal pill, mark), playlist picker, Apply thumbnail and playlist, Save link for hand uploads, deleted-video detection, `/privacy` and `/terms`.
- Fixed during the day: wrong claim that API uploads can never be made public (wording now: private first, may be locked); "Upload failed" shown for a deleted video.

---

## The audit (after Day 10)

When `https://signaldesk.narasimhasn.com/privacy` and `/terms` are live:

1. Google Auth Platform → **Branding**: add the home page, privacy policy and terms links.
2. Record 2–3 minutes: Settings → Connect YouTube (show Google's consent screen with both permissions) → Studio → approve a Short → Upload to YouTube → the video in YouTube Studio with its title, description and AI label → Settings → Disconnect.
3. Fill in the [YouTube API Services – Audit and Quota Extension Form](https://support.google.com/youtube/contact/yt_api_form): "Complete a compliance audit to request for additional quota"; project number **110497707711**; one channel (yours), 1–3 uploads a day after your approval; default quota is enough; the recording and the two URLs.
4. When Google approves, set `YOUTUBE_AUDITED=true` in `.env` (and production), restart the API. Uploads can then be public or scheduled.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Google: "Error 400: redirect_uri_mismatch" | The client's redirect URI must be exactly `http://localhost:8092/api/channels/youtube/callback` (Step 1.4); wait a few minutes after saving |
| Google: "Access blocked: SignalDesk has not completed the Google verification process" | Add your account under Audience → Test users (Step 1.2) |
| "Reconnect YouTube to allow playlists" | The connection was made before the playlist permission was added: Google Cloud → Data access → add `.../auth/youtube`, then Settings → Reconnect and tick all three |
| "Thumbnail not set: … forbidden" | The channel isn't allowed custom thumbnails (YouTube Studio → Settings → Channel → Feature eligibility: verify with a phone) |
| "Google sent no refresh token" | Remove SignalDesk at myaccount.google.com/connections, then Connect YouTube again |
| "This Google account has no YouTube channel" | You picked another Google account; pick narasimha.automation@outlook.com |
| "Google ended SignalDesk's YouTube access" | The 7-day Testing sign-in ran out (or was revoked): Settings → Reconnect |
| "the daily limit is used up (quotaExceeded)" | The project's quota resets at midnight Pacific time |
| Deleted the video in YouTube Studio and want to upload again | In the Studio, **Check status on YouTube**: SignalDesk sees that it is gone and shows Upload again (the old record stays in history) |
| YouTube won't let you make it public ("locked") | Possible until the audit passes: publish by hand (Step 5) |
