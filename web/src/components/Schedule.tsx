import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Button, Chip } from './ui'
import { apiPost, api } from '../lib/api'
import { when } from '../lib/format'
import type { Pack, PackAction, ScheduleChannel, ScheduledPost, YouTubePrivacy } from '../lib/types'
import { nextSlot, scheduleChannelLabel } from '../lib/schedule'

/** Day 10: "Schedule for …" next to a channel's publish button. Times are in this browser's time zone. */
export function ScheduleControl({ url, channel, privacy, shareToFeed, label, confirmText, onDone }: {
  url: string
  channel: ScheduleChannel
  privacy?: YouTubePrivacy
  shareToFeed?: boolean
  label?: string
  confirmText: (at: Date) => string
  onDone: (r: PackAction | null, ok: boolean, message: string) => void
}) {
  const [open, setOpen] = useState(false)
  const [at, setAt] = useState(nextSlot)
  const schedule = useMutation({
    mutationFn: () => apiPost<PackAction>(`${url}/schedule`, { channel, at: new Date(at).toISOString(), privacy, shareToFeed }),
    onSuccess: r => { setOpen(false); onDone(r, true, r.message) },
    onError: e => onDone(null, false, (e as Error).message),
  })
  if (!open) return <Button variant="quiet" onClick={() => setOpen(true)}>{label ?? 'Schedule…'}</Button>
  return (
    <span className="flex flex-wrap items-center gap-2 text-sm">
      <input type="datetime-local" value={at} onChange={e => setAt(e.target.value)} aria-label={`${scheduleChannelLabel[channel]} time`}
        className="rounded-lg border border-line bg-surface px-2 py-1" />
      <Button onClick={() => { if (at && window.confirm(confirmText(new Date(at)))) schedule.mutate() }} disabled={schedule.isPending || !at}>
        {schedule.isPending ? 'Scheduling…' : 'Schedule'}
      </Button>
      <Button variant="quiet" onClick={() => setOpen(false)}>Cancel</Button>
    </span>
  )
}

/** The pack's waiting posts for one channel, with Cancel. */
export function ScheduledLines({ pack, channel, url, timezone, onDone }: {
  pack: Pack
  channel: ScheduleChannel
  url: string
  timezone: string
  onDone: (r: PackAction | null, ok: boolean, message: string) => void
}) {
  const cancel = useMutation({
    mutationFn: (s: ScheduledPost) => api<PackAction>(`${url}/schedule/${s.id}`, { method: 'DELETE' }),
    onSuccess: r => onDone(r, true, r.message),
    onError: e => onDone(null, false, (e as Error).message),
  })
  const rows = pack.schedules.filter(s => s.channel === channel)
  if (rows.length === 0) return null
  return (
    <ul className="mt-2 space-y-1 text-sm">
      {rows.map(s => (
        <li key={s.id} className="flex flex-wrap items-center gap-2">
          <Chip tone={s.status === 'Publishing' ? 'info' : s.warning ? 'warn' : 'echo'}>{s.status === 'Publishing' ? 'Publishing…' : 'Scheduled'}</Chip>
          <span>{when(s.at, timezone)}{s.privacy ? ` · ${s.privacy}` : ''}{channel === 'instagram' && !s.shareToFeed ? ' · Reels tab only' : ''}</span>
          {s.canCancel && (
            <Button variant="quiet" onClick={() => { if (window.confirm(`Cancel the scheduled ${scheduleChannelLabel[channel]} post?`)) cancel.mutate(s) }}
              disabled={cancel.isPending}>Cancel schedule</Button>
          )}
          {s.warning && <span className="w-full text-label text-warn">{s.warning}</span>}
        </li>
      ))}
    </ul>
  )
}
