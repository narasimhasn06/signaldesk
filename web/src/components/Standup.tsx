import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { Card, ErrorNote, Skeleton } from './ui'
import { api } from '../lib/api'
import { dayName } from '../lib/format'
import type { Standup, Workspace } from '../lib/types'

/** Day 11: the daily stand-up, live. The same text goes to Telegram at the time set on Echo's page. */
export function StandupCard({ workspace }: { workspace: Workspace }) {
  const q = useQuery({
    queryKey: ['echo-standup', workspace.slug],
    queryFn: () => api<Standup>(`/api/workspaces/${workspace.slug}/echo/standup`),
    refetchInterval: 60_000,
  })
  const s = q.data
  return (
    <Card title={`Stand-up${s ? ` · ${dayName(s.day)}` : ''}`}>
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!s && !q.error && <Skeleton className="h-32 w-full" />}
      {s && (
        <div className="space-y-3 text-sm">
          {s.paused && <p className="rounded-lg bg-warn-soft px-3 py-2 text-warn">⏸ {s.paused}</p>}
          <div><h3 className="font-medium">Yesterday</h3><p>{s.yesterday}</p></div>
          <div><h3 className="font-medium">Today</h3><p>{s.today}</p></div>
          {s.next.length > 0 && <div><h3 className="font-medium">Next</h3><ul className="list-disc pl-5">{s.next.map(n => <li key={n}>{n}</li>)}</ul></div>}
          <div>
            <h3 className="font-medium">Waiting on you</h3>
            {s.waiting.length === 0
              ? <p className="text-ok">Nothing. All clear.</p>
              : <ul className="list-disc space-y-0.5 pl-5">{s.waiting.map(w => <li key={w.text}><Link to={w.link} className="text-brand hover:underline">{w.text}</Link></li>)}</ul>}
          </div>
        </div>
      )}
    </Card>
  )
}
