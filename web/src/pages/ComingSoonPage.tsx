import { PageHeader } from '../components/ui'

const text: Record<string, string> = {
  Topics: 'Ranked topic cards with sources and score reasons. Pick, skip or combine.',
  Studio: 'Review the content pack: LinkedIn post, script, YouTube and Instagram text, the avatar Short, claims and cost.',
  Calendar: 'Week view of scheduled and published posts per channel.',
  Echo: "Echo's profile, shift log, daily stand-up, timesheet and KPIs.",
  Metrics: 'Views, engagement and cost per channel, fed back into topic scoring.',
}

export default function ComingSoonPage({ title, day }: { title: string; day: number }) {
  return (
    <>
      <PageHeader title={title} />
      <div className="rounded-card border border-dashed border-line px-6 py-12 text-center">
        <p className="font-medium">Coming on Day {day}</p>
        <p className="mx-auto mt-1 max-w-md text-sm text-muted">{text[title]}</p>
      </div>
    </>
  )
}
