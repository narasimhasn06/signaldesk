import { useState, type FormEvent } from 'react'
import { Link, Navigate, useLocation, useNavigate } from 'react-router'
import { useAuth } from '../lib/session'

const demoEmail = import.meta.env.VITE_DEMO_EMAIL as string | undefined
const demoPassword = import.meta.env.VITE_DEMO_PASSWORD as string | undefined
const input = 'mt-1 w-full rounded-lg border border-line bg-surface px-3 py-2'

export default function LoginPage() {
  const { me, login } = useAuth()
  const navigate = useNavigate()
  // Back to the page that asked for the sign-in, such as the Topics link in an email.
  const from = (useLocation().state as { from?: string } | null)?.from ?? '/'
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  if (me) return <Navigate to={from} replace />

  async function run(e: string, p: string) {
    setBusy(true)
    setError('')
    try {
      await login(e, p)
      navigate(from, { replace: true })
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const submit = (e: FormEvent) => { e.preventDefault(); void run(email, password) }

  return (
    <main className="grid min-h-dvh place-items-center p-4">
      <div className="w-full max-w-sm space-y-4 rounded-card border border-line bg-surface p-6 shadow-sm">
        <div>
          <h1 className="text-xl font-semibold">Signal<span className="text-brand">Desk</span></h1>
          <p className="text-sm text-muted">Echo, your AI content employee — daily AI news to posts and Shorts, with your approval.</p>
        </div>
        <form onSubmit={submit} className="space-y-4">
          <label className="block text-sm">Email
            <input type="email" required autoComplete="username" value={email} onChange={e => setEmail(e.target.value)} className={input} />
          </label>
          <label className="block text-sm">Password
            <input type="password" required autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} className={input} />
          </label>
          {error && <p role="alert" className="text-sm text-bad">{error}</p>}
          <button disabled={busy} className="w-full rounded-lg bg-brand px-3 py-2 font-medium text-on-brand hover:bg-brand-hover disabled:opacity-60">
            {busy ? 'Signing in…' : 'Sign in'}
          </button>
        </form>
        {demoEmail && demoPassword && (
          <div className="border-t border-line pt-4">
            <button type="button" disabled={busy} onClick={() => void run(demoEmail, demoPassword)}
              className="w-full rounded-lg border border-line px-3 py-2 text-sm font-medium hover:bg-sunken disabled:opacity-60">
              Try the demo (read-only)
            </button>
            <p className="mt-2 text-center text-label text-muted">Fictional workspaces only: Dhruvika AI Advisory and Kodu Labs.</p>
          </div>
        )}
        <p className="text-center text-label text-muted">
          <Link to="/privacy" className="underline">Privacy</Link> · <Link to="/terms" className="underline">Terms</Link>
        </p>
        <p className="text-center text-label text-muted">
          SignalDesk uses YouTube API Services. <a href="https://www.youtube.com/t/terms" target="_blank" rel="noreferrer" className="underline">YouTube Terms</a> · <a href="https://policies.google.com/privacy" target="_blank" rel="noreferrer" className="underline">Google Privacy Policy</a>
        </p>
      </div>
    </main>
  )
}
