import { useEffect, useRef, useState, type DragEvent, type ReactNode } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import ChipInput from '../components/ChipInput'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton, type Tone } from '../components/ui'
import { api, apiPost, apiPut } from '../lib/api'
import { when } from '../lib/format'
import { nextSlot } from '../lib/schedule'
import type { Upload, UploadAction, UploadChannel, UploadFields, UploadList, UploadTexts, Workspace, YouTubePlaylists, YouTubePrivacy } from '../lib/types'
import { droppedGroups, fieldsOf, LIMITS, putFile, sortFiles, toJpeg, withTexts } from '../lib/upload'
import { useWorkspace } from '../lib/workspaceContext'

const channelName = { youtube: 'YouTube', instagram: 'Instagram' }
const stateTone: Record<UploadChannel['state'], Tone> = { Off: 'neutral', NotReady: 'warn', Ready: 'info', Scheduled: 'echo', Publishing: 'info', Published: 'ok', Failed: 'bad' }
const stateLabel: Record<UploadChannel['state'], string> = { Off: 'not chosen', NotReady: 'not ready', Ready: 'ready', Scheduled: 'waiting', Publishing: 'publishing…', Published: 'published', Failed: 'failed' }
const input = 'mt-1 w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm disabled:opacity-70'
const mb = (bytes: number) => `${Math.max(1, Math.round(bytes / 1024 / 1024))} MB`
const length = (s: number) => `${Math.floor(Math.round(s) / 60)}:${String(Math.round(s) % 60).padStart(2, '0')}`

/** Day 13: finished videos of the owner's own: add the files, check the card, approve once. */
export default function UploadsPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return <Uploads key={current.slug} workspace={current} />
}

type Sending = { id: string; name: string; part: number }

function Uploads({ workspace }: { workspace: Workspace }) {
  const base = `/api/workspaces/${workspace.slug}/uploads`
  const queryClient = useQueryClient()
  const key = ['uploads', workspace.slug]
  const q = useQuery({
    queryKey: key,
    queryFn: () => api<UploadList>(base),
    refetchInterval: s => (s.state.data?.uploads.some(u => u.channels.some(c => c.state === 'Publishing' || c.thumbnail === 'Waiting' || (c.state === 'Scheduled' && new Date(c.at ?? 0).getTime() < Date.now() + 60_000))) ? 4_000 : 60_000),
  })
  const [sending, setSending] = useState<Sending | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notes, setNotes] = useState<string[]>([])
  const busy = sending !== null

  // Closing the page would cut the file off.
  useEffect(() => {
    if (!busy) return
    const stay = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', stay)
    return () => window.removeEventListener('beforeunload', stay)
  }, [busy])

  async function add(groups: File[][]) {
    setError(null)
    setNotes([])
    const found: string[] = []
    try { for (const files of groups) await addGroup(files, found) } catch (e) { setError((e as Error).message) }
    setNotes(found)
    setSending(null)
    await queryClient.invalidateQueries({ queryKey: key })
  }

  async function addGroup(files: File[], found: string[]) {
    const { videos, image, text } = sortFiles(files)
    if (videos.length === 0) throw new Error('Add an MP4 or MOV video. Its thumbnail and text file can come along with it.')
    const alone = videos.length === 1
    if (!alone && (image || text)) found.push('With several videos at once, thumbnails and text files are left out: add those on each card.')
    for (const file of videos) {
      const made = await apiPost<UploadAction>(base, { fileName: file.name, bytes: file.size })
      const id = made.upload!.id
      setSending({ id, name: file.name, part: 0 })
      if (made.warning) found.push(made.warning)
      if (alone && text) {
        const t = await apiPost<UploadTexts>(`${base}/read-text`, { text: await text.text() })
        const lists = t.playlist && made.upload!.channels.some(c => c.channel === 'youtube' && c.account)
          ? await api<YouTubePlaylists>(`/api/workspaces/${workspace.slug}/channels/youtube/playlists`).catch(() => null) : null
        const r = withTexts(fieldsOf(made.upload!), t, lists?.playlists ?? null)
        found.push(...r.notes)
        await apiPut(`${base}/${id}`, r.fields)
      }
      if (alone && image) await sendThumbnail(base, id, image)
      await putFile(made.uploadUrl!, file, made.contentType!, part => setSending({ id, name: file.name, part }))
      await apiPost(`${base}/${id}/arrived`)
      await queryClient.invalidateQueries({ queryKey: key })
    }
  }

  const list = q.data
  const waiting = list?.uploads.filter(u => u.channels.some(c => !['Off', 'Published'].includes(c.state)) || u.channels.every(c => c.state === 'Off')) ?? []
  const done = list?.uploads.filter(u => !waiting.includes(u)) ?? []
  return (
    <>
      <PageHeader title="Uploads" subtitle={`${workspace.name} · your own finished videos: check the card, approve once`} />
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!list && !q.error && <Card><Skeleton className="h-48 w-full" /></Card>}
      {list && (
        <div className="space-y-4">
          {list.notHere ? <Card><p className="text-sm">{list.notHere}</p></Card>
            : list.canEdit && <DropZone maxBytes={list.maxBytes} sending={sending} onFiles={g => void add(g)} />}
          {error && <ErrorNote message={error} />}
          {notes.length > 0 && <ul role="status" className="rounded-lg bg-warn-soft px-4 py-3 text-sm text-warn">{notes.map(n => <li key={n}>{n}</li>)}</ul>}
          {waiting.filter(u => u.id !== sending?.id).map(u => <UploadCard key={`${u.id}-${u.ready}`} upload={u} list={list} base={base} workspace={workspace} />)}
          {waiting.length === 0 && !list.notHere && !busy && <p className="text-sm text-muted">Nothing is waiting. Add a video to start.</p>}
          {done.length > 0 && (
            <Card title="Published">
              <ul className="divide-y divide-line">
                {done.map(u => (
                  <PublishedRow key={u.id} upload={u} list={list} base={base} workspace={workspace} />
                ))}
              </ul>
            </Card>
          )}
        </div>
      )}
    </>
  )
}

function PublishedRow({ upload: u, list, base, workspace }: { upload: Upload; list: UploadList; base: string; workspace: Workspace }) {
  const [open, setOpen] = useState(() => window.location.hash === `#${u.id}`)
  return (
    <li id={u.id} className="scroll-mt-4 py-2 text-sm">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
        <span className="min-w-0 flex-1 basis-60 font-medium">{u.title || u.fileName}</span>
        {u.channels.filter(c => c.state === 'Published').map(c => <ChannelLine key={c.channel} c={c} zone={workspace.timezone} />)}
        {list.canApprove && <ThumbnailLine c={u.channels.find(c => c.channel === 'youtube')} url={`${base}/${u.id}`} slug={workspace.slug} />}
        <Button variant="quiet" aria-expanded={open} aria-controls={`details-${u.id}`} onClick={() => setOpen(o => !o)}>{open ? 'Hide details' : 'View details'}</Button>
      </div>
      {open && (
        <div id={`details-${u.id}`} className="mt-3 mb-2 grid gap-5 lg:grid-cols-[15rem_1fr]">
          <Preview u={u} />
          <Details u={u} list={list} />
        </div>
      )}
    </li>
  )
}

function Preview({ u }: { u: Upload }) {
  return (
    <div className="space-y-3">
      {u.videoUrl && <video src={u.videoUrl} poster={u.thumbnailUrl ?? undefined} controls preload="metadata" className="max-h-96 w-full rounded-lg bg-black" aria-label={`Preview of ${u.fileName}`} />}
      <p className="text-label break-words text-muted">{u.fileName}<br />{length(u.durationSeconds)} · {u.width}×{u.height} · {mb(u.bytes)}{u.isShort ? ' · YouTube Short' : ''}</p>
    </div>
  )
}

/** Everything on an approved or published card, read only, with a copy button for each text. */
function Details({ u, list }: { u: Upload; list: UploadList }) {
  const settings = [
    u.playlistTitle && `Playlist: ${u.playlistTitle}`,
    `Category: ${list.categories.find(c => c.id === u.categoryId)?.name ?? u.categoryId}`,
    `Who can watch: ${u.privacy}`,
    `Made for kids: ${u.madeForKids ? 'yes' : 'no'}`,
  ].filter(Boolean).join(' · ')
  return (
    <div className="min-w-0 space-y-4">
      <CopyText label="Comment to pin" value={u.pinnedComment} hint="Post it under the video yourself, then pin it." strong />
      {u.toYouTube && (
        <div className="space-y-3 rounded-lg border border-line p-3">
          <h3 className="text-sm font-semibold">YouTube</h3>
          <CopyText label="Title" value={u.title} />
          <CopyText label="Description" value={u.description} />
          <CopyText label="Tags" value={u.tags.join(', ')} />
          <p className="text-label text-muted">{settings}</p>
        </div>
      )}
      {u.toInstagram && (
        <div className="space-y-3 rounded-lg border border-line p-3">
          <h3 className="text-sm font-semibold">Instagram Reel</h3>
          <CopyText label="Caption" value={u.caption} />
        </div>
      )}
      <p className="text-label text-muted">AI label: {u.aiContent ? 'yes' : 'no'}</p>
    </div>
  )
}

function CopyText({ label, value, hint, strong }: { label: string; value: string; hint?: string; strong?: boolean }) {
  const [state, setState] = useState<'' | 'Copied' | 'Select the text and press Ctrl+C'>('')
  useEffect(() => {
    if (!state) return
    const t = setTimeout(() => setState(''), 3000)
    return () => clearTimeout(t)
  }, [state])
  if (!value) return null
  return (
    <div className={strong ? 'rounded-lg border border-brand bg-brand-soft p-3' : ''}>
      <div className="flex flex-wrap items-center gap-2">
        <h4 className="text-sm font-medium">{label}</h4>
        <button type="button" aria-label={`Copy: ${label}`} className="text-label text-brand underline"
          onClick={() => navigator.clipboard.writeText(value).then(() => setState('Copied'), () => setState('Select the text and press Ctrl+C'))}>Copy</button>
        <span role="status" className="text-label text-ok">{state}</span>
      </div>
      {hint && <p className="text-label text-muted">{hint}</p>}
      <p className="mt-1 text-sm break-words whitespace-pre-wrap">{value}</p>
    </div>
  )
}

async function sendThumbnail(base: string, id: string, file: File): Promise<UploadAction> {
  const jpeg = await toJpeg(file)
  const to = await apiPost<{ uploadUrl: string; key: string }>(`${base}/${id}/thumbnail`)
  await putFile(to.uploadUrl, jpeg, 'image/jpeg')
  return apiPost<UploadAction>(`${base}/${id}/thumbnail/arrived`, { key: to.key })
}

function DropZone({ maxBytes, sending, onFiles }: { maxBytes: number; sending: Sending | null; onFiles: (groups: File[][]) => void }) {
  const picker = useRef<HTMLInputElement>(null)
  const [over, setOver] = useState(false)
  function drop(e: DragEvent) {
    e.preventDefault()
    setOver(false)
    if (!sending) void droppedGroups(e.dataTransfer).then(onFiles)
  }
  if (sending) {
    const percent = Math.round(sending.part * 100)
    return (
      <Card>
        <p className="text-sm font-medium">{percent < 100 ? `Sending ${sending.name}… ${percent}%` : `Checking ${sending.name}…`}</p>
        <div role="progressbar" aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100} aria-label="Sending the video" className="mt-2 h-2 overflow-hidden rounded-full bg-sunken">
          <div className="h-full bg-brand transition-[width]" style={{ width: `${percent}%` }} />
        </div>
        <p className="mt-2 text-label text-muted">Keep this page open until it is done.</p>
      </Card>
    )
  }
  return (
    <div onDragOver={e => { e.preventDefault(); setOver(true) }} onDragLeave={() => setOver(false)} onDrop={drop}
      className={`rounded-card border-2 border-dashed p-6 text-center ${over ? 'border-brand bg-brand-soft' : 'border-line bg-surface'}`}>
      <p className="font-medium">Drop a project folder here, or the video with its thumbnail and text file</p>
      <p className="mt-1 text-sm text-muted">SignalDesk takes the finished MP4, the thumbnail and upload_pack.md, and fills in the card. Up to {mb(maxBytes)}.</p>
      <Button className="mt-3" onClick={() => picker.current?.click()}>Choose files</Button>
      <input ref={picker} type="file" multiple hidden accept=".mp4,.mov,.m4v,.jpg,.jpeg,.png,.webp,.md,.txt" aria-label="Video, thumbnail and text file"
        onChange={e => { const files = [...(e.target.files ?? [])]; e.target.value = ''; if (files.length > 0) onFiles([files]) }} />
    </div>
  )
}

function ChannelLine({ c, zone, children }: { c: UploadChannel; zone: string; children?: ReactNode }) {
  const later = c.state === 'Published' && c.at
  return (
    <span className="inline-flex flex-wrap items-center gap-1.5 text-sm">
      <Chip tone={later ? 'echo' : stateTone[c.state]}>{channelName[c.channel]} · {later ? 'scheduled' : stateLabel[c.state]}</Chip>
      {c.at && <span className="text-label text-muted">{later ? 'goes public' : ''} {when(c.at, zone)}</span>}
      {!later && c.state === 'Published' && c.privacy && c.privacy !== 'public' && <span className="text-label text-muted">{c.privacy}</span>}
      {c.url && <a href={c.url} target="_blank" rel="noopener noreferrer" className="text-label text-brand underline">open ↗</a>}
      {c.studioUrl && <a href={c.studioUrl} target="_blank" rel="noopener noreferrer" className="text-label text-brand underline">YouTube Studio ↗</a>}
      {children}
    </span>
  )
}

/** YouTube keeps a thumbnail only after it has processed the video, so it goes out a little later. */
function ThumbnailLine({ c, url, slug }: { c?: UploadChannel; url: string; slug: string }) {
  const queryClient = useQueryClient()
  const again = useMutation({ mutationFn: () => apiPost(`${url}/thumbnail/again`), onSettled: () => queryClient.invalidateQueries({ queryKey: ['uploads', slug] }) })
  if (!c?.thumbnail) return null
  if (c.thumbnail === 'Waiting') return <span className="text-label text-muted">Thumbnail: waiting for YouTube to process the video…</span>
  return (
    <span className="text-label text-muted">Thumbnail: {c.thumbnail === 'Set' ? 'sent' : 'not set'} · <button className="underline hover:text-brand" disabled={again.isPending} onClick={() => again.mutate()}>Send again</button>
      {again.error && <span className="text-bad"> {(again.error as Error).message}</span>}
    </span>
  )
}

function UploadCard({ upload: u, list, base, workspace }: { upload: Upload; list: UploadList; base: string; workspace: Workspace }) {
  const url = `${base}/${u.id}`
  const queryClient = useQueryClient()
  const [f, setF] = useState<UploadFields>(() => fieldsOf(u))
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null)
  const [timed, setTimed] = useState(false)
  const [at, setAt] = useState(nextSlot)
  const thumb = useRef<HTMLInputElement>(null)
  const set = <K extends keyof UploadFields>(k: K, v: UploadFields[K]) => setF(x => ({ ...x, [k]: v }))
  const dirty = JSON.stringify(f) !== JSON.stringify(fieldsOf(u))

  const show = (r: UploadAction) => {
    const next = r.upload
    if (next) queryClient.setQueryData<UploadList>(['uploads', workspace.slug], old => old && { ...old, uploads: old.uploads.map(x => (x.id === next.id ? next : x)) })
    void queryClient.invalidateQueries({ queryKey: ['uploads', workspace.slug] })
    void queryClient.invalidateQueries({ queryKey: ['calendar', workspace.slug] })
    setMessage({ text: r.message, ok: true })
  }
  const act = useMutation({ mutationFn: (work: () => Promise<UploadAction>) => work(), onSuccess: show, onError: e => setMessage({ text: (e as Error).message, ok: false }) })
  const save = async () => {
    const r = await apiPut<UploadAction>(url, f)
    if (r.upload) setF(fieldsOf(r.upload))   // as stored: trimmed, without doubled tags
    return r
  }

  const open = u.channels.filter(c => (c.channel === 'youtube' ? f.toYouTube : f.toInstagram) && !['Published', 'Scheduled', 'Publishing'].includes(c.state))
  const published = u.channels.filter(c => c.state === 'Published').map(c => c.channel)
  const planned = u.channels.filter(c => c.scheduleId).map(c => channelName[c.channel])
  const timedOnYouTube = u.channels.some(c => c.channel === 'youtube' && c.state === 'Published' && c.at)
  const stoppable = timedOnYouTube ? ['YouTube', ...planned] : planned
  const locked = [
    planned.length > 0 && `Approved, so the texts are locked. To change them, cancel ${planned.join(' and ')} above first.`,
    timedOnYouTube && 'YouTube already has the video and makes it public at the set time by itself. Until then YouTube calls it private; change its texts in YouTube Studio.',
  ].filter(Boolean).join(' ')
  const names = open.map(c => channelName[c.channel]).join(' and ')
  const problems = [...new Set(u.channels.filter(c => c.state === 'NotReady').flatMap(c => c.problems))]
  const connected = u.channels.some(c => c.channel === 'youtube' && c.account)
  function approve() {
    const time = timed ? new Date(at) : null
    const how = f.toYouTube && !published.includes('youtube') ? `\nYouTube: ${f.privacy}` : ''
    if (!window.confirm(`Publish “${f.title || u.fileName}” to ${names}${time ? ` at ${time.toLocaleString()}` : ' now'}?${how}`)) return
    act.mutate(async () => {
      if (dirty) await save()
      return apiPost<UploadAction>(`${url}/approve`, { at: time?.toISOString() ?? null })
    })
  }

  return (
    <section id={u.id} aria-label={u.title || u.fileName} className="scroll-mt-4 rounded-card border border-line bg-surface p-4 shadow-sm">
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <h2 className="min-w-0 flex-1 basis-60 font-semibold">{u.title || u.fileName}</h2>
        {u.channels.map(c => (
          <ChannelLine key={c.channel} c={c} zone={workspace.timezone}>
            {c.scheduleId && list.canApprove && (
              <button className="text-label text-muted underline hover:text-bad" disabled={act.isPending}
                onClick={() => { if (window.confirm(`Stop the ${channelName[c.channel]} post?`)) act.mutate(() => api<UploadAction>(`${url}/schedule/${c.scheduleId}`, { method: 'DELETE' })) }}>Cancel</button>
            )}
          </ChannelLine>
        ))}
        {(timedOnYouTube || planned.length > 1) && list.canApprove && (
          <button className="text-label text-muted underline hover:text-bad" disabled={act.isPending}
            onClick={() => { if (window.confirm(`Stop ${stoppable.join(' and ')}?${timedOnYouTube ? ' The video stays on YouTube as private.' : ''}`)) act.mutate(() => api<UploadAction>(`${url}/schedule`, { method: 'DELETE' })) }}>{stoppable.length > 1 ? 'Cancel both' : `Cancel ${stoppable[0]}`}</button>
        )}
      </div>
      {!u.ready && (
        <div className="flex flex-wrap items-center gap-3 text-sm">
          <p className="text-warn">The video file didn’t arrive. Remove this card and add the video again.</p>
          {u.canEdit && <Button variant="quiet" disabled={act.isPending} onClick={() => act.mutate(() => api<UploadAction>(url, { method: 'DELETE' }))}>Remove</Button>}
        </div>
      )}
      {u.ready && (
        <div className="grid gap-5 lg:grid-cols-[15rem_1fr]">
          <div className="space-y-3">
            <Preview u={u} />
            {u.canEdit && (
              <>
                <Button variant="quiet" className="w-full" disabled={act.isPending} onClick={() => thumb.current?.click()}>{u.thumbnailUrl ? 'Change thumbnail' : 'Add thumbnail'}</Button>
                <input ref={thumb} type="file" hidden accept=".jpg,.jpeg,.png,.webp" aria-label="Thumbnail"
                  onChange={e => { const file = e.target.files?.[0]; e.target.value = ''; if (file) act.mutate(() => sendThumbnail(base, u.id, file)) }} />
              </>
            )}
            {u.hints.map(h => <p key={h} className="text-label text-muted">{h}</p>)}
          </div>
          <div className="min-w-0 space-y-4">
            {!u.canEdit && locked && <p className="rounded-lg bg-sunken px-3 py-2 text-sm text-muted">{locked}</p>}
            {!u.canEdit && <Details u={u} list={list} />}
            {u.canEdit && <fieldset disabled={act.isPending} className="space-y-4">
              <Channel title="YouTube" on={f.toYouTube} locked={published.includes('youtube')} account={u.channels.find(c => c.channel === 'youtube')?.account} onChange={v => set('toYouTube', v)}>
                <Text id={`title-${u.id}`} label="Title" value={f.title} max={LIMITS.title} onChange={v => set('title', v)} />
                <Text id={`desc-${u.id}`} label="Description" value={f.description} rows={6} onChange={v => set('description', v)} />
                <ChipInput id={`tags-${u.id}`} label="Tags" values={f.tags} max={40} onChange={v => set('tags', v)} placeholder="Type a tag, press Enter" />
                <div className="grid gap-3 sm:grid-cols-2">
                  {connected && <Playlist workspace={workspace} f={f} onChange={(id, title) => setF(x => ({ ...x, playlistId: id, playlistTitle: title }))} />}
                  <label className="block text-sm font-medium">Category
                    <select value={f.categoryId} onChange={e => set('categoryId', e.target.value)} className={input}>{list.categories.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
                  </label>
                  <label className="block text-sm font-medium">Who can watch
                    <select value={f.privacy} onChange={e => set('privacy', e.target.value as YouTubePrivacy)} className={input}>
                      <option value="public">Public</option><option value="unlisted">Unlisted</option><option value="private">Private</option>
                    </select>
                  </label>
                  <label className="block text-sm font-medium">Made for kids
                    <select value={f.madeForKids ? 'yes' : 'no'} onChange={e => set('madeForKids', e.target.value === 'yes')} className={input}><option value="no">No</option><option value="yes">Yes</option></select>
                  </label>
                </div>
              </Channel>
              <Channel title="Instagram Reel" on={f.toInstagram} locked={published.includes('instagram')} account={u.channels.find(c => c.channel === 'instagram')?.account} onChange={v => set('toInstagram', v)}>
                <Text id={`cap-${u.id}`} label="Caption" value={f.caption} max={LIMITS.caption} rows={6} onChange={v => set('caption', v)} />
                <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={f.shareToFeed} onChange={e => set('shareToFeed', e.target.checked)} /> Also show it on the profile’s main grid</label>
              </Channel>
              <div className="grid gap-3 sm:grid-cols-2">
                <Text id={`pin-${u.id}`} label="Comment to pin" value={f.pinnedComment} max={LIMITS.pinnedComment} rows={2} hint="Sent to your Telegram when the video is out; you post and pin it." onChange={v => set('pinnedComment', v)} />
                <label className="block text-sm font-medium">AI label
                  <span className="block text-label font-normal text-muted">Yes for a cloned voice, a lip sync or realistic AI scenes. Clear cartoons usually don’t need it.</span>
                  <select value={f.aiContent === null ? '' : f.aiContent ? 'yes' : 'no'} onChange={e => set('aiContent', e.target.value === '' ? null : e.target.value === 'yes')} className={input}>
                    <option value="">Choose…</option><option value="no">No</option><option value="yes">Yes, show the label</option>
                  </select>
                </label>
              </div>
            </fieldset>}
            {u.channels.filter(c => c.note).map(c => <p key={c.channel} className={`text-sm ${c.state === 'Failed' ? 'text-bad' : 'text-warn'}`}>{channelName[c.channel]}: {c.note}</p>)}
            {!dirty && u.canEdit && problems.length > 0 && <ul className="list-disc pl-5 text-sm text-warn">{problems.map(p => <li key={p}>{p}</li>)}</ul>}
            {u.canEdit && (
              <div className="flex flex-wrap items-center gap-2 border-t border-line pt-4">
                {list.canApprove && open.length > 0 && (
                  <>
                    <Button onClick={approve} disabled={act.isPending || (timed && !at) || (!dirty && problems.length > 0)}>
                      {act.isPending ? 'Working…' : `Approve: ${names} ${timed ? 'at this time' : 'now'}`}
                    </Button>
                    <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={timed} onChange={e => setTimed(e.target.checked)} /> At a time</label>
                    {timed && <input type="datetime-local" value={at} onChange={e => setAt(e.target.value)} aria-label="Publish time" className="rounded-lg border border-line bg-surface px-2 py-1.5 text-sm" />}
                  </>
                )}
                <Button variant="quiet" disabled={!dirty || act.isPending} onClick={() => act.mutate(save)}>{dirty ? 'Save' : 'Saved'}</Button>
                {published.length === 0 && (
                  <Button variant="quiet" className="ml-auto" disabled={act.isPending}
                    onClick={() => { if (window.confirm(`Remove “${u.title || u.fileName}” from SignalDesk? The file on your computer stays.`)) act.mutate(() => api<UploadAction>(url, { method: 'DELETE' })) }}>Remove</Button>
                )}
              </div>
            )}
          </div>
        </div>
      )}
      {message && <p role="status" className={`mt-3 text-sm ${message.ok ? 'text-ok' : 'text-bad'}`}>{message.text}</p>}
    </section>
  )
}

function Channel({ title, on, locked, account, onChange, children }: { title: string; on: boolean; locked: boolean; account?: string | null; onChange: (on: boolean) => void; children: ReactNode }) {
  return (
    <div className="rounded-lg border border-line p-3">
      <label className="flex items-center gap-2 text-sm font-semibold">
        <input type="checkbox" checked={on} disabled={locked} onChange={e => onChange(e.target.checked)} /> {title}
        <span className="font-normal text-muted">{locked ? 'already on the channel: change it there' : account ?? 'not connected'}</span>
      </label>
      {on && !locked && <div className="mt-3 space-y-3">{children}</div>}
    </div>
  )
}

function Text({ id, label, value, max, rows, hint, onChange }: { id: string; label: string; value: string; max?: number; rows?: number; hint?: string; onChange: (v: string) => void }) {
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-medium">{label} {max && <span className={`font-normal ${value.length > max ? 'text-bad' : 'text-muted'}`}>({value.length}/{max})</span>}</label>
      {hint && <p className="text-label text-muted">{hint}</p>}
      {rows ? <textarea id={id} rows={rows} value={value} onChange={e => onChange(e.target.value)} className={input} /> : <input id={id} value={value} onChange={e => onChange(e.target.value)} className={input} />}
    </div>
  )
}

function Playlist({ workspace, f, onChange }: { workspace: Workspace; f: UploadFields; onChange: (id: string | null, title: string | null) => void }) {
  const q = useQuery({ queryKey: ['yt-playlists', workspace.slug], queryFn: () => api<YouTubePlaylists>(`/api/workspaces/${workspace.slug}/channels/youtube/playlists`), staleTime: 300_000 })
  const lists = q.data?.playlists ?? []
  return (
    <label className="block text-sm font-medium">Playlist
      <select value={f.playlistId ?? ''} onChange={e => onChange(e.target.value || null, lists.find(p => p.id === e.target.value)?.title ?? null)} className={input}>
        <option value="">None</option>
        {f.playlistId && !lists.some(p => p.id === f.playlistId) && <option value={f.playlistId}>{f.playlistTitle ?? 'Chosen playlist'}</option>}
        {lists.map(p => <option key={p.id} value={p.id}>{p.title}</option>)}
      </select>
    </label>
  )
}
