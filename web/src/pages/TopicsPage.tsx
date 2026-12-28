import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton, type Tone } from '../components/ui'
import { api, apiPost } from '../lib/api'
import { ago, when } from '../lib/format'
import type { PipelineTopics, ScorePart, Topic, TopicList, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

const statusTone: Record<Topic['status'], Tone> = { Candidate: 'neutral', Card: 'info', Picked: 'ok', Skipped: 'neutral', Combined: 'echo', NeedsLook: 'warn' }
const statusText: Partial<Record<Topic['status'], string>> = { Card: 'Waiting', NeedsLook: 'Needs a look' }

const site = (url: string) => { try { return new URL(url).hostname.replace(/^www\./, '') } catch { return 'link' } }

/** Day 4: the ranked topic cards Echo built from the morning's news, with Pick / Skip / Combine. */
export default function TopicsPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return <Topics key={current.slug} workspace={current} />
}

function Topics({ workspace }: { workspace: Workspace }) {
  const queryClient = useQueryClient()
  const [date, setDate] = useState<string | null>(null)
  const [all, setAll] = useState(false)
  const base = `/api/workspaces/${workspace.slug}`
  const key = ['topics', workspace.slug, date, all]
  const q = useQuery({
    queryKey: key,
    queryFn: () => api<TopicList>(`${base}/topics?${new URLSearchParams({ ...(date ? { date } : {}), all: String(all) })}`),
    refetchInterval: 15_000,   // a Pick on Telegram shows up here within seconds
  })
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['topics', workspace.slug] })
  const build = useMutation({ mutationFn: () => apiPost<PipelineTopics>(`${base}/topics/build`), onSuccess: refresh })
  const send = useMutation({ mutationFn: () => apiPost<{ sent: number }>(`${base}/topics/send`), onSuccess: refresh })

  const data = q.data
  const topics = data?.topics ?? []
  const look = topics.filter(t => t.status === 'NeedsLook')
  const main = topics.filter(t => t.status !== 'NeedsLook')
  const card = (t: Topic, i: number) => (
    <TopicCard key={t.id} topic={t} position={i + 1} workspace={workspace} canDecide={data?.canDecide ?? false}
      others={topics.filter(o => o.id !== t.id && isOpen(o))} onChanged={refresh} />
  )
  const actions = data?.canBuild && (
    <div className="flex flex-wrap gap-2">
      <Button variant="quiet" onClick={() => build.mutate()} disabled={build.isPending}>{build.isPending ? 'Rebuilding…' : 'Rebuild from latest shift'}</Button>
      <Button variant="quiet" onClick={() => send.mutate()} disabled={send.isPending || !data.telegramReady}
        title={data.telegramReady ? '' : 'Set TELEGRAM_BOT_TOKEN and TELEGRAM_OWNER_CHAT_ID in .env'}>
        {send.isPending ? 'Sending…' : 'Send cards to Telegram'}
      </Button>
    </div>
  )

  return (
    <>
      <PageHeader title="Topics" subtitle={`${workspace.name} · ranked from the last 48 hours of news`} actions={actions} />
      <div className="mb-4 flex flex-wrap items-center gap-3 text-sm">
        <label className="flex items-center gap-2">Day
          <select aria-label="Day" value={date ?? data?.date ?? ''} onChange={e => setDate(e.target.value)}
            className="rounded-lg border border-line bg-surface px-2 py-1">
            {(data?.dates.length ? data.dates : [data?.date ?? '']).map(d => <option key={d} value={d}>{d}</option>)}
          </select>
        </label>
        <label className="flex items-center gap-2"><input type="checkbox" checked={all} onChange={e => setAll(e.target.checked)} /> Show all candidates</label>
        {build.data && <span role="status" className="text-muted">{[...(build.data.topics > 0 ? [`Rebuilt: ${build.data.topics} topics, ${build.data.cards} card${build.data.cards === 1 ? '' : 's'}`] : []), ...build.data.notes].join(' · ')}</span>}
        {send.data && <span role="status" className="text-ok">{send.data.sent} card{send.data.sent === 1 ? '' : 's'} sent to Telegram</span>}
        {(build.error || send.error) && <span role="alert" className="text-bad">{((build.error ?? send.error) as Error).message}</span>}
      </div>

      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!data && !q.error && <Card><Skeleton className="h-64 w-full" /></Card>}
      {data && data.topics.length === 0 && (
        <Card><p className="text-sm text-muted">No topics yet. Topics are built after every shift; the owner can run one from the Today page.</p></Card>
      )}
      {data && topics.length > 0 && !topics.some(t => t.status !== 'Candidate' && t.status !== 'NeedsLook') && (
        <Card className="mb-4"><p className="text-sm">No topic was backed up well enough to become a card on this day. That is the trust limit working, not an error.</p></Card>
      )}
      <div className="grid gap-4 xl:grid-cols-2">{main.map(card)}</div>
      {look.length > 0 && (
        <section aria-labelledby="needs-a-look" className="mt-8">
          <h2 id="needs-a-look" className="text-lg font-semibold">Needs a look</h2>
          <p className="mb-3 text-sm text-muted">Interesting, but the sources don't back these up well enough, so they weren't sent to Telegram. Open the links before you pick one.</p>
          <div className="grid gap-4 xl:grid-cols-2">{look.map(card)}</div>
        </section>
      )}
    </>
  )
}

const isOpen = (t: Topic) => t.status === 'Card' || t.status === 'Candidate' || t.status === 'NeedsLook'

function ScoreParts({ parts }: { parts: ScorePart[] }) {
  return (
    <ul className="mt-2 space-y-1.5">
      {parts.map(p => (
        <li key={p.factor} className="text-sm">
          <div className="flex justify-between text-label"><span className="font-medium">{p.factor}</span><span>{p.points} / {p.max}</span></div>
          <div className="h-1.5 rounded bg-sunken"><div className="h-1.5 rounded bg-brand" style={{ width: `${p.max ? (100 * p.points) / p.max : 0}%` }} /></div>
          <p className="text-label text-muted">{p.reason}</p>
        </li>
      ))}
    </ul>
  )
}

function Facts({ sheet }: { sheet: NonNullable<Topic['factSheet']> }) {
  return (
    <details className="mt-2">
      <summary className="cursor-pointer text-sm font-medium text-muted">Facts from the sources ({sheet.facts.length})</summary>
      <ul className="mt-2 space-y-2">
        {sheet.facts.map(f => (
          <li key={`${f.url}|${f.quote}|${f.text}`} className="text-sm">
            <p>{f.text}{f.ownFigure && <span className="text-label text-muted"> · measured by {f.saidBy || f.site} itself</span>}</p>
            <p className="text-label text-muted">{f.text.includes(f.quote) ? "The source's own words" : `“${f.quote}”`} <a href={f.url} target="_blank" rel="noopener noreferrer" className="text-brand hover:underline">{f.site} ↗</a></p>
          </li>
        ))}
      </ul>
      {sheet.conflicts.map(c => <p key={c} className="mt-2 text-sm text-bad">The sources disagree: {c}</p>)}
      {sheet.limits.length > 0 && <p className="mt-2 text-label text-muted">Limits: {sheet.limits.join(' · ')}</p>}
      {sheet.unproven > 0 && <p className="mt-2 text-label text-muted">{sheet.unproven} more {sheet.unproven === 1 ? 'statement was' : 'statements were'} left out: not found word for word in a source.</p>}
      {sheet.notRead.length > 0 && <p className="mt-2 text-label text-muted">Not read: {sheet.notRead.join(' · ')}</p>}
    </details>
  )
}

function TopicCard({ topic: t, position, workspace, canDecide, others, onChanged }: {
  topic: Topic; position: number; workspace: Workspace; canDecide: boolean; others: Topic[]; onChanged: () => void
}) {
  const base = `/api/workspaces/${workspace.slug}/topics/${t.id}`
  const [into, setInto] = useState('')
  const act = useMutation({
    mutationFn: (a: 'pick' | 'skip' | 'combine') => apiPost<Topic>(`${base}/${a}`, a === 'combine' ? { intoId: into } : undefined),
    onSuccess: onChanged,
  })
  const waiting = isOpen(t)

  return (
    <Card className={t.status === 'Skipped' || t.status === 'Combined' ? 'opacity-60' : ''}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-label font-semibold text-muted">#{position}</span>
        <span className="rounded-lg bg-brand px-2 py-0.5 text-sm font-semibold text-on-brand" title="How interesting it is for your audience, out of 100">Interest {t.score}</span>
        {t.trust !== null && <span className="rounded-lg bg-sunken px-2 py-0.5 text-sm font-semibold" title="How well the sources back it up, out of 100. It is not the chance that the news is true.">Trust {t.trust}</span>}
        <Chip tone={statusTone[t.status]}>{statusText[t.status] ?? t.status}</Chip>
        {t.sentAt && <Chip tone="echo">On Telegram</Chip>}
        <span className="text-label text-muted">{t.breakdown.some(p => p.factor === 'Recency' && p.reason.startsWith('publication date')) ? 'date not found' : `newest report ${ago(t.newestAt)}`} · {t.itemCount} {t.itemCount === 1 ? 'story' : 'stories'}</span>
      </div>
      <h2 className="mt-2 text-lg font-semibold leading-snug">{t.title}</h2>
      {t.whatHappened && <p className="mt-1 text-sm">{t.whatHappened}</p>}
      {t.whyItMatters && <p className="mt-2 text-sm"><span className="font-medium">Why it matters:</span> {t.whyItMatters}</p>}
      {t.angle && <p className="mt-1 text-sm"><span className="font-medium">Angle:</span> {t.angle}</p>}

      <div className="mt-3 flex flex-wrap gap-1.5">
        {t.links.map(l => (
          <a key={l} href={l} target="_blank" rel="noopener noreferrer" className="rounded-full bg-sunken px-2.5 py-0.5 text-label hover:text-brand hover:underline">{site(l)} ↗</a>
        ))}
        <span className="text-label text-muted">{t.sourceNames.join(' · ')}</span>
      </div>

      <details className="mt-3">
        <summary className="cursor-pointer text-sm font-medium text-muted">Why this interest score</summary>
        <ScoreParts parts={t.breakdown} />
      </details>
      {t.trust !== null && (
        <details className="mt-2" open={t.status === 'NeedsLook'}>
          <summary className="cursor-pointer text-sm font-medium text-muted">Why this trust score</summary>
          <ScoreParts parts={t.trustBreakdown} />
        </details>
      )}
      {t.factSheet && <Facts sheet={t.factSheet} />}

      {!waiting && t.decidedAt && (
        <p className="mt-3 text-sm text-muted">
          {t.status} {when(t.decidedAt, workspace.timezone)} by {t.decidedByName ?? 'someone'} via {t.decidedVia}
        </p>
      )}
      {t.status === 'Picked' && (
        <Link to={`/studio?topic=${t.id}`} className="mt-2 inline-block text-sm font-medium text-brand hover:underline">Content pack in the Studio →</Link>
      )}
      {canDecide && waiting && (
        <div className="mt-4 flex flex-wrap items-center gap-2">
          <Button onClick={() => act.mutate('pick')} disabled={act.isPending}>Pick</Button>
          <Button variant="quiet" onClick={() => act.mutate('skip')} disabled={act.isPending}>Skip</Button>
          {others.length > 0 && (
            <span className="flex items-center gap-1">
              <select aria-label="Combine into" value={into} onChange={e => setInto(e.target.value)} className="max-w-48 rounded-lg border border-line bg-surface px-2 py-2 text-sm">
                <option value="">Combine into…</option>
                {others.map(o => <option key={o.id} value={o.id}>{o.title.slice(0, 50)}</option>)}
              </select>
              <Button variant="quiet" onClick={() => act.mutate('combine')} disabled={!into || act.isPending}>Combine</Button>
            </span>
          )}
          {act.error && <span role="alert" className="text-sm text-bad">{(act.error as Error).message}</span>}
        </div>
      )}
    </Card>
  )
}
