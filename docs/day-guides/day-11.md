# Day 11 — The employee layer (Echo)

Echo works and reports like a team member. Everything is on the **Echo** page; the stand-up is also on **Today**.

| Part | What it does |
| --- | --- |
| Profile | Role, shift, who it reports to, permission level, channels, last 30 days |
| Stand-up | Every day at 18:00 (time can be changed) on Telegram: yesterday, today, next posts, what waits for the owner |
| Timesheet | Time and AI cost per task and week. Gemini tokens and searches, ElevenLabs credits, at list prices (`GeminiOptions`) |
| Shift log | A day's work in plain sentences, from `activity_log` |
| Weekly report | Mondays 09:00 by email through Brevo |
| Pause | Stops the morning shift and holds every post of the workspace; resume releases posts whose time has passed |
| L3 | Off by default. Echo may schedule a LinkedIn post by itself: owner picked the topic, every line backed, trust 90+, topic on the list, one a day, 09:00-20:00, Telegram notice 30 minutes before |

## Set up the email (Render)

1. Brevo > SMTP & API > API keys > Generate, name `signaldesk`.
2. Render > signaldesk-api > Environment: `Brevo__ApiKey` = the key, `Brevo__From` = `Echo (SignalDesk) <hello@narasimhasn.com>`. Save and deploy.
3. Echo page > How Echo works for you: type your address, Save, Send a test report.
4. "Unrecognised IP address": Brevo > Security > Authorised IPs: add Render's outbound addresses (Render > signaldesk-api > Connect > Outbound).

The stand-up and report run only where `Radar__TimerEnabled=true` (Render), so the laptop never sends a second one.

## Validate

- [ ] Echo page shows role, shift and permission level
- [ ] "Send it now" delivers the stand-up; the 18:00 one arrives with the right counts
- [ ] Timesheet total = sum of `cost_entries` for the week
- [ ] Test report arrives and reads well on a phone
- [ ] Pause holds a scheduled post; resume releases it
- [ ] CI green
