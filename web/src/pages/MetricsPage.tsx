import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Card, ErrorNote, PageHeader, Skeleton } from '../components/ui'
import { ViewsChart } from '../components/ViewsChart'
import { api, ApiError, apiPost, apiPut } from '../lib/api'
import { ago, usd, when } from '../lib/format'
import type { ChannelNumbers, Metrics, MetricsMessage, PasteResult, PostNumbers, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

const count = (n: number | null) => (n === null ? '–' : n.toLocaleString())
const percent = (n: number | null) => (n === null ? '–' : `${(n * 100).toFixed(1)}%`)

/** Day 12: how the posts did, and what Echo learns from it. */
export default function MetricsPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return <Numbers key={current.slug} workspace={current} />
}

function Numbers({ workspace }: { workspace: Workspace }) {
  const base = `/api/workspaces/${workspace.slug}/metrics`
  const [days, setDays] = useState(30)
  const queryClient = useQueryClient()
  const key = ['metrics', workspace.slug, days]
  const q = useQuery({ queryKey: key, queryFn: () => api<Metrics>(`${base}?days=${days}`) })
  const m = q.data
  const show = (r: MetricsMessage) => { void queryClient.invalidateQueries({ queryKey: ['metrics', workspace.slug] }); queryClient.setQueryData(key, r.metrics) }
  const read = useMutation({ mutationFn: () => apiPost<MetricsMessage>(`${base}/read?days=${days}`), onSuccess: show })

  return (
    <>
      <PageHeader title="Metrics" subtitle={m?.lastReadAt ? `Numbers read ${ago(m.lastReadAt)}` : 'How your posts are doing'}
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <select aria-label="Period" value={days} onChange={e => setDays(Number(e.target.value))} className="min-h-10 rounded-lg border border-line bg-surface px-3 text-sm">
              {[7, 30, 90].map(d => <option key={d} value={d}>Last {d} days</option>)}
            </select>
            {m?.canManage && workspace.kind === 'Real' && <Button variant="quiet" onClick={() => read.mutate()} disabled={read.isPending}>{read.isPending ? 'Reading…' : 'Read now'}</Button>}
          </div>
        } />
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {read.error && <div className="mb-4"><ErrorNote message={(read.error as Error).message} /></div>}
      {read.data && <p role="status" className="mb-4 text-sm text-ok">{read.data.message}</p>}
      {!m && !q.error && <Card><Skeleton className="h-64 w-full" /></Card>}
      {m && (
        <div className="space-y-4">
          {m.notes.length > 0 && (
            <div className="rounded-lg bg-warn-soft px-4 py-3 text-sm text-warn"><p className="font-medium">Some numbers are missing</p><ul className="mt-1 list-disc pl-5">{m.notes.map(n => <li key={n}>{n}</li>)}</ul></div>
          )}
          <Totals m={m} />
          {m.overview.channels.length > 0 && <div className="grid gap-4 lg:grid-cols-3">{m.overview.channels.map(c => <ChannelCard key={c.channel} c={c} />)}</div>}
          <Posts m={m} base={base} days={days} onSaved={show} />
          {workspace.newsShift && <Learning m={m} base={base} days={days} onChanged={show} />}
        </div>
      )}
    </>
  )
}

function Totals({ m }: { m: Metrics }) {
  const o = m.overview
  const facts = [
    { label: 'Views', value: count(o.views), hint: 'LinkedIn and Instagram; YouTube is separate' },
    { label: 'Posts', value: String(o.posts.length), hint: `${o.posts.filter(p => p.views !== null).length} with view numbers` },
    { label: 'AI cost', value: usd(o.usd), hint: 'Same period, list prices' },
    { label: 'Cost per 1,000 views', value: o.usdPerThousandViews === null ? '–' : usd(o.usdPerThousandViews), hint: o.usdPerThousandViews === null ? 'Shown from 100 views on' : 'AI cost ÷ views, without YouTube' },
  ]
  return (
    <dl className="grid grid-cols-2 gap-3 lg:grid-cols-4">
      {facts.map(f => (
        <div key={f.label} className="rounded-card border border-line bg-surface px-4 py-3 shadow-sm">
          <dt className="text-label text-muted">{f.label}</dt><dd className="text-xl font-semibold">{f.value}</dd><dd className="text-label text-muted">{f.hint}</dd>
        </div>
      ))}
    </dl>
  )
}

function ChannelCard({ c }: { c: ChannelNumbers }) {
  const change = c.followerChange
  return (
    <Card title={c.channel}>
      <p className="text-xl font-semibold">{c.measured === 0 ? '–' : count(c.views)} <span className="text-sm font-normal text-muted">views on {c.measured} of {c.posts} {c.posts === 1 ? 'post' : 'posts'}</span></p>
      <div className="mt-2 min-h-28">
        {c.trend.length > 1 ? <ViewsChart trend={c.trend} label={c.channel} />
          : <p className="flex min-h-28 items-center text-sm text-muted">{c.channel === 'LinkedIn' ? 'LinkedIn numbers are added by you: use the “Add numbers” button in the LinkedIn row of each story below.' : 'The trend starts after the second day of numbers.'}</p>}
      </div>
      <dl className="mt-2 divide-y divide-line text-sm">
        {c.channel !== 'YouTube' && <Line label="Engagement" value={percent(c.engagement)} />}
        <Line label="Likes · comments" value={c.likes === null && c.comments === null ? '–' : `${count(c.likes)} · ${count(c.comments)}`} />
        <Line label={c.channel === 'YouTube' ? 'Subscribers' : 'Followers'} value={c.followers === null ? 'Not read' : `${count(c.followers)}${change === null ? '' : ` (${change > 0 ? '+' : ''}${change})`}`} />
      </dl>
    </Card>
  )
}

const Line = ({ label, value }: { label: string; value: string }) => <div className="flex justify-between gap-3 py-1.5"><dt className="text-muted">{label}</dt><dd>{value}</dd></div>

const ORDER = ['LinkedIn', 'YouTube', 'Instagram']

/** One entry per story, with a row for each channel it went out on; the story with the most views first. */
function Posts({ m, base, days, onSaved }: { m: Metrics; base: string; days: number; onSaved: (r: MetricsMessage) => void }) {
  // The Telegram reminder links straight to a post's form (/metrics?post=…).
  const [params, setParams] = useSearchParams()
  const [editing, setOpen] = useState<string | null>(params.get('post'))
  const setEditing = (id: string | null) => { setOpen(id); if (params.has('post')) setParams({}, { replace: true }) }
  const byPack = new Map<string, PostNumbers[]>()
  for (const p of m.overview.posts) byPack.set(p.packId ?? p.title, [...(byPack.get(p.packId ?? p.title) ?? []), p])
  const stories = [...byPack.values()].map(posts => ({
    posts: posts.sort((x, y) => ORDER.indexOf(x.channel) - ORDER.indexOf(y.channel)),
    // YouTube's views are shown in their own row and never added to another channel's.
    views: posts.some(p => p.channel !== 'YouTube' && p.views !== null) ? posts.reduce((n, p) => n + (p.channel === 'YouTube' ? 0 : p.views ?? 0), 0) : null,
  })).sort((x, y) => (y.views ?? -1) - (x.views ?? -1))
  return (
    <Card title="Stories, most views first">
      {stories.length === 0 ? <p className="text-sm text-muted">Nothing was published in this period.</p> : (
        <ul className="space-y-4 text-sm">
          {stories.map(({ posts, views }) => (
            <li key={posts[0].packId ?? posts[0].title} className="rounded-lg border border-line">
              <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 border-b border-line bg-sunken px-4 py-3">
                <Link to={posts[0].packId ? `/studio?pack=${posts[0].packId}` : '/uploads'} className="min-w-0 font-semibold hover:underline">{posts[0].title}</Link>
                <span className="text-muted">{views === null ? '' : `${count(views)} ${views === 1 ? 'view' : 'views'}${posts.some(p => p.channel === 'YouTube') ? ' without YouTube' : ''}`}</span>
              </div>
              <ul className="divide-y divide-line px-4">
                {posts.map(p => <PostRow key={p.id} p={p} m={m} base={base} days={days} editing={editing === p.id} onEdit={setEditing} onSaved={onSaved} />)}
              </ul>
            </li>
          ))}
        </ul>
      )}
      <p className="mt-3 text-label text-muted">YouTube and Instagram are read every morning at 08:00, for 30 days after a post. LinkedIn gives personal posts' numbers only to approved apps, so you paste those in. “–” means the channel gave no number. YouTube’s numbers come from YouTube and are shown as given; engagement is worked out by SignalDesk, for LinkedIn and Instagram only.</p>
    </Card>
  )
}

function PostRow({ p, m, base, days, editing, onEdit, onSaved }: { p: PostNumbers; m: Metrics; base: string; days: number; editing: boolean; onEdit: (id: string | null) => void; onSaved: (r: MetricsMessage) => void }) {
  const details = [
    p.reach !== null && `reach ${count(p.reach)}`, p.shares !== null && `shares ${count(p.shares)}`, p.saves !== null && `saves ${count(p.saves)}`,
    p.readAt ? `${p.byHand ? 'added' : 'read'} ${ago(p.readAt)}` : 'no numbers yet',
  ].filter(Boolean).join(' · ')
  return (
    <li className="py-3">
      <div className="flex flex-wrap items-start gap-x-4 gap-y-2">
        <div className="min-w-0 flex-1 basis-64">
          <p className="flex flex-wrap items-center gap-x-3 gap-y-1"><span className="w-20 font-medium">{p.channel}</span><span className="text-muted">{when(p.liveAt, m.timezone)}</span>{p.url && <a href={p.url} target="_blank" rel="noreferrer" className="text-brand hover:underline">Open post</a>}</p>
          <p className="mt-1 text-label text-muted">{details}</p>
        </div>
        <dl className="grid w-full grid-cols-4 gap-x-2 sm:w-auto sm:gap-x-4">
          <Cell label="Views" value={count(p.views)} />
          <Cell label="Likes" value={count(p.likes)} />
          <Cell label="Comments" value={count(p.comments)} />
          {p.channel !== 'YouTube' && <Cell label="Engagement" value={percent(p.engagement)} />}
        </dl>
      </div>
      {p.channel === 'LinkedIn' && m.canManage && !editing && <Button variant="quiet" className="mt-2" onClick={() => onEdit(p.id)}>{p.readAt ? 'Update numbers' : 'Add numbers'}</Button>}
      {editing && p.channel === 'LinkedIn' && m.canManage && <NumbersForm p={p} base={base} days={days} onClose={() => onEdit(null)} onSaved={r => { onEdit(null); onSaved(r) }} />}
    </li>
  )
}

const Cell = ({ label, value }: { label: string; value: string }) => <div className="sm:w-20 sm:text-right"><dt className="text-label text-muted">{label}</dt><dd className="font-medium">{value}</dd></div>

function NumbersForm({ p, base, days, onClose, onSaved }: { p: PostNumbers; base: string; days: number; onClose: () => void; onSaved: (r: MetricsMessage) => void }) {
  const text = (n: number | null) => (n === null ? '' : String(n))
  const [form, setForm] = useState({ views: text(p.views), likes: text(p.likes), comments: text(p.comments), shares: text(p.shares) })
  const save = useMutation({
    mutationFn: () => apiPost<MetricsMessage>(`${base}/posts/${p.id}?days=${days}`, Object.fromEntries(Object.entries(form).map(([k, v]) => [k, v.trim() === '' ? null : Number(v)]))),
    onSuccess: onSaved,
  })
  const paste = useMutation({
    mutationFn: (raw: string) => apiPost<PasteResult>(`${base}/posts/${p.id}/paste`, { text: raw }),
    onSuccess: r => setForm({ views: text(r.numbers.views), likes: text(r.numbers.likes), comments: text(r.numbers.comments), shares: text(r.numbers.shares) }),
  })
  const box = useRef<HTMLFormElement>(null)
  useEffect(() => { box.current?.scrollIntoView({ block: 'center' }) }, [])
  const missing = paste.data ? ([['views', 'Impressions'], ['likes', 'Reactions'], ['comments', 'Comments'], ['shares', 'Reposts']] as const).filter(([k]) => form[k] === '').map(([, l]) => l) : []
  const fields = save.error instanceof ApiError ? save.error.fields : {}
  const submit = (e: FormEvent) => { e.preventDefault(); save.mutate() }
  return (
    <form ref={box} onSubmit={submit} className="mt-3 rounded-lg bg-sunken p-3">
      <ol className="mb-3 list-decimal space-y-0.5 pl-5">
        <li>{p.url ? <a href={p.url} target="_blank" rel="noreferrer" className="font-medium text-brand hover:underline">Open the post on LinkedIn</a> : 'Open the post on LinkedIn'} and click “View analytics”.</li>
        <li>On that page press Ctrl+A, then Ctrl+C.</li>
        <li>Click in the box below and press Ctrl+V. The numbers fill in by themselves.</li>
      </ol>
      <textarea aria-label="Paste from LinkedIn" rows={2} value="" onChange={() => {}} placeholder="Paste LinkedIn's analytics page here"
        onPaste={e => { e.preventDefault(); paste.mutate(e.clipboardData.getData('text/plain')) }}
        className="mb-2 block w-full resize-none rounded-lg border border-dashed border-line bg-surface px-3 py-2" />
      {paste.isPending && <p className="mb-2 text-muted">Reading…</p>}
      {paste.error && <p role="alert" className="mb-2 text-bad">{(paste.error as Error).message}</p>}
      {paste.data?.warning && <p role="alert" className="mb-2 text-warn">{paste.data.warning}</p>}
      {paste.data && !paste.error && <p role="status" className="mb-2 text-ok">Numbers found. Check them, then save.{missing.length > 0 && ` Not found: ${missing.join(', ')}. Type ${missing.length === 1 ? 'it' : 'them'} in.`}</p>}
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        {([['views', 'Impressions'], ['likes', 'Reactions'], ['comments', 'Comments'], ['shares', 'Reposts']] as const).map(([k, label]) => (
          <label key={k}>{label}
            <input type="number" min={0} step={1} inputMode="numeric" value={form[k]} onChange={e => setForm(f => ({ ...f, [k]: e.target.value }))} className="mt-1 block w-full rounded-lg border border-line bg-surface px-3 py-2" />
            {fields[k]?.map(x => <span key={x} className="mt-1 block text-label text-bad">{x}</span>)}
          </label>
        ))}
      </div>
      <div className="mt-3 flex flex-wrap items-center gap-2">
        <Button type="submit" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save numbers'}</Button><Button type="button" variant="quiet" onClick={onClose}>Cancel</Button>
        {save.error && Object.keys(fields).length === 0 && <span role="alert" className="text-bad">{(save.error as Error).message}</span>}
      </div>
    </form>
  )
}

function Learning({ m, base, days, onChanged }: { m: Metrics; base: string; days: number; onChanged: (r: MetricsMessage) => void }) {
  const l = m.learning
  const act = useMutation({ mutationFn: (a: 'review' | 'reset') => apiPost<MetricsMessage>(`${base}/learning/${a}?days=${days}`), onSuccess: onChanged })
  const toggle = useMutation({ mutationFn: (enabled: boolean) => apiPut<MetricsMessage>(`${base}/learning?days=${days}`, { enabled }), onSuccess: onChanged })
  const error = (act.error ?? toggle.error) as Error | null
  return (
    <Card title="What Echo learns">
      <p className="max-w-3xl text-sm">Every Monday Echo compares your published stories with their views on LinkedIn and Instagram. If one scoring factor clearly goes with more views, it gets 2 more points and the least useful factor loses 2. It needs {l.needed} measured stories, and never moves more than 10 points from your own weights. The trust limit is never touched.</p>
      <p className="mt-2 text-sm font-medium">{Math.min(l.stories, l.needed)} of {l.needed} stories measured{l.stories > l.needed && ` (${l.stories} in total)`}</p>
      <dl className="mt-3 grid grid-cols-2 gap-2 sm:grid-cols-5">
        {l.factors.map((f, i) => (
          <div key={f} className="rounded-lg bg-sunken px-3 py-2"><dt className="text-label text-muted">{f}</dt><dd className="text-lg font-semibold">{l.weights[i]}</dd>
            {l.ownerWeights && l.ownerWeights[i] !== l.weights[i] && <dd className="text-label text-muted">yours: {l.ownerWeights[i]}</dd>}</div>
        ))}
      </dl>
      {m.canManage && (
        <div className="mt-4 flex flex-wrap items-center gap-3 text-sm">
          <label className="flex items-center gap-2"><input type="checkbox" checked={l.enabled} disabled={toggle.isPending} onChange={e => toggle.mutate(e.target.checked)} /> Let Echo adjust the scoring</label>
          <Button variant="quiet" onClick={() => act.mutate('review')} disabled={act.isPending}>Review now</Button>
          {l.ownerWeights && <Button variant="quiet" onClick={() => act.mutate('reset')} disabled={act.isPending}>Put my weights back</Button>}
        </div>
      )}
      {act.data && <p role="status" className="mt-2 text-sm text-ok">{act.data.message}</p>}
      {error && <p role="alert" className="mt-2 text-sm text-bad">{error.message}</p>}
      {l.reviews.length > 0 && (
        <ul className="mt-3 divide-y divide-line text-sm">{l.reviews.map(r => <li key={r.at} className="flex flex-wrap gap-x-3 py-1.5"><span className="w-28 shrink-0 text-muted">{when(r.at, m.timezone)}</span><span className="min-w-0 flex-1 basis-60">{r.reason}</span></li>)}</ul>
      )}
    </Card>
  )
}
