import type { ScheduleChannel } from './types'

export const scheduleChannelLabel: Record<ScheduleChannel, string> = { linkedin: 'LinkedIn', youtube: 'YouTube', instagram: 'Instagram' }

/** The value a datetime-local input wants, in this browser's time: the next quarter hour, at least an hour from now. */
export function nextSlot(now = new Date()): string {
  const d = new Date(now.getTime() + 60 * 60_000)
  d.setMinutes(Math.ceil(d.getMinutes() / 15) * 15, 0, 0)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
}
