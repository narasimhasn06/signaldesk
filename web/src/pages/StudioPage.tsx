import { useState } from 'react'
import { useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton, type Tone } from '../components/ui'
import { api, apiPost, apiPut } from '../lib/api'
import { ago, when } from '../lib/format'
import type { ChannelName, Composition, Draft, DraftInput, DraftVersion, Pack, PackAction, PackList, PackStatus, RenderEstimate, RenderInfo, RenderList, RenderStatus, VideoApproval, Workspace, YouTubePrivacy } from '../lib/types'
import { lineDiff } from '../lib/diff'
import { useWorkspace } from '../lib/workspaceContext'
import { ScheduleControl, ScheduledLines } from '../components/Schedule'

const statusLabel: Record<PackStatus, string> = {
  Writing: 'Writing…', NeedsFixes: 'Needs fixes', AwaitingApproval: 'Waiting for approval', ReadyToPublish: 'Ready to publish',
  Publishing: 'Publishing…', Published: 'Published', PublishFailed: 'Publish failed', Failed: 'Writer failed', Discarded: 'Discarded',
}
const statusTone: Record<PackStatus, Tone> = {
  Writing: 'info', NeedsFixes: 'bad', AwaitingApproval: 'warn', ReadyToPublish: 'echo', Publishing: 'info', Published: 'ok', PublishFailed: 'bad', Failed: 'bad', Discarded: 'neutral',
}
const channelLabel: Record<ChannelName, string> = { linkedin: 'LinkedIn', script: 'Short script', youtube: 'YouTube', instagram: 'Instagram' }

/** Day 5: content packs. Each picked topic becomes four drafts; every claim is checked against the sources before approval. */
export default function StudioPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return <Studio key={current.slug} workspace={current} />
}

function Studio({ workspace }: { workspace: Workspace }) {
  const [params, setParams] = useSearchParams()
  const base = `/api/workspaces/${workspace.slug}`
  const list = useQuery({ queryKey: ['packs', workspace.slug], queryFn: () => api<PackList>(`${base}/packs`), refetchInterval: 15_000 })
  const topicParam = params.get('topic')
  const fromTopic = topicParam ? list.data?.packs.find(p => p.topicId === topicParam)?.id : undefined
  const [showDiscarded, setShowDiscarded] = useState(false)
  const packs = list.data?.packs ?? []
  const discarded = packs.filter(p => p.status === 'Discarded').length
  const shown = packs.filter(p => showDiscarded || p.status !== 'Discarded' || p.id === params.get('pack'))
  const selected = params.get('pack') ?? fromTopic ?? shown[0]?.id ?? null
  const select = (id: string) => setParams({ pack: id })

  return (
    <>
      <PageHeader title="Studio" subtitle={`${workspace.name} · content packs from picked topics`} />
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {topicParam && list.data && !fromTopic && !params.get('pack') && <WriteForTopic workspace={workspace} topicId={topicParam} onDone={select} />}
      {list.data && list.data.packs.length === 0 && !topicParam && (
        <Card><p className="text-sm text-muted">No content packs yet. Pick a topic on the Topics page (or in Telegram) and Echo writes the pack in about a minute.</p></Card>
      )}
      {!list.data && !list.error && <Card><Skeleton className="h-40 w-full" /></Card>}
      {list.data && list.data.packs.length > 0 && (
        <div className="grid gap-4 lg:grid-cols-[18rem_1fr]">
          <nav aria-label="Content packs" className="space-y-2">
            {shown.map(p => (
              <button key={p.id} onClick={() => select(p.id)}
                className={`w-full rounded-card border p-3 text-left text-sm ${p.id === selected ? 'border-brand bg-surface' : 'border-line bg-surface hover:bg-sunken'}`}>
                <span className="line-clamp-2 font-medium">{p.topicTitle}</span>
                <span className="mt-1 flex flex-wrap items-center gap-1.5">
                  <Chip tone={statusTone[p.status]}>{statusLabel[p.status]}</Chip>
                  {p.unsupported > 0 && <Chip tone="bad">{p.unsupported} unsupported</Chip>}
                  <span className="text-label text-muted">{ago(p.createdAt)}</span>
                </span>
              </button>
            ))}
            {discarded > 0 && (
              <button className="px-1 text-sm text-muted underline" onClick={() => setShowDiscarded(v => !v)}>{showDiscarded ? 'Hide discarded' : `Show ${discarded} discarded`}</button>
            )}
          </nav>
          {selected && <PackView key={selected} workspace={workspace} packId={selected} />}
        </div>
      )}
    </>
  )
}

function WriteForTopic({ workspace, topicId, onDone }: { workspace: Workspace; topicId: string; onDone: (id: string) => void }) {
  const queryClient = useQueryClient()
  const write = useMutation({
    mutationFn: () => apiPost<PackAction>(`/api/workspaces/${workspace.slug}/topics/${topicId}/pack`),
    onSuccess: r => { queryClient.invalidateQueries({ queryKey: ['packs', workspace.slug] }); onDone(r.pack.id) },
  })
  return (
    <Card className="mb-4">
      <p className="text-sm">This topic has no content pack yet. A Pick starts the writer in the background; you can also start it now.</p>
      <div className="mt-3 flex items-center gap-3">
        <Button onClick={() => write.mutate()} disabled={write.isPending}>{write.isPending ? 'Writing (up to a minute)…' : 'Write the content pack'}</Button>
        {write.error && <span role="alert" className="text-sm text-bad">{(write.error as Error).message}</span>}
      </div>
    </Card>
  )
}

function PackView({ workspace, packId }: { workspace: Workspace; packId: string }) {
  const queryClient = useQueryClient()
  const url = `/api/workspaces/${workspace.slug}/packs/${packId}`
  const q = useQuery({
    queryKey: ['pack', workspace.slug, packId],
    queryFn: () => api<Pack>(url),
    refetchInterval: d => {
      const x = d.state.data
      const busy = x?.status === 'Writing' || x?.status === 'Publishing' || x?.instagram.state === 'Queued' || x?.instagram.state === 'Publishing'
        || x?.schedules.some(s => s.status === 'Publishing')
      return busy ? 4_000 : 20_000
    },
  })
  const [message, setMessage] = useState<{ text: string; ok: boolean; at: number } | null>(null)
  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['pack', workspace.slug, packId] })
    queryClient.invalidateQueries({ queryKey: ['packs', workspace.slug] })
  }
  const action = useMutation({
    mutationFn: (a: 'approve' | 'approve?channel=video' | 'publish' | 'regenerate' | 'send' | 'request-approval' | 'discard' | 'restore') => apiPost<PackAction>(`${url}/${a}`),
    onSuccess: r => { queryClient.setQueryData(['pack', workspace.slug, packId], r.pack); setMessage({ text: r.message, ok: true, at: Date.now() }); refresh() },
    onError: e => { setMessage({ text: (e as Error).message, ok: false, at: Date.now() }); refresh() },
  })

  const done = (r: PackAction | null, ok: boolean, text?: string) => {
    if (r) queryClient.setQueryData(['pack', workspace.slug, packId], r.pack)
    setMessage({ text: text ?? r?.message ?? (ok ? '' : 'Failed'), ok, at: Date.now() })
    refresh()
  }

  const p = q.data
  if (q.error) return <ErrorNote message={(q.error as Error).message} />
  if (!p) return <Card><Skeleton className="h-96 w-full" /></Card>

  const unsupported = p.claims.filter(c => c.verdict === 'Unsupported')
  const published = p.publications.find(x => x.succeeded && x.channel === 'linkedin')
  const canApproveNow = p.canApprove && (p.status === 'AwaitingApproval' || p.status === 'PublishFailed') && p.approval.decision !== 'Blocked'
  // Echo's own objections go into the question before anything is published.
  const warning = p.signal.ready ? '' : `\n\nEcho advises against it:\n${p.signal.reasons.slice(0, 4).map(r => `• ${r}`).join('\n')}`
  const canPublishNow = p.canApprove && p.status === 'ReadyToPublish' && p.approvedAt !== null && p.approval.decision === 'Publish'

  return (
    <div className="space-y-4">
      <Card>
        <div className="flex flex-wrap items-center gap-2">
          <Chip tone={statusTone[p.status]}>{statusLabel[p.status]}</Chip>
          <span className="text-label text-muted">written by {p.writtenBy || '…'} · checked by {p.checkedBy || '…'} · updated {ago(p.updatedAt)}</span>
          {p.sentAt && <Chip tone="echo">On Telegram</Chip>}
        </div>
        <h2 className="mt-2 text-lg font-semibold leading-snug">{p.topicTitle}</h2>
        {['NeedsFixes', 'AwaitingApproval'].includes(p.status) && (
          <div className={`mt-3 rounded-lg px-3 py-2 text-sm ${p.signal.ready ? 'bg-ok-soft text-ok' : 'bg-warn-soft text-warn'}`}>
            <p className="font-medium">{p.signal.ready ? '✅ Ready: every claim is backed by a source' : '⚠️ Check this before you approve'}{p.signal.trust !== null && ` · Trust ${p.signal.trust}`}</p>
            {!p.signal.ready && <ul className="mt-1 list-disc pl-5">{p.signal.reasons.map(r => <li key={r}>{r}</li>)}</ul>}
          </div>
        )}
        <p className="mt-3 text-sm font-medium">LinkedIn post</p>

        {published?.url && (
          <p className="mt-2 text-sm text-ok">Published on LinkedIn {when(published.createdAt, workspace.timezone)} · <a className="underline" href={published.url} target="_blank" rel="noopener noreferrer">open the post ↗</a></p>
        )}
        {p.statusReason && p.status !== 'Published' && <p className="mt-2 text-sm text-muted">{p.statusReason}</p>}
        {p.approvedAt && <p className="mt-1 text-label text-muted">Approved {when(p.approvedAt, workspace.timezone)} by {p.approvedByName} via {p.approvedVia}</p>}

        {p.status !== 'Published' && p.status !== 'Writing' && p.status !== 'ReadyToPublish' && p.status !== 'Discarded' && (p.signal.ready || p.approval.decision !== 'Publish') && (
          <div className={`mt-3 rounded-lg px-3 py-2 text-sm ${p.approval.decision === 'Blocked' ? 'bg-bad-soft text-bad' : p.approval.decision === 'Publish' ? 'bg-ok-soft text-ok' : 'bg-sunken text-muted'}`}>
            <span className="font-medium">{p.approval.decision === 'Blocked' ? 'Approval blocked: ' : 'Approve: '}</span>{p.approval.reason}
          </div>
        )}

        <div className="mt-4 flex flex-wrap items-center gap-2">
          {canApproveNow && (
            <Button onClick={() => {
              const publishes = p.approval.decision === 'Publish'
              if (!publishes || window.confirm(`Approve and publish this post on LinkedIn now? It goes out publicly under your name.${warning}`)) action.mutate('approve')
            }} disabled={action.isPending}>
              {p.approval.decision !== 'Publish' ? 'Approve' : p.signal.ready ? 'Approve and publish' : 'Approve anyway and publish'}
            </Button>
          )}
          {canApproveNow && p.approval.decision === 'Publish' && (
            <ScheduleControl url={url} channel="linkedin" label="Approve and schedule…" onDone={done}
              confirmText={at => `Approve this post and publish it on LinkedIn at ${at.toLocaleString()}? It goes out publicly under your name then, unless you edit it or cancel the schedule first.${warning}`} />
          )}
          {canPublishNow && (
            <Button onClick={() => { if (window.confirm('Publish the approved post on LinkedIn now?')) action.mutate('publish') }} disabled={action.isPending}>Publish now</Button>
          )}
          {p.canEdit && <Button variant="quiet" onClick={() => action.mutate('regenerate')} disabled={action.isPending}>{action.isPending && action.variables === 'regenerate' ? 'Rewriting (up to 5 minutes)…' : 'Regenerate'}</Button>}
          {p.canApprove && ['AwaitingApproval', 'NeedsFixes', 'Failed', 'PublishFailed'].includes(p.status) && (
            <Button variant="quiet" onClick={() => action.mutate('discard')} disabled={action.isPending}>Discard</Button>
          )}
          {p.canApprove && p.status === 'Discarded' && <Button onClick={() => action.mutate('restore')} disabled={action.isPending}>Bring it back</Button>}
          {p.canApprove && p.telegramReady && !['Published', 'Writing', 'Discarded'].includes(p.status) && (
            <Button variant="quiet" onClick={() => action.mutate('send')} disabled={action.isPending}>{p.sentAt ? 'Send to Telegram again' : 'Send to Telegram'}</Button>
          )}
          {!p.canApprove && p.canRequestApproval && (
            <Button variant="quiet" onClick={() => action.mutate('request-approval')} disabled={action.isPending}>Ask the owner to approve</Button>
          )}
          {message && !(message.text.startsWith('Echo is still working') && new Date(p.updatedAt).getTime() > message.at) && <span role={message.ok ? 'status' : 'alert'} className={`text-sm ${message.ok ? 'text-ok' : 'text-bad'}`}>{message.text}</span>}
        </div>
        <ScheduledLines pack={p} channel="linkedin" url={url} timezone={workspace.timezone} onDone={done} />
        <VideoApprovalRow video={p.video} canApprove={p.canApprove} pending={action.isPending && action.variables === 'approve?channel=video'}
          timezone={workspace.timezone} onApprove={() => action.mutate('approve?channel=video')} />
        {p.video.state === 'Approved' || p.youTube.state === 'Uploaded' || p.youTube.state === 'Failed' || p.schedules.some(s => s.channel === 'youtube')
          ? <YouTubeRow workspace={workspace} pack={p} onDone={(r, ok, text) => done(r, ok, text)} />
          : null}
        {p.video.state === 'Approved' || !['NotReady', 'NotAllowed'].includes(p.instagram.state)
          ? <InstagramRow workspace={workspace} pack={p} onDone={done} />
          : null}
        {p.notes.length > 0 && (
          <ul className="mt-3 list-disc space-y-0.5 pl-5 text-label text-muted">{p.notes.map(n => <li key={n}>{n}</li>)}</ul>
        )}
      </Card>

      {p.status === 'Writing' && <Card><p className="text-sm text-muted">Echo is writing and checking the drafts. This page updates by itself.</p></Card>}

      <div className="grid items-start gap-4 2xl:grid-cols-[minmax(0,1fr)_26rem]">
        <Drafts workspace={workspace} pack={p} onSaved={(r) => { queryClient.setQueryData(['pack', workspace.slug, packId], r.pack); setMessage({ text: r.message, ok: true, at: Date.now() }); refresh() }} />
        <div className="space-y-4">
      {p.status !== 'Writing' && p.status !== 'Failed' && <VideoCard workspace={workspace} pack={p} />}

      <Card title={`Fact-check · ${p.claims.length} claim${p.claims.length === 1 ? '' : 's'}${unsupported.length ? ` · ${unsupported.length} not backed up` : ''}`}>
        {p.claims.length === 0 && <p className="text-sm text-muted">No factual claims found.</p>}
        <ul className="space-y-2">
          {p.claims.map(c => (
            <li key={c.id} className={`rounded-lg border px-3 py-2 text-sm ${c.verdict === 'Unsupported' ? 'border-bad/40 bg-bad-soft' : 'border-line'}`}>
              <div className="flex flex-wrap items-center gap-2">
                <Chip tone={c.verdict === 'Unsupported' ? 'bad' : 'ok'}>{c.verdict === 'Unsupported' ? 'Not backed up' : 'Backed up'}</Chip>
                <span className="text-label text-muted">{channelLabel[c.channel]} · {c.checkedBy}</span>
                {c.sourceUrl && <a href={c.sourceUrl} target="_blank" rel="noopener noreferrer" className="text-label text-brand underline">{c.sourceName ?? 'source'} ↗</a>}
              </div>
              <p className="mt-1">{c.text}</p>
              <p className="text-label text-muted">{c.reason}</p>
            </li>
          ))}
        </ul>
        {unsupported.length > 0 && <p className="mt-3 text-sm text-bad">Edit the drafts below to remove or fix these, then save: the check runs again and approval unlocks.</p>}
      </Card>

      <Card title="Sources">
        <ol className="space-y-1 text-sm">
          {p.sources.map(s => (
            <li key={s.number}><span className="text-muted">[{s.number}]</span> {s.name}: <a href={s.url} target="_blank" rel="noopener noreferrer" className="text-brand underline">{s.title}</a></li>
          ))}
        </ol>
      </Card>
        </div>
      </div>
    </div>
  )
}

/** Day 8: the Short is approved on its own, after its finished video exists. */
function VideoApprovalRow({ video, canApprove, pending, timezone, onApprove }: {
  video: VideoApproval; canApprove: boolean; pending: boolean; timezone: string; onApprove: () => void
}) {
  const tone: Tone = video.state === 'Approved' ? 'ok' : video.state === 'Blocked' ? 'warn' : 'info'
  return (
    <div className="mt-4 border-t border-line pt-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-medium">Short (YouTube and Instagram)</span>
        <Chip tone={tone}>{video.state === 'Approved' ? 'Approved' : video.state === 'Blocked' ? 'Not ready' : 'Waiting for approval'}</Chip>
      </div>
      {video.state === 'Approved'
        ? <p className="mt-1 text-label text-muted">Approved {video.approvedAt ? when(video.approvedAt, timezone) : ''} by {video.approvedByName} via {video.approvedVia}. Upload it to YouTube and publish it on Instagram below.</p>
        : <p className={`mt-1 text-sm ${video.state === 'Blocked' ? 'text-warn' : 'text-muted'}`}>{video.reason}</p>}
      {video.state === 'Pending' && canApprove && (
        <Button className="mt-2" onClick={() => { if (window.confirm('Approve this finished Short? The YouTube upload uses exactly this video.')) onApprove() }} disabled={pending}>
          Approve the Short
        </Button>
      )}
    </div>
  )
}

/** Day 9: upload the approved Short to YouTube (public, private or at a set time), or record a hand upload by its link. */
function YouTubeRow({ workspace, pack, onDone }: { workspace: Workspace; pack: Pack; onDone: (r: PackAction | null, ok: boolean, text?: string) => void }) {
  const yt = pack.youTube
  const packUrl = `/api/workspaces/${workspace.slug}/packs/${pack.id}`
  const url = `${packUrl}/youtube`
  const [privacy, setPrivacy] = useState<YouTubePrivacy>('private')
  const [schedule, setSchedule] = useState('')
  const [error, setError] = useState('')
  const [link, setLink] = useState('')
  const manual = useMutation({
    mutationFn: () => apiPost<PackAction>(`${url}/manual`, { url: link }),
    onSuccess: r => { setError(''); setLink(''); onDone(r, true) },
    onError: e => setError((e as Error).message),
  })
  const canRecord = pack.canApprove && yt.state !== 'NotAllowed' && yt.state !== 'Uploading' && yt.canUpload
  const upload = useMutation({
    mutationFn: () => apiPost<PackAction>(url, { privacy, publishAt: schedule ? new Date(schedule).toISOString() : null }),
    onSuccess: r => { setError(''); onDone(r, true) },
    onError: e => setError((e as Error).message),
  })
  const extras = useMutation({
    mutationFn: () => apiPost<PackAction>(`${url}/extras`),
    onSuccess: r => { setError(''); onDone(r, true) },
    onError: e => setError((e as Error).message),
  })
  const check = useMutation({
    mutationFn: () => apiPost<PackAction>(`${url}/refresh`),
    onSuccess: r => { setError(''); onDone(r, true) },
    onError: e => setError((e as Error).message),
  })
  const tone: Tone = yt.state === 'Uploaded' ? (yt.privacy === 'public' ? 'ok' : 'info') : yt.state === 'Failed' ? 'bad' : yt.state === 'Ready' ? 'info' : 'warn'
  const label = yt.state === 'Uploaded' ? `On YouTube · ${yt.privacy ?? 'private'}${yt.byHand ? ' · by hand' : ''}` : yt.state === 'Ready' ? 'Ready to upload'
    : yt.state === 'Failed' ? 'Upload failed' : yt.state === 'Uploading' ? 'Uploading…' : yt.state === 'NotAllowed' ? 'Not published here' : 'Not ready'
  const where = yt.account ? `YouTube, ${yt.account},` : 'YouTube'
  const confirmText = () => schedule
    ? `Upload this Short to ${where} now and schedule it public for ${new Date(schedule).toLocaleString()}?`
    : `Upload this Short to ${where} as ${privacy}?`
  return (
    <div className="mt-3 rounded-lg bg-sunken px-3 py-2">
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-medium">YouTube</span>
        <Chip tone={tone}>{label}</Chip>
        {yt.account && <span className="text-label text-muted">{yt.account}</span>}
        {yt.state !== 'NotAllowed' && <span className="text-label text-muted">{yt.remaining} of {yt.maxPerDay} uploads left today</span>}
      </div>
      <p className={`mt-1 text-sm ${yt.state === 'Failed' ? 'text-bad' : 'text-muted'}`}>{yt.reason}</p>
      {yt.state === 'Uploaded' && yt.url && (
        <p className="mt-1 text-sm">
          <a className="text-brand underline" href={yt.url} target="_blank" rel="noopener noreferrer">Open the Short ↗</a>
          {yt.studioUrl && <> · <a className="text-brand underline" href={yt.studioUrl} target="_blank" rel="noopener noreferrer">YouTube Studio ↗</a></>}
          {yt.uploadedAt && <span className="text-label text-muted"> · uploaded {when(yt.uploadedAt, workspace.timezone)}{yt.uploadedByName ? ` by ${yt.uploadedByName}` : ''}</span>}
          {yt.checkedAt && <span className="text-label text-muted"> · checked {ago(yt.checkedAt)}</span>}
        </p>
      )}
      {yt.state === 'Uploaded' && (
        <p className="mt-1 text-label text-muted">
          Thumbnail: {yt.thumbnailSet ? 'set' : 'not set'} · Playlist: {yt.playlistTitle ?? 'none'}
        </p>
      )}
      {yt.state === 'Uploaded' && (
        <div className="mt-2 flex flex-wrap gap-2">
          <Button variant="quiet" onClick={() => check.mutate()} disabled={check.isPending}>{check.isPending ? 'Checking…' : 'Check status on YouTube'}</Button>
          {pack.canApprove && (
            <Button variant="quiet" onClick={() => extras.mutate()} disabled={extras.isPending}>
              {extras.isPending ? 'Applying…' : 'Apply thumbnail and playlist'}
            </Button>
          )}
        </div>
      )}
      {yt.canUpload && (
        <div className="mt-2 flex flex-wrap items-end gap-3 text-sm">
          <label>Privacy
            <select value={privacy} onChange={e => setPrivacy(e.target.value as YouTubePrivacy)} disabled={!!schedule}
              className="ml-2 rounded-lg border border-line bg-surface px-2 py-1">
              <option value="private">Private</option>
              <option value="unlisted">Unlisted</option>
              <option value="public">Public</option>
            </select>
          </label>
          <label>Schedule public at (optional)
            <input type="datetime-local" value={schedule} onChange={e => setSchedule(e.target.value)}
              className="ml-2 rounded-lg border border-line bg-surface px-2 py-1" />
          </label>
          <Button onClick={() => { if (window.confirm(confirmText())) upload.mutate() }} disabled={upload.isPending}>
            {upload.isPending ? 'Uploading (up to a minute)…' : yt.state === 'Failed' ? 'Try the upload again' : 'Upload to YouTube'}
          </Button>
          {!schedule && pack.schedules.every(s => s.channel !== 'youtube') && (
            <ScheduleControl url={packUrl} channel="youtube" privacy={privacy} label="Upload later…" onDone={onDone}
              confirmText={at => `Upload this Short to YouTube as ${privacy} at ${at.toLocaleString()}?`} />
          )}
        </div>
      )}
      <ScheduledLines pack={pack} channel="youtube" url={packUrl} timezone={workspace.timezone} onDone={onDone} />
      {yt.canUpload && (
        <p className="mt-2 text-label text-muted">
          The title, description and tags go up as you see them in the YouTube tab. #Shorts is added to the description if it isn't there, and the
          video gets YouTube's “altered or synthetic content” label. By uploading, you confirm that you have the rights to this video and that it
          follows the <a className="text-brand underline" href="https://www.youtube.com/t/terms" target="_blank" rel="noopener noreferrer">YouTube Terms of Service</a>.
        </p>
      )}
      {canRecord && (
        <form className="mt-2 flex flex-wrap items-center gap-2 text-sm" onSubmit={e => { e.preventDefault(); if (link.trim()) manual.mutate() }}>
          <span className="text-label text-muted">Uploaded it by hand in YouTube Studio (Download MP4 in the video card, title and description from the YouTube tab)? Paste its link:</span>
          <input value={link} onChange={e => setLink(e.target.value)} placeholder="https://youtube.com/shorts/…" aria-label="YouTube link"
            className="min-w-64 flex-1 rounded-lg border border-line bg-surface px-2 py-1" />
          <Button variant="quiet" type="submit" disabled={manual.isPending || !link.trim()}>{manual.isPending ? 'Saving…' : 'Save link'}</Button>
        </form>
      )}
      {error && <p role="alert" className="mt-1 text-sm text-bad">{error}</p>}
    </div>
  )
}

/** Day 10: the approved Short on Instagram as a Reel (cover = the channel thumbnail, AI info label set). */
function InstagramRow({ workspace, pack, onDone }: { workspace: Workspace; pack: Pack; onDone: (r: PackAction | null, ok: boolean, text?: string) => void }) {
  const ig = pack.instagram
  const packUrl = `/api/workspaces/${workspace.slug}/packs/${pack.id}`
  const [feed, setFeed] = useState(true)
  const publish = useMutation({
    mutationFn: () => apiPost<PackAction>(`${packUrl}/instagram`, { shareToFeed: feed }),
    onSuccess: r => onDone(r, true),
    onError: e => onDone(null, false, (e as Error).message),
  })
  const tone: Tone = ig.state === 'Published' ? 'ok' : ig.state === 'Failed' ? 'bad' : ig.state === 'Ready' ? 'info'
    : ig.state === 'Scheduled' ? 'echo' : ig.state === 'Queued' || ig.state === 'Publishing' ? 'info' : 'warn'
  const label: Record<typeof ig.state, string> = {
    NotAllowed: 'Not published here', NotReady: 'Not ready', Ready: 'Ready to publish', Failed: 'Publish failed', Scheduled: 'Scheduled',
    Queued: 'Queued', Publishing: 'Publishing…', Published: 'On Instagram',
  }
  return (
    <div className="mt-3 rounded-lg bg-sunken px-3 py-2">
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-medium">Instagram</span>
        <Chip tone={tone}>{label[ig.state]}</Chip>
        {ig.account && <span className="text-label text-muted">{ig.account}</span>}
      </div>
      <p className={`mt-1 text-sm ${ig.state === 'Failed' ? 'text-bad' : 'text-muted'}`}>{ig.reason}</p>
      {ig.state === 'Published' && ig.url && (
        <p className="mt-1 text-sm">
          <a className="text-brand underline" href={ig.url} target="_blank" rel="noopener noreferrer">Open the Reel ↗</a>
          {ig.publishedAt && <span className="text-label text-muted"> · published {when(ig.publishedAt, workspace.timezone)}{ig.publishedByName ? ` by ${ig.publishedByName}` : ''}</span>}
          <span className="text-label text-muted"> · cover: {ig.coverSet ? 'channel thumbnail' : 'first frame'} · AI info label</span>
        </p>
      )}
      {ig.canPublish && (
        <div className="mt-2 flex flex-wrap items-center gap-3 text-sm">
          <label className="flex items-center gap-1.5">
            <input type="checkbox" checked={feed} onChange={e => setFeed(e.target.checked)} />
            Also show in the profile grid
          </label>
          <Button onClick={() => { if (window.confirm(`Publish this Short on Instagram${ig.account ? ` (${ig.account})` : ''} now? Reels are public.`)) publish.mutate() }}
            disabled={publish.isPending}>
            {publish.isPending ? 'Queuing…' : ig.state === 'Failed' ? 'Try again' : 'Publish now'}
          </Button>
          <ScheduleControl url={packUrl} channel="instagram" shareToFeed={feed} onDone={onDone}
            confirmText={at => `Publish this Short on Instagram at ${at.toLocaleString()}? Reels are public.`} />
        </div>
      )}
      {ig.canPublish && <p className="mt-1 text-label text-muted">Instagram fetches the MP4 and its cover from R2, processes it (usually under a minute), then Echo publishes it with the AI info label.</p>}
      <ScheduledLines pack={pack} channel="instagram" url={packUrl} timezone={workspace.timezone} onDone={onDone} />
    </div>
  )
}

function Drafts({ workspace, pack, onSaved }: { workspace: Workspace; pack: Pack; onSaved: (r: PackAction) => void }) {
  const [tab, setTab] = useState<ChannelName>('linkedin')
  const draft = pack.drafts.find(d => d.channel === tab)
  return (
    <Card>
      <div role="tablist" className="mb-3 flex flex-wrap gap-1">
        {pack.drafts.map(d => (
          <button key={d.channel} role="tab" aria-selected={tab === d.channel} onClick={() => setTab(d.channel)}
            className={`rounded-lg px-3 py-1.5 text-sm ${tab === d.channel ? 'bg-brand text-on-brand' : 'bg-sunken hover:text-brand'}`}>
            {channelLabel[d.channel]}{pack.claims.some(c => c.channel === d.channel && c.verdict === 'Unsupported') ? ' ⚠' : ''}
          </button>
        ))}
      </div>
      {draft && <DraftEditor key={`${draft.channel}-${draft.version}`} workspace={workspace} pack={pack} draft={draft} onSaved={onSaved} />}
    </Card>
  )
}

/** Platform limits shown as counters (Echo's own targets are tighter; the checker warns about those). */
const bodyLimit: Record<ChannelName, number> = { linkedin: 3000, script: 1500, youtube: 5000, instagram: 2200 }
const rewriteChips: Record<ChannelName, string[]> = {
  linkedin: ['Shorter hook', 'More technical', 'Simpler words', 'Shorter overall'],
  script: ['Punchier hook', 'Simpler words', 'More technical', 'Stronger call to action'],
  youtube: ['Catchier title', 'More search-friendly tags', 'Shorter description'],
  instagram: ['Shorter caption', 'Friendlier tone', 'Fewer hashtags'],
}

function Counter({ n, max }: { n: number; max: number }) {
  return <span className={`text-label ${n > max ? 'font-medium text-bad' : n > max * 0.9 ? 'text-warn' : 'text-muted'}`}>{n.toLocaleString()} / {max.toLocaleString()}</span>
}

function DraftEditor({ workspace, pack, draft, onSaved }: { workspace: Workspace; pack: Pack; draft: Draft; onSaved: (r: PackAction) => void }) {
  const [form, setForm] = useState({ title: draft.title, body: draft.body, comment: draft.comment, tags: draft.tags.join(', '), lines: draft.lines.join('\n') })
  const [preview, setPreview] = useState(false)
  const [history, setHistory] = useState(false)
  const [copied, setCopied] = useState(false)
  const save = useMutation({
    mutationFn: () => {
      const input: DraftInput = { body: form.body }
      if (draft.channel === 'youtube') { input.title = form.title; input.tags = form.tags.split(',').map(t => t.trim()).filter(Boolean) }
      if (draft.channel !== 'script') input.comment = form.comment
      if (draft.channel === 'script') input.lines = form.lines.split('\n').map(t => t.trim()).filter(Boolean)
      return apiPut<PackAction>(`/api/workspaces/${workspace.slug}/packs/${pack.id}/drafts/${draft.channel}`, input)
    },
    onSuccess: onSaved,
  })
  const ro = !draft.editable
  const dirty = form.body !== draft.body || form.title !== draft.title || form.comment !== draft.comment
    || form.tags !== draft.tags.join(', ') || form.lines !== draft.lines.join('\n')
  const input = 'w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm'

  return (
    <div className="space-y-3">
      <p className="text-label text-muted">
        Version {draft.version} of {draft.versions} · {originLabel(draft.origin)} by {draft.createdByName} {ago(draft.createdAt)}
        {draft.channel === 'script' ? ` · ${draft.words} words` : ''}
        {' · '}<button className="text-brand underline" onClick={() => setHistory(h => !h)}>{history ? 'Hide history' : 'History'}</button>
        {draft.channel === 'linkedin' && <>{' · '}<button className="text-brand underline" onClick={() => setPreview(v => !v)}>{preview ? 'Edit' : 'Preview'}</button></>}
      </p>
      {history && <History workspace={workspace} pack={pack} draft={draft} canRestore={!ro} onRestored={r => { setHistory(false); onSaved(r) }} />}
      {preview && draft.channel === 'linkedin' && <LinkedInPreview workspace={workspace} text={form.body} />}
      {draft.channel === 'youtube' && (
        <label className="block text-sm font-medium">Title <Counter n={form.title.length} max={100} />
          <input className={`${input} mt-1`} value={form.title} readOnly={ro} onChange={e => setForm(f => ({ ...f, title: e.target.value }))} />
        </label>
      )}
      <label className={`block text-sm font-medium ${preview ? 'hidden' : ''}`}>
        <span className="flex justify-between gap-2"><span>{draft.channel === 'linkedin' ? 'Post' : draft.channel === 'script' ? 'Spoken script (hook, three beats, call to action)' : draft.channel === 'youtube' ? 'Description' : 'Caption'}</span><Counter n={form.body.length} max={bodyLimit[draft.channel]} /></span>
        <textarea className={`${input} mt-1 font-normal leading-relaxed`} rows={draft.channel === 'linkedin' ? 16 : 12} value={form.body} readOnly={ro}
          onChange={e => setForm(f => ({ ...f, body: e.target.value }))} />
      </label>
      {draft.channel === 'linkedin' && (draft.comment || form.comment) && (
        <label className="block text-sm font-medium">First comment (source links)
          <textarea className={`${input} mt-1`} rows={4} value={form.comment} readOnly={ro} onChange={e => setForm(f => ({ ...f, comment: e.target.value }))} />
        </label>
      )}
      {(draft.channel === 'youtube' || draft.channel === 'instagram') && (form.comment || !ro) && (
        <div>
          <label className="block text-sm font-medium"><span className="flex justify-between gap-2"><span>Pinned comment</span><Counter n={form.comment.length} max={300} /></span>
            <textarea className={`${input} mt-1 font-normal`} rows={5} value={form.comment} readOnly={ro} onChange={e => setForm(f => ({ ...f, comment: e.target.value }))} />
          </label>
          <div className="mt-1 flex flex-wrap items-center gap-2">
            <Button variant="quiet" disabled={!form.comment} onClick={() => void navigator.clipboard.writeText(form.comment).then(() => { setCopied(true); window.setTimeout(() => setCopied(false), 2000) })}>{copied ? 'Copied' : 'Copy comment'}</Button>
            <span className="text-label text-muted">Post it under the video and pin it yourself: {draft.channel === 'youtube' ? 'YouTube' : 'Instagram'} doesn't let apps pin comments. Echo sends it to Telegram once the video is public.</span>
          </div>
        </div>
      )}
      {draft.channel === 'script' && (
        <label className="block text-sm font-medium">On-screen headlines (one per line, one for each middle paragraph)
          <textarea className={`${input} mt-1`} rows={4} value={form.lines} readOnly={ro} onChange={e => setForm(f => ({ ...f, lines: e.target.value }))} />
        </label>
      )}
      {draft.channel === 'youtube' && (
        <label className="block text-sm font-medium">Tags (comma separated)
          <input className={`${input} mt-1`} value={form.tags} readOnly={ro} onChange={e => setForm(f => ({ ...f, tags: e.target.value }))} />
        </label>
      )}
      {draft.issues.length > 0 && (
        <ul className="space-y-0.5 text-label text-warn">{draft.issues.map(i => <li key={i}>• {i}</li>)}</ul>
      )}
      {!ro && (
        <div className="flex flex-wrap items-center gap-3">
          <Button onClick={() => save.mutate()} disabled={!dirty || save.isPending}>{save.isPending ? 'Saving and checking…' : 'Save and re-check'}</Button>
          {dirty && <Button variant="quiet" onClick={() => setForm({ title: draft.title, body: draft.body, comment: draft.comment, tags: draft.tags.join(', '), lines: draft.lines.join('\n') })}>Undo changes</Button>}
          {save.error && <span role="alert" className="text-sm text-bad">{(save.error as Error).message}</span>}
        </div>
      )}
      {!ro && !dirty && <RewriteBox workspace={workspace} pack={pack} draft={draft} onDone={onSaved} />}
      {ro && <p className="text-label text-muted">Read only: {pack.status === 'Writing' ? 'Echo is writing.' : pack.status === 'Published' && draft.channel === 'linkedin' ? 'this post is already on LinkedIn.' : pack.status === 'Discarded' ? 'discarded. Bring it back to edit it.' : 'your role cannot edit drafts.'}</p>}
    </div>
  )
}

const renderTone: Record<RenderStatus, Tone> = { Queued: 'info', Rendering: 'info', Ready: 'ok', Failed: 'bad' }
const partLabel: Record<string, string> = { hook: 'Hook', body: 'Body', close: 'Close' }

/** Day 6: the Short's voice (cloned voice) and, for the real presenter, lip-synced face clips for hook and close. */
function VideoCard({ workspace, pack }: { workspace: Workspace; pack: Pack }) {
  const url = `/api/workspaces/${workspace.slug}/packs/${pack.id}`
  const queryClient = useQueryClient()
  const q = useQuery({
    queryKey: ['renders', workspace.slug, pack.id],
    queryFn: () => api<RenderList>(`${url}/renders`),
    refetchInterval: (query) => [...(query.state.data?.renders ?? []), ...(query.state.data?.compositions ?? [])].some(r => r.status === 'Queued' || r.status === 'Rendering') ? 5_000 : false,
  })
  const start = useMutation({
    mutationFn: () => apiPost<{ message: string; renders: RenderList }>(`${url}/render`),
    onSuccess: d => queryClient.setQueryData(['renders', workspace.slug, pack.id], d.renders),
  })
  // Day 8: a render spends credits, so the owner sees the estimate before confirming.
  const confirmRender = useMutation({
    mutationFn: () => api<RenderEstimate>(`${url}/render/estimate`),
    onSuccess: e => {
      const face = e.faceSeconds > 0 ? ` and about ${e.faceSeconds.toFixed(1)} s of lip-synced face video` : ''
      if (window.confirm(`Render the voice${face} for script v${e.scriptVersion}?\n\nEstimated cost: about ${e.credits.toLocaleString()} ElevenLabs credits (≈ $${e.usd.toFixed(2)}).`)) start.mutate()
    },
  })
  const compose = useMutation({
    mutationFn: () => apiPost<{ message: string; renders: RenderList }>(`${url}/compose`),
    onSuccess: d => queryClient.setQueryData(['renders', workspace.slug, pack.id], d.renders),
  })
  if (q.error) return <ErrorNote message={(q.error as Error).message} />
  if (!q.data) return <Card><Skeleton className="h-32 w-full" /></Card>
  const d = q.data
  const latest = d.renders[0]
  const running = latest && (latest.status === 'Queued' || latest.status === 'Rendering')
  // Show the render the Short is built from. A failed attempt is shown only until a newer Short exists; after that it
  // moves to "Earlier renders".
  const lastShort = d.compositions[0]
  const failedAfterShort = latest?.status === 'Failed' && (!lastShort || latest.createdAt > lastShort.createdAt)
  const shown = running || failedAfterShort ? latest : d.renders.find(r => r.status === 'Ready') ?? latest
  const earlier = d.renders.filter(r => r !== shown)
  const blocked = pack.claims.some(c => c.channel === 'script' && c.verdict === 'Unsupported')
  const readyRender = d.renders.find(r => r.status === 'Ready')
  const script = pack.drafts.find(x => x.channel === 'script')
  const lipsync = d.engine === 'Lipsync'
  return (
    <Card title={`Video · ${lipsync ? 'voice + lip-synced face (hook and close)' : 'voice only'}`}>
      <p className="text-sm text-muted">
        Echo reads the Short script in the presenter voice{lipsync ? ', then lip-syncs your recorded face to the hook and the close. The middle part plays over text cards.' : '. This workspace has no recorded presenter, so the Short uses voice over visuals.'}
        {script && <> The script is {script.words} words (aim for 120–150).</>}
      </p>
      <div className="mt-3 flex flex-wrap items-center gap-2">
        {d.canRender && pack.status !== 'Discarded' && (
          <Button onClick={() => confirmRender.mutate()} disabled={start.isPending || confirmRender.isPending || !!running || !!d.problem || blocked}>
            {running ? 'Rendering…' : latest?.status === 'Ready' ? 'Render again' : 'Render video'}
          </Button>
        )}
        {!d.canRender && <span className="text-label text-muted">Only the owner can start a render.</span>}
        {d.totalCredits > 0 && <span className="text-label text-muted">This pack so far: {d.totalCredits.toLocaleString()} credits ≈ ${d.totalUsd.toFixed(2)}</span>}
      </div>
      {d.problem && <p className="mt-2 text-sm text-bad">{d.problem}</p>}
      {script && readyRender && readyRender.draftVersion !== script.version && !running && (
        <div className="mt-3 rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">
          The script changed after the voice was made (v{readyRender.draftVersion} → v{script.version}).
          {d.canRender ? ' Render again for the new words (it costs credits; the estimate shows first), or Re-compose below to keep the old voice with the new headlines (free).' : ' The owner can render again; Re-compose keeps the old voice with the new headlines.'}
        </div>
      )}
      {blocked && <p className="mt-2 text-sm text-bad">The Short script has a claim without a source. Fix it before rendering.</p>}
      {start.error && <p role="alert" className="mt-2 text-sm text-bad">{(start.error as Error).message}</p>}
      <ShortView compositions={d.compositions} workspace={workspace} canCompose={d.canCompose && d.renders.some(r => r.status === 'Ready')}
        composing={compose.isPending} onCompose={() => compose.mutate()} message={compose.data?.message} error={compose.error ? (compose.error as Error).message : null} />
      {shown && (
        <details className="mt-4" open={shown.status !== 'Ready'}>
          <summary className="cursor-pointer text-sm font-medium">Voice and face clips (render)</summary>
          <RenderView render={shown} workspace={workspace} />
        </details>
      )}
      {earlier.length > 0 && (
        <details className="mt-3 text-label text-muted">
          <summary className="cursor-pointer">Other renders ({earlier.length})</summary>
          <ul className="mt-1 space-y-0.5">
            {earlier.map(r => <li key={r.id}>{when(r.createdAt, workspace.timezone)} · {r.status} · v{r.draftVersion} · {r.estimatedCredits.toLocaleString()} credits{r.error ? ` · ${r.error}` : ''}</li>)}
          </ul>
        </details>
      )}
    </Card>
  )
}

function RenderView({ render: r, workspace }: { render: RenderInfo; workspace: Workspace }) {
  const parts = ['hook', 'body', 'close'] as const
  return (
    <div className="mt-4 space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        <Chip tone={renderTone[r.status]}>{r.status}</Chip>
        <span className="text-label text-muted">{r.step} · script v{r.draftVersion} · {r.engine === 'Lipsync' ? `clip ${r.baseClip}` : 'voice only'} · started {ago(r.createdAt)}</span>
      </div>
      {r.error && <p role="alert" className="text-sm text-bad">{r.error}</p>}
      <div className="grid gap-3 sm:grid-cols-3">
        {parts.map(part => {
          const face = r.assets.find(a => a.part === part && a.kind === 'face')
          const voice = r.assets.find(a => a.part === part && a.kind === 'voice')
          if (!face && !voice) return null
          return (
            <div key={part} className="rounded-lg border border-line p-2">
              <p className="mb-1 text-label font-medium">{partLabel[part]} · {(face ?? voice)!.durationSeconds.toFixed(1)} s</p>
              {face
                ? <video src={face.url} controls playsInline preload="metadata" className="aspect-[9/16] w-full rounded bg-sunken" />
                : voice && <audio src={voice.url} controls preload="none" className="w-full" />}
            </div>
          )
        })}
      </div>
      {r.costs.length > 0 && (
        <table className="w-full text-left text-label">
          <thead className="text-muted"><tr><th className="py-1">Item</th><th>Units</th><th className="text-right">Credits</th><th className="text-right">≈ USD</th></tr></thead>
          <tbody>
            {r.costs.map((c, i) => (
              <tr key={i} className="border-t border-line"><td className="py-1">{c.item}</td><td>{c.units.toLocaleString(undefined, { maximumFractionDigits: 1 })} {c.unit}</td><td className="text-right">{c.credits.toLocaleString()}</td><td className="text-right">${c.estimatedUsd.toFixed(3)}</td></tr>
            ))}
            <tr className="border-t border-line font-medium"><td className="py-1">Estimated total</td><td /><td className="text-right">{r.estimatedCredits.toLocaleString()}</td><td className="text-right">${r.estimatedUsd.toFixed(3)}</td></tr>
            {r.measuredCredits !== null && <tr className="text-muted"><td className="py-1">Measured on the account</td><td /><td className="text-right">{r.measuredCredits.toLocaleString()}</td><td /></tr>}
          </tbody>
        </table>
      )}
      {r.finishedAt && <p className="text-label text-muted">Finished {when(r.finishedAt, workspace.timezone)}</p>}
    </div>
  )
}

/** Day 7: the finished Short (cards, face clips, captions, music), with Re-compose and download. */
function ShortView({ compositions, workspace, canCompose, composing, onCompose, message, error }: {
  compositions: Composition[]; workspace: Workspace; canCompose: boolean; composing: boolean; onCompose: () => void
  message?: string; error: string | null
}) {
  const c = compositions[0]
  const busy = c && (c.status === 'Queued' || c.status === 'Rendering')
  if (!c && !canCompose) return null
  return (
    <div className="mt-4 rounded-lg border border-line p-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-medium">Finished Short</span>
        {c && <Chip tone={renderTone[c.status]}>{c.status}</Chip>}
        {c && <span className="text-label text-muted">{c.step}{c.status === 'Ready' ? ` · ${c.durationSeconds.toFixed(1)} s · cards from script v${c.draftVersion} · ${c.music ? `music: ${c.music}` : 'no music'}${c.encodeSeconds ? ` · encoded in ${c.encodeSeconds.toFixed(0)} s` : ''}` : ''}</span>}
      </div>
      {c?.error && <p role="alert" className="mt-2 text-sm text-bad">{c.error}</p>}
      {c?.status === 'Ready' && c.url && (
        <div className="mt-3 flex flex-wrap items-start gap-4">
          <video key={c.id} src={c.url} poster={c.thumbnailUrl ?? undefined} controls playsInline preload="metadata"
            className="aspect-[9/16] w-full max-w-[300px] rounded-lg bg-sunken" />
          <div className="space-y-2 text-sm">
            <a href={c.url} download className="block text-brand underline">Download MP4 ({(c.bytes / 1_048_576).toFixed(1)} MB)</a>
            {c.thumbnailUrl && <a href={c.thumbnailUrl} target="_blank" rel="noopener noreferrer" className="block text-brand underline">Thumbnail ↗</a>}
            <p className="text-label text-muted">Made {when(c.finishedAt ?? c.createdAt, workspace.timezone)}</p>
          </div>
        </div>
      )}
      <div className="mt-3 flex flex-wrap items-center gap-2">
        {canCompose && (
          <Button variant="quiet" onClick={onCompose} disabled={composing || !!busy}>
            {busy ? 'Putting it together…' : c ? 'Re-compose' : 'Compose the Short'}
          </Button>
        )}
        <span className="text-label text-muted">{c ? 'Re-compose redraws the cards from the current headlines.' : 'Puts the Short together from the last ready render.'} It doesn't use ElevenLabs credits.</span>
      </div>
      {message && busy && <p role="status" className="mt-2 text-sm text-ok">{message}</p>}
      {error && <p role="alert" className="mt-2 text-sm text-bad">{error}</p>}
    </div>
  )
}

const originLabel = (o: string) => ({ edit: 'edited', rewrite: 'rewritten', restore: 'restored', regenerate: 'rewritten' } as Record<string, string>)[o] ?? 'written'

const INSTRUCTION_MAX = 2000

/** Day 8: rewrite only this draft, with an instruction; the claims of this draft are checked again. */
function RewriteBox({ workspace, pack, draft, onDone }: { workspace: Workspace; pack: Pack; draft: Draft; onDone: (r: PackAction) => void }) {
  const [instruction, setInstruction] = useState('')
  const tooLong = instruction.trim().length > INSTRUCTION_MAX   // shown, never cut off without a word
  const rewrite = useMutation({
    mutationFn: (text: string) => apiPost<PackAction>(`/api/workspaces/${workspace.slug}/packs/${pack.id}/drafts/${draft.channel}/rewrite`, { instruction: text }),
    onSuccess: r => { setInstruction(''); onDone(r) },
  })
  return (
    <div className="rounded-lg border border-line bg-sunken p-3">
      <label htmlFor={`rw-${draft.channel}`} className="text-sm font-medium">Rewrite only this {channelLabel[draft.channel]} draft</label>
      <div className="mt-2 flex flex-wrap gap-1.5">
        {rewriteChips[draft.channel].map(c => (
          <button key={c} type="button" onClick={() => setInstruction(i => (i.trim() ? `${i.trimEnd()}\n${c}` : c))} disabled={rewrite.isPending}
            className="rounded-full border border-line bg-surface px-2.5 py-1 text-label hover:border-brand">{c}</button>
        ))}
      </div>
      <textarea id={`rw-${draft.channel}`} value={instruction} rows={5} onChange={e => setInstruction(e.target.value)} disabled={rewrite.isPending}
        placeholder="What should change? e.g. add the 5.9% figure (only if a source has it)"
        className="mt-2 block w-full resize-y rounded-lg border border-line bg-surface px-3 py-2 text-sm" />
      <div className="mt-2 flex flex-wrap items-center gap-3">
        <Button variant="quiet" onClick={() => rewrite.mutate(instruction)} disabled={rewrite.isPending || tooLong}>
          {rewrite.isPending ? 'Rewriting…' : instruction.trim() ? 'Rewrite' : 'Fresh version'}
        </Button>
        <span className={`text-label ${tooLong ? 'text-bad' : 'text-muted'}`}>{instruction.trim().length.toLocaleString()} / {INSTRUCTION_MAX.toLocaleString()}{tooLong ? ': too long, shorten it first' : ''}</span>
      </div>
      <p className="mt-1 text-label text-muted">Makes a new version; the earlier ones stay in History. New facts are only used if a source has them.</p>
      {rewrite.error && <p role="alert" className="mt-1 text-sm text-bad">{(rewrite.error as Error).message}</p>}
    </div>
  )
}

/** Day 8: every version of this draft, what changed against the current one, and Restore. */
function History({ workspace, pack, draft, canRestore, onRestored }: {
  workspace: Workspace; pack: Pack; draft: Draft; canRestore: boolean; onRestored: (r: PackAction) => void
}) {
  const base = `/api/workspaces/${workspace.slug}/packs/${pack.id}/drafts/${draft.channel}`
  const q = useQuery({ queryKey: ['versions', pack.id, draft.channel, draft.version], queryFn: () => api<DraftVersion[]>(`${base}/versions`) })
  const [picked, setPicked] = useState<number | null>(null)
  const restore = useMutation({ mutationFn: (v: number) => apiPost<PackAction>(`${base}/versions/${v}/restore`), onSuccess: onRestored })
  if (q.error) return <ErrorNote message={(q.error as Error).message} />
  if (!q.data) return <Skeleton className="h-24 w-full" />
  const current = q.data.find(v => v.isCurrent)
  const sel = q.data.find(v => v.version === picked) ?? q.data.find(v => !v.isCurrent)
  const text = (v: DraftVersion) => [v.title, v.body, v.lines.join('\n'), v.tags.join(', ')].filter(Boolean).join('\n\n')
  return (
    <div className="grid gap-3 rounded-lg border border-line p-3 md:grid-cols-[12rem_minmax(0,1fr)]">
      <ol className="space-y-1 text-label">
        {q.data.map(v => (
          <li key={v.version}>
            <button onClick={() => setPicked(v.version)} disabled={v.isCurrent}
              className={`w-full rounded px-2 py-1 text-left ${sel?.version === v.version ? 'bg-brand text-on-brand' : v.isCurrent ? 'text-muted' : 'hover:bg-sunken'}`}>
              v{v.version} · {originLabel(v.origin)}{v.isCurrent ? ' (current)' : ''}<br />
              <span className="opacity-80">{v.createdByName} · {when(v.createdAt, workspace.timezone)}</span>
            </button>
          </li>
        ))}
      </ol>
      <div className="min-w-0">
        {!sel || !current ? <p className="text-sm text-muted">Only one version so far.</p> : (
          <>
            <p className="mb-2 text-label text-muted">
              Changes from v{sel.version} to the current v{current.version}: <span className="text-bad line-through">removed</span> · <span className="text-ok">added</span>
            </p>
            <div className="max-h-80 overflow-auto rounded bg-sunken p-2 font-mono text-label leading-relaxed">
              {lineDiff(text(sel), text(current)).map((l, i) => (
                <div key={i} className={l.kind === 'del' ? 'bg-bad-soft text-bad line-through' : l.kind === 'add' ? 'bg-ok-soft text-ok' : ''}>{l.text || '\u00a0'}</div>
              ))}
            </div>
            {canRestore && (
              <Button className="mt-2" variant="quiet" onClick={() => restore.mutate(sel.version)} disabled={restore.isPending}>
                {restore.isPending ? 'Restoring…' : `Restore v${sel.version}`}
              </Button>
            )}
            {restore.error && <p role="alert" className="mt-1 text-sm text-bad">{(restore.error as Error).message}</p>}
          </>
        )}
      </div>
    </div>
  )
}

/** Day 8: roughly how the post looks in the LinkedIn feed (it folds after about three lines). */
function LinkedInPreview({ workspace, text }: { workspace: Workspace; text: string }) {
  const [open, setOpen] = useState(false)
  const fold = 210
  const shown = open || text.length <= fold ? text : text.slice(0, fold).trimEnd()
  return (
    <div className="rounded-lg border border-line bg-surface p-4 text-sm shadow-sm">
      <div className="flex items-center gap-2">
        <span className="grid h-10 w-10 place-items-center rounded-full bg-brand font-semibold text-on-brand">{workspace.name.slice(0, 1)}</span>
        <span><span className="block font-semibold">{workspace.name}</span><span className="text-label text-muted">now · public</span></span>
      </div>
      <p className="mt-3 whitespace-pre-wrap break-words leading-relaxed">
        {shown}{!open && text.length > fold && <>… <button className="text-muted hover:underline" onClick={() => setOpen(true)}>see more</button></>}
      </p>
    </div>
  )
}
