import { useState } from 'react'
import { useInfiniteQuery, useMutation, useQuery } from '@tanstack/react-query'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton, type Tone } from '../components/ui'
import { api, apiPost } from '../lib/api'
import { ago, when } from '../lib/format'
import type { ActivityEntry, ServiceCall, ServiceHealth, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

const PAGE = 50
const field = 'min-h-10 rounded-lg border border-line bg-surface px-3 text-sm'

/** Day 12: how the outside services are doing, who did what, and every call SignalDesk made. For the owner. */
export default function ActivityPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return (
    <>
      <PageHeader title="Activity" subtitle={`Services and history · ${current.name}`} />
      {current.role !== 'Owner' ? <ErrorNote message="Only the workspace owner can see this page." /> : (
        <div key={current.slug} className="space-y-4">
          {current.kind === 'Real' && <Services workspace={current} />}
          <History workspace={current} />
          {current.kind === 'Real' && <Calls workspace={current} />}
        </div>
      )}
    </>
  )
}

const stateTone: Record<ServiceHealth['state'], Tone> = { Working: 'ok', Problem: 'warn', Down: 'bad', Unused: 'neutral' }
const stateText: Record<ServiceHealth['state'], string> = { Working: 'Working', Problem: 'Last call failed', Down: 'Not answering', Unused: 'Not used yet' }

function Services({ workspace }: { workspace: Workspace }) {
  const base = `/api/workspaces/${workspace.slug}/services`
  const q = useQuery({ queryKey: ['services', workspace.slug], queryFn: () => api<ServiceHealth[]>(base), refetchInterval: 30_000 })
  const test = useMutation({ mutationFn: () => apiPost<{ message: string }>(`${base}/test-alert`) })
  return (
    <Card title="Services">
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!q.data && !q.error && <Skeleton className="h-24 w-full" />}
      {q.data && (
        <ul className="grid gap-2 text-sm sm:grid-cols-2 lg:grid-cols-4">
          {q.data.map(s => (
            <li key={s.provider} className="min-w-0 rounded-lg bg-sunken px-3 py-2">
              <p className="flex flex-wrap items-center justify-between gap-2"><span className="font-medium">{s.provider}</span><Chip tone={stateTone[s.state]}>{stateText[s.state]}</Chip></p>
              <p className="mt-1 break-words text-label text-muted">
                {s.state === 'Problem' || s.state === 'Down' ? `${s.lastProblem} · ${ago(s.lastProblemAt!)}` : s.lastOkAt ? `Last call ${ago(s.lastOkAt)}` : 'Since the last update of the server'}
              </p>
            </li>
          ))}
        </ul>
      )}
      <div className="mt-3 flex flex-wrap items-center gap-3">
        <Button variant="quiet" onClick={() => test.mutate()} disabled={test.isPending}>{test.isPending ? 'Sending…' : 'Send a test alert'}</Button>
        {test.data && <span role="status" className="text-sm text-ok">{test.data.message}</span>}
        {test.error && <span role="alert" className="text-sm text-bad">{(test.error as Error).message}</span>}
      </div>
      <p className="mt-2 text-label text-muted">When a service stops answering, SignalDesk leaves it alone for two minutes at a time and tells you on Telegram, once when it goes down and once when it is back. A post is never repeated by itself.</p>
    </Card>
  )
}

/** Actions that aren't part of Echo's own shift log. */
const OTHER: Record<string, string> = {
  'auth.login': 'Signed in', 'auth.login_failed': 'A sign-in failed', 'brand_profile.saved': 'Saved the brand profile', 'email.test_sent': 'Sent a test email',
  'source.added': 'Added a news source', 'source.changed': 'Changed a news source', 'source.deleted': 'Removed a news source', 'topic_settings.saved': 'Saved the topic scoring',
  'telegram.rejected': 'Ignored a Telegram message from someone else', 'channel.connected': 'Connected a channel', 'channel.disconnected': 'Disconnected a channel',
  'content_settings.saved': 'Saved the writing settings', 'presenter.saved': 'Saved the presenter', 'pack.schedule_ran': 'Ran a scheduled post', 'echo.settings_saved': "Saved Echo's settings",
  'echo.auto_post_skipped': 'Left a post for your approval',
}

function History({ workspace }: { workspace: Workspace }) {
  const [who, setWho] = useState('')
  const [text, setText] = useState('')
  const [q, setQ] = useState('')
  const list = useInfiniteQuery({
    queryKey: ['activity', workspace.slug, who, q], initialPageParam: '',
    queryFn: ({ pageParam }) => api<ActivityEntry[]>(`/api/workspaces/${workspace.slug}/activity?${new URLSearchParams({ who, q, ...(pageParam ? { before: pageParam } : {}) })}`),
    getNextPageParam: last => (last.length < PAGE ? undefined : String(last[last.length - 1].id)),
  })
  const rows = list.data?.pages.flat() ?? []
  return (
    <Card title="Who did what">
      <form className="mb-3 flex flex-wrap gap-2" onSubmit={e => { e.preventDefault(); setQ(text.trim()) }}>
        <select aria-label="Who" value={who} onChange={e => setWho(e.target.value)} className={field}>
          <option value="">Everyone</option><option value="echo">Echo</option><option value="people">People</option><option value="problems">Problems only</option>
        </select>
        <input aria-label="Search" value={text} onChange={e => setText(e.target.value)} placeholder="Search a word or request id" className={`${field} min-w-0 flex-1 basis-48`} />
        <Button type="submit" variant="quiet">Search</Button>
      </form>
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {!list.data && !list.error && <Skeleton className="h-40 w-full" />}
      {list.data && rows.length === 0 && <p className="text-sm text-muted">Nothing found.</p>}
      <ul className="divide-y divide-line text-sm">
        {rows.map(a => (
          <li key={a.id} className="py-2">
            <details>
              <summary className="flex cursor-pointer flex-wrap items-baseline gap-x-3 gap-y-1">
                <span className="w-24 shrink-0 text-muted">{when(a.createdAt, workspace.timezone)}</span>
                <span className="shrink-0 font-medium">{a.actor === 'echo' ? 'Echo' : a.actor === 'scheduler' ? 'Scheduler' : a.actor}</span>
                <span className={`min-w-0 flex-1 basis-52 ${a.action.includes('fail') ? 'text-bad' : ''}`}>{a.text ?? OTHER[a.action] ?? a.action}</span>
              </summary>
              <pre className="mt-2 max-w-full overflow-x-auto whitespace-pre-wrap break-all rounded-lg bg-sunken p-3 text-label">{a.action}{'\n'}{a.details}{a.requestId && `\nrequest ${a.requestId}`}</pre>
            </details>
          </li>
        ))}
      </ul>
      {list.hasNextPage && <Button variant="quiet" className="mt-3" onClick={() => void list.fetchNextPage()} disabled={list.isFetchingNextPage}>{list.isFetchingNextPage ? 'Loading…' : 'Show older'}</Button>}
    </Card>
  )
}

const PROVIDERS = ['Gemini', 'ElevenLabs', 'Cloudflare R2', 'LinkedIn', 'YouTube', 'Instagram', 'Telegram', 'Brevo']

function Calls({ workspace }: { workspace: Workspace }) {
  const [provider, setProvider] = useState('')
  const [problems, setProblems] = useState(true)
  const list = useInfiniteQuery({
    queryKey: ['service-calls', workspace.slug, provider, problems], initialPageParam: '',
    queryFn: ({ pageParam }) => api<ServiceCall[]>(`/api/workspaces/${workspace.slug}/services/calls?${new URLSearchParams({ provider, problems: String(problems), ...(pageParam ? { before: pageParam } : {}) })}`),
    getNextPageParam: last => (last.length < PAGE ? undefined : String(last[last.length - 1].id)),
  })
  const rows = list.data?.pages.flat() ?? []
  return (
    <Card title="Calls to services">
      <div className="mb-3 flex flex-wrap items-center gap-3 text-sm">
        <select aria-label="Service" value={provider} onChange={e => setProvider(e.target.value)} className={field}>
          <option value="">All services</option>{PROVIDERS.map(p => <option key={p}>{p}</option>)}
        </select>
        <label className="flex items-center gap-2"><input type="checkbox" checked={problems} onChange={e => setProblems(e.target.checked)} /> Problems only</label>
      </div>
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {!list.data && !list.error && <Skeleton className="h-24 w-full" />}
      {list.data && rows.length === 0 && <p className="text-sm text-muted">{problems ? 'No problems in the last 30 days.' : 'No calls yet.'}</p>}
      <ul className="divide-y divide-line text-sm">
        {rows.map(c => (
          <li key={c.id} className="flex flex-wrap items-baseline gap-x-3 gap-y-1 py-2">
            <span className="w-24 shrink-0 text-muted">{when(c.at, workspace.timezone)}</span>
            <span className="w-24 shrink-0 font-medium">{c.provider}</span>
            <span className="min-w-0 flex-1 basis-60 break-all">{c.method} {c.target}</span>
            <span className={c.error ? 'text-bad' : 'text-muted'}>{c.error ?? `HTTP ${c.status}`}{c.attempts > 1 && `, ${c.attempts} tries`} · {(c.milliseconds / 1000).toFixed(1)} s</span>
          </li>
        ))}
      </ul>
      {list.hasNextPage && <Button variant="quiet" className="mt-3" onClick={() => void list.fetchNextPage()} disabled={list.isFetchingNextPage}>{list.isFetchingNextPage ? 'Loading…' : 'Show older'}</Button>}
      <p className="mt-3 text-label text-muted">Kept for 30 days. Keys and content are never stored here.</p>
    </Card>
  )
}
