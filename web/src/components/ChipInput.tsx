import { useState, type KeyboardEvent } from 'react'

type Props = {
  id: string
  label: string
  hint?: string
  values: string[]
  onChange: (values: string[]) => void
  max: number
  disabled?: boolean
  placeholder?: string
  /** Changes what was typed before it is added, e.g. adds a # to a hashtag. */
  prepare?: (raw: string) => string
}

/** A list of short words: type and press Enter or comma to add, × to remove. */
export default function ChipInput({ id, label, hint, values, onChange, max, disabled, placeholder, prepare }: Props) {
  const [draft, setDraft] = useState('')

  function add() {
    const raw = draft.trim().replace(/,$/, '').trim()
    if (!raw) return
    const value = prepare ? prepare(raw) : raw
    if (!values.some(v => v.toLowerCase() === value.toLowerCase()) && values.length < max) onChange([...values, value])
    setDraft('')
  }

  function onKey(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); add() }
    else if (e.key === 'Backspace' && !draft && values.length > 0) onChange(values.slice(0, -1))
  }

  return (
    <div>
      <label htmlFor={id} className="block text-sm font-medium">{label} <span className="font-normal text-muted">({values.length}/{max})</span></label>
      {hint && <p className="text-label text-muted">{hint}</p>}
      <div className={`mt-1 flex flex-wrap items-center gap-1.5 rounded-lg border border-line bg-surface px-2 py-1.5 ${disabled ? 'opacity-70' : ''}`}>
        {values.map(v => (
          <span key={v} className="inline-flex items-center gap-1 rounded-full bg-brand-soft px-2.5 py-0.5 text-sm">
            {v}
            {!disabled && (
              <button type="button" aria-label={`Remove ${v}`} onClick={() => onChange(values.filter(x => x !== v))}
                className="rounded-full px-1 text-muted hover:text-bad">×</button>
            )}
          </span>
        ))}
        {!disabled && values.length < max && (
          <input id={id} value={draft} onChange={e => setDraft(e.target.value)} onKeyDown={onKey} onBlur={add}
            placeholder={placeholder} className="min-w-32 flex-1 bg-transparent px-1 py-1 text-sm outline-none" />
        )}
      </div>
    </div>
  )
}
