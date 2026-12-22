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
