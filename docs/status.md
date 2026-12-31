# SignalDesk — Status log

Newest entry at the top. Each day gets a status note when it is validated.

## Current status

| Day | Topic | Status |
| --- | --- | --- |
| 1 | Repo, skeleton and CI | ✅ Validated 17 Dec 2026 — 40 tests, CI #6 green on `1f964b7` |
| 2 | Accounts and sandboxes | ✅ Validated 21 Dec 2026 — 7/7 services, 48 tests, CI #10 green on `3fdde85` |
| 3 | News radar (ingestion) | ✅ Validated 22 Dec 2026 — 99 tests, 77 stories / 15 sources, CI #12 green on `277cd74` |
| 4 | Topic scoring and topic cards | ✅ Validated 22 Dec 2026 (CI #14) |
| 5 | Writer, fact-check, LinkedIn publishing — **Gate 1** | ✅ Validated 22 Dec 2026 (CI #17) — first LinkedIn post live |
| 6 | Avatar studio | ✅ Validated 22 Dec 2026 (CI #19) — voice + lip-synced hook/close, ~1,900 credits per Short |
| 7 | Split-screen composer and captions | ✅ Validated 22 Dec 2026 (CI #21) — 58.5 s Short with captions and subscribe end screen; Hindi Short for Kodu Labs |
| 8 | Studio: review, edit, regenerate — **Gate 2** | ✅ Validated 22 Dec 2026 (CI #24, `1c8de01`) |
| 9 | YouTube Shorts publishing | ✅ Validated 23 Dec 2026 (CI #26, `edfa850`) — first Short public via the API with channel-format thumbnail and playlist |
| 10 | Instagram Reels, scheduler, deploy — **Gate 3** | 🟡 Part A validated 23 Dec 2026 (CI #28, `23f8ad3`) — first API Reel live with AI label; Part B (deploy) in progress |
| 11 | Employee layer (Echo) | ✅ Validated 25 Dec 2026 — Echo page, stand-up on Telegram and test report by email live; pause tested in code only |
| 12 | Metrics loop, hardening, launch pack | 🟡 Parts A and B validated 26 Dec 2026; Part C (launch pack) in progress |
| 13 | Uploads page, YesterOops, more channels | 🟡 Part A live 27 Dec 2026 (public, Instagram and timed upload still to check); Part B built; Part C planned |

## Open items carried between days

- ElevenLabs: hybrid Shorts on Starter (decided 21 Dec); revisit Creator plan if publishing volume needs it
- Day 10: add the deployed LinkedIn and YouTube redirect URLs; optional Google budget alert on account `0187E8-B103C1-58DC78`
- Day 4: Gemini stories are undated (shown as found now) and GitHub repos are many; rank or trim them in scoring
- Day 5: fact-check reads feed summaries only (fetch the article text); prefer sources without a paywall. Script length: writer now retries under 110 words (Day 6)
- Until Day 10 Part B is live the 06:30 IST shift needs the laptop awake with Docker Desktop running
- YouTube API audit: decided 22 Dec to apply. Form goes in after Day 10 (needs the live privacy/terms pages and app). Until it passes, uploads go up private; YouTube allowed making the 23 Dec upload public in Studio, but may lock others (then publish by hand). Then set `YOUTUBE_AUDITED=true`
- Google sign-in for YouTube lasts 7 days while the app is in Testing: reconnect by 31 Dec

## Log

### 31 Dec 2026 — The 06:30 shift failed; the backup delivered at 06:46

- Most likely cause, reproduced in a test: the search found a page again that Echo had dated back to its real day, more than five days ago. The duplicate check looked only at recent days, the address is stored only once, and so saving the whole shift failed. The check now also looks for the same address at any age.
- The failed shift stayed "running", so the backup waited 15 minutes. A failed shift is now closed at once and tried a second time straight away; if that fails too, the backup tries again every ten minutes or so (six tries a day at most). A failed topic build is tried twice as well.
- Each workspace runs on its own, so a problem in one can't stop the next. The Telegram message gives the database's real reason.
- Text the database can't hold (a zero character, half an emoji) is cleaned before saving.
- A source that isn't sure stays unsure: "The FBI is reportedly investigating" had become "The FBI is investigating". Code now keeps the source's own words when a fact drops such a word, and the writers and the fact-check have the same rule.
- The first draft of the day came back with five objections, each with the right sentence beside it, and left the pasting to the owner. The final editor now gives finished replacement words; Echo puts them in, changes nothing else, and has the draft checked again. Only objections without such words go to the writer.
- The editor sees which part is the title, the text and the comment to pin (it had read the comment as text after the hashtags). For a story that suits LinkedIn only, problems in the unused video texts no longer count against "Ready".
- The Short's cards ran one beat behind the voice: the script had four headlines for three beats, the first about the hook. The writer now gives one headline per beat, and with more than that Echo picks the ones that fit what is said. **417 automated tests.**

### 30 Dec 2026 — Last fixes before the 7-day trial

- **What does the second article add?** (raised by the same LinkedIn reader) Another site now confirms a story only when it has a figure, a name, a quote or an answer given to that site that the first page doesn't have, proven to be in its text. A reworded press release earns nothing; own reporting that quotes the release at length keeps its points. Not caught: a rewrite that invents a detail. Side effect: some real but thin reports lose the 25 points too.
- No more "Say who reports this figure" when the sentence names the one who reports that figure. Every other objection stays.
- Telegram offers a video only when the script, YouTube and Instagram texts are clean, and no credits are spent on one that couldn't be approved.
- Studio: a discarded draft says so and has no render button. **408 automated tests.**

### 29 Dec 2026 — Clean-up, first part

- **Discard** a draft (Studio and Telegram), with "Bring it back". Only while nothing of it is published or scheduled. Discarded drafts leave the stand-up and are folded away in the Studio.
- The stand-up no longer says "approve" for a draft Echo would not post.
- **Cancel both** on a timed upload: Instagram's post is cancelled and the publish time is taken off at YouTube, where the video stays private.
- Telegram warns once when a video that should be public is still private on YouTube 15 minutes later (checked every half hour). Migration `Day13StillPrivate`.
- The YouTube audit switch and its texts are gone (`YOUTUBE_AUDITED` is no longer read): uploads go public without it.
- ElevenLabs cost estimate follows the Creator plan ($22 for 121,000 credits). **395 automated tests.**
- Still to do after the trial: delete video files 30 days after publishing, README, case study and screenshots.

### 29 Dec 2026 — Topics by email (point 3 of the reliability plan)

- After the 06:30 shift the topic cards also go to the owner's email address (Echo page), once a day, with up to 3 tries. An empty morning is said there too. The email links to the Topics page and has no pick button: mail programs open links by themselves.
- Echo page: one address, two switches (topics, weekly report) and "Send today's topics now". Migration `Day13TopicsEmail`.
- Signing in goes back to the page that was asked for, and `?ws=` in a link opens the right workspace. **392 automated tests.**

### 29 Dec 2026 — A reprint is not a second source

- Raised by a reader on LinkedIn: news sites copy the same press release, so two sources can be one. Echo now compares the texts: a report whose text is 40% or more word for word the original's, or another report's, earns no confirmation points, and the card says which site it repeats. A release told again in new words is not caught.
- Clearer last line on Telegram for a draft Echo advises against. **391 automated tests.**

### 29 Dec 2026 — Three taps on Telegram (point 2 of the reliability plan)

- Pick the topic, approve the text, approve the video. Approving the text schedules LinkedIn for the next free day at 12:00 and starts the video when the final editor said the topic suits a Short; the finished video arrives in Telegram, and approving it schedules YouTube (public) and Instagram for the next free evening at 18:00. One post a day per channel. Buttons for "Post now", "Without video"/"With video" and an undo for each step. Times: `Content__LinkedInAt`, `Content__ShortAt`.
- A draft Echo advises against has no approve button on the phone, and an old button is refused. A video can only be approved from its own message, never a newer one unseen.
- "perplexity" (the measure) no longer counts as the company Perplexity; research that only researchers can use rates lower; the main point must be the news itself, with "preliminary" kept.
- LinkedIn posts: 3 or 4 points of at most 20 words, at most one date, under 800 characters.
- **389 automated tests.**

### 28 Dec 2026 — Morning shift fixed

- First scheduled YesterOops video went public on YouTube and Instagram at 09:00.
- Narasimha SN got no topics: n8n's request was cut off after the first two workspaces, its retry too, and the 06:45 backup only looked whether any shift had run. The run now goes on without the caller, one at a time, real workspaces first; the backup runs each workspace that was missed; problems go to Telegram.
- The half-finished shift broke the Today page. An unfinished shift now shows as Running or Interrupted, is closed by the next one and doesn't count as done; a page that breaks keeps the menu.
- Uploads: **View details** on a published video (and on an approved card) shows every text read only, with copy buttons; the comment to pin comes first. A video YouTube will make public later reads "scheduled", not "private".
- Topics: a story found by search takes its date from the page itself, and older news is left out; without a date it gets half the recency points and says so. Echo now first writes down the source's main point, proven by a quote, and every card is checked against it.
- Topics: an announcement and the reports about it are joined into one card once their pages have been read; a story whose pages are all over a week old is left out.
- Studio: the rewrite box has several lines and takes 2,000 characters. Drafts no longer keep stray letters of another alphabet, and a plan told as done fails the fact-check.
- Fact-check: a draft that comes back without any claim is checked again on its own; if nothing comes back twice, the pack is not "Ready" and says so.
- `scripts\upload.ps1 <folder>` sends finished projects from the PC to Uploads. The card now takes its playlist from the text file.
- Better drafts: `gemini-4-hydrogen` writes the drafts and topic cards, `gemini-4-neon` is the final editor for every pack (the everyday model still reads and sorts the news). Its objections block approval like unsupported claims, Echo corrects them up to twice, and without the editor's yes a pack is not "Ready". It also says whether a topic is worth posting and suits a Short. Live test on real mistakes: `scripts\quality-check.ps1`. First live run, 28 Dec: 12 of 12 test drafts judged right, 2 of 3 drafts written from scratch ready, the third stopped for one line in its Short script.
- Writing, rewriting and rebuilding topics go on when the browser's connection drops; a pack left half-written by a restart is written again after 20 minutes.
- Studio answers within a minute ("Echo is still working on this") and picks up the result, because the hosting cuts longer requests off. The editor no longer sees the list of sources without its links. Approve on Telegram refuses a pack that Echo advises against; the Studio asks again and names the reasons.

### 27 Dec 2026 — Day 13 Part B live

- YesterOops workspace connected to its own YouTube and Instagram. Google needs the account as a test user. Meta: the account was added to the portfolio, invited as an Instagram Tester, and shared through "Generate token" with both accounts ticked; the token already on the server then covered both.
- Fixed: the title marked "← CHOSEN" in a text file is taken without its score and mark; a sign-in message no longer shows in another workspace.

### 27 Dec 2026 — Day 13 Part B built

- Settings → Add a workspace: one per channel, with its own YouTube, Instagram, uploads, calendar and numbers. Without the news shift it shows only Uploads, Calendar, Metrics and Settings, collects no news and sends no stand-up or weekly report.
- Instagram accounts are picked from the list Meta gives for the system-user token; a separate token is possible. An account can be connected to one workspace only.
- Google's sign-in now always asks which account to use.
- Seeding leaves added workspaces alone. Migration `Day13Workspaces` adds `workspaces.news_shift`. 354 tests, outside services simulated.

### 27 Dec 2026 — Day 13 Part A built

- Uploads page: drop a project folder or files, the card fills in from the text file, one approval sends the video to YouTube and Instagram, now or at a time. Plan: `plan/day-13-uploads.md`.
- Files go from the browser straight to R2 with a one-hour link, so the bucket needs the CORS rule in the plan. The CSP now allows `*.r2.cloudflarestorage.com` for this.
- A YouTube video with a time goes up at once as private and YouTube makes it public itself; Instagram waits in the scheduler. Echo's own figures leave uploads out; Calendar and Metrics show them.
- Migration `Day13Uploads` adds the table `uploads`, `upload_id` on `publications` and `scheduled_posts`, and `publish_at` on `scheduled_posts`; `pack_id` becomes optional. 351 tests, outside services simulated.
- First live upload worked except the thumbnail: YouTube keeps one for a Short only after processing the video. It now waits for that (checked every 30 seconds, up to a day) and can be sent again from the card. Migration `Day13Thumbnails`.

### 26 Dec 2026 — Day 12 Parts A and B validated, Part C started

- Live checks: test alert on Telegram, services list, LinkedIn paste on two real posts, 08:00 reading, trend lines, backup made and restored (Postgres 18).
- First morning without a card: 39 new stories, 10 topics read, none reached trust 80, 5 under "Needs a look". The log now records such a morning.
- Two different code repositories are never joined into one topic; the calendar shows when a Short went public; the Activity page uses plain sentences.
- README and case study written. 324 tests.
- Ready for the YouTube API audit: YouTube's numbers are shown as given and stay out of totals, engagement and topic scoring; they are deleted on Disconnect, when a video is gone, and after 30 days without permission. The upload shows the channel and what is added. Privacy page updated. 326 tests, no migration.
- 27 Dec, search fix: nothing passed the trust limit on 26 and 27 Dec because the search for other reports used addresses the model typed instead of the links Google Search returned. Now one search per story (at most 6 per build, `Topics__SearchCandidates`), Google's own links, papers linked in an article are followed, journals and universities are known, and a topic picked below the limit is searched again. The writer and the fact-check keep a figure with the group it was measured on; long pinned comments are shortened at a sentence. 328 tests, no migration.
- 27 Dec, GitHub check: `binkljinokef/anthropics-skills`, a 15-hour-old copy with 11 stars and no skill in it, got the full 35 points for an original source and became a picked topic (not published). Now `RepositoryTrust` gives 0 to 35 points by owner, age, stars and size, and says why on the topic card; copies with a borrowed name and nearly empty projects are dropped when the news is collected. No key needed. 343 tests, no migration.
- Every pack now has a comment to pin under its Short and Reel: written and fact-checked with the drafts, copied from the Studio, sent to Telegram once the video is public. YouTube and Instagram have no way for an app to pin it.
- Key figures on the video cards show their unit ("23 GiB").
- Walkthrough video public on YouTube: https://youtu.be/SQ6li9jQ6_A (1:55, chapters, subtitles). Launch texts are in the "SignalDesk Launch Pack" doc.
- Day 13 agreed: Uploads page, YesterOops workspace, adding channels (`plan/day-13-uploads.md`). Starts after the launch.

### 25 Dec 2026 — Day 12 Part B built

- Safe retries, circuit breaker and call log around all eight outside services; alerts on Telegram; Activity page; site rules; advice check; LinkedIn paste box and reminder; tested backup script. Guide: `day-guides/day-12.md`.
- Migration `20261226120000_Day12Hardening` adds the table `provider_calls`, two columns on `topic_settings` and one on `publications`. 321/321 tests, outside services simulated.

### 25 Dec 2026 — Day 12 Part A built

- Metrics page, daily reading of YouTube and Instagram, LinkedIn's numbers typed in, weekly scoring review with limits. Guide: `day-guides/day-12.md`.
- Fixed from the Day 11 check: a private Short no longer counts as published, "Apply thumbnail and playlist" is no longer logged as an upload, and Shorts scheduled in YouTube Studio appear under Next.
- Migration `20261226060000_Day12Metrics` adds four tables, `publications.public_at` and two columns on `topic_settings`; tested on a database with rows. 290/290 tests. The channels were simulated.

### 25 Dec 2026 — Day 11 built

- Echo page (profile, KPIs, stand-up, timesheet, shift log, settings), stand-up at 18:00 on Telegram, weekly report through Brevo, pause and resume, L3 rules (off). Guide: `day-guides/day-11.md`.
- Every AI call now counts its tokens for the task it belongs to (`work_entries`, `cost_entries.work_entry_id`). Costs from before today show as one line per recording.
- Differs from the plan: L3 gives 30 minutes' notice and posts at most once a day; views, engagement and followers come with Day 12's metrics; "top post" waits for them too.
- Migration `20261225150000_Day11Echo` only adds tables and empty columns; tested on a database with rows. 274/274 tests.

### 25 Dec 2026 — First live run of the trust score, two fixes

- First real run: 61 topics, 1 card (trust 85), 1 under "Needs a look" (75).
- Card text could land on the wrong story when Gemini left a topic out and renumbered the rest (seen in the 06:30 cards). Answers are now matched by the headline they repeat, never by number alone.
- A fact that says more than its quote is replaced by the source's own words; conditions need a quote too; "own figure" is only for measured results.
- Echo follows the links inside a report to find the maker's own page, instead of relying on a search for it.
- README badges, pictures and link addresses no longer count as facts; at most 3 of the 10 topics read are plain GitHub repositories.
- Only the maker's own site counts as the original source, and a page that never names the maker counts for nothing (a rival's page had lifted one topic to 90).
- A second check corrects card wording that twists a proven fact; topics without a depth rating are asked for again.
- First pack from the new pipeline (Things and MCP): Ready at once, facts correct, but written like release notes and without the privacy caveat. Echo now has style rules, puts what happens to the user's data first among the conditions, and checks who does what.
- 254/254 tests.

### 25 Dec 2026 — Trust score and self-checking live (`632610a`)

- Echo opens the source pages in full (respects robots.txt, public addresses only) and keeps only facts whose quote is in the page word for word.
- Trust score 0-100: original source 35, confirmed elsewhere 25, facts match 25, outlet record 10, no contradictions 5. It says how well a story is backed up, not the chance that it is true. An official page alone reaches 75 at most, so a card needs an independent report too.
- Cards need trust 80 and interest 50 (Settings, Topic scoring). Up to 20 points below the trust limit goes under "Needs a look" on Topics; lower is hidden. A day can have no cards.
- Drafts are written from proven facts, checked against the full pages (benefits, advice, links, whose figure it is) and corrected by Echo in up to 2 rounds. Studio and Telegram say Ready or Check this.
- Also: times in IST, credit estimate learns from measured renders, missing card text is asked for again, daily channel check with a Telegram warning.
- Migration `20261225100000_Day11TrustScore` tested on a database with existing rows. 237/237 tests. Gemini was simulated in the tests: check the first real run.

### 23 Dec 2026 (22:50 IST) — Day 10 Part B paused after Step 2

- Done: Neon project `signaldesk` (Postgres 17, Singapore, direct connection); `day10-deploy-prep.ps1` added the generated values to `.env`, copied the laptop database to Neon (3 workspaces, 4 packs, 3 channel connections, 12 migrations), pushed base-01..03 and 3 music tracks (282 MB) to R2, and wrote `.local/render.env` (48 variables; delete after pasting into Render).
- Part B code is on the laptop, not yet committed.
- Next: move accounts to narasimha.automation@outlook.com (checklist doc, GitHub, Vercel, Render first), then Part B Step 3 (Render) onward.

### 23 Dec 2026 (20:40 IST) — Day 10 Part A validated

- Instagram: Connect Instagram checks the system-user token from `.env` (Unified login) and stores it encrypted; Reels publish through the Graph API (REELS container → status poll → `media_publish`), with the channel-format thumbnail as cover, `is_ai_generated=true` (AI info label), and a check of the 24-hour publishing limit first. Permalink saved in `publications`; Telegram confirmation.
- Scheduler: `scheduled_posts` table; LinkedIn (approve and schedule), YouTube (upload later) and Instagram (publish now / schedule). Runs in the API every 30 s, checks approvals again at the time, never retries a cut-off post blind.
- Calendar page: week view per channel with cancel. Deferred: drag-to-reschedule and best-time suggestions (Day 12 metrics).
- @narasimha.automation already had 2 Reels and 19 followers, so the "post a few by hand" item is closed.
- Validated: CI #28 (`23f8ad3`), 201/201 tests; first Reel published through the API at 20:28 (instagram.com/p/DhS5eAwNlD8) with caption, channel-thumbnail cover and the "AI content" label.
- Part B decided: everything on one Render web service (1c-2g, $25/month, Singapore), Neon (Singapore) with the laptop database copied over, Vercel for the web app, shift timer inside the API instead of n8n. Guide: `day-guides/day-10-deploy.md`.

### 23 Dec 2026 (19:50 IST) — Day 9 validated

- YouTube: Connect YouTube (Google sign-in, refresh token encrypted, revoked on Disconnect), upload of the approved Short with title, description (+ `#Shorts`), tags, category, language and the altered/synthetic content label; link saved in `publications`; Telegram confirmation; at most 3 API uploads per workspace in 24 hours; Check status on YouTube.
- Uploads go up private; the 23 Dec Short was made public in YouTube Studio (YouTube allowed it before the audit). If YouTube locks one, publish by hand and paste the link (Save link); scheduling stays off until the audit.
- Validated: CI #26 (`edfa850`), 193/193 tests. Next: Day 10, Instagram Reels, scheduler and deployment (Gate 3).
- Thumbnail in the channel's format (face, label pill, three-line headline, teal pill, mark; Lato, or Noto for Hindi/Kannada) and a chosen playlist ("Playlist for Shorts" in Settings) are applied after each upload; "Apply thumbnail and playlist" fixes earlier or hand-uploaded videos. Needs the extra `youtube` scope and one reconnect.
- Public `/privacy` and `/terms` pages for the audit. Shorts may be up to 3 minutes (the plan said 60 s).
- Claude now compiles and runs the full test suite in its own workspace before handover (.NET 10 SDK + Postgres there; package DLLs from the laptop's last build).

### 22 Dec 2026 (22:10 IST) — Day 8 validated (Gate 2)

- Studio: per-channel approval (the LinkedIn post, and the Short separately, tied to one finished Short), version history with a changes view and restore, rewrite one draft with an instruction, character counters, LinkedIn preview, render cost estimate before confirming, Ask the owner to approve.
- Checked by hand: Dhruvika edit/rewrite/restore/approve; Narasimha SN Short approved while its LinkedIn post stayed published; viewer read only; Telegram Regenerate reply rewrote the post. 171/171 tests; CI #24 green.
- Next: Day 9, YouTube publishing (decide on the YouTube API audit first).

### 22 Dec 2026 (20:00 IST) — Day 7 validated

- Finished Shorts for all three workspaces: Narasimha SN (face + cards, 58.5 s), Dhruvika (voice only), Kodu Labs (Hindi). Re-compose costs no ElevenLabs credits. 167/167 tests; CI #21 green.
- Open: add music tracks; confirm the Hindi card fix on a re-composed Kodu Labs Short.
- Next: Day 8 — Studio review, edit, regenerate (Gate 2).

### 22 Dec 2026 — Day 7 built

- Composer: intro card, face clips (hook and close) with the workspace bar, one headline card per body beat, end card; word-by-word captions with the spoken word highlighted; music bed at −24 dB; loudness −14 LUFS; one ffmpeg encode; Short + thumbnail in R2.
- Starts automatically when a render is ready; Re-compose redraws the cards without ElevenLabs calls.
- Kodu Labs: Short language Hindi; the render translates the script with Gemini first.
- Next: run `day7-run.ps1`, watch the Short on a phone, re-compose, then the Kodu Labs Hindi Short.

### 22 Dec 2026 (18:35 IST) — Day 6 validated

- Narasimha SN Short rendered from a 133-word script: 5.7 s hook and 2.7 s close lip-synced to the base clip, 45 s body voice, all in R2; measured 1,894 credits (lip-sync rate corrected to 135/s). Dhruvika voice-only render (769 credits). Forced failure alerted on Telegram. 156/156 tests; CI #19 green.
- Next: Day 7 — split-screen composer and captions.

### 22 Dec 2026 — Day 6 built

- Avatar studio on ElevenLabs instead of HeyGen (the Day 2 hybrid decision): cloned voice for hook, body and close; Eleven Lipsync re-mouths a base clip for the hook and close; files in R2; cost entries per call plus measured credits; one retry then Failed + Telegram alert.
- Dhruvika and Kodu Labs are voice only (library voices); no stock presenter.
- Writer retries when the script is under 110 words; Short script, YouTube and Instagram drafts stay editable after the LinkedIn post is published.
- Next: run `day6-run.ps1`, lengthen the Claude pack's script, render with `-Render`, then the Dhruvika and forced-failure checks.

### 22 Dec 2026 (17:15 IST) — Day 5 validated, Gate 1 passed

- First real LinkedIn post from SignalDesk (Claude Sonnet/Opus 5.6), approved on the web after an invented-claim test blocked approval as designed. Dhruvika stops at ready to publish. 145/145 tests; CI #17 green.
- Fixes during the run: ContentClaim rename, per-draft re-check, outlet names not counted as claims, Telegram resend retires old buttons, gitleaks allowlist for `LinkedInClient linkedIn`.
- Open: fact-check against full article text (not only feed summaries); prefer non-paywalled sources; script length 120–150 words before Day 6; consider editing the live post to say the doubled limit is a holiday promotion.
- Next: Day 6 — avatar studio (script to avatar video).

### 22 Dec 2026 (16:40 IST) — Day 5 code written

- Content packs: a Pick queues the writer (one Gemini JSON call) for a LinkedIn post, a 45–60 s Short script with 3–4 headlines, YouTube title/description/tags and an Instagram caption. Echo adds the real source links (news sites first, video and search-only links last) and hashtags itself.
- Fact-check: a second Gemini call matches every claim to a numbered source, and a number check (works without Gemini) flags any figure not in a source. An unsupported claim blocks approval until edited out; every save re-checks.
- Approval and publishing: owner only, web or Telegram (Approve / Edit on web / Regenerate). L1 and fictional workspaces stop at ready to publish. LinkedIn OAuth (openid, profile, w_member_social) stores the member token encrypted with Data Protection (key ring in Postgres); Posts API text post as the member; optional links in a first comment; never posted twice.
- Web: Studio page (drafts with versions, issues, claims, sources, approve/publish), Settings → Channels and Writing. Tests: pack schema, number check, escaping, publish rules, token round trip, invented-claim block, roles, L1, LinkedIn connect + publish against a fake LinkedIn, Telegram approve.
- Next: `scripts\day5-run.ps1`, then guide Steps 2–6.

### 22 Dec 2026 (15:35 IST) — Day 4 validated

- `day4-run.ps1` all green: 118/118 tests; live shift for Narasimha SN gave 6 cards with 2–3 working links each, sent to Telegram. Pick and Skip from Telegram showed on the Topics page. CI #14 green on `9e28186`.
- Fixed during the run: merged duplicate stories keep the other sites' links (`news_items.also_urls`, migration `Day4AlsoUrls`).
- Open: live owner-only check with a second Telegram account; rank news sites above YouTube/aggregator links in Day 5.
- Next: Day 5 — content pack from the picked topic (Claude Sonnet/Opus 5.6).

### 22 Dec 2026 (14:45 IST) — Day 4 code written

- Topics: after every shift the API embeds the last 48 h of news (`gemini-embedding-001`, 768 numbers in `news_items.embedding`), groups stories by meaning (cosine ≥ 0.80; headline words without Gemini), scores each topic 0–100 (recency, sources, Gemini-rated depth, audience fit, novelty; weights per workspace) and writes cards for the top 6, preferring topics with 2+ links.
- Telegram: cards with Pick / Skip / Combine after the 06:30 scheduled shift (Narasimha SN by default); taps arrive by long polling locally, `POST /api/channels/hooks/telegram` with the secret header once deployed; only the owner chat id may act, others are refused and logged.
- Web: Topics page (score breakdown, links, Pick/Skip/Combine, rebuild, send), Settings → Topic scoring. New tests: clustering of three copies, novelty penalty, scoring, card text, owner-only webhook, decisions and settings.
- Next: `scripts\day4-run.ps1`, then guide Steps 2–4.

### 22 Dec 2026 (14:40 IST) — Day 3 validated

- All 5 checks ticked in `day-guides/day-03.md` (full status note there). n8n "Echo morning shift" and "Echo error handler" published; first scheduled run tomorrow 06:30 IST.
- Next: Day 4 — topic scoring and topic cards (Gemini embeddings, scoring, Telegram Pick / Skip / Combine by 07:30 IST).

### 22 Dec 2026 (14:12 IST) — Day 3 script all green

- `day3-run.ps1`: build OK, migration `Day3Radar` (fix: `banned_topics` gets default `'{}'` so existing brand profiles migrate), **99/99 tests**, web OK, n8n: 3 credentials + 2 workflows imported.
- Live shift `narasimha-sn`: **15/15 sources OK**, 77 stories in the last 48 h, 0 duplicate links. Gemini grounded search now asks to search first, retries in prose, and can build stories from grounding supports (first run had answered JSON from memory with no sources).
- Next: guide Steps 2–4 (publish n8n, check pages, commit, push).

### 22 Dec 2026 (14:30 IST) — Day 3 code written

- News radar: tables `sources`, `news_items`, `shifts` (+ `brand_profiles.banned_topics`); collectors for RSS/Atom, Hacker News (official API), GitHub search (new LLM / agent repos) and Gemini grounded search (only stories whose link matches a real Google Search source); link canonicalisation, near-duplicate titles (Jaccard ≥ 0.6 within 72 h), 48-hour / sponsored / banned-topic / not-AI filters; a failing source stops only itself.
- API: `POST /api/shifts/start` (n8n, `X-Echo-Key`), owner `POST /api/workspaces/{slug}/shifts`, `GET .../shifts`, `GET .../news`, sources CRUD. Web: Today shift card, News page, Settings → News sources + Banned topics.
- 15 default sources per workspace, feed addresses checked today. Anthropic, Meta AI and Microsoft have no working feed, so grounded search covers them; VentureBeat's feed has stalled since Aug 2026, so Ars Technica is used instead.
- n8n: "Echo morning shift" (06:30 IST cron → API) and "Echo error handler" (Mailpit email + Telegram); credentials made from `.env` by the script.
- New tests: radar rules (canonical URLs, title similarity, filters, dedupe, feed parsing, grounded matching) and a full shift against a fake web with one broken feed. Web type-check, lint and build pass; C# not compiled yet (no .NET SDK on Claude's side).
- Next: `scripts\day3-run.ps1`, then guide Steps 2–4.

### 21 Dec 2026 (20:05 IST) — Day 2 validated

- All 11 checks ticked in `day-guides/day-02.md` (full status note there). Keys imported into the browser password manager (15 entries) with `scripts/export-keys-for-browser.ps1`; import CSV deleted.
- Next: Day 3 — news radar (RSS + Gemini grounded search, 06:30 IST). Bring any favourite AI news sources.

### 21 Dec 2026 (20:00 IST) — CI #10 green

- `3fdde85` (gitleaks fix): CI #10 green on api, web, stack, secrets. Ready for "validate Day 2".

### 21 Dec 2026 (19:55 IST) — CI #8: gitleaks false positive

- Commit `deda663` pushed; api, web, stack green; **secrets** failed: the default `linkedin-client-id` rule matched an options parameter list (type and parameter names) in `IntegrationStatus.cs` line 13 — not a key. CI #9 then flagged the notes that quoted it. Fix: allowlist with `regexTarget = "line"` in `.gitleaks.toml`, fingerprints in `.gitleaksignore`, notes reworded. No secret was exposed.

### 21 Dec 2026 (19:46 IST) — Step 10.2 full check green

- `day2-check.ps1`: Gemini OK (3 sources), ElevenLabs key OK (skip = no credits spent), Telegram OK, Instagram OK, R2 OK, API status **7 of 7 configured**. Secret scan of files to commit: clean.

### 21 Dec 2026 (19:42 IST) — Step 10.1 build + tests green

- `day1-run.ps1` all green: Day 2 C# compiled first time, API image rebuilt, **48/48 tests passed**, web lint 0 / build OK. (First attempt failed with a Docker BuildKit "rpc error … EOF" right after Docker Desktop started; a plain re-run fixed it.)
- Next: 10.2 full check (API should report seven services configured), commit, push, CI.

### 21 Dec 2026 (19:28 IST) — Step 8 R2 done · Sitting 2 complete

- Bucket `signaldesk-media`, custom domain `media-signaldesk.narasimhasn.com` active, scoped token in `.env`; test upload readable at the public URL. (Check script now also verifies Docker is running and keeps the aws-cli output out of the summary.)
- Next: Sitting 3 — Step 10 build + 48 tests, full check, commit, push, CI; then "validate Day 2".

### 21 Dec 2026 (19:05 IST) — Step 7 Instagram done

- `day2-check.ps1 -Only instagram`: OK — @narasimha.automation (17841410735826409) via SignalDesk System User token; publishing allowed (0/100 in 24 h). Next: Step 8 Cloudflare R2.

### 21 Dec 2026 (18:58 IST) — Instagram switched to the Unified-login token

- @narasimha.automation added to the Narasimhasn portfolio; system-user token generated (never expires).
- Code: `InstagramOptions` now needs `INSTAGRAM_ACCESS_TOKEN` + `INSTAGRAM_USER_ID` (Meta app id/secret optional); docker-compose, `.env.example`, `.env` (user id + Meta app id prefilled), status rule + 1 new test (now 48 expected), check script reads the token from `.env`. Not compiled yet.

### 21 Dec 2026 (18:25 IST) — Step 7 Instagram: Meta flow changed

- New Meta apps get only **Unified login** (business portfolio required → Narasimhasn). Login configuration `1472219468431041` (system-user token, never expires) created; redirect URL saved. SignalDesk will store one long-lived token instead of an Instagram OAuth app id/secret — code, check script and Day 2/Day 10 guides to be updated once the token works.

### 21 Dec 2026 (17:40 IST) — Step 6 Google/YouTube

- Project `signaldesk-518411` (owner narasimha.automation@outlook.com, the channel owner): YouTube Data API v3 enabled, consent screen in Testing, Web client "SignalDesk local" with the localhost YouTube redirect; `GOOGLE_CLIENT_ID/SECRET` in `.env`. Next: Step 7 Instagram.

### 21 Dec 2026 (17:00 IST) — Step 5 LinkedIn app

- SignalDesk Company Page + developer app (id 264669903) created and verified; both products added; local redirect URL saved. Details in `setup-accounts.md`.

### 21 Dec 2026 (16:25 IST) — Decided: hybrid Shorts on Starter

- Format: **hybrid Short** — lip-synced face only for the hook (~10 s) and close (~5 s), cloned voice over visuals in between (~5,000 credits each). Stay on Starter; move to Creator later only if volume needs it. Lip-sync test video approved. Step 4 done; next Step 5 LinkedIn.

### 21 Dec 2026 (16:25 IST) — Lip-sync test passed (Step 4.4)

- Voice v3 + Eleven Lipsync on `base-02-15s.mp4`: completed in ~90 s, output 1080×1920 24 fps, mouth looks natural on frame check. **4,172 credits** (≈270 credits per second of video). Credits used this month now ~11,060 of 30,530.
- Cost model and hybrid-Short option written into `setup-accounts.md`; plan decision (Starter vs Creator, hybrid vs full talking head) due before Day 6.

### 21 Dec 2026 (16:15 IST) — Presenter voices chosen (Step 4.3)

- ElevenLabs API key `signaldesk` (restricted) works: Starter plan, 6,888 / 30,530 credits used. Check script now lists library voices too (`voice_type=non-default`).
- Voices in collection NM-Collections: Dhruvika AI Advisory = Raju `3gsg3cxXyFLcGIfNbM6C` (English, Indian); Kodu Labs = Viraj `CN3wrf4wja2qO5yPhs0E` (Hindi) + Sushant R `dpt1m3zwZwMGSVaWVR5I` (Kannada). Own clone: `99S8Az8ZETlmuUpFeDdW`.
- Next: Step 4.4 lip-sync test.

### 21 Dec 2026 (15:40 IST) — Step 3 Telegram done · Sitting 1 complete

- Bot **Echo (SignalDesk)** created (separate from GrowthDesk Alerts); token + owner chat id in `.env`; hello message received 15:33.
- Bot picture: `docs/brand/echo-avatar.png` (SignalDesk signal mark, 640×640, full-bleed for Telegram's circle crop).
- Next: Sitting 2 — Step 4 ElevenLabs API key + lip-sync test (voice `99S8Az8ZETlmuUpFeDdW`, base-02), then LinkedIn, Google/YouTube, Instagram, R2.

### 21 Dec 2026 (15:08 IST) — Step 2 Gemini done

- `day2-check.ps1 -Only gemini`: OK, gemini-3.5-flash-lite, 4 grounded sources. Budget alert form on account `0187E8-B103C1-58DC78` reached (optional). Next: Step 3 Telegram.

### 21 Dec 2026 (15:00 IST) — Gemini billing on (prepay)

- SignalDesk AI key now Tier 1 · Prepay on billing account `0187E8-B103C1-58DC78`; ₹1,000 prepaid (minimum), auto-reload off, so spend is capped by the balance. Budget alert failed because the console page was on the old, closed account (`01B1A8…`, n8n project); optional to redo on the new account.

### 21 Dec 2026 (14:50 IST) — Gemini: 2.5 models closed, billing needed

- New key gets 404 "no longer available to new users" on gemini-2.5-flash and gemini-2.5-flash-lite. Switched to `gemini-3.5-flash-lite` (code default, docker-compose, .env, .env.example, check script, setup-accounts). Grounding on Gemini 3 is paid-tier only (5,000 grounded prompts/month free), so billing + ₹500 budget alert are back on. Check script gained `-ListModels`.

### 21 Dec 2026 (14:40 IST) — Gemini billing not needed yet

- Checked: Google AI Pro subscription does not cover Gemini API keys; but gemini-2.5-flash has Search grounding free (500 RPD). Decision: free-tier key, no billing for now. Day 2 guide Step 2 updated.

### 21 Dec 2026 (14:25 IST) — Voice clone chosen (Step 1 done)

- Two Instant Voice Clones compared; chosen: `Narasimha (SignalDesk) v3`, voice id `99S8Az8ZETlmuUpFeDdW` (sample from base-03, cleaned). v2 (`EKDCbY6P0c7Ru4uvugYj`, from base-02) not used.
- Step 1 complete: base clips + voice clone. Next: Step 2 Gemini, Step 3 Telegram.

### 21 Dec 2026 (14:10 IST) — Original base clips checked

- 9 originals, all 1080×1920 at ~30 fps. New blue-shirt clips: base-01 (68 s), 02, 03, 04; base-05…09 are the originals of the earlier white-polo clips.
- Use: base-01/02/03 (blue, steady), base-07 (white, steady); base-06 and base-08 after trimming (hand gestures / end). Skip: base-05 (low angle, close), base-09 (camera moves, head cut off). base-04 usable but framed far.
- New voice sample from the original base-02: `.local/voice-samples/voice-sample-v2-base02.mp3`.

### 21 Dec 2026 (13:15 IST) — Base clips reviewed

- 7 clips + 5 photos in `.local/base-clips/`. All clips are 478×850 (sent through a sharing app that compressed them), not 1080p; originals needed.
- Usable after trimming: base-01, base-02, base-05 (white polo, glasses, seated). Redo or drop: base-03/base-04 (camera moves, low angle, head cut off), base-06 (40 s, too short, far away), base-07 (sleeveless vest, moves toward the camera).
- Photos are not used by Eleven Lipsync, and they don't match the clips' look (no glasses, different beard and shirt).
- Voice sample made for the Instant Voice Clone: `.local/voice-samples/voice-sample-base02.mp3` (107 s, 192 kbps, mono).

### 20 Dec 2026 (12:40 IST) — Day 2 Sitting 1 started

- Checked: no Day 2 keys in `.env` yet, no base clips; Day 2 code (Step 9) still uncommitted and not compiled.
- Claude appended the empty Day 2 key block from `.env.example` to `.env` (old `.env` backed up to `.local/env-backup-before-day2`) and created `.local/base-clips/`.
- Next: Step 1 base clips + voice clone, Step 2 Gemini, Step 3 Telegram.

### 19 Dec 2026 (23:55 IST) — Avatar route changed to ElevenLabs

- Decided: no HeyGen. ElevenLabs (existing Starter plan) does the voice clone and text to speech, and **Eleven Lipsync** re-mouths 3–4 base clips he records once. Fictional presenters (Dhruvika, Kodu Labs) get AI-generated base clips on Day 6.
- Claude changed the uncommitted Day 2 code: `HeyGenOptions` → `ElevenLabsOptions` (`ELEVENLABS_API_KEY`, TTS model `eleven_multilingual_v2`, lip-sync model `eleven_lipsync_v1`), status endpoint, tests, docker-compose, `.env.example`, gitleaks allowlist, README.
- `scripts/day2-check.ps1`: HeyGen section replaced by `-Only elevenlabs` (`-ListVoices`; `-VoiceId <id> -BaseClip <mp4>` runs a real voice + lip-sync test and prints the credits it used).
- Day 2 guide: Step 1 is now "record base clips + voice clone", Step 4 "ElevenLabs key, presenter voices, lip-sync test"; validate list and troubleshooting updated. Plan doc Days 2, 6 and 7 updated to match.

### 19 Dec 2026 (23:20 IST) — Instagram account ready

- Created @narasimha.automation (Creator, separate from YesterOops) and added it to the @narasimha-automation YouTube links.
- Day 2 still in progress: Step 9 code written but not yet built or committed; his Steps 1–8 next.

### 17 Dec 2026 (20:30 IST) — Day 2 guide and code written

- `day-guides/day-02.md` written after checking each provider's current docs. Changes from the plan: Instagram uses **Instagram Login** (no Facebook Page; `INSTAGRAM_APP_ID/SECRET`), Gemini needs **billing on** for Search grounding on Gemini 3 (default model `gemini-2.5-flash`), HeyGen API runs on a **separate prepaid wallet**, R2 domain is **`media-signaldesk.narasimhasn.com`**, and YouTube uploads stay **private until an API audit**.
- Step 9 done by Claude (not compiled yet): typed settings for all seven services, `GET /api/integrations/status` (owners only), 7 new tests, `scripts/day2-check.ps1`, `docs/setup-accounts.md`, Day 2 names in `.env.example` and `docker-compose.yml`.
- Next: Sitting 1 — Step 1 base clips + voice clone, Step 2 Gemini, Step 3 Telegram.

### 17 Dec 2026 (19:45 IST) — Day 1 validated

- Screen checks passed, including the demo viewer (Viewer badge, Dhruvika + Kodu Labs only) after quoting the `#` password in `.env`.
- GitHub: `d080cdd` → `5260e97` (Dependabot SDK 11 PR merged by mistake) → `4347aaa` (Dependabot rule) → `1f964b7` (Dockerfile back to .NET 10 SDK). CI #6 green. PR #1 (aspnet 11) closed.
- Step 18 repo settings reported done. Still to confirm: `N8N_ENCRYPTION_KEY` and seed passwords in the password manager.
- Full status note in `day-guides/day-01.md`. Next: Day 2 (accounts and sandboxes) — ask for the Day 2 guide.

### 17 Dec 2026 (19:00 IST) — Day 1 run script all green

- Migration blocked at first by Windows **Smart App Control** ("An Application Control policy has blocked this file", 0x800711C7) refusing the locally built DLLs. He turned Smart App Control off (policy state now 0); .NET builds now load normally on this laptop.
- `scripts\day1-run.ps1`: build OK, migration `20261217132551_Day1Workspaces` created, Docker stack up (db, api, mailpit, n8n), **40/40 tests passed**, web lint 0 warnings and build OK.
- Checked: `.env`, `node_modules`, `bin/obj` and `.claude-outputs/` are git-ignored; 94 files ready for the first commit.
- Next: Step 16 screen checks, Step 17 first commit + push, Step 18 repo settings, "validate Day 1".

### 17 Dec 2026 (18:10 IST) — Day 1 build delivered (Steps 3–13)

- Steps 1–2 done: `git init -b main`, remote `origin` = https://github.com/narasimhasn06/signaldesk.git (nothing committed yet).
- Claude wrote the solution into this folder: `SignalDesk.slnx` with Core, Infrastructure, Api, Worker and Tests (40 tests), `web/` (React + Vite + Tailwind; built and linted clean before hand-over), `docker-compose.yml` (db 5436, api 8092, Mailpit 8028/1028, n8n 5682), `.env.example`, CI (api, web, stack, secrets), Dependabot, gitleaks config, `scripts/day1-run.ps1`, README. Shared pieces adapted from the public GrowthDesk repo.
- The C# wasn't compiled on Claude's side (no .NET SDK there), so the first build may need small fixes.
- `.claude-outputs/` holds Claude's hand-over archive; it is git-ignored.
- Next: Sitting 2 — Step 14 (.env), Step 15 (`scripts\day1-run.ps1`), Step 16 screen checks, Step 17 first commit + push, Step 18 repo settings, "validate Day 1".

### 17 Dec 2026 (17:45 IST) — Day 1 Step 0 done

- Dev machine for SignalDesk: this laptop (code, Claude folder link). Docker was missing here, so Docker Desktop was installed with everything possible on D: — program `D:\Programs\DockerDesktop`, data `D:\DockerData`, installer `D:\Installers`.
- Versions: .NET SDK 10.0.301 (SDK 11.0.100 also installed — `global.json` will pin 10), Node v24.18.0, npm 11.16.0, Docker 29.10.2 (Compose v5.8.1, hello-world OK), Git 2.52.0, dotnet-ef 10.0.16. Ports 5436/8092/5176/5682/8028/1028 free.
- Next: Step 1 (`git init`), Step 2 (GitHub repo), Step 3 (GrowthDesk read access).

### 17 Dec 2026 — Project set up

- SignalDesk folder created at `D:\ws\Projects\Portfolio-Build\signaldesk`; it is now the reference for all SignalDesk documents.
- Added: `docs/README.md`, `docs/project-brief.md`, `docs/plan/12-day-build-plan.md` (copy of the Claude Doc), `docs/day-guides/day-01.md`, this status log.
- Next: Day 1, Sitting 1 (Steps 0–3), then "start Day 1 build".
