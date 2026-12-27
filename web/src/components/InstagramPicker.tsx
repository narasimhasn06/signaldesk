import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { apiPost } from '../lib/api'
import type { Workspace } from '../lib/types'
import { Button, Skeleton } from './ui'

type Choice = { id: string; name: string; takenBy: string | null }

/** Day 13: the Instagram accounts shared with SignalDesk in Meta Business settings; each belongs to one workspace. */
export function InstagramPicker({ workspace, connected }: { workspace: Workspace; connected: boolean }) {
  const [open, setOpen] = useState(false)
  if (!open) return <Button variant={connected ? 'quiet' : 'primary'} className="mt-2" onClick={() => setOpen(true)}>{connected ? 'Use another account' : 'Connect Instagram'}</Button>
  return <Picker workspace={workspace} onClose={() => setOpen(false)} />
}

function Picker({ workspace, onClose }: { workspace: Workspace; onClose: () => void }) {
  const url = `/api/workspaces/${workspace.slug}/channels/instagram`
  const queryClient = useQueryClient()
  const [token, setToken] = useState('')
  const [accountId, setAccountId] = useState('')
  const q = useQuery({ queryKey: ['instagram-accounts', workspace.slug], queryFn: () => apiPost<Choice[]>(`${url}/accounts`, {}), retry: false, staleTime: 0 })
  const connect = useMutation({
    mutationFn: (input: { accountId: string; token?: string }) => apiPost(`${url}/connect`, input),
    onSuccess: () => { setToken(''); void queryClient.invalidateQueries({ queryKey: ['channels', workspace.slug] }); void queryClient.invalidateQueries({ queryKey: ['instagram-limit', workspace.slug] }); onClose() },
  })
  const input = 'mt-1 block w-full rounded-lg border border-line bg-surface px-3 py-2 text-sm'
  return (
    <div className="mt-3 max-w-xl rounded-lg border border-line p-3 text-sm">
      <p className="font-medium">Which account is {workspace.name}’s?</p>
      {q.isPending && <Skeleton className="mt-2 h-10 w-full" />}
      {q.error && <p role="alert" className="mt-2 text-bad">The list could not be read: {(q.error as Error).message}</p>}
      <ul className="mt-2 divide-y divide-line">
        {q.data?.map(c => (
          <li key={c.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <span>{c.name}{c.takenBy && <span className="text-muted"> · used by {c.takenBy}</span>}</span>
            {!c.takenBy && <Button variant="quiet" disabled={connect.isPending} onClick={() => connect.mutate({ accountId: c.id })}>Connect</Button>}
          </li>
        ))}
      </ul>
      {q.data && (
        <p className="mt-2 text-label text-muted">
          Not in the list? Add the account to your portfolio in Meta Business settings. Then, in the Meta developer app under Generate access tokens, invite it with “Add account”, accept the invite in Instagram, and click “Generate token” with all your accounts ticked. You don’t need to copy the token: just{' '}
          <button className="underline" onClick={() => void q.refetch()}>read the list again</button>.
        </p>
      )}
      <details className="mt-3">
        <summary className="cursor-pointer text-label text-muted">Use a separate access token for this account</summary>
        <form className="mt-2 space-y-2" onSubmit={e => { e.preventDefault(); connect.mutate({ accountId, token }) }}>
          <label className="block">Instagram account id
            <input value={accountId} inputMode="numeric" placeholder="17841…" autoComplete="off" onChange={e => setAccountId(e.target.value.trim())} className={input} />
          </label>
          <label className="block">Access token
            <input type="password" value={token} autoComplete="off" onChange={e => setToken(e.target.value)} className={input} />
          </label>
          <p className="text-label text-muted">Only needed when the account belongs to another Meta business. It is stored encrypted and never shown again.</p>
          <Button type="submit" variant="quiet" disabled={connect.isPending || !accountId || !token}>{connect.isPending ? 'Checking…' : 'Check and connect'}</Button>
        </form>
      </details>
      {connect.error && <p role="alert" className="mt-2 text-bad">{(connect.error as Error).message}</p>}
      <Button variant="quiet" className="mt-3" onClick={onClose}>Close</Button>
    </div>
  )
}
