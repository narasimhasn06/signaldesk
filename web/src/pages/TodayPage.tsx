import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton } from '../components/ui'
import { api, apiPost } from '../lib/api'
import { ago, runTone, shiftTone, when } from '../lib/format'
import { useAuth } from '../lib/session'
import type { Shift, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'
import { StandupCard } from '../components/Standup'

const levels = {
  L1: 'Echo drafts only and never publishes.',
  L2: 'Echo publishes only after you approve.',
  L3: 'Echo may post low-risk LinkedIn posts on your allowed topics; everything else waits for approval.',
} as const

const filterLabels: Record<string, string> = {
  TooOld: 'older than 48 h', Sponsored: 'sponsored', BannedTopic: 'banned topic', BlockedSite: 'blocked site', NotAi: 'not about AI',
  Undated: 'no date', Invalid: 'broken link',
}

export default function TodayPage() {
  const { me } = useAuth()
  const { current } = useWorkspace()
  if (!current) return <p className="text-muted">You are not a member of any workspace yet.</p>
  const firstName = me?.name.split(' ')[0] ?? ''

  return (
    <>
      <PageHeader title="Today" subtitle={`${current.name} · ${current.timezone}`} />
      <div className="grid gap-4 lg:grid-cols-2">
        <ShiftCard key={current.slug} workspace={current} firstName={firstName} />
        <div className="space-y-4">
          <StandupCard key={current.slug} workspace={current} />
          <Card title="Echo's permission">
            <div className="flex flex-wrap gap-2">
              <Chip tone="echo">Permission {current.permissionLevel}</Chip>
              <Chip>{current.kind === 'Real' ? 'Real workspace' : 'Fictional workspace'}</Chip>
            </div>
            <p className="mt-2 text-sm text-muted">{levels[current.permissionLevel]}</p>
          </Card>
        </div>
      </div>
    </>
  )
}

function ShiftCard({ workspace, firstName }: { workspace: Workspace; firstName: string }) {
  const queryClient = useQueryClient()
  const shifts = useQuery({
    queryKey: ['shifts', workspace.slug],
    queryFn: () => api<Shift[]>(`/api/workspaces/${workspace.slug}/shifts?take=5`),
    refetchInterval: q => (q.state.data?.[0]?.status === 'Running' ? 10_000 : false),
  })
  const run = useMutation({
    mutationFn: () => apiPost<Shift>(`/api/workspaces/${workspace.slug}/shifts`),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['shifts', workspace.slug] })
      void queryClient.invalidateQueries({ queryKey: ['news', workspace.slug] })
      void queryClient.invalidateQueries({ queryKey: ['sources', workspace.slug] })
    },
  })

  const isOwner = workspace.role === 'Owner'
  const latest = shifts.data?.[0]

  return (
    <Card title="Echo's shift">
      {shifts.error && <ErrorNote message={(shifts.error as Error).message} />}
      {!shifts.data && !shifts.error && <Skeleton className="h-40 w-full" />}
      {shifts.data && !latest && (
        <>
          <p className="text-lg">Hi {firstName}. Echo hasn't run a shift here yet.</p>
          <p className="mt-1 text-sm text-muted">Every morning at 06:30 IST Echo reads this workspace's news sources and keeps the AI news of the last 48 hours.</p>
        </>
      )}
      {latest && <ShiftSummary shift={latest} timeZone={workspace.timezone} />}
      {run.data?.topics && (
        <p role="status" className="mt-2 text-sm">
          Echo grouped the news into {run.data.topics.topics} topics and made {run.data.topics.cards} cards.{' '}
          <Link to="/topics" className="font-medium text-brand hover:underline">Open Topics →</Link>
          {run.data.topics.notes.length > 0 && <span className="block text-label text-muted">{run.data.topics.notes.join(' · ')}</span>}
        </p>
      )}

      {isOwner && (
        <div className="mt-4 flex flex-wrap items-center gap-3">
          <Button onClick={() => run.mutate()} disabled={run.isPending}>{run.isPending ? 'Echo is reading the news…' : 'Run a shift now'}</Button>
          {run.isPending && <span role="status" className="text-sm text-muted">This takes up to a minute.</span>}
          {run.error && <span role="alert" className="text-sm text-bad">{(run.error as Error).message}</span>}
        </div>
      )}

      {shifts.data && shifts.data.length > 1 && (
        <div className="mt-5">
          <h3 className="mb-1 text-label font-semibold text-muted">Earlier shifts</h3>
          <ul className="divide-y divide-line text-sm">
            {shifts.data.slice(1).map(s => (
              <li key={s.id} className="flex flex-wrap items-center gap-2 py-1.5">
                <span className="w-28 shrink-0 text-muted">{when(s.startedAt, workspace.timezone)}</span>
                <Chip tone={shiftTone(s.status)}>{s.status}</Chip>
                <span>{s.itemsNew} new</span>
                {s.sourcesFailed > 0 && <span className="text-bad">{s.sourcesFailed} failed</span>}
              </li>
            ))}
          </ul>
        </div>
      )}
    </Card>
  )
}

const INTERRUPTED_AFTER = 15 * 60_000

/** A shift without results yet: still going on, or cut off before it was done. */
function UnfinishedShift({ shift, timeZone }: { shift: Shift; timeZone: string }) {
  const [now] = useState(() => Date.now())
  const cut = now - new Date(shift.startedAt).getTime() > INTERRUPTED_AFTER
  return (
    <div>
      <div className="flex flex-wrap items-center gap-2">
        <Chip tone={cut ? 'bad' : 'info'}>{cut ? 'Interrupted' : 'Running'}</Chip>
        <span className="text-sm">Started {when(shift.startedAt, timeZone)} ({ago(shift.startedAt)})</span>
      </div>
      <p className="mt-2 text-sm">{cut ? 'This shift stopped before it was done. Run one now to get the news.' : 'Echo is reading the news. This page updates by itself.'}</p>
    </div>
  )
}

function ShiftSummary({ shift, timeZone }: { shift: Shift; timeZone: string }) {
  if (shift.status === 'Running') return <UnfinishedShift shift={shift} timeZone={timeZone} />
  const failed = shift.sources.filter(s => s.status === 'failed')
  const skipped = shift.sources.filter(s => s.status === 'skipped')
  const filtered = Object.entries(shift.filtered).filter(([, n]) => n > 0)
  const stats = [
    { label: 'New stories', value: shift.itemsNew },
    { label: 'Already known', value: shift.itemsMerged },
    { label: 'Filtered out', value: shift.itemsFiltered },
    { label: 'Sources failed', value: `${shift.sourcesFailed} of ${shift.sourcesTotal}` },
  ]

  return (
    <div>
      <div className="flex flex-wrap items-center gap-2">
        <Chip tone={shiftTone(shift.status)}>{shift.status}</Chip>
        <span className="text-sm">Started {when(shift.startedAt, timeZone)} ({ago(shift.startedAt)})</span>
        <Chip>{shift.trigger === 'Schedule' ? 'Scheduled' : 'Started by hand'}</Chip>
      </div>
      <dl className="mt-3 grid grid-cols-2 gap-2 sm:grid-cols-4">
        {stats.map(s => (
          <div key={s.label} className="rounded-lg bg-sunken px-3 py-2">
            <dt className="text-label text-muted">{s.label}</dt>
            <dd className="text-lg font-semibold">{s.value}</dd>
          </div>
        ))}
      </dl>
      {filtered.length > 0 && (
        <p className="mt-2 text-label text-muted">Filtered: {filtered.map(([k, n]) => `${n} ${filterLabels[k] ?? k}`).join(' · ')}</p>
      )}
      {failed.length > 0 && (
        <div className="mt-3">
          <h3 className="text-label font-semibold text-bad">Sources that failed (skipped this shift)</h3>
          <ul className="mt-1 space-y-1 text-sm">
            {failed.map(f => (
              <li key={f.sourceId}><Chip tone={runTone(f.status)}>{f.name}</Chip> <span className="text-muted">{f.error}</span></li>
            ))}
          </ul>
        </div>
      )}
      {skipped.length > 0 && (
        <p className="mt-2 text-label text-muted">Not run: {skipped.map(s => `${s.name} (${s.error})`).join(', ')}</p>
      )}
      <p className="mt-3 text-sm"><Link to="/news" className="font-medium text-brand hover:underline">See the news Echo found →</Link></p>
    </div>
  )
}
