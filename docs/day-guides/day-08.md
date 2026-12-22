# SignalDesk — Day 8 guide: the Studio review screen (Gate 2)

_Written 22 Dec 2026 · Phase 2 (the Short) · Plan reference: [Day 8 in the build plan](../plan/12-day-build-plan.md#day-8--studio-review-edit-and-regenerate)_

**Goal:** one screen where you review the whole pack, change any piece, rewrite only what is wrong, go back to an earlier version, and approve the LinkedIn post and the Short separately.

**Time:** about 35 minutes:

- **Sitting 1 (≈15 min):** Step 1 runs `day8-run.ps1`: build, migration, stack, tests, web, and a check of the newest pack. Nothing is spent or published.
- **Sitting 2 (≈20 min):** Steps 2–6 on the Studio page, then commit and push. Then say "validate Day 8".

**Who does what**

- **Claude:** wrote the code, tests and script. The C# hasn't been compiled yet: Step 1's build is the first compile. The web app type-checks, lints and builds.
- **You:** run the script, try the Studio, commit and push.

---

## What's new on the Studio page

| Area | What it does |
| --- | --- |
| **Top card** | Two approvals. **LinkedIn post**: Approve publishes it, as on Day 5. **Short (YouTube and Instagram)**: approved on its own once a finished Short of the current script exists. Editors get **Ask the owner to approve**, which sends the draft to your Telegram |
| **Centre: the four drafts** | Character counters for the platform limits (LinkedIn 3,000, Instagram 2,200, YouTube title 100). **Preview** shows the LinkedIn post as it folds in the feed ("…see more" after about three lines). **History** lists every version, shows what changed (removed lines struck out, added lines green) and **Restore**s one. **Rewrite only this draft** takes an instruction (chips like "Shorter hook", or your own words) |
| **Right column** | The video (Short player, render, Re-compose), the fact-check, the sources. On a wide screen it sits beside the drafts; on a laptop it moves below them |

**How it behaves**

- **Every change is a version.** Edits, rewrites and restores all create a new version, so nothing is lost. Restoring v1 makes a new version with v1's text.
- **A rewrite changes only that draft,** and only its claims are checked again. The instruction can't add facts: "add the 5.9% figure" works only if a source has 5.9%, otherwise the checker flags it.
- **Approvals per channel:**
  - Changing the LinkedIn draft withdraws the LinkedIn approval.
  - Changing the script, YouTube or Instagram text withdraws the Short's approval.
  - A Short approval belongs to one finished Short, so a re-compose needs a new approval.
- **Re-render vs Re-compose:** when the script changes after the voice was made, a yellow note says so.
  - **Render again** shows the estimated cost first, for example "about 1,900 credits (≈ $0.32)", then asks you to confirm.
  - **Re-compose** is free and keeps the old voice with the new headlines.
  - The Short can only be approved once voice and cards match the current script.
- **Telegram:**
  - The LinkedIn draft message now ends with the Studio link.
  - **Regenerate** now asks *"What should change?"*. Reply with an instruction ("shorter hook") to rewrite the LinkedIn draft, or reply **all** to rewrite the whole pack.
- **Roles:**

  | Role | Can do |
  | --- | --- |
  | Viewer | Read only: buttons hidden, and the API answers 403 |
  | Editor | Edit, rewrite, restore, re-compose, ask for approval |
  | Owner | All of that, plus approve and render (render spends credits) |

| Changed from the plan | Why |
| --- | --- |
| Topic and sources are in the right column, not a third column on the left | The pack list already takes the left side; three columns next to it would be too narrow on a laptop |
| The Short has one approval for YouTube and Instagram together | They publish the same video; Day 9/10 can split them if needed |
| Telegram's Regenerate asks for a reply instead of rewriting at once | That's how "Regenerate with a reply instruction" works in Telegram: a reply to Echo's question |

---

## Sitting 1

### Step 1 — Run the Day 8 script (You, ≈15 min)

Stop the web dev server (Ctrl+C), then:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day8-run.ps1
```

| Step | What it does |
| --- | --- |
| 0–1 | Checks `.env`, then builds |
| 2 | Migration `Day8Studio`: the Short's approval columns on `content_packs` |
| 3–5 | Stack, tests, web |
| 6 | Prints the newest pack's LinkedIn and Short approval state, each draft's version, and what a new render would cost |

If step 1 fails to compile, paste the first red error into the chat.

---

## Sitting 2

`cd web; npm run dev`, then open the Studio page, workspace **Dhruvika AI Advisory**, on its Claude 5.6 pack. Use Dhruvika: it can't publish anything, so it's safe to try buttons.

### Step 2 — Edit, rewrite, restore (≈5 min)

1. **LinkedIn** tab: change a line, **Save and re-check** (v2).
2. Under **Rewrite only this LinkedIn draft**, click **Shorter hook**, then **Rewrite** (v3, "rewritten"). It takes about 10 seconds with Gemini.
3. **History**: pick v1, check the changes view, then **Restore v1** (v4, "restored", same text as v1).
4. Click **Preview** to see the post as it folds in the feed.

### Step 3 — Script change: re-render or re-compose (≈3 min)

1. **Short script** tab: change one word in the spoken script and save.
2. The video card shows the yellow "script changed" note, and the Short's approval says it needs a new render.
3. Click **Render video** or **Render again**. The confirm box shows the estimated credits. **Cancel** it; there's no need to spend credits here.
4. Change a headline instead, save, and click **Re-compose**. No estimate is shown, because it's free.

### Step 4 — Approve per channel (≈3 min)

1. **Approve** the LinkedIn post (Dhruvika stops at "ready to publish"). The Short row still says **Not ready** or **Waiting for approval**.
2. On your own **Narasimha SN** pack, where the Short is current, click **Approve the Short**. The LinkedIn post was already published on Day 5, and the Short row now shows **Approved**.

### Step 5 — Viewer and Telegram (≈5 min)

1. Sign out, then sign in as the **demo viewer** (`demo@signaldesk.test`). Open Dhruvika's pack: no Save, Rewrite, Restore or Approve buttons. Sign back in as the owner.
2. In Telegram, on a LinkedIn draft message, tap **🔄 Regenerate**. Echo asks *"What should change?"*: reply *shorter hook*. The draft is rewritten (and the Studio shows a new version).

### Step 6 — Commit and push

```powershell
git add -A
git status          # no .env, nothing under .local
git commit -m "Day 8: Studio review (versions, rewrite, per-channel approval)"
git push
```

When CI is green, say **"validate Day 8"**.

---

## API

| Endpoint | Who |
| --- | --- |
| `POST …/packs/{id}/approve?channel=linkedin\|video` | Owner (`linkedin` is the default) |
| `POST …/packs/{id}/drafts/{channel}/rewrite` `{ instruction }` | Owner and editor |
| `GET …/packs/{id}/drafts/{channel}/versions` | Members |
| `POST …/packs/{id}/drafts/{channel}/versions/{n}/restore` | Owner and editor |
| `POST …/packs/{id}/request-approval` | Owner and editor (sends the draft to the owner's Telegram) |
| `GET …/packs/{id}/render/estimate` | Members |

---

## Validate Day 8

- [x] Edit the LinkedIn draft, regenerate the hook, restore the first version (Step 2)
- [x] Script edit offers re-render with a cost estimate; re-compose works without one (Step 3)
- [x] Approve LinkedIn only; video stays pending (Step 4)
- [x] Viewer cannot edit or approve (button hidden and API returns 403) (Step 5, and the tests)
- [x] Tests pass, CI green (Step 6)

### Day 8 status note

**Validated 22 Dec 2026 (22:10 IST)** — `1c8de01`, CI #24 green; 171/171 tests, web lint and build clean.

- Dhruvika: LinkedIn post edited, rewritten ("Shorter hook"), restored to v1 as v4 of 4, then approved: "stops at ready to publish"; its Short shows "Not ready" (no render yet).
- Narasimha SN (Claude Sonnet 5.6 pack): LinkedIn already published and read only; the Short (cards from script v4) approved on its own: "Approved 22 Dec, 21:30 … via web. Publishing comes on Days 9–10." A new render of script v4 is estimated at about 2,067 credits (≈ $0.35).
- Viewer (Kiran, Kodu Labs): read only, no approve or render buttons.
- Telegram: draft message carries the Studio link and claim count; Regenerate asks "What should change?", the reply rewrote the LinkedIn draft.
- Fixed during the run:
  - a Radar test depended on test order (the new estimate test runs a Narasimha SN shift first): it now checks that its own shift adds no banned news;
  - Telegram Desktop kept the reply box open after answering: the bot's confirmation now closes it.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Step 1: C# compile error | Paste the first red error into the chat |
| Rewrite says "No GEMINI_API_KEY" | Without Gemini, the rewrite comes from the topic card and ignores the instruction. Set `GEMINI_API_KEY`, then `docker compose up -d api` |
| "Approve the Short" isn't there | The row says why: no finished Short, the voice or cards are from an older script, or a claim in the script, YouTube or Instagram text has no source |
| Telegram reply does nothing | Reply to Echo's *question* message (swipe it, or long-press → Reply), not to the draft |
