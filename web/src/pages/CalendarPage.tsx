import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton, type Tone } from '../components/ui'
import { scheduleChannelLabel } from '../lib/schedule'
import { api } from '../lib/api'
import type { Calendar, CalendarItem, ScheduleChannel, ScheduleStatus, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

const statusTone: Record<ScheduleStatus, Tone> = { Scheduled: 'echo', Publishing: 'info', Done: 'ok', Failed: 'bad', Cancelled: 'neutral' }
const statusLabel: Record<ScheduleStatus, string> = { Scheduled: 'Scheduled', Publishing: 'Publishing…', Done: 'Published', Failed: 'Failed', Cancelled: 'Cancelled' }
const channelTone: Record<ScheduleChannel, string> = {
  linkedin: 'border-l-[#0a66c2]', youtube: 'border-l-[#ff0033]', instagram: 'border-l-[#d62976]',
}

/** Monday 00:00 (this browser's time) of the week holding d. */
function monday(d: Date): Date {
  const m = new Date(d.getFullYear(), d.getMonth(), d.getDate())
  m.setDate(m.getDate() - ((m.getDay() + 6) % 7))
  return m
}
const dayKey = (d: Date) => `${d.getFullYear()}-${d.getMonth()}-${d.getDate()}`
const time = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })

/** Day 10: the week's scheduled and published posts per channel, in this browser's time zone. */
export default function CalendarPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return <CalendarView key={current.slug} workspace={current} />
}

function CalendarView({ workspace }: { workspace: Workspace }) {
  const [opened] = useState(() => new Date())
  const [start, setStart] = useState(() => monday(opened))
  const noon = new Date(start.getFullYear(), start.getMonth(), start.getDate(), 12)
  const offset = -noon.getTimezoneOffset()
  const url = `/api/workspaces/${workspace.slug}/calendar?week=${encodeURIComponent(noon.toISOString())}&offset=${offset}`
  const q = useQuery({
    queryKey: ['calendar', workspace.slug, start.toISOString()],
    queryFn: () => api<Calendar>(url),
    refetchInterval: d => (d.state.data?.items.some(i => i.status === 'Publishing') ? 5_000 : 30_000),
  })
  const queryClient = useQueryClient()
  const cancel = useMutation({
    mutationFn: (i: CalendarItem) => api(`/api/workspaces/${workspace.slug}/${i.uploadId ? `uploads/${i.uploadId}` : `packs/${i.packId}`}/schedule/${i.scheduleId}`, { method: 'DELETE' }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['calendar', workspace.slug] }),
  })
  const days = Array.from({ length: 7 }, (_, i) => new Date(start.getFullYear(), start.getMonth(), start.getDate() + i))
  const shift = (weeks: number) => setStart(new Date(start.getFullYear(), start.getMonth(), start.getDate() + weeks * 7))
  const today = dayKey(opened)
  const byDay = new Map<string, CalendarItem[]>()
  for (const i of q.data?.items ?? []) {
    const k = dayKey(new Date(i.at))
    byDay.set(k, [...(byDay.get(k) ?? []), i])
  }
  const counts = (q.data?.items ?? []).reduce<Record<string, number>>((a, i) => ({ ...a, [i.status]: (a[i.status] ?? 0) + 1 }), {})
  const range = `${days[0].toLocaleDateString([], { day: 'numeric', month: 'short' })} – ${days[6].toLocaleDateString([], { day: 'numeric', month: 'short', year: 'numeric' })}`

  return (
    <>
      <PageHeader title="Calendar" subtitle={`${workspace.name} · scheduled and published posts, in your time zone`} />
      <Card>
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="quiet" onClick={() => shift(-1)} aria-label="Previous week">←</Button>
          <Button variant="quiet" onClick={() => setStart(monday(new Date()))}>This week</Button>
          <Button variant="quiet" onClick={() => shift(1)} aria-label="Next week">→</Button>
          <span className="font-medium">{range}</span>
          <span className="ml-auto flex flex-wrap gap-1.5">
            {(['Scheduled', 'Done', 'Failed'] as ScheduleStatus[]).filter(s => counts[s]).map(s => (
              <Chip key={s} tone={statusTone[s]}>{counts[s]} {statusLabel[s].toLowerCase()}</Chip>
            ))}
          </span>
        </div>
        <p className="mt-2 text-label text-muted">
          Schedule a post from its pack in the <Link to="/studio" className="underline">Studio</Link>: LinkedIn after approving the post, YouTube and Instagram after approving the Short.
          Echo checks the approval again at the time, so an edit stops a scheduled post. Your own videos come from <Link to="/uploads" className="underline">Uploads</Link>.
        </p>
      </Card>
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {cancel.error && <ErrorNote message={(cancel.error as Error).message} />}
      {!q.data && !q.error && <Card className="mt-4"><Skeleton className="h-64 w-full" /></Card>}
      {q.data && (
        <div className="mt-4 grid gap-3 md:grid-cols-2 xl:grid-cols-7">
          {days.map(d => {
            const items = byDay.get(dayKey(d)) ?? []
            const isToday = dayKey(d) === today
            return (
              <section key={dayKey(d)} aria-label={d.toDateString()}
                className={`min-h-32 rounded-card border bg-surface p-2 ${isToday ? 'border-brand' : 'border-line'}`}>
                <h2 className={`mb-2 text-sm font-medium ${isToday ? 'text-brand' : ''}`}>
                  {d.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' })}{isToday ? ' · today' : ''}
                </h2>
                {items.length === 0 && <p className="text-label text-muted">Nothing planned.</p>}
                <ul className="space-y-2">
                  {items.map(i => (
                    <li key={(i.scheduleId ?? '') + (i.packId ?? i.uploadId) + i.channel + i.at} className={`rounded-lg border-l-4 bg-sunken px-2 py-1.5 text-sm ${channelTone[i.channel]}`}>
                      <div className="flex flex-wrap items-center gap-1.5">
                        <span className="font-medium tabular-nums">{time(i.at)}</span>
                        <span className="text-label">{scheduleChannelLabel[i.channel]}</span>
                        <Chip tone={i.warning ? 'warn' : statusTone[i.status]}>{statusLabel[i.status]}</Chip>
                      </div>
                      <Link to={i.uploadId ? `/uploads#${i.uploadId}` : `/studio?pack=${i.packId}`} className="mt-0.5 line-clamp-2 hover:text-brand hover:underline">{i.topicTitle}</Link>
                      {i.url && <a href={i.url} target="_blank" rel="noopener noreferrer" className="text-label text-brand underline">open ↗</a>}
                      {i.warning && <p className="text-label text-warn">{i.warning}</p>}
                      {!i.warning && i.note && i.status !== 'Done' && <p className="text-label text-muted line-clamp-3">{i.note}</p>}
                      {i.canCancel && (
                        <button className="text-label text-muted underline hover:text-bad" disabled={cancel.isPending}
                          onClick={() => { if (window.confirm(`Cancel this ${scheduleChannelLabel[i.channel]} post?`)) cancel.mutate(i) }}>
                          Cancel
                        </button>
                      )}
                    </li>
                  ))}
                </ul>
              </section>
            )
          })}
        </div>
      )}
    </>
  )
}
