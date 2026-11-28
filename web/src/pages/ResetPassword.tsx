import { useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { post } from '../api/client'
import { Field, Notice } from '../components'
import { PasswordRules, passwordIsStrong } from '../password'

/** Opened from the link in the reset email: /reset-password?token=... */
export function ResetPassword() {
  const [params] = useSearchParams()
  const token = params.get('token') ?? ''
  const [next, setNext] = useState('')
  const [repeat, setRepeat] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState(false)

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (next !== repeat) return setError('The two passwords are different.')
    try {
      await post('/auth/reset-password', { token, newPassword: next })
      setDone(true)
    } catch (err) { setError((err as Error).message) }
  }

  return (
    <div style={{ minHeight: '100vh', display: 'grid', placeItems: 'center', padding: 16 }}>
      <form onSubmit={submit} className="card stack" style={{ width: '100%', maxWidth: 400 }}>
        <h1>Choose a new password</h1>
        {!token && <Notice>This link is missing its code. Open the link from the email again, or ask the administrator.</Notice>}
        {done ? (
          <>
            <Notice kind="ok">Your password has been changed. Log in with your phone number, Member ID and the new password.</Notice>
            <Link to="/login" className="btn full">Go to log in</Link>
          </>
        ) : (
          <>
            <Field label="New password"><input type="password" value={next} onChange={(e) => setNext(e.target.value)} required autoComplete="new-password" /></Field>
            <Field label="New password again"><input type="password" value={repeat} onChange={(e) => setRepeat(e.target.value)} required autoComplete="new-password" /></Field>
            <PasswordRules password={next} />
            <Notice>{error}</Notice>
            <button className="btn full" disabled={!token || !passwordIsStrong(next) || next !== repeat}>Save password</button>
          </>
        )}
      </form>
    </div>
  )
}
