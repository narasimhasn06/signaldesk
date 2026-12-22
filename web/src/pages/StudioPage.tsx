import { useState } from 'react'
import { useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton, type Tone } from '../components/ui'
import { api, apiPost, apiPut } from '../lib/api'
import { ago, when } from '../lib/format'
import type { ChannelName, Draft, DraftInput, Pack, PackAction, PackList, PackStatus, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

const statusLabel: Record<PackStatus, string> = {
  Writing: 'Writing…', NeedsFixes: 'Needs fixes', AwaitingApproval: 'Waiting for approval', ReadyToPublish: 'Ready to publish',
  Publishing: 'Publishing…', Published: 'Published', PublishFailed: 'Publish failed', Failed: 'Writer failed',
}
const statusTone: Record<PackStatus, Tone> = {
  Writing: 'info', NeedsFixes: 'bad', AwaitingApproval: 'warn', ReadyToPublish: 'echo', Publishing: 'info', Published: 'ok', PublishFailed: 'bad', Failed: 'bad',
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
  const selected = params.get('pack') ?? fromTopic ?? list.data?.packs[0]?.id ?? null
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
            {list.data.packs.map(p => (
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
    refetchInterval: d => (d.state.data?.status === 'Writing' || d.state.data?.status === 'Publishing' ? 4_000 : 20_000),
  })
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null)
  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['pack', workspace.slug, packId] })
    queryClient.invalidateQueries({ queryKey: ['packs', workspace.slug] })
  }
  const action = useMutation({
    mutationFn: (a: 'approve' | 'publish' | 'regenerate' | 'send') => apiPost<PackAction>(`${url}/${a}`),
    onSuccess: r => { queryClient.setQueryData(['pack', workspace.slug, packId], r.pack); setMessage({ text: r.message, ok: true }); refresh() },
    onError: e => { setMessage({ text: (e as Error).message, ok: false }); refresh() },
  })

  const p = q.data
  if (q.error) return <ErrorNote message={(q.error as Error).message} />
  if (!p) return <Card><Skeleton className="h-96 w-full" /></Card>

  const unsupported = p.claims.filter(c => c.verdict === 'Unsupported')
  const published = p.publications.find(x => x.succeeded)
  const canApproveNow = p.canApprove && (p.status === 'AwaitingApproval' || p.status === 'PublishFailed') && p.approval.decision !== 'Blocked'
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

        {published?.url && (
          <p className="mt-2 text-sm text-ok">Published on LinkedIn {when(published.createdAt, workspace.timezone)} · <a className="underline" href={published.url} target="_blank" rel="noopener noreferrer">open the post ↗</a></p>
        )}
        {p.statusReason && p.status !== 'Published' && <p className="mt-2 text-sm text-muted">{p.statusReason}</p>}
        {p.approvedAt && <p className="mt-1 text-label text-muted">Approved {when(p.approvedAt, workspace.timezone)} by {p.approvedByName} via {p.approvedVia}</p>}

        {p.status !== 'Published' && p.status !== 'Writing' && !(p.status === 'ReadyToPublish' && p.approval.decision !== 'Publish') && (
          <div className={`mt-3 rounded-lg px-3 py-2 text-sm ${p.approval.decision === 'Blocked' ? 'bg-bad-soft text-bad' : p.approval.decision === 'Publish' ? 'bg-ok-soft text-ok' : 'bg-sunken text-muted'}`}>
            <span className="font-medium">{p.approval.decision === 'Blocked' ? 'Approval blocked: ' : 'Approve: '}</span>{p.approval.reason}
          </div>
        )}

        <div className="mt-4 flex flex-wrap items-center gap-2">
          {canApproveNow && (
            <Button onClick={() => {
              const publishes = p.approval.decision === 'Publish'
              if (!publishes || window.confirm('Approve and publish this post on LinkedIn now? It goes out publicly under your name.')) action.mutate('approve')
            }} disabled={action.isPending}>
              {p.approval.decision === 'Publish' ? 'Approve and publish' : 'Approve'}
            </Button>
          )}
          {canPublishNow && (
            <Button onClick={() => { if (window.confirm('Publish the approved post on LinkedIn now?')) action.mutate('publish') }} disabled={action.isPending}>Publish now</Button>
          )}
          {p.canEdit && <Button variant="quiet" onClick={() => action.mutate('regenerate')} disabled={action.isPending}>{action.isPending && action.variables === 'regenerate' ? 'Rewriting (up to a minute)…' : 'Regenerate'}</Button>}
          {p.canApprove && p.telegramReady && p.status !== 'Published' && p.status !== 'Writing' && (
            <Button variant="quiet" onClick={() => action.mutate('send')} disabled={action.isPending}>{p.sentAt ? 'Send to Telegram again' : 'Send to Telegram'}</Button>
          )}
          {message && <span role={message.ok ? 'status' : 'alert'} className={`text-sm ${message.ok ? 'text-ok' : 'text-bad'}`}>{message.text}</span>}
        </div>
        {p.notes.length > 0 && (
          <ul className="mt-3 list-disc space-y-0.5 pl-5 text-label text-muted">{p.notes.map(n => <li key={n}>{n}</li>)}</ul>
        )}
      </Card>

      {p.status === 'Writing' && <Card><p className="text-sm text-muted">Echo is writing and checking the drafts. This page updates by itself.</p></Card>}

      <Card title={`Fact-check · ${p.claims.length} claim${p.claims.length === 1 ? '' : 's'}${unsupported.length ? ` · ${unsupported.length} without a source` : ''}`}>
        {p.claims.length === 0 && <p className="text-sm text-muted">No factual claims found.</p>}
        <ul className="space-y-2">
          {p.claims.map(c => (
            <li key={c.id} className={`rounded-lg border px-3 py-2 text-sm ${c.verdict === 'Unsupported' ? 'border-bad/40 bg-bad-soft' : 'border-line'}`}>
              <div className="flex flex-wrap items-center gap-2">
                <Chip tone={c.verdict === 'Unsupported' ? 'bad' : 'ok'}>{c.verdict === 'Unsupported' ? 'No source' : 'Supported'}</Chip>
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

      <Drafts workspace={workspace} pack={p} onSaved={(r) => { queryClient.setQueryData(['pack', workspace.slug, packId], r.pack); setMessage({ text: r.message, ok: true }); refresh() }} />

      <Card title="Sources">
        <ol className="space-y-1 text-sm">
          {p.sources.map(s => (
            <li key={s.number}><span className="text-muted">[{s.number}]</span> {s.name}: <a href={s.url} target="_blank" rel="noopener noreferrer" className="text-brand underline">{s.title}</a></li>
          ))}
        </ol>
      </Card>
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

function DraftEditor({ workspace, pack, draft, onSaved }: { workspace: Workspace; pack: Pack; draft: Draft; onSaved: (r: PackAction) => void }) {
  const [form, setForm] = useState({ title: draft.title, body: draft.body, comment: draft.comment, tags: draft.tags.join(', '), lines: draft.lines.join('\n') })
  const save = useMutation({
    mutationFn: () => {
      const input: DraftInput = { body: form.body }
      if (draft.channel === 'youtube') { input.title = form.title; input.tags = form.tags.split(',').map(t => t.trim()).filter(Boolean) }
      if (draft.channel === 'linkedin') input.comment = form.comment
      if (draft.channel === 'script') input.lines = form.lines.split('\n').map(t => t.trim()).filter(Boolean)
      return apiPut<PackAction>(`/api/workspaces/${workspace.slug}/packs/${pack.id}/drafts/${draft.channel}`, input)
    },
    onSuccess: onSaved,
  })
  const ro = !pack.canEdit
  const dirty = form.body !== draft.body || form.title !== draft.title || form.comment !== draft.comment
    || form.tags !== draft.tags.join(', ') || form.lines !== draft.lines.join('\n')
  const input = 'w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm'

  return (
    <div className="space-y-3">
      <p className="text-label text-muted">
        Version {draft.version} of {draft.versions} · {draft.origin === 'edit' ? `edited by ${draft.createdByName}` : `written by ${draft.createdByName}`} {ago(draft.createdAt)}
        {' · '}{form.body.length.toLocaleString()} characters{draft.channel === 'script' ? ` · ${draft.words} words` : ''}
      </p>
      {draft.channel === 'youtube' && (
        <label className="block text-sm font-medium">Title <span className="text-label text-muted">({form.title.length}/70)</span>
          <input className={`${input} mt-1`} value={form.title} readOnly={ro} onChange={e => setForm(f => ({ ...f, title: e.target.value }))} />
        </label>
      )}
      <label className="block text-sm font-medium">
        {draft.channel === 'linkedin' ? 'Post' : draft.channel === 'script' ? 'Spoken script (hook, three beats, call to action)' : draft.channel === 'youtube' ? 'Description' : 'Caption'}
        <textarea className={`${input} mt-1 font-normal leading-relaxed`} rows={draft.channel === 'linkedin' ? 16 : 12} value={form.body} readOnly={ro}
          onChange={e => setForm(f => ({ ...f, body: e.target.value }))} />
      </label>
      {draft.channel === 'linkedin' && (draft.comment || form.comment) && (
        <label className="block text-sm font-medium">First comment (source links)
          <textarea className={`${input} mt-1`} rows={4} value={form.comment} readOnly={ro} onChange={e => setForm(f => ({ ...f, comment: e.target.value }))} />
        </label>
      )}
      {draft.channel === 'script' && (
        <label className="block text-sm font-medium">On-screen headlines (one per line)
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
      {ro && pack.status !== 'Published' && <p className="text-label text-muted">Read only: {pack.status === 'Writing' ? 'Echo is writing.' : 'your role cannot edit drafts.'}</p>}
    </div>
  )
}
