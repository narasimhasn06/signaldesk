# SignalDesk — Day 4 guide: topic scoring and topic cards

_Written 22 Dec 2026 · Phase 1 (Echo's morning shift) · Plan reference: [Day 4 in the build plan](../plan/12-day-build-plan.md#day-4--topic-scoring-and-topic-cards)_

**Goal:** by 07:30 IST the owner gets 5–6 ranked topic cards on Telegram and the Topics page, and can pick one with a tap.

**Time:** about 45 minutes:

- **Sitting 1 (≈25 min):** Step 1 runs `day4-run.ps1` (build, migration, stack, tests, web, one live shift with topics, cards to Telegram)
- **Sitting 2 (≈20 min):** Steps 2–4: tap the cards in Telegram, check the Topics page and Settings, then commit and push. After that, say "validate Day 4"

**Who does what**

- **Claude:** wrote steps 1–9 of the plan (code, tests, script). Nothing was compiled on Claude's side, so Step 1's build is the first compile.
- **You:** run the script, tap the Telegram cards, check the pages, commit and push.

---

## How it works

1. **After every shift** the API builds topics from the workspace's news of the last 48 hours:
   - **Embeddings:** each story gets a Gemini embedding (`gemini-embedding-001`, cut to 768 numbers and stored in `news_items.embedding`).
   - **Grouping:** stories whose meaning is close (cosine ≥ 0.80) become one topic: one story, several outlets.
2. **Score (0–100)** with five factors, each worth its workspace weight (Settings → Topic scoring):

   | Factor | Default weight | Full points when |
   | --- | --- | --- |
   | Recency | 20 | The newest report is minutes old (falls to 0 at 48 h) |
   | Sources | 25 | 4+ independent sources, and the top source has weight 5 |
   | Technical depth | 20 | Gemini rates it 5/5 for the brand profile's audience (one call rates the best 15) |
   | Audience fit | 20 | The topic mentions 3+ of the focus keywords or audience words |
   | Novelty | 15 | Nothing similar was picked in 14 days (full penalty) or shown in 3 days (half) |

3. **Cards:** the top 6 topics with **at least two source links** come first, and only then single-link topics. One Gemini call writes each card's title, "what happened" (2 sentences), "why it matters" and a suggested angle, using only the reports' facts.
4. **Telegram:** after the **06:30 scheduled shift**, the cards of workspaces with "Send to Telegram" switched on (Narasimha SN by default) go to your chat with **✅ Pick**, **⏭ Skip** and **🔗 Combine** buttons. A shift you run by hand builds topics but sends nothing. Use **Send cards to Telegram** on the Topics page for that.
5. **Taps reach the API:**
   - **Locally:** the API polls Telegram every 25 seconds, because Telegram can't reach `localhost`.
   - **Deployed (Day 10):** `POST /api/channels/hooks/telegram` with the `X-Telegram-Bot-Api-Secret-Token` header.
   - **Who may act:** only `TELEGRAM_OWNER_CHAT_ID`. Anything from another chat is refused and logged (`telegram.rejected`).
6. **Combine:**
   - **Telegram:** tap Combine on card A, then on card B (within 10 minutes), and A merges into B.
   - **Web:** choose "Combine into…" on a card.

Without a Gemini key every step still works in a simpler way: topics are grouped by headline words, depth counts as 3/5 and the card shows the lead headline. The script and the Topics page say when this happens.

| Changed from the plan | Why |
| --- | --- |
| Telegram taps arrive by **long polling** locally, and by the webhook once deployed | Telegram can only call a public https address. The webhook endpoint is built and tested now and switched on at Day 10 (`TELEGRAM_UPDATES_MODE=webhook`). |
| Embeddings are cut to 768 numbers and stored as a Postgres `real[]` | Gemini's 768 cut keeps clustering quality at a quarter of the storage. No pgvector extension is needed for a few hundred stories a day. |
| Cards prefer topics with 2+ links | The Day 4 check asks for "at least 2 working source links" on each card |
| Merged duplicate stories now keep the other sites' links (`news_items.also_urls`, migration `Day4AlsoUrls`) | Day 3 merged the same story from OpenAI and TechCrunch into one item with one link, so a card could never show both |

---

## Sitting 1

### Step 1 — Run the Day 4 script (You, ≈15 min)

Start Docker Desktop, then from the repo root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day4-run.ps1
```

| Step | What it does |
| --- | --- |
| 0 | Checks `.env`. It warns, but doesn't stop, if the Gemini or Telegram keys are empty. |
| 1–2 | Builds, then adds the migrations `Day4Topics` (`topics`, `topic_sources`, `topic_settings`, `news_items.embedding`) and `Day4AlsoUrls` (`news_items.also_urls`). |
| 3 | Rebuilds and starts the stack. The API log should say `Telegram polling started`. |
| 4–5 | Tests (all earlier ones plus the Day 4 ones), web lint and build. |
| 6 | Runs a real shift for `narasimha-sn`, then builds topics, which embeds today's news and makes two Gemini calls. It prints each card with its score parts, opens every source link and shows its HTTP status, then **sends the cards to your Telegram**. |

Options: `-NoTelegram` (build cards but don't send), `-SkipLive`, `-Workspace dhruvika`.

**Reading step 6:**
- A red `404` or `no answer` link is broken.
- A yellow `403` is usually a site that blocks scripts but opens fine in a browser. Click it to check.
- `WARN` means fewer than 5 cards or a card with one link. That can be a quiet news day; the notes line says why.

**If step 1 fails to compile,** paste the first red error into the chat.

---

## Sitting 2

### Step 2 — Use the cards in Telegram (You, ≈5 min)

1. Open the chat with **@signaldesk_echo_bot**. You should see a header and 5–6 cards, each with a score, sources and three buttons.
2. Tap **✅ Pick** on the topic you'd post about. Within a few seconds a small "Picked" notice appears and the card loses its buttons ("✅ Picked at 14:05 via telegram").
3. Tap **⏭ Skip** on another card.
4. **Optional:** tap **🔗 Combine** on one card, then **🔗 Combine** on a second card to merge the first into it.
5. **Owner-only check:** have someone else (a family member, or your work phone's Telegram account) send `/start` to **@signaldesk_echo_bot**. They get no answer, and the API log shows the refusal with their chat id:
   ```powershell
   docker logs signaldesk-api-1 --tail 30 | Select-String "refused"
   ```
   It is also stored in the activity log as `telegram.rejected`. The automated test `Telegram_webhook_needs_the_secret_and_only_the_owner_can_act` checks the same for button taps.

> While the API is running it is the only thing reading the bot's updates, so `day2-check.ps1 -Only telegram` (which also reads updates) will report a conflict. Stop the API first if you need that check.

### Step 3 — Look at the pages (You, ≈5 min)

`cd web; npm run dev`, then open http://localhost:5176 as the owner.

- **Topics:**
  - The cards in rank order, each showing score, status and links.
  - **Why this score** opens the five factors, each with points and a reason.
  - The Telegram pick from Step 2 shows **Picked … via telegram**. The page refreshes every 15 seconds.
  - **Show all candidates** lists every topic built. **Rebuild from latest shift** re-scores without fetching news. **Send cards to Telegram** sends any cards that haven't been sent.
- **Settings → Topic scoring:**
  - Five weight sliders that must add up to 100.
  - Cards per shift.
  - "Send the cards to my Telegram after the 06:30 shift".
  - Focus keywords.
- As the **editor** (Dhruvika) you can Pick and Skip on the web but not change scoring. As the **demo viewer** you can only read.

### Step 4 — Commit and push (You)

```powershell
git add -A
git status          # check: no .env, nothing under .local
git commit -m "Day 4: topic clustering, scoring and cards; Telegram Pick/Skip/Combine"
git push
```

When CI is green, say **"validate Day 4"**.

---

## API

| Endpoint | Who |
| --- | --- |
| `GET /api/workspaces/{slug}/topics?date=YYYY-MM-DD&all=true` | Members. The latest build of that day, plus topics already decided |
| `POST .../topics/build` | Owner. Re-scores from the latest shift and replaces undecided topics of that shift |
| `POST .../topics/send` | Owner. Sends unsent cards to Telegram |
| `POST .../topics/{id}/pick`, `.../skip`, `.../combine` `{ intoId }` | Owner and editor |
| `GET / PUT .../topic-settings` | Members read, owner changes |
| `POST /api/channels/hooks/telegram` (header `X-Telegram-Bot-Api-Secret-Token`) | Telegram (deployed) |

**Cost per workspace per build:**
- One embedding call for new stories (a few hundred short texts)
- One judge call (15 topics)
- One card-writer call (6 cards)

With three workspaces that's about 9 small Gemini calls a day.

---

## Validate Day 4

- [x] A shift produces 5–6 cards, each with at least 2 working source links (script step 6)
- [x] Pick on Telegram changes the topic status within seconds and shows on the web page (Steps 2–3)
- [x] A message from another chat id is rejected and logged (automated webhook test; live check with a second account still to do)
- [x] Score reasons are visible on the card ("Why this score" on the web; the score parts on Telegram)
- [x] Tests pass, CI green (Step 4)

### Day 4 status note

**Validated 22 Dec 2026 (15:35 IST).** CI #14 green on `9e28186`.

- `day4-run.ps1`: build, migrations `Day4Topics` and `Day4AlsoUrls`, stack, **118/118 tests**, web lint and build all OK.
- Live shift for Narasimha SN: 80 topics built, **6 cards, every card with 2–3 links, 0 broken links**, all 6 sent to Telegram. Top card: "Anthropic releases Claude Sonnet 5.6 and Opus 5.6" (score 80, TechCrunch, Simon Willison, The Verge).
- Telegram: card #1 **Picked** at 15:19, the rest **Skipped** at 15:20; the cards lost their buttons and the Topics page showed "Picked … via telegram".
- Owner-only rule: covered by `Telegram_webhook_needs_the_secret_and_only_the_owner_can_act`; `Telegram polling started` confirmed in the API log. The live check (a second account sending `/start`, then a `refused` line in `docker logs`) is still open.
- Fixed while running: two raw-string test literals; merged duplicate stories now keep the other sites' links (`news_items.also_urls`), which the Day 4 test caught.
- Open: Gemini grounded search adds YouTube and aggregator links (explainx.ai) as sources; rank news sites above them when writing posts (Day 5). Dhruvika and Kodu get topics from their next shift (or "Rebuild from latest shift").

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Step 1: C# compile error | Paste the first red error into the chat |
| Note "embeddings failed (…404…)" | The embedding model id changed. List what your key can use with `scripts\day2-check.ps1 -Only gemini -ListModels`, set `GEMINI_EMBEDDING_MODEL` in `.env`, then `docker compose up -d api` |
| Many cards about the same story | Grouping is too strict: add `Topics__ClusterThreshold: "0.75"` under the api service in `docker-compose.yml` |
| Unrelated stories grouped together | Too loose: use `0.85` |
| Cards arrive but taps do nothing | Check `docker logs signaldesk-api-1 --tail 50` for `Telegram polling started`. "Conflict" means another program is reading the bot's updates (a second API, or `day2-check.ps1 -Only telegram`); stop it |
| "Only the owner of this bot can do that." on your own taps | `TELEGRAM_OWNER_CHAT_ID` isn't your chat id. Find yours with `day2-check.ps1 -Only telegram` (stop the API first), fix `.env`, then `docker compose up -d api` |
| Send cards: "Telegram is not set up" | `TELEGRAM_BOT_TOKEN` or `TELEGRAM_OWNER_CHAT_ID` is empty in `.env` |
| No cards at all | No news in the last 48 hours for that workspace: run a shift first (Today page) |

## Get ready for Day 5

Day 5 turns a **picked topic** into a content pack:
- a LinkedIn post
- a 45–60 s Short script
- the YouTube and Instagram text

The pack is fact-checked against the topic's sources, and the first real LinkedIn post goes out after you approve it. Before Day 5, pick a topic you'd be happy to post about on your own LinkedIn.
