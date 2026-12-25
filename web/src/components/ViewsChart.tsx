import { useState, type KeyboardEvent, type PointerEvent } from 'react'
import { dayName } from '../lib/format'
import type { DayViews } from '../lib/types'

const W = 320, H = 120, L = 8, R = 8, T = 22, B = 20

/** Total views of a channel's posts, day by day: one line, so one color and no legend. Hover, tap or arrow keys show a day. */
export function ViewsChart({ trend, label }: { trend: DayViews[]; label: string }) {
  const [at, setAt] = useState<number | null>(null)
  const time = (d: string) => new Date(`${d}T00:00:00Z`).getTime()
  const [first, last] = [trend[0], trend[trend.length - 1]]
  const top = Math.max(1, ...trend.map(d => d.views))
  const x = (d: DayViews) => L + (time(d.day) - time(first.day)) / Math.max(1, time(last.day) - time(first.day)) * (W - L - R)
  const y = (n: number) => T + (1 - n / top) * (H - T - B)
  const shown = at === null ? last : trend[at]

  const move = (e: PointerEvent<SVGSVGElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    const px = (e.clientX - box.left) / box.width * W
    setAt(trend.reduce((best, d, i) => (Math.abs(x(d) - px) < Math.abs(x(trend[best]) - px) ? i : best), 0))
  }
  const keys = (e: KeyboardEvent) => {
    const step = e.key === 'ArrowLeft' ? -1 : e.key === 'ArrowRight' ? 1 : 0
    if (step) { e.preventDefault(); setAt(i => Math.min(trend.length - 1, Math.max(0, (i ?? trend.length - 1) + step))) }
  }
  const labelX = Math.min(W - 60, Math.max(60, x(shown)))

  return (
    <svg viewBox={`0 0 ${W} ${H}`} className="block w-full touch-pan-y select-none" role="img" tabIndex={0} onPointerMove={move} onPointerDown={move} onPointerLeave={() => setAt(null)} onKeyDown={keys} onBlur={() => setAt(null)}
      aria-label={`${label}: total views from ${first.views.toLocaleString()} on ${dayName(first.day, false)} to ${last.views.toLocaleString()} on ${dayName(last.day, false)}`}>
      <line x1={L} x2={W - R} y1={H - B} y2={H - B} stroke="var(--line)" />
      {at !== null && <line x1={x(shown)} x2={x(shown)} y1={T} y2={H - B} stroke="var(--muted)" strokeWidth={1} />}
      <polyline points={trend.map(d => `${x(d)},${y(d.views)}`).join(' ')} fill="none" stroke="var(--brand)" strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
      <circle cx={x(shown)} cy={y(shown.views)} r={4} fill="var(--brand)" stroke="var(--surface)" strokeWidth={2} />
      <text x={labelX} y={12} textAnchor="middle" fontSize={11} fill="var(--ink)">{dayName(shown.day, false)}: {shown.views.toLocaleString()}</text>
      <text x={L} y={H - 6} fontSize={11} fill="var(--muted)">{dayName(first.day, false)}</text>
      <text x={W - R} y={H - 6} fontSize={11} textAnchor="end" fill="var(--muted)">{dayName(last.day, false)}</text>
    </svg>
  )
}
