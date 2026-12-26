# Day 12 — Metrics, hardening, launch pack

## Part A — Metrics loop

| Part | What it does |
| --- | --- |
| Metrics page | Views, engagement, followers and trend per channel, posts by views, AI cost per 1,000 views; 7, 30 or 90 days |
| Daily reading | 08:00: YouTube (views, likes, comments, subscribers) and Instagram (likes, comments, followers; views, reach, shares, saves with `instagram_manage_insights`) for posts of the last 30 days. "Read now" does it at once |
| LinkedIn | Personal profiles' numbers need LinkedIn's vetted Community Management API, so the owner types them in from "View analytics" |
| Learning | Mondays 08:30: compares published stories (first numbers after two days, ranked inside each channel) with their score factors. From 8 stories on, a clear link (r of 0.5 or more) moves 2 points; at most 10 points from the owner's weights. Can be switched off or undone. The trust limit is never touched |
| Published counts | A Short counts from the moment YouTube shows it to everyone, not from its upload; YouTube is asked every 30 minutes until then |
| Weekly report | Views, most seen post, a reminder for LinkedIn's numbers, and any scoring change |

A number a channel doesn't give is shown as "–", never as 0.

### Validate Part A

- [ ] "Read now" shows numbers for at least one Short and one Reel
- [ ] LinkedIn numbers can be typed in
- [ ] "Review now" adds a line under "What Echo learns"
- [ ] The stand-up says "uploaded" for a private Short and "published" once it is public
- [ ] CI green

## Part B — Hardening

| Part | What it does |
| --- | --- |
| Safe retries | Reading, Gemini and storing files are tried up to 3 times with a short random wait. A post, an upload or a paid voice is never repeated by itself: the first one may have arrived |
| Circuit breaker | After 5 failed calls in a row SignalDesk leaves a service alone for 2 minutes, then tests it with one call. Telegram is never cut off, because it carries the alerts |
| Alerts on Telegram | Once when a service stops answering, once when it is back, and when Gemini, ElevenLabs, R2 or Brevo refuse the key, credit or plan. Render, publish and sign-in problems were already reported |
| Activity page | Settings → **Activity and services**: state of every service, who did what (filter, search, request id), and every outside call of the last 30 days. Keys and content are not stored |
| Guardrails | Banned topics and words (before), now also **Never use these sites** and **Use only these sites** in Settings → Topic scoring; drafts with investment, medical, legal or tax advice can't be approved; the writer may not speak as another real person |
| LinkedIn numbers | Paste the whole "Post analytics" page and the four numbers fill in; Telegram asks for them once, two days after a post |
| Backups | `scripts/backup.ps1` copies the live database to `.local/backups` and proves that it can be restored |

### Failure drill

| Case | Shown | Told on Telegram | Proof |
| --- | --- | --- | --- |
| A service is down | Activity page: Not answering | "… is not answering", later "… is back" | `HardeningApiTests`, `HardeningRulesTests` |
| A sign-in has ended | Settings → Channels; Studio | "A channel needs you", every morning after the shift | `ChannelHealth` tests |
| A render failed | Studio: the reason and Try again | Render alert with the reason | render tests |

The drill runs in the automated tests with simulated services. "Send a test alert" on the Activity page proves the way to the phone.

### By hand

1. **Before the push:** `powershell -ExecutionPolicy Bypass -File .\scripts\backup.ps1` → green OK line. Again once a week.
2. **Cloudflare R2:** bucket `signaldesk-media` → Settings → Object lifecycle rules → Add rule: name `raw after 30 days`, prefix `raw/`, delete objects 30 days after upload. Finished Shorts are under `final/` and stay.
3. **Keys:** rotate any key that was ever pasted into a chat, an email or a screenshot (table in `docs/setup-accounts.md`).

### Validate Part B

- [ ] Backup script ends with OK
- [ ] Activity page shows the services; the test alert arrives on Telegram
- [ ] A pasted LinkedIn page fills the numbers
- [ ] R2 lifecycle rule for `raw/` is on
- [ ] CI green

## Part C — Launch pack

To follow.
