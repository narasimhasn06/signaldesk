# Day 13 — Uploads page, YesterOops and more channels

**Goal:** a finished video made outside Echo is added to SignalDesk, checked on one card, and published to YouTube and Instagram after one approval. The same works for YesterOops and for any channel added later.

**Who does what:** the owner adds the files and approves. SignalDesk checks them, publishes at the chosen time and reports on Telegram.

## Decisions

| Question | Decision | Why |
| --- | --- | --- |
| Where does an upload live? | In its own table `uploads`. `publications` and `scheduled_posts` point to a content pack or to an upload | Echo's packs need a topic, sources and a fact-check; a finished video has none |
| How do files get in? | The browser sends them straight to R2 with a link that works for one file and one hour | A 200 MB video never passes through the API server (2 GB of memory) |
| Biggest video | 500 MB; for Instagram 300 MB and 15 minutes (Meta's limits) | Uploads are streamed from R2 to YouTube, never held in memory |
| "Approve for a time" | YouTube gets the video at once as private and makes it public itself at that time. Instagram has no such option, so SignalDesk publishes the Reel at that time | HD is ready when the video goes public, and it goes public even if the server is down |
| Edits after approval | The card is locked while something is waiting. Cancel first, then edit | What was approved is what goes out |
| AI label, made for kids, category | Chosen on the card and remembered per workspace. The first upload can't be approved until the AI question is answered | YesterOops cartoons and Echo's videos need different answers |
| Real accounts | Only real workspaces can add videos; fictional ones show why not | As everywhere in SignalDesk |

YouTube dropped the rule that kept uploads from unaudited apps private (its change log, 2 November 2026), so `YouTube__Audited=true` is set and uploads can go out public. The audit form sent on 27 December is withdrawn once the first public upload is confirmed.

## Part A — Uploads page

1. **Data:** table `uploads`; `pack_id` becomes optional and `upload_id` is added on `publications` and `scheduled_posts`; one open schedule per upload and channel, enforced by the database. Migration `Day13Uploads`.
2. **Storage:** one-hour upload links for R2 (signature in the link, file type fixed), size check, streaming download, delete.
3. **Adding:** drop a video or a whole project folder. From a folder SignalDesk takes the finished video (the one the text file names, never the `_reel` copy or a working clip), the thumbnail and the text file, and fills in title, description, tags, pinned comment and Instagram caption. Several folders at once give one card each.
4. **Checks:** the server reads length and size from the stored file (ffprobe). The card lists what stops the upload (title missing, too long for Instagram, channel not connected) apart from what is only worth knowing (a wide video on Instagram, a file added before).
5. **Card:** player, thumbnail, all texts with counters, playlist, category, AI label, made for kids, privacy, Instagram on or off, pinned comment.
6. **Publishing:** "Approve and publish now" or "Approve for a time". The scheduler does the work, so the page can be closed. A failed channel can be tried again alone; a channel that has the video never gets it twice. At most 10 own uploads per workspace in 24 hours, counted apart from Echo's 3.
7. **After publishing:** Telegram message with the link, and the comment to pin once the video is public. Calendar and Metrics show uploads next to Echo's posts; Echo's own figures (stories, cost per story, scoring) leave them out.
8. **Tests** with fake YouTube, Instagram and R2.

**Validate Part A**

**Status 27 Dec 2026:** built and tested with simulated services (351 tests). Waiting for the live checks below.

R2 dashboard → the media bucket → Settings → CORS Policy → Add:

```json
[
  {
    "AllowedOrigins": ["https://signaldesk.narasimhasn.com", "http://localhost:5176"],
    "AllowedMethods": ["PUT"],
    "AllowedHeaders": ["Content-Type"],
    "ExposeHeaders": ["ETag"],
    "MaxAgeSeconds": 3600
  }
]
```

- [ ] R2 has the CORS rule for signaldesk.narasimhasn.com
- [ ] A project folder dropped on the page fills the card
- [ ] One video published as Public on YouTube from the page, with thumbnail and playlist
- [ ] The same video on Instagram with its cover
- [ ] One video approved for a time shows on the Calendar and goes out on time
- [ ] CI green, Render and Vercel live

**First live test (27 Dec):** a private upload arrived with the right texts, playlist, category and AI label, but YouTube dropped the thumbnail, because it was sent before the video was processed. The thumbnail now waits for YouTube (`ThumbnailFollowUp`), also for Echo's own Shorts, and "Send again" on the card repeats it.

## Part B — YesterOops and "Add a channel"

1. **Add a workspace** in Settings: name, language, colour, news shift on or off. Without a news shift the News, Topics, Studio and Echo pages are hidden, and no news is collected.
2. **YesterOops** is created this way, with its own YouTube and Instagram accounts.
3. **Instagram per workspace:** Meta's system-user token covers every account assigned to that system user, so Settings lists those accounts and the owner picks one. An account of another Meta business can get its own token, typed into SignalDesk, stored encrypted and never shown again.
4. **YouTube:** the owner's YesterOops Google account is added as a test user of the Google app, then connected in Settings. It needs the weekly reconnect too, with a Telegram reminder the day before.
5. An account belongs to one workspace: SignalDesk refuses to connect it to a second one, so a video can't go to the wrong channel.
6. Seeding touches only the three original workspaces, so a new one never gets news sources by itself.

**Status 27 Dec 2026:** built and tested with simulated services (354 tests). Waiting for the live checks below.

**Validate Part B**

- [ ] YesterOops exists, shows only its own pages and accounts
- [ ] One YesterOops Short published to both accounts from SignalDesk
- [ ] The 06:30 shift still runs for the other workspaces only

## Part C — Folder command, tidy-up and proof

1. **`scripts\upload.ps1 <folder>`** sends one project folder from the laptop, for videos made with the video skills. It only adds the card; approving stays in SignalDesk. **Built 28 Dec.** Add several folders with a space between them; `-Workspace narasimha-sn` for the other channel; `-Check` shows the files without sending. The password is typed once per 8 hours and never stored.
2. **Subtitles:** an `.srt` in the folder goes to YouTube. This needs one more Google permission, so it is asked for only when used.
3. **Storage:** a video file is deleted from R2 30 days after it was published everywhere (R2's free space is 10 GB). The card and its links stay.
4. **One interface per platform**, written down in `docs/`, so Facebook or TikTok can be added later as its own piece of work.
5. Old "until the audit passes" wording removed from the app, README and docs.
6. README, case study and screenshots updated.

**Validate Part C**

- [ ] A folder sent by the command appears as a card
- [ ] Docs and screenshots updated, CI green

## Limits to know

- Nothing can pin a comment or set end screens through YouTube's or Instagram's API; the owner does both.
- Instagram gets the first frame as cover when there is no thumbnail.
- Videos over 15 minutes need a phone-verified YouTube channel.
