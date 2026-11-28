import type { ReactNode } from 'react'
import { Navigate, Route, Routes } from 'react-router-dom'
import { useAuth } from './auth'
import { Admin } from './pages/Admin'
import { ChangePassword } from './pages/ChangePassword'
import { Dashboard } from './pages/Dashboard'
import { DeletedRecords } from './pages/DeletedRecords'
import { Disconnections } from './pages/Disconnections'
import { Login } from './pages/Login'
import { ResetPassword } from './pages/ResetPassword'
import { More } from './pages/More'
import { Payment } from './pages/Payment'
import { ReadMeter } from './pages/ReadMeter'
import { ReadRound } from './pages/ReadRound'
import { Register } from './pages/Register'
import { Reports, SharedReports } from './pages/Reports'
import { TapProfilePage } from './pages/TapProfile'
import { Taps } from './pages/Taps'

/** Sends anyone not logged in to /login, and anyone with a temporary password to change it. */
function Private({ children, admin = false }: { children: ReactNode; admin?: boolean }) {
  const { session } = useAuth()
  if (!session) return <Navigate to="/login" replace />
  if (session.mustChangePassword) return <Navigate to="/change-password" replace />
  if (admin && session.role !== 'admin') return <Navigate to="/" replace />
  return <>{children}</>
}

export function App() {
  const { session } = useAuth()
  const practice = Boolean(import.meta.env.VITE_TRAINING)
  if (practice) document.title = 'PRACTICE - ' + document.title.replace(/^PRACTICE - /, '')
  return (
    <>
    {practice && <div className="training-banner">PRACTICE VERSION: nothing here is real. Practise freely.</div>}
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route path="/reset-password" element={<ResetPassword />} />
      <Route path="/change-password" element={session ? <ChangePassword /> : <Navigate to="/login" replace />} />
      <Route path="/" element={<Private><Dashboard /></Private>} />
      <Route path="/taps" element={<Private><Taps /></Private>} />
      <Route path="/taps/:tapId" element={<Private><TapProfilePage /></Private>} />
      <Route path="/taps/:tapId/pay" element={<Private><Payment /></Private>} />
      <Route path="/read" element={<Private><ReadRound /></Private>} />
      <Route path="/read/:tapId" element={<Private><ReadMeter /></Private>} />
      <Route path="/disconnections" element={<Private><Disconnections /></Private>} />
      <Route path="/reports" element={<Private><Reports /></Private>} />
      <Route path="/reports/all" element={<Private><SharedReports /></Private>} />
      <Route path="/more" element={<Private><More /></Private>} />
      <Route path="/register" element={<Private admin><Register /></Private>} />
      <Route path="/deleted" element={<Private admin><DeletedRecords /></Private>} />
      <Route path="/admin" element={<Private admin><Admin /></Private>} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
    </>
  )
}
