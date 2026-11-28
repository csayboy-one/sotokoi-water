import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { post } from '../api/client'
import type { Session } from '../api/types'
import { useAuth } from '../auth'
import { Field, Notice } from '../components'
import { PasswordRules, passwordIsStrong } from '../password'

type Mode = 'login' | 'setup' | 'forgot'

export function Login() {
  const { login, createFirstAdmin } = useAuth()
  const navigate = useNavigate()
  const [mode, setMode] = useState<Mode>('login')
  const [phone, setPhone] = useState('')
  const [memberId, setMemberId] = useState('')
  const [password, setPassword] = useState('')
  const [fullName, setFullName] = useState('')
  const [adminEmail, setAdminEmail] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [sent, setSent] = useState(false)
  const [welcome, setWelcome] = useState<Session | null>(null)

  const go = (m: Mode) => { setMode(m); setError(null); setSent(false) }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(null)
    setBusy(true)
    try {
      if (mode === 'forgot') {
        await post('/auth/forgot-password', { phone })
        setSent(true)
      } else if (mode === 'setup') {
        setWelcome(await createFirstAdmin(fullName, phone, password, adminEmail))
      } else {
        const s = await login(phone, memberId, password)
        navigate(s.mustChangePassword ? '/change-password' : '/', { replace: true })
      }
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  // After first-time setup the Member ID must be seen and written down: it is needed at every login.
  if (welcome) {
    return (
      <div style={{ minHeight: '100vh', display: 'grid', placeItems: 'center', padding: 16 }}>
        <div className="card stack" style={{ width: '100%', maxWidth: 420 }}>
          <h1>Your Member ID</h1>
          <div className="big-number" style={{ fontSize: 40, letterSpacing: 2, color: 'var(--water)' }}>{welcome.memberCode}</div>
          <Notice kind="warn">Write this down and keep it safe. To log in you need your phone number, this Member ID and your password, every time. It never changes and is never given to anyone else.</Notice>
          <button className="btn full" onClick={() => navigate('/', { replace: true })}>I have written it down</button>
        </div>
      </div>
    )
  }

  return (
    <div style={{ minHeight: '100vh', display: 'grid', placeItems: 'center', padding: 16 }}>
      <form onSubmit={submit} className="card stack" style={{ width: '100%', maxWidth: 400 }}>
        <div className="row" style={{ gap: 12 }}>
          <img src="/icon-192.png" alt="" width={48} height={48} style={{ borderRadius: 12 }} />
          <div>
            <h1>Sotokoi Water Collection App</h1>
            <div className="muted">Water Resources &amp; Environment Committee</div>
          </div>
        </div>

        {mode === 'setup' && <Notice kind="warn">First-time setup: this creates the first administrator. It only works once.</Notice>}
        {mode === 'forgot' && !sent && <p className="muted">Enter your phone number. Committee members: the administrator is told and will give you a new temporary password. Administrators: a reset link is sent to your email address.</p>}
        {sent && <Notice kind="ok">Request sent. Committee members: the administrator has been told and will give you a new temporary password. Administrators: check your email for a reset link (valid 30 minutes). If nothing arrives, the number or email may not be on file.</Notice>}

        {mode === 'setup' && (
          <Field label="Full name">
            <input value={fullName} onChange={(e) => setFullName(e.target.value)} required autoComplete="name" />
          </Field>
        )}
        <Field label="Phone number">
          <input value={phone} onChange={(e) => setPhone(e.target.value)} required inputMode="tel" autoComplete="username" />
        </Field>
        {mode === 'login' && (
          <Field label="Member ID (for example M-7K3Q9X)">
            <input value={memberId} onChange={(e) => setMemberId(e.target.value.toUpperCase())} required autoCapitalize="characters"
              autoComplete="off" spellCheck={false} />
          </Field>
        )}
        {mode !== 'forgot' && (
          <Field label="Password">
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} required
              autoComplete={mode === 'setup' ? 'new-password' : 'current-password'} />
          </Field>
        )}
        {mode === 'setup' && (
          <Field label="Your email address (used to reset your password if you forget it)">
            <input type="email" value={adminEmail} onChange={(e) => setAdminEmail(e.target.value)} required autoComplete="email" />
          </Field>
        )}
        {mode === 'setup' && <PasswordRules password={password} phone={phone} />}

        <Notice>{error}</Notice>
        {!sent && (
          <button className="btn full" disabled={busy || (mode === 'setup' && (!passwordIsStrong(password, phone) || !adminEmail.includes('@')))}>
            {mode === 'setup' ? 'Create administrator' : mode === 'forgot' ? 'Send reset request' : 'Log in'}
          </button>
        )}
        {mode === 'login' && <button type="button" className="btn secondary full" onClick={() => go('forgot')}>Forgot password?</button>}
        {mode === 'login' && <button type="button" className="btn secondary full" onClick={() => go('setup')}>First-time setup</button>}
        {mode !== 'login' && <button type="button" className="btn secondary full" onClick={() => go('login')}>Back to log in</button>}
      </form>
    </div>
  )
}
