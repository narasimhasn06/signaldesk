import { useMemo, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Card, Chip, ErrorNote, PageHeader, Skeleton } from '../components/ui'
import { api } from '../lib/api'
import { ago } from '../lib/format'
import type { NewsItem } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

/** Day 3: the raw news Echo collected in the last 48 hours. Day 4 groups it into topic cards. */
export default function NewsPage() {
  const { current } = useWorkspace()
  const [text, setText] = useState('')
  const [source, setSource] = useState('')
  const news = useQuery({
    queryKey: ['news', current?.slug],
    queryFn: () => api<NewsItem[]>(`/api/workspaces/${current!.slug}/news`),
    enabled: !!current,
  })

  const sources = useMemo(() => [...new Set((news.data ?? []).flatMap(n => n.sources))].sort(), [news.data])
  const shown = useMemo(() => {
    const q = text.trim().toLowerCase()
    return (news.data ?? []).filter(n =>
      (!q || n.title.toLowerCase().includes(q) || n.summary.toLowerCase().includes(q)) &&
      (!source || n.sources.includes(source)))
  }, [news.data, text, source])

  if (!current) return null
  const subtitle = news.data ? `${news.data.length} stories from the last 48 hours · ${current.name}` : current.name

  return (
    <>
      <PageHeader title="News" subtitle={subtitle} />
      <div className="mb-4 flex flex-wrap gap-2">
        <input aria-label="Search the news" placeholder="Search titles and summaries" value={text} onChange={e => setText(e.target.value)}
          className="min-w-56 flex-1 rounded-lg border border-line bg-surface px-3 py-2 text-sm" />
        <select aria-label="Source" value={source} onChange={e => setSource(e.target.value)}
          className="rounded-lg border border-line bg-surface px-2 py-2 text-sm">
          <option value="">All sources</option>
          {sources.map(s => <option key={s} value={s}>{s}</option>)}
        </select>
      </div>

      {news.error && <ErrorNote message={(news.error as Error).message} />}
      {!news.data && !news.error && <Card><Skeleton className="h-64 w-full" /></Card>}
      {news.data && news.data.length === 0 && (
        <Card><p className="text-sm text-muted">No news yet. The owner can start a shift from the Today page, or wait for the 06:30 IST run.</p></Card>
      )}
      {news.data && news.data.length > 0 && shown.length === 0 && <p className="text-sm text-muted">Nothing matches that search.</p>}

      <ul className="space-y-2">
        {shown.map(n => (
          <li key={n.id} className="rounded-card border border-line bg-surface p-3">
            <a href={n.url} target="_blank" rel="noopener noreferrer" className="font-medium hover:text-brand hover:underline">{n.title}</a>
            {n.summary && <p className="mt-1 line-clamp-2 text-sm text-muted">{n.summary}</p>}
            <div className="mt-2 flex flex-wrap items-center gap-1.5">
              <span className="text-label text-muted">{n.origin === 'GroundedSearch' && n.publishedAt === n.firstSeenAt ? `date not found · seen ${ago(n.firstSeenAt)}` : ago(n.publishedAt)}</span>
              {n.sources.map(s => <Chip key={s} tone={n.sources.length > 1 ? 'info' : 'neutral'}>{s}</Chip>)}
              {n.sources.length > 1 && <span className="text-label text-muted">{n.sources.length} sources</span>}
            </div>
          </li>
        ))}
      </ul>
    </>
  )
}
