import type { Tone } from '../components/ui'

export const roleTone = (role: string): Tone => (role === 'Owner' ? 'ok' : role === 'Editor' ? 'info' : 'neutral')
