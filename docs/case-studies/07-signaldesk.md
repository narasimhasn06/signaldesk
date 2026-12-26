# Case study: SignalDesk, an AI content employee

**Role:** design, build and operation · **Built:** 17–26 December 2026 · **Live:** [signaldesk.narasimhasn.com](https://signaldesk.narasimhasn.com) · **Video:** [2-minute walkthrough](https://youtu.be/SQ6li9jQ6_A) · **Code:** [github.com/narasimhasn06/signaldesk](https://github.com/narasimhasn06/signaldesk)

## The problem

A founder who wants to post regularly about their field has to read the news, decide what matters, check it, write for each channel, make a video and publish it. Most stop after a few weeks.

General AI writing tools speed up only the writing. They also state things that no source says, and the person whose name is on the post carries that risk.

## The solution

SignalDesk gives the job to one AI employee, Echo, who works to a daily schedule and reports to the owner.

1. **Reads** the news sources at 06:30 and groups reports of the same story.
2. **Checks** the promising stories by opening the original pages and keeping only facts quoted there word for word.
3. **Suggests** the stories that pass, as Telegram cards with Pick, Skip and Combine.
4. **Writes** a LinkedIn post, a video script, and the YouTube and Instagram text.
5. **Produces** a Short with the owner's cloned voice, a lip-synced opening and close, captions and a thumbnail.
6. **Publishes** after approval, then reads the results and reports back.

![Topic card with both scores](../images/topics.png)

## Three decisions that shaped it

**Trust is calculated, not asked for.** An AI model asked "is this true?" sounds confident either way. SignalDesk scores what code can check: was the original page read, does another site confirm it, are the facts there word for word. Stories below the limit are held back, even if that means a morning without a card. That happened on 26 December: 39 new stories, 10 topics read, none passed, 5 kept for a human look.

**Approval is tied to the exact text.** If a post is edited after approval, the approval is withdrawn and a scheduled post does not go out.

**Failures reach the owner.** When Instagram refused a Reel, the message was on Telegram with the reason, and the post waited for a decision instead of being tried again and again.

## Results so far

These are early numbers from the real workspace, read on 26 December 2026, four days after the first post.

| | |
| --- | --- |
| Posts published | 7 (3 on LinkedIn, 2 on YouTube, 2 on Instagram) from 3 stories |
| Views on LinkedIn | 688 on the 2 posts with numbers so far |
| Views on YouTube | 24 on 2 Shorts |
| AI cost | $1.10 in total at list prices, hosting not included |
| Hosting | One Render server at $25 a month, plus Neon, Vercel and Cloudflare R2 |
| Owner's time to approve | 31 minutes, the typical wait after a draft is ready (25 December) |
| Automated tests | 326 |

It is too early to say whether SignalDesk grows an audience. None of the first three LinkedIn posts was approved without edits by the owner, so the writing rules were tightened on 25 December.

![Metrics page](../images/metrics.png)

## What did not go to plan

- **LinkedIn's numbers.** LinkedIn gives post numbers for personal profiles only to approved partners. The owner copies the numbers from LinkedIn and pastes them in, and SignalDesk picks out the right ones.
- **YouTube.** Until Google audits the app, uploads start as private and are made public in YouTube Studio.
- **Backups.** The first backup failed because the hosted database was newer than the backup tool. The script now uses a matching version and test-restores each copy.

## What a client could reuse

- Daily research with sources for any field, not only AI news
- Approval by phone, with a record of who approved what
- Short videos in the owner's own voice, with their consent
- Alerts, cost tracking and a pause switch for any AI automation

## Stack

ASP.NET Core (.NET 10), Postgres on Neon, React on Vercel, Docker on Render, Cloudflare R2, n8n, FFmpeg, Gemini, ElevenLabs, Telegram, LinkedIn, YouTube and Instagram APIs, Brevo, GitHub Actions.

---

Want something like this for your business? Write to hello@narasimhasn.com.
