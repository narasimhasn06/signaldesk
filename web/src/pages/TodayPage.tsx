import { Card, Chip, PageHeader } from '../components/ui'
import { useAuth } from '../lib/session'
import { useWorkspace } from '../lib/workspaceContext'

const levels = {
  L1: 'Echo drafts only and never publishes.',
  L2: 'Echo publishes only after you approve.',
  L3: 'Echo may auto-post low-risk LinkedIn posts; everything else waits for approval.',
} as const

const plan = [
  { day: 'Day 3', text: 'Morning news radar collects the last 48 hours of AI news at 06:30 IST.' },
  { day: 'Day 4', text: '5–6 ranked topic cards on Telegram and the Topics page by 07:30 IST.' },
  { day: 'Day 5', text: 'Pick a topic → LinkedIn post, Short script, YouTube and Instagram text, fact-checked.' },
  { day: 'Days 6–8', text: 'Avatar video, split-screen Short with captions, review in the Studio.' },
]

export default function TodayPage() {
  const { me } = useAuth()
  const { current } = useWorkspace()
  if (!current) return <p className="text-muted">You are not a member of any workspace yet.</p>
  const firstName = me?.name.split(' ')[0] ?? ''

  return (
    <>
      <PageHeader title="Today" subtitle={`${current.name} · ${current.timezone}`} />
      <div className="grid gap-4 lg:grid-cols-2">
        <Card title="Echo's shift">
          <p className="text-lg">Hi {firstName}. Echo hasn't started work yet.</p>
          <p className="mt-1 text-sm text-muted">The morning shift (06:30–07:30 IST) arrives on Day 3. Until then, set up how this workspace sounds in Settings.</p>
          <div className="mt-3 flex flex-wrap gap-2">
            <Chip tone="echo">Permission {current.permissionLevel}</Chip>
            <Chip>{current.kind === 'Real' ? 'Real workspace' : 'Fictional workspace'}</Chip>
          </div>
          <p className="mt-2 text-sm text-muted">{levels[current.permissionLevel]}</p>
        </Card>
        <Card title="Coming next">
          <ol className="space-y-2 text-sm">
            {plan.map(p => (
              <li key={p.day} className="flex gap-3"><span className="w-20 shrink-0 font-medium text-brand">{p.day}</span><span>{p.text}</span></li>
            ))}
          </ol>
        </Card>
      </div>
    </>
  )
}
