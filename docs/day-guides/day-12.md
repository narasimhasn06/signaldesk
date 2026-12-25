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

## Part B — Hardening, Part C — Launch pack

To follow.
