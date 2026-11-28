import { Link, useNavigate } from 'react-router-dom'
import { useAuth } from '../auth'
import { api } from '../api/client'
import { Layout, useLoad } from '../components'

export function More() {
  const { session, logout } = useAuth()
  const navigate = useNavigate()
  const mine = useLoad(() => api<{ memberCode: string }>('/auth/me'), [])
  const isAdmin = session?.role === 'admin'
  const roleName = { admin: 'Administrator', member: 'Committee member', viewer: 'Viewer' }[session?.role ?? 'viewer']
  return (
    <Layout sub={roleName} title={session?.fullName ?? 'More'}>
      <div className="stack" style={{ maxWidth: 520 }}>
        {mine.data && (
          <div className="card stack">
            <span className="muted small">Your Member ID. You need it, with your phone number and password, every time you log in.</span>
            <span className="big-number member-id">{mine.data.memberCode}</span>
          </div>
        )}
        {isAdmin && <Link to="/register" className="list-item"><strong>Register a tap</strong><span className="muted">One tap, or import the paper register</span></Link>}
        <Link to="/reports" className="list-item">{isAdmin
          ? <><strong>Reports</strong><span className="muted">Monthly figures, payments PDF, outstanding balances</span></>
          : <><strong>My collections</strong><span className="muted">What you collected this month, with your receipts</span></>}</Link>
        {isAdmin && <Link to="/deleted" className="list-item"><strong>Deleted records</strong><span className="muted">Everything deleted, with who, when and why. Restore mistakes</span></Link>}
        {isAdmin && <Link to="/admin" className="list-item"><strong>Administration</strong><span className="muted">Months, water rate, users, backups</span></Link>}
        <Link to="/change-password" className="list-item"><strong>Change my password</strong></Link>
        <button className="btn secondary full" onClick={() => { logout(); navigate('/login') }}>Log out</button>
      </div>
    </Layout>
  )
}
