import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router'
import { useMutation } from '@tanstack/react-query'
import { ApiError, apiPost, apiPut } from '../lib/api'
import { useAuth } from '../lib/session'
import type { Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'
import { Button, Card } from './ui'

type Form = { name: string; language: string; accentColor: string; newsShift: boolean }

function Fields({ id, form, onChange, errors }: { id: string; form: Form; onChange: (f: Form) => void; errors: Record<string, string[]> }) {
  const err = (k: string) => errors[k]?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)
  const input = 'mt-1 block w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm'
  return (
    <div className="space-y-4 text-sm">
      <div className="grid gap-4 sm:grid-cols-[1fr_12rem_auto]">
        <div>
          <label htmlFor={`${id}-name`} className="font-medium">Name</label>
          <input id={`${id}-name`} value={form.name} maxLength={60} placeholder="e.g. YesterOops" onChange={e => onChange({ ...form, name: e.target.value })} className={input} />
          {err('name')}
        </div>
        <div>
          <label htmlFor={`${id}-language`} className="font-medium">Video language</label>
          <select id={`${id}-language`} value={form.language} onChange={e => onChange({ ...form, language: e.target.value })} className={input}>
            <option value="en">English</option><option value="hi">Hindi</option><option value="kn">Kannada</option>
          </select>
          {err('language')}
        </div>
        <div>
          <label htmlFor={`${id}-color`} className="font-medium">Colour</label>
          <input id={`${id}-color`} type="color" value={form.accentColor} onChange={e => onChange({ ...form, accentColor: e.target.value.toUpperCase() })} className="mt-1 block h-10 w-14 rounded border border-line bg-surface" />
          {err('accentColor')}
        </div>
      </div>
      <label className="flex items-start gap-2">
        <input type="checkbox" className="mt-1" checked={form.newsShift} onChange={e => onChange({ ...form, newsShift: e.target.checked })} />
        <span><span className="font-medium">Echo reads AI news here every morning</span>
          <span className="block text-label text-muted">Leave this off for a channel with videos you make yourself. You then get only Uploads, Calendar, Metrics and Settings. On, it uses AI credits every day.</span></span>
      </label>
    </div>
  )
}

const fieldsOf = (e: unknown) => (e instanceof ApiError ? e.fields : {})
const Problem = ({ error }: { error: Error | null }) => (error && Object.keys(fieldsOf(error)).length === 0 ? <p role="alert" className="mt-2 text-sm text-bad">{error.message}</p> : null)

export function WorkspaceCard({ workspace: w }: { workspace: Workspace }) {
  const { refresh } = useAuth()
  const loaded = { name: w.name, language: w.language, accentColor: w.accentColor, newsShift: w.newsShift }
  const [form, setForm] = useState<Form>(loaded)
  const save = useMutation({ mutationFn: () => apiPut(`/api/workspaces/${w.slug}`, form), onSuccess: refresh })
  const dirty = JSON.stringify(form) !== JSON.stringify(loaded)
  function submit(e: FormEvent) {
    e.preventDefault()
    if (w.newsShift && !form.newsShift && !window.confirm(`Stop the morning news for ${w.name}? News, Topics, Studio and Echo are hidden until you turn it on again. Nothing is deleted, and posts already scheduled still go out.`)) return
    save.mutate()
  }
  return (
    <Card title="Workspace">
      <form onSubmit={submit}>
        <Fields id="workspace" form={form} onChange={setForm} errors={fieldsOf(save.error)} />
        <div className="mt-4 flex items-center gap-3">
          <Button type="submit" variant="quiet" disabled={!dirty || save.isPending}>{save.isPending ? 'Saving…' : 'Save workspace'}</Button>
          {save.isSuccess && !dirty && <span role="status" className="text-sm text-ok">Saved</span>}
        </div>
        <Problem error={save.error} />
      </form>
    </Card>
  )
}

const EMPTY: Form = { name: '', language: 'en', accentColor: '#F97316', newsShift: false }

/** One more channel: a workspace with its own YouTube, Instagram, uploads, calendar and numbers. */
export function AddWorkspaceCard() {
  const { refresh } = useAuth()
  const { select } = useWorkspace()
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const [form, setForm] = useState<Form>(EMPTY)
  const add = useMutation({
    mutationFn: () => apiPost<{ slug: string }>('/api/workspaces', form),
    onSuccess: async r => {
      await refresh()
      select(r.slug)
      setForm(EMPTY)
      setOpen(false)
      navigate('/settings')
      window.scrollTo({ top: 0 })
    },
  })
  return (
    <Card title="Another channel" className="mt-4">
      <p className="-mt-1 mb-3 text-sm text-muted">Each channel gets its own workspace, with its own YouTube and Instagram accounts. A video can only go to the accounts of the workspace it is in.</p>
      {!open && <Button variant="quiet" onClick={() => setOpen(true)}>Add a workspace</Button>}
      {open && (
        <form onSubmit={e => { e.preventDefault(); add.mutate() }}>
          <Fields id="new" form={form} onChange={setForm} errors={fieldsOf(add.error)} />
          <div className="mt-4 flex gap-2">
            <Button type="submit" disabled={add.isPending || form.name.trim().length < 2}>{add.isPending ? 'Adding…' : 'Add workspace'}</Button>
            <Button type="button" variant="quiet" onClick={() => setOpen(false)}>Cancel</Button>
          </div>
          <Problem error={add.error} />
        </form>
      )}
    </Card>
  )
}
