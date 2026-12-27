import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import ChipInput from '../components/ChipInput'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton } from '../components/ui'
import { ApiError, api, apiDelete, apiPost, apiPut } from '../lib/api'
import { ago, runTone, when } from '../lib/format'
import type { BrandProfile, BrandProfileInput, ChannelList, ChannelState, ContentSettings, NewsSource, Presenter, SourceCategory, SourceList, TopicSettings, Workspace, YouTubePlaylists } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'
import { AddWorkspaceCard, WorkspaceCard } from '../components/WorkspaceSettings'
import { InstagramPicker } from '../components/InstagramPicker'
import { useAuth } from '../lib/session'

const LANGUAGES = [
  { code: 'en', label: 'English' },
  { code: 'kn', label: 'Kannada' },
  { code: 'hi', label: 'Hindi' },
]

const SLIDERS = [
  { key: 'toneFormal', left: 'Casual', right: 'Formal' },
  { key: 'toneTechnical', left: 'Plain', right: 'Technical' },
  { key: 'toneOpinion', left: 'Neutral', right: 'Opinionated' },
] as const

const MAX_TEXT = 300

export default function SettingsPage() {
  const { current } = useWorkspace()
  const { me } = useAuth()
  if (!current) return null
  const news = current.newsShift
  return (
    <>
      <PageHeader title="Settings" subtitle={current.name}
        actions={current.role === 'Owner' && <Link to="/activity" className="text-sm font-medium text-brand hover:underline">Activity and services</Link>} />
      {/* key: switching workspace starts a fresh form */}
      {current.role === 'Owner' && <WorkspaceCard key={`workspace-${current.slug}`} workspace={current} />}
      {news && <div className="mt-4"><BrandProfileForm key={current.slug} workspace={current} /></div>}
      <ChannelsCard key={`channels-${current.slug}`} workspace={current} />
      {news && <><WritingCard key={`writing-${current.slug}`} workspace={current} />
      <PresenterCard key={`presenter-${current.slug}`} workspace={current} />
      <SourcesCard key={`sources-${current.slug}`} workspace={current} />
      <TopicScoring key={`topics-${current.slug}`} workspace={current} />
      {current.role === 'Owner' && <TestEmail workspace={current} />}</>}
      {me?.canAddWorkspace && <AddWorkspaceCard />}
    </>
  )
}

function BrandProfileForm({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/brand-profile`
  const q = useQuery({ queryKey: ['brand-profile', workspace.slug], queryFn: () => api<BrandProfile>(url) })
  if (q.error) return <ErrorNote message={(q.error as Error).message} />
  if (!q.data) return <Card><Skeleton className="h-64 w-full" /></Card>
  return <BrandProfileEditor url={url} slug={workspace.slug} loaded={q.data} />
}

const toInput = ({ updatedAt: _u, canEdit: _c, ...input }: BrandProfile): BrandProfileInput => input

function BrandProfileEditor({ url, slug, loaded }: { url: string; slug: string; loaded: BrandProfile }) {
  const queryClient = useQueryClient()
  const [form, setForm] = useState<BrandProfileInput>(() => toInput(loaded))
  const [saved, setSaved] = useState(false)

  const save = useMutation({
    mutationFn: (input: BrandProfileInput) => apiPut<BrandProfile>(url, input),
    onSuccess: data => {
      queryClient.setQueryData(['brand-profile', slug], data)
      setForm(toInput(data))
      setSaved(true)
      window.setTimeout(() => setSaved(false), 3000)
    },
  })

  const readOnly = !loaded.canEdit
  const fieldErrors = save.error instanceof ApiError ? save.error.fields : {}
  const errorFor = (field: string) => fieldErrors[field]?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)
  const set = <K extends keyof BrandProfileInput>(key: K, value: BrandProfileInput[K]) => {
    setSaved(false)
    setForm(f => ({ ...f, [key]: value }))
  }

  function submit(e: FormEvent) {
    e.preventDefault()
    save.mutate(form)
  }

  const text = 'mt-1 w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm disabled:opacity-70'

  return (
    <Card title="Brand profile">
      <p className="-mt-1 mb-4 text-sm text-muted">
        Echo writes every post and script in this voice.{readOnly && ' You can view this profile; only the owner or an editor can change it.'}
      </p>
      <form onSubmit={submit} className="space-y-5">
        <div>
          <label htmlFor="voice" className="block text-sm font-medium">Voice</label>
          <textarea id="voice" rows={2} maxLength={MAX_TEXT} disabled={readOnly} value={form.voice}
            onChange={e => set('voice', e.target.value)} className={text} />
          <p className="text-right text-label text-muted">{form.voice.length}/{MAX_TEXT}</p>
          {errorFor('voice')}
        </div>
        <div>
          <label htmlFor="audience" className="block text-sm font-medium">Audience</label>
          <input id="audience" maxLength={MAX_TEXT} disabled={readOnly} value={form.audience}
            onChange={e => set('audience', e.target.value)} className={text} />
          {errorFor('audience')}
        </div>

        <fieldset className="space-y-3">
          <legend className="text-sm font-medium">Tone</legend>
          {SLIDERS.map(s => (
            <div key={s.key}>
              <div className="flex justify-between text-label text-muted"><span>{s.left}</span><span>{form[s.key]}</span><span>{s.right}</span></div>
              <input type="range" min={0} max={100} step={5} disabled={readOnly} value={form[s.key]}
                aria-label={`${s.left} to ${s.right}`} onChange={e => set(s.key, Number(e.target.value))} className="w-full" />
              {errorFor(s.key)}
            </div>
          ))}
        </fieldset>

        <div className="grid gap-5 md:grid-cols-2">
          <div>
            <ChipInput id="banned" label="Banned words" hint="Echo never uses these. Press Enter after each one."
              values={form.bannedWords} max={30} disabled={readOnly} placeholder="e.g. revolutionary"
              onChange={v => set('bannedWords', v)} prepare={v => v.toLowerCase()} />
            {errorFor('bannedWords')}
          </div>
          <div>
            <ChipInput id="hashtags" label="Default hashtags" hint="Letters, numbers or _ only."
              values={form.defaultHashtags} max={10} disabled={readOnly} placeholder="#AI"
              onChange={v => set('defaultHashtags', v)} prepare={v => (v.startsWith('#') ? v : `#${v}`).replace(/\s+/g, '')} />
            {errorFor('defaultHashtags')}
          </div>
        </div>

        <div>
          <ChipInput id="banned-topics" label="Banned topics" hint="News about these is dropped by Echo's morning radar (whole words, any case)."
            values={form.bannedTopics} max={30} disabled={readOnly} placeholder="e.g. crypto"
            onChange={v => set('bannedTopics', v)} prepare={v => v.toLowerCase()} />
          {errorFor('bannedTopics')}
        </div>

        <fieldset>
          <legend className="text-sm font-medium">Languages</legend>
          <div className="mt-1 flex flex-wrap gap-4">
            {LANGUAGES.map(l => (
              <label key={l.code} className="flex items-center gap-2 text-sm">
                <input type="checkbox" disabled={readOnly} checked={form.languages.includes(l.code)}
                  onChange={e => set('languages', e.target.checked
                    ? [...form.languages, l.code]
                    : form.languages.filter(c => c !== l.code))} />
                {l.label}
              </label>
            ))}
          </div>
          {errorFor('languages')}
        </fieldset>

        {save.error && <ErrorNote message={(save.error as Error).message} />}
        {!readOnly && (
          <div className="flex items-center gap-3">
            <Button type="submit" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save brand profile'}</Button>
            {saved && <span role="status" className="text-sm text-ok">Brand profile saved</span>}
          </div>
        )}
      </form>
    </Card>
  )
}

function TestEmail({ workspace }: { workspace: Workspace }) {
  const send = useMutation({ mutationFn: () => apiPost<{ sentTo: string }>(`/api/workspaces/${workspace.slug}/test-email`) })
  return (
    <Card title="Email check" className="mt-4">
      <p className="mb-3 text-sm text-muted">Sends a test email to you. Locally it lands in Mailpit (localhost:8028).</p>
      <div className="flex flex-wrap items-center gap-3">
        <Button variant="quiet" onClick={() => send.mutate()} disabled={send.isPending}>{send.isPending ? 'Sending…' : 'Send test email'}</Button>
        {send.data && <span role="status" className="text-sm text-ok">Sent to {send.data.sentTo}</span>}
        {send.error && <span role="alert" className="text-sm text-bad">{(send.error as Error).message}</span>}
      </div>
    </Card>
  )
}

const CATEGORIES: SourceCategory[] = ['Vendor', 'News', 'Developer', 'Search']
const KIND_LABEL: Record<NewsSource['kind'], string> = {
  Rss: 'Feed', HackerNews: 'Hacker News API', GitHubTrending: 'GitHub search', GroundedSearch: 'Gemini + Google Search',
}

function SourcesCard({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/sources`
  const queryClient = useQueryClient()
  const q = useQuery({ queryKey: ['sources', workspace.slug], queryFn: () => api<SourceList>(url) })
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['sources', workspace.slug] })
  const update = useMutation({
    mutationFn: ({ id, ...change }: { id: string; enabled?: boolean; weight?: number }) => apiPut<NewsSource>(`${url}/${id}`, change),
    onSuccess: refresh,
  })
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`${url}/${id}`), onSuccess: refresh })

  if (q.error) return <div className="mt-4"><ErrorNote message={(q.error as Error).message} /></div>
  if (!q.data) return <Card className="mt-4"><Skeleton className="h-40 w-full" /></Card>
  const { sources, canEdit } = q.data
  const enabled = sources.filter(s => s.enabled).length

  return (
    <Card title="News sources" className="mt-4">
      <p className="-mt-1 mb-3 text-sm text-muted">
        Echo reads these every morning at 06:30 IST ({enabled} of {sources.length} on). Weight 1–5 says how much a story from a source counts when topics are ranked.
        {!canEdit && ' Only the owner can change them.'}
      </p>
      <div className="overflow-x-auto">
        <table className="w-full min-w-[40rem] text-sm">
          <thead className="text-left text-label text-muted">
            <tr><th className="py-1 pr-2">On</th><th className="pr-2">Source</th><th className="pr-2">Type</th><th className="pr-2">Weight</th><th className="pr-2">Last shift</th>{canEdit && <th />}</tr>
          </thead>
          <tbody className="divide-y divide-line">
            {sources.map(s => (
              <tr key={s.id} className={s.enabled ? '' : 'opacity-60'}>
                <td className="py-2 pr-2">
                  <input type="checkbox" aria-label={`${s.name} on`} checked={s.enabled} disabled={!canEdit || update.isPending}
                    onChange={e => update.mutate({ id: s.id, enabled: e.target.checked })} />
                </td>
                <td className="pr-2">
                  <span className="font-medium">{s.name}</span>
                  <span className="block text-label text-muted">{s.category}{s.requireAiKeywords ? ' · AI stories only' : ''}</span>
                </td>
                <td className="pr-2 text-muted">{KIND_LABEL[s.kind]}</td>
                <td className="pr-2">
                  <select aria-label={`${s.name} weight`} value={s.weight} disabled={!canEdit || update.isPending}
                    onChange={e => update.mutate({ id: s.id, weight: Number(e.target.value) })}
                    className="rounded border border-line bg-surface px-1 py-0.5">
                    {[1, 2, 3, 4, 5].map(w => <option key={w} value={w}>{w}</option>)}
                  </select>
                </td>
                <td className="pr-2">
                  {s.lastRunAt
                    ? <span title={s.lastError ?? ''}><Chip tone={runTone(s.lastStatus)}>{s.lastStatus}</Chip> <span className="text-label text-muted">{s.lastItemCount} items · {ago(s.lastRunAt)}</span></span>
                    : <span className="text-label text-muted">not run yet</span>}
                  {s.lastStatus === 'failed' && s.lastError && <span className="block max-w-64 truncate text-label text-bad">{s.lastError}</span>}
                </td>
                {canEdit && (
                  <td className="text-right">
                    {s.kind === 'Rss' && (
                      <button type="button" onClick={() => { if (window.confirm(`Remove ${s.name}?`)) remove.mutate(s.id) }}
                        className="rounded px-2 py-1 text-label text-muted hover:bg-bad-soft hover:text-bad">Remove</button>
                    )}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {(update.error || remove.error) && <div className="mt-2"><ErrorNote message={((update.error ?? remove.error) as Error).message} /></div>}
      {canEdit && <AddSource url={url} onAdded={refresh} />}
    </Card>
  )
}

function AddSource({ url, onAdded }: { url: string; onAdded: () => void }) {
  const [name, setName] = useState('')
  const [feed, setFeed] = useState('')
  const [category, setCategory] = useState<SourceCategory>('News')
  const [weight, setWeight] = useState(3)
  const add = useMutation({
    mutationFn: () => apiPost<NewsSource>(url, { name, url: feed, category, weight }),
    onSuccess: () => { setName(''); setFeed(''); onAdded() },
  })
  const fields = add.error instanceof ApiError ? add.error.fields : {}
  const input = 'rounded-lg border border-line bg-surface px-3 py-2 text-sm'

  function submit(e: FormEvent) {
    e.preventDefault()
    add.mutate()
  }

  return (
    <form onSubmit={submit} className="mt-4 border-t border-line pt-4">
      <h3 className="mb-2 text-sm font-medium">Add an RSS or Atom feed</h3>
      <div className="flex flex-wrap gap-2">
        <input aria-label="Source name" placeholder="Name, e.g. Mistral news" value={name} onChange={e => setName(e.target.value)} className={`${input} w-48`} />
        <input aria-label="Feed address" placeholder="https://…/feed.xml" value={feed} onChange={e => setFeed(e.target.value)} className={`${input} min-w-64 flex-1`} />
        <select aria-label="Category" value={category} onChange={e => setCategory(e.target.value as SourceCategory)} className={input}>
          {CATEGORIES.filter(c => c !== 'Search').map(c => <option key={c} value={c}>{c}</option>)}
        </select>
        <select aria-label="Weight" value={weight} onChange={e => setWeight(Number(e.target.value))} className={input}>
          {[1, 2, 3, 4, 5].map(w => <option key={w} value={w}>Weight {w}</option>)}
        </select>
        <Button type="submit" variant="quiet" disabled={add.isPending || !name.trim() || !feed.trim()}>{add.isPending ? 'Adding…' : 'Add source'}</Button>
      </div>
      {Object.values(fields).flat().map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)}
      {add.error && Object.keys(fields).length === 0 && <p className="mt-1 text-label text-bad">{(add.error as Error).message}</p>}
    </form>
  )
}

const WEIGHTS = [
  { key: 'weightRecency', label: 'Recency', hint: 'newer stories score higher' },
  { key: 'weightSources', label: 'Sources', hint: 'more independent sources, higher source weight' },
  { key: 'weightDepth', label: 'Technical depth', hint: 'Gemini rates 1–5 for this audience' },
  { key: 'weightFit', label: 'Audience fit', hint: 'mentions the focus keywords and audience words' },
  { key: 'weightNovelty', label: 'Novelty', hint: 'penalty if picked in 14 days or shown in 3' },
] as const

type TopicSettingsInput = Omit<TopicSettings, 'canEdit'>

function TopicScoring({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/topic-settings`
  const queryClient = useQueryClient()
  const q = useQuery({ queryKey: ['topic-settings', workspace.slug], queryFn: () => api<TopicSettings>(url) })
  if (q.error) return <div className="mt-4"><ErrorNote message={(q.error as Error).message} /></div>
  if (!q.data) return <Card className="mt-4"><Skeleton className="h-40 w-full" /></Card>
  return <TopicScoringEditor url={url} loaded={q.data} onSaved={d => queryClient.setQueryData(['topic-settings', workspace.slug], d)} />
}

function TopicScoringEditor({ url, loaded, onSaved }: { url: string; loaded: TopicSettings; onSaved: (s: TopicSettings) => void }) {
  const [form, setForm] = useState<TopicSettingsInput>(() => { const { canEdit: _c, ...rest } = loaded; return rest })
  const [saved, setSaved] = useState(false)
  const save = useMutation({
    mutationFn: () => apiPut<TopicSettings>(url, form),
    onSuccess: d => { onSaved(d); setSaved(true); window.setTimeout(() => setSaved(false), 3000) },
  })
  const readOnly = !loaded.canEdit
  const total = WEIGHTS.reduce((n, w) => n + form[w.key], 0)
  const fields = save.error instanceof ApiError ? save.error.fields : {}
  const set = <K extends keyof TopicSettingsInput>(k: K, v: TopicSettingsInput[K]) => { setSaved(false); setForm(f => ({ ...f, [k]: v })) }

  return (
    <Card title="Topic scoring" className="mt-4">
      <p className="-mt-1 mb-3 text-sm text-muted">
        After each shift Echo groups the news into topics and scores each one out of 100. The five weights below must add up to 100.
        {readOnly && ' Only the owner can change them.'}
      </p>
      <div className="space-y-3">
        {WEIGHTS.map(w => (
          <div key={w.key}>
            <div className="flex justify-between text-sm"><span><span className="font-medium">{w.label}</span> <span className="text-label text-muted">{w.hint}</span></span><span>{form[w.key]}</span></div>
            <input type="range" min={0} max={60} step={5} value={form[w.key]} disabled={readOnly} aria-label={`${w.label} weight`}
              onChange={e => set(w.key, Number(e.target.value))} className="w-full" />
          </div>
        ))}
        <p className={`text-sm font-medium ${total === 100 ? 'text-ok' : 'text-bad'}`}>Total {total} / 100</p>
        {fields.weights?.map(m => <p key={m} className="text-label text-bad">{m}</p>)}
      </div>
      <div className="mt-4 grid gap-4 md:grid-cols-2">
        <div>
          <ChipInput id="focus" label="Focus keywords" hint="A topic that mentions these fits the audience better."
            values={form.focusKeywords} max={30} disabled={readOnly} placeholder="e.g. agents"
            onChange={v => set('focusKeywords', v)} prepare={v => v.toLowerCase()} />
          {fields.focusKeywords?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)}
        </div>
        <div className="space-y-3 text-sm">
          <label className="block">
            <span className="flex justify-between"><span className="font-medium">Minimum trust</span><span>{form.minTrust}</span></span>
            <input type="range" min={50} max={100} step={5} value={form.minTrust} disabled={readOnly} aria-label="Minimum trust"
              onChange={e => set('minTrust', Number(e.target.value))} className="w-full" />
            <span className="text-label text-muted">How well the sources must back a topic up before it becomes a card. Up to 20 points below goes under “Needs a look”. Above 90 many days will have no cards.</span>
          </label>
          {fields.minTrust?.map(m => <p key={m} className="text-label text-bad">{m}</p>)}
          <label className="block">
            <span className="flex justify-between"><span className="font-medium">Minimum interest</span><span>{form.minInterest}</span></span>
            <input type="range" min={0} max={100} step={5} value={form.minInterest} disabled={readOnly} aria-label="Minimum interest"
              onChange={e => set('minInterest', Number(e.target.value))} className="w-full" />
          </label>
          {fields.minInterest?.map(m => <p key={m} className="text-label text-bad">{m}</p>)}
          <label className="flex items-center gap-2">Cards per shift
            <select value={form.cardsPerBuild} disabled={readOnly} onChange={e => set('cardsPerBuild', Number(e.target.value))}
              className="rounded border border-line bg-surface px-2 py-1">
              {[3, 4, 5, 6, 7, 8].map(n => <option key={n} value={n}>{n}</option>)}
            </select>
          </label>
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={form.sendToTelegram} disabled={readOnly} onChange={e => set('sendToTelegram', e.target.checked)} />
            Send the cards to my Telegram after the 06:30 shift
          </label>
        </div>
      </div>
      <div className="mt-4 grid gap-4 md:grid-cols-2">
        <div>
          <ChipInput id="blocked-sites" label="Never use these sites" hint="Their news is dropped, and they never count as a source."
            values={form.blockedSites} max={50} disabled={readOnly} placeholder="e.g. example.com" onChange={v => set('blockedSites', v)} prepare={v => v.toLowerCase()} />
          {fields.blockedSites?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)}
        </div>
        <div>
          <ChipInput id="allowed-sites" label="Use only these sites (optional)" hint="Leave this empty to allow every site. With entries, all other sites are ignored, so expect far fewer topics."
            values={form.allowedSites} max={50} disabled={readOnly} placeholder="e.g. openai.com" onChange={v => set('allowedSites', v)} prepare={v => v.toLowerCase()} />
          {fields.allowedSites?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)}
        </div>
      </div>
      {save.error && Object.keys(fields).length === 0 && <div className="mt-3"><ErrorNote message={(save.error as Error).message} /></div>}
      {!readOnly && (
        <div className="mt-4 flex items-center gap-3">
          <Button type="button" onClick={() => save.mutate()} disabled={save.isPending || total !== 100}>{save.isPending ? 'Saving…' : 'Save topic scoring'}</Button>
          {saved && <span role="status" className="text-sm text-ok">Saved. Use "Rebuild from latest shift" on Topics to see the effect.</span>}
        </div>
      )}
    </Card>
  )
}

/** Day 5 + Day 9: connected accounts (LinkedIn, YouTube) + Day 10 (Instagram). */
function ChannelsCard({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/channels`
  const q = useQuery({ queryKey: ['channels', workspace.slug], queryFn: () => api<ChannelList>(url) })
  // LinkedIn and Google send the browser back to /settings?linkedin|youtube=connected|error&message=…
  const [note] = useState(() => {
    const p = new URLSearchParams(window.location.search)
    const status = p.get('linkedin') ?? p.get('youtube')
    if (!status) return null
    return { ok: status === 'connected', text: p.get('message') ?? '' }
  })
  // Read once: another workspace's Settings must not show this sign-in's message.
  useEffect(() => { if (note) window.history.replaceState(window.history.state, '', window.location.pathname) }, [note])
  const li = q.data?.channels.find(c => c.channel === 'linkedin')
  const yt = q.data?.channels.find(c => c.channel === 'youtube')
  const ig = q.data?.channels.find(c => c.channel === 'instagram')
  const ytInfo = q.data?.youTube

  return (
    <Card title="Channels" className="mt-4">
      {note && <p role="status" className={`mb-3 text-sm ${note.ok ? 'text-ok' : 'text-bad'}`}>{note.text}</p>}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!q.data && !q.error && <Skeleton className="h-12 w-full" />}
      <div className="space-y-4">
        {li && (workspace.newsShift || li.connected) && <ChannelRow workspace={workspace} channel={li} label="LinkedIn" canManage={!!q.data?.canManage}
          disconnectNote="Echo will stop publishing here until you reconnect." />}
        {yt && (
          <div>
            <ChannelRow workspace={workspace} channel={yt} label="YouTube" canManage={!!q.data?.canManage}
              disconnectNote="SignalDesk forgets the Google sign-in and asks Google to revoke it, and deletes the YouTube numbers it has stored. Videos already uploaded stay on YouTube. To renew the sign-in, use Reconnect instead." />
            {yt.connected && !yt.expired && q.data?.canManage && <PlaylistPicker workspace={workspace} />}
            {yt.canConnect && ytInfo && (
              <ul className="mt-2 space-y-1 text-label text-muted">
                {!ytInfo.audited && <li>Uploads go up as <strong>private</strong>: make them public in YouTube Studio. Until Google's YouTube API audit passes, YouTube may lock an upload private; then upload it by hand and paste the link in the Studio.</li>}
                {ytInfo.refreshTokenDays > 0 && <li>While the Google app is in Testing, the connection lasts {ytInfo.refreshTokenDays} days: reconnect weekly.</li>}
                <li>Sign in with the Google account that owns {workspace.name}’s channel. While the Google app is in Testing, that account must be one of its test users.</li>
                {workspace.newsShift && <li>At most {ytInfo.maxUploadsPerDay} uploads by Echo in any 24 hours, so a mistake can't flood the channel (your own videos don't count).</li>}
              </ul>
            )}
          </div>
        )}
        {ig && (
          <div>
            <ChannelRow workspace={workspace} channel={ig} label="Instagram" canManage={!!q.data?.canManage}
              disconnectNote="SignalDesk forgets its copy of the token. Reels already published stay on Instagram; revoke the token itself in Meta Business settings." />
            {ig.connected && <InstagramLimit workspace={workspace} />}
            {ig.canConnect && q.data?.canManage && <InstagramPicker workspace={workspace} connected={ig.connected} />}
            {ig.canConnect && (
              <ul className="mt-2 space-y-1 text-label text-muted">
                <li>Videos go out as Reels with their thumbnail as the cover. Instagram allows 100 API posts in 24 hours.</li>
              </ul>
            )}
          </div>
        )}
      </div>
      <p className="mt-3 text-label text-muted">
        Echo publishes only after you approve. Tokens are stored encrypted and never shown. <Link to="/privacy" className="underline">Privacy policy</Link>
      </p>
    </Card>
  )
}

/** Day 9: the playlist every YouTube upload is added to. */
function PlaylistPicker({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/channels/youtube`
  const queryClient = useQueryClient()
  const q = useQuery({ queryKey: ['yt-playlists', workspace.slug], queryFn: () => api<YouTubePlaylists>(`${url}/playlists`) })
  const save = useMutation({
    mutationFn: (playlistId: string) => apiPut(`${url}/playlist`, { playlistId: playlistId || null }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['yt-playlists', workspace.slug] }),
  })
  if (q.error) return <p className="mt-2 text-label text-bad">Playlists: {(q.error as Error).message}</p>
  if (!q.data) return <Skeleton className="mt-2 h-8 w-72" />
  return (
    <div className="mt-2 flex flex-wrap items-center gap-2 text-sm">
      <label className="flex items-center gap-2">Playlist for Shorts
        <select value={q.data.selectedId ?? ''} onChange={e => save.mutate(e.target.value)} disabled={save.isPending || !q.data.canManage}
          className="rounded-lg border border-line bg-surface px-2 py-1">
          <option value="">None</option>
          {q.data.playlists.map(p => <option key={p.id} value={p.id}>{p.title} ({p.videos}{p.privacy && p.privacy !== 'public' ? `, ${p.privacy}` : ''})</option>)}
        </select>
      </label>
      {!q.data.canManage && <span className="text-label text-warn">Reconnect YouTube to allow playlists (Google asks for "Manage your YouTube account").</span>}
      {q.data.canManage && q.data.playlists.length === 0 && <span className="text-label text-muted">No playlists on the channel yet: create one in YouTube Studio.</span>}
      {save.isSuccess && <span className="text-label text-ok">Saved.</span>}
      {save.error && <span role="alert" className="text-label text-bad">{(save.error as Error).message}</span>}
    </div>
  )
}

/** Day 10: Instagram's publishing limit, read from Meta. */
function InstagramLimit({ workspace }: { workspace: Workspace }) {
  const q = useQuery({
    queryKey: ['instagram-limit', workspace.slug],
    queryFn: () => api<{ used: number; total: number; remaining: number }>(`/api/workspaces/${workspace.slug}/channels/instagram/limit`),
    retry: false,
  })
  if (q.error) return <p className="mt-1 text-label text-bad">{(q.error as Error).message}</p>
  if (!q.data) return null
  return <p className="mt-1 text-label text-muted">{q.data.used} of {q.data.total} API posts used in the last 24 hours ({q.data.remaining} left).</p>
}

function ChannelRow({ workspace, channel: c, label, canManage, disconnectNote }: {
  workspace: Workspace; channel: ChannelState; label: string; canManage: boolean; disconnectNote: string
}) {
  const url = `/api/workspaces/${workspace.slug}/channels/${c.channel}`
  const queryClient = useQueryClient()
  const connect = useMutation({
    mutationFn: () => apiPost<{ url?: string; message?: string }>(`${url}/connect`),
    // LinkedIn and YouTube answer with a sign-in page; Instagram (a system-user token from .env) connects at once.
    onSuccess: r => { if (r.url) window.location.href = r.url; else queryClient.invalidateQueries({ queryKey: ['channels', workspace.slug] }) },
  })
  const disconnect = useMutation({
    mutationFn: () => apiDelete(url),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['channels', workspace.slug] }),
  })
  return (
    <div className="flex flex-wrap items-center gap-3 text-sm">
      <span className="w-20 font-medium">{label}</span>
      {c.connected
        ? <Chip tone={c.expired ? 'bad' : c.expiresSoon ? 'warn' : 'ok'}>{c.expired ? 'Expired' : `Connected as ${c.accountName}`}</Chip>
        : <Chip>Not connected</Chip>}
      {c.connected && c.expiresAt && (
        <span className={`text-label ${c.expiresSoon || c.expired ? 'text-warn' : 'text-muted'}`}>
          {c.expired ? 'Reconnect to publish again.' : `Valid until ${when(c.expiresAt, workspace.timezone)}${c.expiresSoon ? ' · reconnect soon' : ''}`}
        </span>
      )}
      {canManage && c.canConnect && (c.connected || c.channel !== 'instagram') && (
        <Button variant={c.connected ? 'quiet' : 'primary'} onClick={() => connect.mutate()} disabled={connect.isPending}>
          {connect.isPending ? (label === 'Instagram' ? 'Checking the token…' : `Opening ${label === 'YouTube' ? 'Google' : label}…`) : c.connected ? 'Reconnect' : `Connect ${label}`}
        </Button>
      )}
      {canManage && c.connected && (
        <Button variant="quiet" onClick={() => { if (window.confirm(`Disconnect ${label}? ${disconnectNote}`)) disconnect.mutate() }}
          disabled={disconnect.isPending}>Disconnect</Button>
      )}
      {!c.canConnect && c.reason && <span className="text-label text-muted">{c.reason}</span>}
      {(connect.error || disconnect.error) && <span role="alert" className="text-bad">{((connect.error ?? disconnect.error) as Error).message}</span>}
    </div>
  )
}

/** Day 5: how Echo writes and where the source links go. */
function WritingCard({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/content-settings`
  const queryClient = useQueryClient()
  const q = useQuery({ queryKey: ['content-settings', workspace.slug], queryFn: () => api<ContentSettings>(url) })
  const save = useMutation({
    mutationFn: (s: Omit<ContentSettings, 'canEdit'>) => apiPut<ContentSettings>(url, s),
    onSuccess: d => queryClient.setQueryData(['content-settings', workspace.slug], d),
  })
  if (q.error) return <div className="mt-4"><ErrorNote message={(q.error as Error).message} /></div>
  if (!q.data) return <Card className="mt-4"><Skeleton className="h-24 w-full" /></Card>
  const s = q.data
  const ro = !s.canEdit
  return (
    <Card title="Writing" className="mt-4">
      <fieldset className="space-y-1 text-sm" disabled={ro || save.isPending}>
        <legend className="mb-1 font-medium">LinkedIn source links</legend>
        <label className="flex items-center gap-2">
          <input type="radio" name="links" checked={s.linkPlacement === 'Body'} onChange={() => save.mutate({ linkPlacement: 'Body', allowEmoji: s.allowEmoji })} />
          At the end of the post
        </label>
        <label className="flex items-center gap-2">
          <input type="radio" name="links" checked={s.linkPlacement === 'FirstComment'} onChange={() => save.mutate({ linkPlacement: 'FirstComment', allowEmoji: s.allowEmoji })} />
          In a first comment Echo adds right after posting
        </label>
      </fieldset>
      <label className="mt-3 flex items-center gap-2 text-sm">
        <input type="checkbox" checked={s.allowEmoji} disabled={ro || save.isPending} onChange={e => save.mutate({ linkPlacement: s.linkPlacement, allowEmoji: e.target.checked })} />
        Allow emoji in drafts
      </label>
      <p className="mt-2 text-label text-muted">Applies to packs written from now on. {ro && 'Only the owner can change these.'}</p>
      {save.error && <p role="alert" className="mt-2 text-sm text-bad">{(save.error as Error).message}</p>}
    </Card>
  )
}

/** Day 6: who presents the Short: the ElevenLabs voice, lip sync or voice only, base clips, and how to say tricky words. */
function PresenterCard({ workspace }: { workspace: Workspace }) {
  const url = `/api/workspaces/${workspace.slug}/presenter`
  const queryClient = useQueryClient()
  const q = useQuery({ queryKey: ['presenter', workspace.slug], queryFn: () => api<Presenter>(url) })
  const [form, setForm] = useState<Omit<Presenter, 'availableClips' | 'canEdit' | 'problem' | 'fictional'> | null>(null)
  const save = useMutation({
    mutationFn: (f: NonNullable<typeof form>) => apiPut<Presenter>(url, f),
    onSuccess: d => { queryClient.setQueryData(['presenter', workspace.slug], d); setForm(null) },
  })
  if (q.error) return <div className="mt-4"><ErrorNote message={(q.error as Error).message} /></div>
  if (!q.data) return <Card className="mt-4"><Skeleton className="h-40 w-full" /></Card>
  const p = q.data
  const f = form ?? { voiceId: p.voiceId, avatarEngine: p.avatarEngine, baseClips: p.baseClips, pronunciations: p.pronunciations, shortLanguage: p.shortLanguage, accentColor: p.accentColor, endTitle: p.endTitle, endSubtitle: p.endSubtitle, youTubeHandle: p.youTubeHandle, instagramHandle: p.instagramHandle }
  const ro = !p.canEdit || save.isPending
  const fields = save.error instanceof ApiError ? save.error.fields : {}
  const err = (k: string) => fields[k]?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)
  const set = (patch: Partial<typeof f>) => setForm({ ...f, ...patch })
  const toggleClip = (c: string) => set({ baseClips: f.baseClips.includes(c) ? f.baseClips.filter(x => x !== c) : [...f.baseClips, c] })
  const missing = f.baseClips.filter(c => !p.availableClips.includes(c))
  return (
    <Card title="Presenter" className="mt-4">
      <form className="space-y-4 text-sm" onSubmit={e => { e.preventDefault(); save.mutate(f) }}>
        <div>
          <label htmlFor="voice" className="font-medium">ElevenLabs voice id</label>
          <input id="voice" value={f.voiceId} disabled={ro} onChange={e => set({ voiceId: e.target.value.trim() })}
            className="mt-1 block w-full max-w-md rounded-lg border border-line bg-surface px-3 py-2 font-mono" placeholder="e.g. a cloned voice id" />
          {err('voiceId')}
        </div>
        <fieldset disabled={ro}>
          <legend className="font-medium">Video</legend>
          <label className="mt-1 flex items-center gap-2">
            <input type="radio" name="engine" checked={f.avatarEngine === 'VoiceOnly'} onChange={() => set({ avatarEngine: 'VoiceOnly' })} />
            Voice only (voice over visuals)
          </label>
          <label className="flex items-center gap-2">
            <input type="radio" name="engine" disabled={p.fictional} checked={f.avatarEngine === 'Lipsync'} onChange={() => set({ avatarEngine: 'Lipsync' })} />
            Lip sync a recorded face for the hook and the close {p.fictional && <span className="text-label text-muted">(not for fictional workspaces)</span>}
          </label>
          {err('avatarEngine')}
        </fieldset>
        {f.avatarEngine === 'Lipsync' && (
          <fieldset disabled={ro}>
            <legend className="font-medium">Base clips</legend>
            {p.availableClips.length === 0 && <p className="text-label text-muted">No clips found. Put the recorded .mp4 files in .local\base-clips on the computer running SignalDesk.</p>}
            <div className="mt-1 flex flex-wrap gap-3">
              {p.availableClips.map(c => (
                <label key={c} className="flex items-center gap-1.5"><input type="checkbox" checked={f.baseClips.includes(c)} onChange={() => toggleClip(c)} />{c}</label>
              ))}
            </div>
            {missing.length > 0 && <p className="mt-1 text-label text-bad">Not found in the clips folder: {missing.join(', ')}</p>}
            <p className="mt-1 text-label text-muted">Echo picks one clip per pack, so videos don't all start the same way.</p>
            {err('baseClips')}
          </fieldset>
        )}
        <div className="flex flex-wrap gap-6">
          <div>
            <label htmlFor="lang" className="font-medium">Short language</label>
            <select id="lang" value={f.shortLanguage} disabled={ro} onChange={e => set({ shortLanguage: e.target.value as Presenter['shortLanguage'] })}
              className="mt-1 block rounded-lg border border-line bg-surface px-3 py-2">
              <option value="en">English</option>
              <option value="hi">Hindi (translated, needs Gemini)</option>
              <option value="kn">Kannada (translated, needs Gemini)</option>
            </select>
            {err('shortLanguage')}
          </div>
          <div>
            <label htmlFor="accent" className="font-medium">Accent colour</label>
            <div className="mt-1 flex items-center gap-2">
              <input id="accent" type="color" value={f.accentColor} disabled={ro} onChange={e => set({ accentColor: e.target.value.toUpperCase() })}
                className="h-10 w-14 rounded border border-line bg-surface" />
              <span className="font-mono text-label">{f.accentColor}</span>
            </div>
            {err('accentColor')}
          </div>
        </div>
        <p className="-mt-2 text-label text-muted">The Short's top bar, card numbers and caption highlight. For Hindi or Kannada, the voice must speak that language.</p>
        <fieldset disabled={ro} className="space-y-2">
          <legend className="font-medium">End screen (subscribe slide)</legend>
          <div className="grid gap-2 sm:grid-cols-2">
            {([['endTitle', 'Title', 'Daily AI signals'], ['endSubtitle', 'Line under it', 'for developers & builders'],
              ['youTubeHandle', 'YouTube handle', '@your-channel'], ['instagramHandle', 'Instagram handle', '@your.account']] as const).map(([key, label, hint]) => (
              <label key={key} className="block text-label">
                {label}
                <input value={f[key]} placeholder={hint} disabled={ro || (p.fictional && (key === 'youTubeHandle' || key === 'instagramHandle'))}
                  onChange={e => set({ [key]: e.target.value })} className="mt-1 block w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm" />
                {err(key)}
              </label>
            ))}
          </div>
          <p className="text-label text-muted">Shown for the last 3 seconds with a SUBSCRIBE button.{p.fictional ? ' Fictional workspaces show no real handles.' : ''}</p>
        </fieldset>
        <div>
          <ChipInput id="pron" label="Pronunciations" hint="word=how to say it, e.g. n8n=n eight n. Press Enter after each one." max={40}
            values={f.pronunciations} disabled={ro} onChange={v => set({ pronunciations: v })} />
          {err('pronunciations')}
        </div>
        {p.canEdit && (
          <div className="flex items-center gap-2">
            <Button type="submit" disabled={ro || form === null}>{save.isPending ? 'Saving…' : 'Save presenter'}</Button>
            {form && <Button type="button" variant="quiet" onClick={() => setForm(null)}>Cancel</Button>}
          </div>
        )}
        {!p.canEdit && <p className="text-label text-muted">Your role cannot change the presenter.</p>}
        {p.problem && <p className="text-sm text-bad">{p.problem}</p>}
        {save.error && !Object.keys(fields).length && <p role="alert" className="text-sm text-bad">{(save.error as Error).message}</p>}
      </form>
    </Card>
  )
}
