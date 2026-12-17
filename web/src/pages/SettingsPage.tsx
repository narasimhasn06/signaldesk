import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import ChipInput from '../components/ChipInput'
import { Button, Card, ErrorNote, PageHeader, Skeleton } from '../components/ui'
import { ApiError, api, apiPost, apiPut } from '../lib/api'
import type { BrandProfile, BrandProfileInput, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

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
  if (!current) return null
  return (
    <>
      <PageHeader title="Settings" subtitle={current.name} />
      {/* key: switching workspace starts a fresh form */}
      <BrandProfileForm key={current.slug} workspace={current} />
      {current.role === 'Owner' && <TestEmail workspace={current} />}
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
