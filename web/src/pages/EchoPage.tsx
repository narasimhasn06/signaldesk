import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import ChipInput from '../components/ChipInput'
import { StandupCard } from '../components/Standup'
import { Button, Card, Chip, ErrorNote, PageHeader, Skeleton } from '../components/ui'
import { api, ApiError, apiPost, apiPut } from '../lib/api'
import { addDays, dayName, duration, usd, when } from '../lib/format'
import { useAuth } from '../lib/session'
import type { EchoMessage, EchoProfile, EchoSettings, ShiftLog, Timesheet, Workspace } from '../lib/types'
import { useWorkspace } from '../lib/workspaceContext'

const levels = [
  { id: 'L1', title: 'L1 · Drafts only', text: 'Echo writes, and never publishes.' },
  { id: 'L2', title: 'L2 · Asks first', text: 'Echo publishes only after you approve. Recommended.' },
  { id: 'L3', title: 'L3 · May post on its own', text: 'After you pick a topic, Echo may post it on LinkedIn without asking: only if every line is backed, trust is 90 or more, and the topic is on your list. At most one a day, between 09:00 and 20:00, announced on Telegram 30 minutes before. Everything else still waits for you.' },
] as const
const channelName: Record<string, string> = { linkedin: 'LinkedIn', youtube: 'YouTube', instagram: 'Instagram' }

/** Day 11: Echo as a colleague: profile, stand-up, shift log, timesheet, and how it reports. */
export default function EchoPage() {
  const { current } = useWorkspace()
  if (!current) return null
  return <Echo key={current.slug} workspace={current} />
}

function Echo({ workspace }: { workspace: Workspace }) {
  const base = `/api/workspaces/${workspace.slug}/echo`
  const queryClient = useQueryClient()
  const key = ['echo', workspace.slug]
  const q = useQuery({ queryKey: key, queryFn: () => api<EchoProfile>(base) })
  const e = q.data
  const onChanged = (next: EchoProfile) => {
    queryClient.setQueryData(key, next)
    for (const k of ['echo-standup', 'echo-log', 'pack', 'packs', 'calendar']) void queryClient.invalidateQueries({ queryKey: [k, workspace.slug] })
  }

  return (
    <>
      <PageHeader title="Echo" subtitle={`AI content employee · ${workspace.name}`} />
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!e && !q.error && <Card><Skeleton className="h-64 w-full" /></Card>}
      {e && (
        <div className="space-y-4">
          <div className="grid items-start gap-4 xl:grid-cols-2">
            <div className="space-y-4">
              <Profile echo={e} base={base} onChanged={onChanged} />
              <Kpis echo={e} />
            </div>
            <StandupCard workspace={workspace} />
          </div>
          <TimesheetCard base={base} workspace={workspace} />
          <LogCard base={base} workspace={workspace} />
          {e.canManage && e.settings && <SettingsForm key={`${e.permissionLevel}-${JSON.stringify(e.settings)}`} base={base} echo={e} settings={e.settings} onSaved={onChanged} />}
        </div>
      )}
    </>
  )
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return <div className="flex flex-wrap gap-x-3 py-1.5"><dt className="w-28 shrink-0 text-muted">{label}</dt><dd className="min-w-0 flex-1">{children}</dd></div>
}

function Profile({ echo: e, base, onChanged }: { echo: EchoProfile; base: string; onChanged: (e: EchoProfile) => void }) {
  const [asking, setAsking] = useState(false)
  const act = useMutation({
    mutationFn: (a: 'pause' | 'resume') => apiPost<EchoMessage>(`${base}/${a}`),
    onSuccess: r => { setAsking(false); onChanged(r.echo) },
  })
  const paused = e.pausedAt !== null
  return (
    <Card>
      <div className="flex flex-wrap items-center gap-4">
        <img src="/echo-avatar.png" alt="" width={72} height={72} className="rounded-2xl" />
        <div className="min-w-0">
          <h2 className="text-lg font-semibold">Echo</h2>
          <p className="text-sm text-muted">AI Content Employee</p>
          <div className="mt-1"><Chip tone={paused ? 'warn' : 'ok'}>{paused ? 'Paused' : 'At work'}</Chip></div>
        </div>
      </div>
      <p className="mt-3 text-sm">Reads the AI news every morning, checks the sources, writes posts and Shorts, and publishes what you approve.</p>
      <dl className="mt-3 divide-y divide-line text-sm">
        <Fact label="Shift">06:30 every day ({e.timezone})</Fact>
        <Fact label="Reports to">{e.reportsTo}</Fact>
        <Fact label="May publish">{levels.find(l => l.id === e.permissionLevel)?.title}</Fact>
        <Fact label="Channels">{e.channels.length === 0 ? 'None connected' : e.channels.map(c => `${channelName[c.channel] ?? c.channel} (${c.account})`).join(', ')}</Fact>
        {e.workingSince && <Fact label="First shift">{when(e.workingSince, e.timezone)}</Fact>}
      </dl>
      {e.canManage && (
        <div className="mt-4">
          {paused ? (
            <>
              <p className="mb-2 text-sm text-warn">Paused since {when(e.pausedAt!, e.timezone)}. No morning shift, and nothing is published.
                {e.heldPosts > 0 && ` ${e.heldPosts} scheduled ${e.heldPosts === 1 ? 'post is' : 'posts are'} past ${e.heldPosts === 1 ? 'its' : 'their'} time and will go out as soon as you resume. Cancel ${e.heldPosts === 1 ? 'it' : 'them'} in the Calendar first if you don't want that.`}</p>
              <Button onClick={() => act.mutate('resume')} disabled={act.isPending}>{act.isPending ? 'Resuming…' : 'Resume Echo'}</Button>
            </>
          ) : asking ? (
            <div className="rounded-lg bg-warn-soft p-3 text-sm">
              <p>Pause Echo in this workspace? The morning shift stops and every scheduled post is held until you resume.</p>
              <div className="mt-2 flex flex-wrap gap-2">
                <Button onClick={() => act.mutate('pause')} disabled={act.isPending}>{act.isPending ? 'Pausing…' : 'Yes, pause'}</Button>
                <Button variant="quiet" onClick={() => setAsking(false)}>Keep working</Button>
              </div>
            </div>
          ) : <Button variant="quiet" onClick={() => { act.reset(); setAsking(true) }}>Pause Echo</Button>}
          {act.data && !asking && <p role="status" className="mt-2 text-sm text-ok">{act.data.message}</p>}
          {act.error && <p role="alert" className="mt-2 text-sm text-bad">{(act.error as Error).message}</p>}
        </div>
      )}
    </Card>
  )
}

function Stat({ label, value, hint }: { label: string; value: string; hint?: string }) {
  return (
    <div className="rounded-lg bg-sunken px-3 py-2">
      <dt className="text-label text-muted">{label}</dt>
      <dd className="text-lg font-semibold">{value}</dd>
      {hint && <dd className="text-label text-muted">{hint}</dd>}
    </div>
  )
}

function Kpis({ echo }: { echo: EchoProfile }) {
  const k = echo.kpis
  const total = Object.values(k.published).reduce((a, b) => a + b, 0)
  return (
    <Card title={`Last ${k.days} days`}>
      <dl className="grid grid-cols-2 gap-2">
        <Stat label="Published" value={String(total)} hint={Object.entries(k.published).map(([c, n]) => `${c} ${n}`).join(' · ') || 'Nothing yet'} />
        <Stat label="Approved without edits" value={k.packs === 0 ? '–' : `${k.readyUntouched} of ${k.packs}`} hint="LinkedIn posts in Echo's own words" />
        <Stat label="Your time to approve" value={k.medianApprovalMinutes === null ? '–' : duration(k.medianApprovalMinutes)} hint="Typical wait after a draft is ready" />
        <Stat label="AI cost per story" value={k.usdPerStory === null ? '–' : usd(k.usdPerStory)} hint="All AI cost ÷ stories published" />
      </dl>
      <p className="mt-2 text-label text-muted">Views, likes and followers are on the <Link to="/metrics" className="text-brand hover:underline">Metrics page</Link>.</p>
    </Card>
  )
}

function Stepper({ label, onBack, onNext, nextDisabled }: { label: string; onBack: () => void; onNext: () => void; nextDisabled: boolean }) {
  return (
    <div className="mb-3 flex items-center gap-2 text-sm">
      <Button variant="quiet" onClick={onBack} aria-label="Earlier">←</Button>
      <span className="min-w-36 text-center font-medium">{label}</span>
      <Button variant="quiet" onClick={onNext} disabled={nextDisabled} aria-label="Later">→</Button>
    </div>
  )
}

function TimesheetCard({ base, workspace }: { base: string; workspace: Workspace }) {
  const [week, setWeek] = useState<string | null>(null)
  const [open, setOpen] = useState(false)
  const q = useQuery({ queryKey: ['echo-timesheet', workspace.slug, week], queryFn: () => api<Timesheet>(`${base}/timesheet${week ? `?week=${week}` : ''}`) })
  const latest = useQuery({ queryKey: ['echo-timesheet', workspace.slug, null], queryFn: () => api<Timesheet>(`${base}/timesheet`) })
  const t = q.data
  return (
    <Card title="Timesheet">
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!t && !q.error && <Skeleton className="h-40 w-full" />}
      {t && (
        <>
          <Stepper label={`${dayName(t.week, false)} – ${dayName(addDays(t.week, 6), false)}`} onBack={() => setWeek(addDays(t.week, -7))} onNext={() => setWeek(addDays(t.week, 7))}
            nextDisabled={!latest.data || t.week >= latest.data.week} />
          <dl className="mb-3 grid grid-cols-2 gap-2 sm:grid-cols-4">
            <Stat label="Time worked" value={duration(t.minutes)} />
            <Stat label="AI cost" value={usd(t.usd)} hint={t.credits > 0 ? `${t.credits.toLocaleString()} ElevenLabs credits` : undefined} />
            <Stat label="Stories published" value={String(t.publishedStories)} />
            <Stat label="Cost per story" value={t.usdPerStory === null ? '–' : usd(t.usdPerStory)} />
          </dl>
          {t.lines.length === 0 ? <p className="text-sm text-muted">No work in this week.</p> : (
            <>
              <div className="overflow-x-auto">
                <table className="w-full text-sm">
                  <thead><tr className="text-left text-label text-muted"><th className="py-1 font-medium">Task</th><th className="text-right font-medium">Times</th><th className="pl-3 text-right font-medium">Time</th><th className="pl-3 text-right font-medium">Cost</th></tr></thead>
                  <tbody>{t.totals.map(r => (
                    <tr key={r.task} className="border-t border-line"><td className="py-1.5">{r.task}</td><td className="text-right">{r.count}</td><td className="pl-3 text-right">{duration(r.minutes)}</td><td className="pl-3 text-right">{usd(r.usd)}</td></tr>
                  ))}</tbody>
                </table>
              </div>
              <button className="mt-3 text-sm font-medium text-brand hover:underline" onClick={() => setOpen(o => !o)} aria-expanded={open}>{open ? 'Hide the lines' : `Show all ${t.lines.length} lines`}</button>
              {open && (
                <ul className="mt-2 divide-y divide-line text-sm">
                  {t.lines.map(l => (
                    <li key={l.startedAt + l.task + l.title} className="flex flex-wrap items-baseline gap-x-3 py-1.5">
                      <span className="w-28 shrink-0 text-muted">{when(l.startedAt, workspace.timezone)}</span>
                      <span className="min-w-0 flex-1 basis-60">{l.task}{l.title && <span className="text-muted"> · {l.packId ? <Link to={`/studio?pack=${l.packId}`} className="hover:underline">{l.title}</Link> : l.title}</span>}{!l.succeeded && <span className="text-bad"> · failed</span>}</span>
                      <span className="text-muted">{duration(l.minutes)}</span><span className="w-16 text-right">{usd(l.usd)}</span>
                    </li>
                  ))}
                </ul>
              )}
            </>
          )}
          <p className="mt-3 text-label text-muted">Costs are estimates from the providers' list prices (Gemini tokens and searches, ElevenLabs credits). Hosting is not included.</p>
        </>
      )}
    </Card>
  )
}

function LogCard({ base, workspace }: { base: string; workspace: Workspace }) {
  const [date, setDate] = useState<string | null>(null)
  const q = useQuery({ queryKey: ['echo-log', workspace.slug, date], queryFn: () => api<ShiftLog>(`${base}/log${date ? `?date=${date}` : ''}`) })
  const today = useQuery({ queryKey: ['echo-log', workspace.slug, null], queryFn: () => api<ShiftLog>(`${base}/log`) })
  const l = q.data
  return (
    <Card title="Shift log">
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {!l && !q.error && <Skeleton className="h-32 w-full" />}
      {l && (
        <>
          <Stepper label={dayName(l.date)} onBack={() => setDate(addDays(l.date, -1))} onNext={() => setDate(addDays(l.date, 1))} nextDisabled={!today.data || l.date >= today.data.date} />
          {l.entries.length === 0 ? <p className="text-sm text-muted">Nothing happened on this day.</p> : (
            <ol className="divide-y divide-line text-sm">
              {l.entries.map((x, i) => (
                <li key={`${x.at}-${i}`} className="flex flex-wrap items-baseline gap-x-3 py-1.5">
                  <span className="w-14 shrink-0 text-muted">{when(x.at, workspace.timezone).split(', ')[1]}</span>
                  <Chip tone={x.who === 'Echo' ? 'echo' : 'neutral'}>{x.who}</Chip>
                  <span className={`min-w-0 flex-1 basis-60 ${x.problem ? 'text-bad' : ''}`}>{x.text}{x.packId && <> <Link to={`/studio?pack=${x.packId}`} className="text-brand hover:underline">open</Link></>}</span>
                </li>
              ))}
            </ol>
          )}
        </>
      )}
    </Card>
  )
}

function SettingsForm({ base, echo, settings, onSaved }: { base: string; echo: EchoProfile; settings: EchoSettings; onSaved: (e: EchoProfile) => void }) {
  const { refresh } = useAuth()
  const [form, setForm] = useState(settings)
  const [level, setLevel] = useState(echo.permissionLevel)
  const save = useMutation({
    mutationFn: () => apiPut<EchoMessage>(`${base}/settings`, { ...form, permissionLevel: level }),
    onSuccess: r => { onSaved(r.echo); if (r.echo.permissionLevel !== echo.permissionLevel) void refresh() },
  })
  const send = useMutation({ mutationFn: (path: 'standup/send' | 'topics/test' | 'report/test') => apiPost<{ message: string }>(`${base}/${path}`) })
  const fields = save.error instanceof ApiError ? save.error.fields : {}
  const dirty = level !== echo.permissionLevel || JSON.stringify(form) !== JSON.stringify(settings)
  const set = <K extends keyof EchoSettings>(k: K, v: EchoSettings[K]) => setForm(f => ({ ...f, [k]: v }))
  const canMail = !send.isPending && !dirty && echo.emailReady && settings.reportEmail !== ''
  const problem = (k: string) => fields[k]?.map(m => <p key={m} className="mt-1 text-label text-bad">{m}</p>)

  return (
    <Card title="How Echo works for you">
      <fieldset>
        <legend className="text-sm font-medium">What may Echo publish?</legend>
        <div className="mt-2 space-y-2">
          {levels.map(l => {
            const off = l.id === 'L3' && echo.kind !== 'Real'
            return (
              <label key={l.id} className={`flex gap-3 rounded-lg border p-3 text-sm ${level === l.id ? 'border-brand' : 'border-line'} ${off ? 'opacity-60' : ''}`}>
                <input type="radio" name="level" checked={level === l.id} disabled={off} onChange={() => setLevel(l.id)} className="mt-0.5" />
                <span><span className="font-medium">{l.title}</span><span className="block text-muted">{off ? 'Not available: a fictional workspace never publishes.' : l.text}</span></span>
              </label>
            )
          })}
        </div>
        {problem('permissionLevel')}
      </fieldset>
      {level === 'L3' && (
        <div className="mt-3">
          <ChipInput id="auto-topics" label="Topics Echo may post by itself" hint="A story must mention one of these. Press Enter after each one."
            values={form.autoPostTopics} max={20} placeholder="e.g. n8n" onChange={v => set('autoPostTopics', v)} />
          {problem('autoPostTopics')}
        </div>
      )}

      <div className="mt-5 grid gap-5 md:grid-cols-2">
        <div className="text-sm">
          <label className="flex items-center gap-2 font-medium"><input type="checkbox" checked={form.standupEnabled} onChange={e => set('standupEnabled', e.target.checked)} /> Daily stand-up on Telegram</label>
          <label className="mt-2 flex items-center gap-2">Every day at
            <input type="time" value={form.standupAt} disabled={!form.standupEnabled} onChange={e => set('standupAt', e.target.value)} className="rounded-lg border border-line bg-surface px-2 py-1" /></label>
          {problem('standupAt')}
          {!echo.telegramReady && <p className="mt-1 text-label text-warn">Telegram is not set up on this server.</p>}
          <Button variant="quiet" className="mt-2" onClick={() => send.mutate('standup/send')} disabled={send.isPending || !echo.telegramReady}>Send it now</Button>
        </div>
        <div className="text-sm">
          <label className="block"><span className="font-medium">Your email address</span>
            <input type="email" value={form.reportEmail} placeholder="you@example.com" onChange={e => set('reportEmail', e.target.value)} className="mt-1 block w-full rounded-lg border border-line bg-surface px-3 py-2" /></label>
          {problem('reportEmail')}
          {!echo.emailReady && <p className="mt-1 text-label text-warn">Email is not set up on this server yet, so nothing is sent.</p>}
          <label className="mt-3 flex items-center gap-2"><input type="checkbox" checked={form.topicsEmailEnabled} onChange={e => set('topicsEmailEnabled', e.target.checked)} /> Topics by email, after the morning shift</label>
          <label className="mt-2 flex items-center gap-2"><input type="checkbox" checked={form.reportEnabled} onChange={e => set('reportEnabled', e.target.checked)} /> Weekly report by email, Mondays at 09:00</label>
          <div className="mt-2 flex flex-wrap gap-2">
            <Button variant="quiet" onClick={() => send.mutate('topics/test')} disabled={!canMail}>Send today’s topics now</Button>
            <Button variant="quiet" onClick={() => send.mutate('report/test')} disabled={!canMail}>Send a test report</Button>
          </div>
          {dirty && <p className="mt-1 text-label text-muted">Save your changes first.</p>}
        </div>
      </div>
      {send.data && <p role="status" className="mt-3 text-sm text-ok">{send.data.message}</p>}
      {send.error && <p role="alert" className="mt-3 text-sm text-bad">{(send.error as Error).message}</p>}

      <div className="mt-5 flex flex-wrap items-center gap-3">
        <Button onClick={() => save.mutate()} disabled={!dirty || save.isPending}>{save.isPending ? 'Saving…' : 'Save'}</Button>
        {save.error && Object.keys(fields).length === 0 && <span role="alert" className="text-sm text-bad">{(save.error as Error).message}</span>}
        {!dirty && <span className="text-sm text-muted">All changes saved.</span>}
      </div>
    </Card>
  )
}
