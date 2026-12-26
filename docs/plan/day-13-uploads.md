# Day 13 — Uploads page (planned, starts after the launch pack)

**Goal:** finished videos made outside Echo are added to SignalDesk, checked on one card and published after one approval.

## Agreed on 26 Dec 2026

- New page **Uploads**: a card per video with the player, thumbnail, title, description, tags, playlist, pinned comment, target (YouTube, Instagram or both), Approve and Approve for a time.
- Two ways in: a command that sends a project folder (video, thumbnail, subtitles, text file), or drag and drop. Files go straight to R2, not through the API server.
- Reuses approvals, schedule, thumbnails, playlists, AI label, Telegram, Calendar and Metrics.
- **YesterOops** is included from the start as its own workspace with its own YouTube and Instagram accounts. No news shift there.
- **Add a channel:** the owner creates another workspace from Settings (name, language, colour, news shift on or off) and connects its accounts, without a code change.
- Platforms sit behind one interface, so another one (for example Facebook or TikTok) can be added later as its own piece of work.

## To solve in the design

- Instagram uses one token from the server's settings today; several accounts need one per workspace, stored encrypted.
- Every Google account must be a test user of the Google app until it is verified.
- YouTube uploads stay private until the API audit passes; the card says so and offers the Studio link.
- Upload limits per channel per day; a video is never uploaded twice.
- Subtitles need one more YouTube permission. End screens cannot be set by an app.
- Warn when a wide or too long video is sent to Instagram.
