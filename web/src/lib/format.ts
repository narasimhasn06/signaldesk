import type { Tone } from '../components/ui'

export const roleTone = (role: string): Tone => (role === 'Owner' ? 'ok' : role === 'Editor' ? 'info' : 'neutral')

/** "5 min ago", "3 h ago", "2 days ago". */
export function ago(iso: string, now = Date.now()): string {
  const minutes = Math.max(0, Math.round((now - new Date(iso).getTime()) / 60_000))
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes} min ago`
  const hours = Math.round(minutes / 60)
  if (hours < 48) return `${hours} h ago`
  return `${Math.round(hours / 24)} days ago`
}

/** Date and time in the workspace's time zone, e.g. "22 Dec, 06:30". */
export function when(iso: string, timeZone: string): string {
  return new Intl.DateTimeFormat('en-IN', { timeZone, day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', hour12: false })
    .format(new Date(iso))
}

export const shiftTone = (status: string): Tone =>
  status === 'Succeeded' ? 'ok' : status === 'Partial' ? 'warn' : status === 'Failed' ? 'bad' : 'info'

export const runTone = (status: string | null): Tone =>
  status === 'ok' ? 'ok' : status === 'failed' ? 'bad' : status === 'skipped' ? 'neutral' : 'neutral'

/** "3 min", "2.5 h", "< 1 min". */
export const duration = (minutes: number): string =>
  minutes < 1 ? '< 1 min' : minutes < 90 ? `${Math.round(minutes)} min` : `${Math.round(minutes / 6) / 10} h`

/** Small AI costs need more digits than "$0.00". */
export const usd = (n: number): string => (n === 0 ? '$0' : n < 0.1 ? `$${n.toFixed(3)}` : `$${n.toFixed(2)}`)

/** Adds days to a "2026-12-25" date. */
export function addDays(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + days)
  return d.toISOString().slice(0, 10)
}

export const dayName = (date: string, weekday = true): string =>
  new Intl.DateTimeFormat('en-IN', { timeZone: 'UTC', day: 'numeric', month: 'short', ...(weekday ? { weekday: 'short' } : {}) }).format(new Date(`${date}T00:00:00Z`))
