import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { post } from '../api/client'
import { useAuth } from '../auth'
import { Field, Notice } from '../components'
import { PasswordRules, passwordIsStrong } from '../password'

export function ChangePassword() {
  const { session, passwordChanged } = useAuth()
  const navigate = useNavigate()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [repeat, setRepeat] = useState('')
  const [error, setError] = useState<string | null>(null)

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (next !== repeat) return setError('The two new passwords are different.')
    try {
      await post('/auth/change-password', { currentPassword: current, newPassword: next })
      passwordChanged()
      navigate('/', { replace: true })
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <div style={{ minHeight: '100vh', display: 'grid', placeItems: 'center', padding: 16 }}>
      <form onSubmit={submit} className="card stack" style={{ width: '100%', maxWidth: 400 }}>
        <h1>Choose your password</h1>
        {session?.mustChangePassword && <p className="muted">You logged in with a temporary password. Choose your own to continue.</p>}
        <Field label="Current password"><input type="password" value={current} onChange={(e) => setCurrent(e.target.value)} required autoComplete="current-password" /></Field>
        <Field label="New password (8 characters or more)"><input type="password" value={next} onChange={(e) => setNext(e.target.value)} required minLength={8} autoComplete="new-password" /></Field>
        <Field label="New password again"><input type="password" value={repeat} onChange={(e) => setRepeat(e.target.value)} required minLength={8} autoComplete="new-password" /></Field>
        <PasswordRules password={next} />
        <Notice>{error}</Notice>
        <button className="btn full" disabled={!passwordIsStrong(next) || next !== repeat || !current}>Save password</button>
      </form>
    </div>
  )
}
