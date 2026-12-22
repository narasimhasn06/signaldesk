# SignalDesk — Day 5 guide: writer, fact-check and LinkedIn publishing

_Written 22 Dec 2026 · Phase 1 (Echo's morning shift) · Plan reference: [Day 5 in the build plan](../plan/12-day-build-plan.md#day-5--writer-fact-check-and-linkedin-publishing)_

**Goal:** a picked topic becomes a full content pack in under 2 minutes, every claim is tied to a source, and the first real LinkedIn post goes out from your workspace after you approve it.

**Time:** about 50 minutes:

- **Sitting 1 (≈20 min):** Step 1 runs `day5-run.ps1`: build, migration, stack, tests, web, then the content pack for the topic you picked on Day 4 (Claude Sonnet and Opus 5.6). The LinkedIn draft goes to your Telegram.
- **Sitting 2 (≈30 min):** Steps 2–6: connect LinkedIn, test an invented claim, approve and publish, check Dhruvika, commit and push. Then say "validate Day 5".

**Who does what**

- **Claude:** wrote steps 1–9 of the plan (code, tests, script). Nothing was compiled on Claude's side, so Step 1's build is the first compile.
- **You:** run the script, connect LinkedIn, read the post, approve it, commit and push.

> **The post in Step 4 is real and public, under your name.** Read it fully before you approve. Nothing is published without your Approve tap or click.

---

## How it works

1. **Pick → pack.** A Pick (web or Telegram) starts the writer in the background. The pack shows up on the new **Studio** page about a minute later. When the workspace sends cards to Telegram, the LinkedIn draft also arrives there.
2. **Writer.** One Gemini call (JSON answer) uses the topic card, the topic's news items as numbered sources, and the brand profile. It writes:
   - **LinkedIn:**
     - A hook, 3–5 short points and one question.
     - Echo then adds the source links and 3 hashtags, under 1,300 characters.
     - No emoji unless Settings → Writing allows them.
   - **Short script:**
     - 120–150 words: a hook under 3 seconds, three beats and a call to action.
     - 3–4 on-screen headlines for the visual half.
   - **YouTube:**
     - A title under 70 characters.
     - A description with the source links, and tags.
   - **Instagram:** a caption that names the sources, and 5–8 hashtags.

   The links are always the topic's real links, added by Echo, never written by the model. News sites come first; YouTube videos and pages found only by Gemini's search come last. That closes the Day 4 open item.
3. **Fact-check.**
   - A second Gemini call lists every factual claim in the four drafts and matches each one to a source number.
   - The **number check** also runs, with or without Gemini: every figure in a draft (a percentage, a price, a version, a count above ten) must appear in a source.
   - A claim without a source makes the pack **Needs fixes**, and **Approve is blocked** until you edit the claim out. Every save runs the check again.
4. **Approve.** Who can approve depends on the workspace:

   | Workspace | Approve does |
   | --- | --- |
   | Narasimha SN (real, L2, LinkedIn connected) | Publishes the LinkedIn post at once |
   | Narasimha SN before LinkedIn is connected | Stops at **Ready to publish**; **Publish now** appears after you connect |
   | Dhruvika AI Advisory (fictional) | Always stops at **Ready to publish** |
   | Kodu Labs (L1, drafts only) | Always stops at **Ready to publish**; it can't even connect LinkedIn |

   - Only the **owner** can approve, on the web or on Telegram. Editors can edit and regenerate.
   - Any edit after approval withdraws the approval.
   - A pack is never posted twice.
5. **LinkedIn connection.**
   - **Settings → Channels → Connect LinkedIn** sends you to LinkedIn's sign-in. LinkedIn sends you back to the API, which stores your member token **encrypted** (ASP.NET Data Protection; the key ring is in Postgres) and shows it as connected.
   - The token lasts about 60 days. Settings warns 7 days before it runs out.
   - Posts are text-only and public, authored by you (`urn:li:person:…`), through LinkedIn's Posts API.
6. **Links in the first comment (optional).** Settings → Writing → "In a first comment". Echo then posts the links as your first comment right after the post. Default: links at the end of the post.

| Changed from the plan | Why |
| --- | --- |
| A number check runs next to the Gemini fact-check | It catches the commonest invented claim (a made-up figure) even when the model misses it, and it works without a Gemini key |
| Telegram's **Edit on web** replies with a link instead of opening one | Telegram refuses `localhost` addresses on buttons; the button becomes a link button on Day 10 |
| Data Protection keys are stored in Postgres (`data_protection_keys`), not a file | Encrypted tokens survive a rebuilt API container |
| Regenerate on the web waits for the new drafts; on Telegram it runs in the background | A web click can wait a minute; Telegram's buttons must answer at once |

---

## Sitting 1

### Step 1 — Run the Day 5 script (You, ≈15 min)

Start Docker Desktop, close VS Code (it locks a web package during `npm ci`, as on Day 4), then from the repo root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day5-run.ps1
```

| Step | What it does |
| --- | --- |
| 0 | Checks `.env`. It warns, but doesn't stop, if Gemini, Telegram or the LinkedIn client keys are empty. |
| 1–2 | Builds, then adds the migration `Day5Content`: `content_packs`, `drafts`, `claims`, `channel_connections`, `publications`, `content_settings`, `data_protection_keys`. |
| 3–5 | Rebuilds and starts the stack, runs all tests, then web lint and build. |
| 6 | Finds the topic you picked today in Narasimha SN and writes its pack (two Gemini calls). It prints the four drafts, every claim with its verdict, and what Approve would do, then **sends the LinkedIn draft to your Telegram**. |

Options:

- `-NoTelegram`: don't send the draft.
- `-SkipLive`
- `-TopicId <id>`: use another picked topic.

**Reading step 6:**

- **Green claims** have a source, **red** ones don't. If a red claim is true, add its source on the Topics page later; for now, edit it out in Step 3.
- **Yellow `!` lines** are warnings (length, word count, hashtags). They don't block approval.
- **`Approve: ReadyOnly - LinkedIn is not connected yet`** is expected until Step 2.

**If step 1 fails to compile,** paste the first red error into the chat.

---

## Sitting 2

### Step 2 — Connect LinkedIn (You, ≈5 min)

1. `cd web; npm run dev`, open http://localhost:5176 and sign in as the owner. Select **Narasimha SN** in the top-left dropdown.
2. **Settings → Channels → Connect LinkedIn.** LinkedIn's sign-in page opens:
   - Sign in with the LinkedIn account you post from.
   - Allow SignalDesk to use your name and photo, and to **create posts on your behalf**.
3. You land back on Settings with **"LinkedIn connected as …"** and the token's end date (about 60 days out).

If LinkedIn shows "redirect_uri does not match", the app's Auth tab needs `http://localhost:8092/api/channels/linkedin/callback` exactly (Day 2 added it). If it says the scope isn't authorized, check that the app has both **Share on LinkedIn** and **Sign In with LinkedIn using OpenID Connect** under Products.

### Step 3 — Prove an invented claim is blocked (You, ≈5 min)

1. Open **Studio**: the Claude Sonnet and Opus 5.6 pack, or the link the script printed.
2. On the **LinkedIn** tab, add a made-up sentence with a number, for example *"It is also 37% faster than last month's model."*, then **Save and re-check**.
3. You should see all of these:
   - The pack turns **Needs fixes**.
   - The fact-check lists the sentence as **No source** ("37 is not in any source").
   - The box above says **Approval blocked**.
   - The Telegram message updates to "⚠️ 1 claim without a source". Approve there answers "1 claim has no source".
4. Remove the sentence (or **Undo changes** before saving) and save again: the pack is back to **Waiting for approval**.

### Step 4 — Read, approve and publish (You, ≈5 min)

1. Read the LinkedIn post carefully: facts, tone, the three links, the hashtags. Edit anything you'd say differently, and save.
2. Approve **one** way:
   - **Telegram:** tap **✅ Approve** on the LinkedIn draft. The message changes to "🚀 Published … open the post".
   - **Web:** **Approve and publish**, then confirm.
3. Open the post on LinkedIn:
   - Check that the links open.
   - Take a **screenshot for the case study** and save it in `.local\screenshots\day5-linkedin-post.png`.

If LinkedIn refuses the post, the pack shows **Publish failed** with LinkedIn's reason. Paste it into the chat. `NONEXISTENT_VERSION` means `LINKEDIN_API_VERSION` in `.env` needs a newer `YYYYMM`.

### Step 5 — Check the fictional workspace (You, ≈5 min)

1. Switch to **Dhruvika AI Advisory**.
2. On **Topics**, either pick a card or click **Rebuild from latest shift** and then pick one.
3. On **Studio**, open its pack once it appears; reload after a minute if needed.
4. **Approve.** It must stop at **Ready to publish** ("Fictional workspace: no real channel is connected"), and Settings → Channels says fictional workspaces never connect real accounts.

### Step 6 — Commit and push (You)

```powershell
git add -A
git status          # check: no .env, nothing under .local
git commit -m "Day 5: writer, fact-check and LinkedIn publishing"
git push
```

When CI is green, say **"validate Day 5"** and include the LinkedIn post link.

---

## API

| Endpoint | Who |
| --- | --- |
| `GET /api/workspaces/{slug}/packs`, `GET …/packs/{id}` | Members |
| `POST …/topics/{id}/pack` | Owner and editor. Writes the pack for a picked topic, or returns it |
| `PUT …/packs/{id}/drafts/{linkedin\|script\|youtube\|instagram}` `{ title?, body?, comment?, tags?, lines? }` | Owner and editor. New version, re-check |
| `POST …/packs/{id}/regenerate` | Owner and editor |
| `POST …/packs/{id}/approve`, `…/publish`, `…/send` | Owner |
| `GET / PUT …/content-settings` `{ linkPlacement: Body\|FirstComment, allowEmoji }` | Members read, owner changes |
| `GET …/channels`, `POST …/channels/linkedin/connect`, `DELETE …/channels/linkedin` | Members read, owner connects |
| `GET /api/channels/linkedin/callback` | LinkedIn (signed state, 15 minutes) |

**Cost per pack:** 2 small Gemini calls (writer and fact-check), plus 1 more per saved edit (re-check) and 2 per regenerate.

---

## Validate Day 5

- [x] Picking a topic creates a pack with all four drafts (Step 1 and the Studio page)
- [x] A deliberately invented claim is flagged and blocks approval (Step 3)
- [x] LinkedIn connected for the Narasimha SN workspace (Step 2)
- [x] One approved post appears on your LinkedIn with working links; screenshot saved (Step 4)
- [x] Dhruvika (fictional) stops at "ready to publish" with no real channel connected (Step 5)
- [x] Tests pass, CI green (Step 6)

### Day 5 status note

**Validated 22 Dec 2026 (17:15 IST). Gate 1 passed: the first real LinkedIn post went out from SignalDesk.** CI #17 green on `5699fde` (Day 5 code `655f4b7`).

- `day5-run.ps1`: build, migration `Day5Content`, stack, **145/145 tests**, web OK. The pack for "Anthropic releases Claude Sonnet 5.6 and Opus 5.6" was written by `gemini-3.5-flash-lite` with 12 claims, all supported, and sent to Telegram.
- Invented-claim check: "It is also 37% faster than last month's model." was flagged (No source), the pack went to Needs fixes and Approve disappeared; removing it restored Waiting for approval.
- LinkedIn connected (token encrypted, about 60 days). Post published 22 Dec 16:50 via web: https://www.linkedin.com/feed/update/urn:li:share:754110033243207680/. Formatting, hashtags and the three source links (shortened to lnkd.in by LinkedIn) came through.
- Dhruvika: two packs written; Approve stopped at Ready to publish ("Fictional workspace…").
- Fixed while running: `Claim` renamed `ContentClaim` (clashed with System.Security.Claims); saving one draft now re-checks only that draft; naming the outlets is no longer a claim; a draft sent to Telegram again retires the older copy's buttons; gitleaks false positive on `LinkedInClient linkedIn` parameter lists allow-listed.
- Open: the fact-check reads only feed summaries, so qualifiers in the full article can be missed (the 2x usage limit is a holiday promotion for subscribers). Prefer outlets without a paywall. The writer returned a 75-word script (target 120–150): fix before Day 6's voice-over. Gemini verdicts vary between runs.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Step 1: C# compile error | Paste the first red error into the chat |
| Step 6: "no picked topic today" | Tap Pick on a card (Telegram or Topics), or pass `-TopicId` |
| Note "Gemini writer failed …; used the template writer" | The drafts are plain copies of the card. Click **Regenerate** once Gemini answers again |
| Many red claims that are true | The sources' summaries are short. Edit the claim to what the source says, or remove it. Each save re-checks |
| Connect LinkedIn: "Set LINKEDIN_CLIENT_ID…" | Fill both in `.env` (password manager), then `docker compose up -d api` |
| Back on Settings with "The sign-in link expired…" | More than 15 minutes passed, or the API restarted with a new key ring. Click Connect again |
| Publish failed: HTTP 401 | The token was revoked or expired: Settings → Reconnect, then **Publish now** in the Studio |
| Publish failed: HTTP 426 / NONEXISTENT_VERSION | Set `LINKEDIN_API_VERSION` in `.env` to a current version from LinkedIn's versioning page, then `docker compose up -d api` |
| Telegram Approve does nothing | Same as Day 4: check `docker logs signaldesk-api-1 --tail 50` for `Telegram polling started` |

## Get ready for Day 6

Day 6 turns the approved **Short script** into an avatar video:
1. Your cloned voice reads it (ElevenLabs text to speech).
2. A trimmed base clip is lip-synced to the audio (Eleven Lipsync).
3. The result is stored on R2.

Before Day 6:
- Check ElevenLabs credits (Settings → Subscription); a hybrid Short needs about 5,000.
- Check that `.local\base-clips\` still has base-01 to base-03.
