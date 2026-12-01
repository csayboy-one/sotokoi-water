import { useState } from 'react'
import { api, download, post, put } from '../api/client'
import { useAuth } from '../auth'
import { DeleteSheet } from '../delete'
import type { PeriodRow, ResetRequest, Role, User } from '../api/types'
import { Field, Layout, Notice, Sheet, useKabilos, useLoad } from '../components'
import { date, monthName } from '../format'

const SETTINGS: { key: string; label: string; help: string }[] = [
  { key: 'water_rate_per_unit', label: 'Price per unit (D)', help: 'Used for months opened from now on.' },
  { key: 'reconnection_fee', label: 'Reconnection fee (D)', help: 'Paid before a disconnected tap is reconnected.' },
  { key: 'unpaid_months_to_disconnect', label: 'Unpaid months before disconnection', help: 'Consecutive overdue months.' },
  { key: 'days_until_overdue', label: 'Days to pay after the month ends', help: 'Bills become overdue after this.' },
  { key: 'next_receipt_no', label: 'Next receipt number', help: 'Continues the paper receipt book.' }
]

function nextPeriod(p?: string) {
  if (!p) return new Date().toISOString().slice(0, 7)
  const [y, m] = p.split('-').map(Number)
  return m === 12 ? `${y + 1}-01` : `${y}-${String(m + 1).padStart(2, '0')}`
}

export function Admin() {
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null)
  const ok = (text: string) => setMessage({ kind: 'ok', text })
  const fail = (e: unknown) => setMessage({ kind: 'error', text: (e as Error).message })
  return (
    <Layout sub="Administrator" title="Administration">
      <div className="stack" style={{ maxWidth: 760 }}>
        {message && <Notice kind={message.kind}>{message.text}</Notice>}
        <ResetRequests fail={fail} />
        <Months ok={ok} fail={fail} />
        <Settings ok={ok} fail={fail} />
        <Letterhead ok={ok} fail={fail} />
        <EmailSetup ok={ok} />
        <Users ok={ok} fail={fail} />
        <Backup fail={fail} />
      </div>
    </Layout>
  )
}

type Feedback = { ok: (t: string) => void; fail: (e: unknown) => void }

function Months({ ok, fail }: Feedback) {
  const periods = useLoad(() => api<PeriodRow[]>('/periods'), [])
  const open = periods.data?.find((p) => !p.closedAt)
  const next = nextPeriod(periods.data?.[0]?.period)

  async function close(force: boolean) {
    if (!open) return
    try {
      await post(`/periods/${open.period}/close${force ? '?force=true' : ''}`)
      ok(`${monthName(open.period)} closed.`)
      periods.reload()
    } catch (e) {
      if (!force && confirm(`${(e as Error).message}\n\nClose the month anyway?`)) return close(true)
      fail(e)
    }
  }
  async function reopen(period: string) {
    try { await post(`/periods/${period}/reopen`); ok(`${monthName(period)} is open again. You can now enter its readings and payments.`); periods.reload() }
    catch (e) { fail(e) }
  }
  const closedMonths = (periods.data ?? []).filter((p) => p.closedAt)
  async function openNext() {
    try { await post('/periods', { period: next }); ok(`${monthName(next)} opened for readings.`); periods.reload() }
    catch (e) { fail(e) }
  }

  return (
    <section className="card stack">
      <h2>Billing months</h2>
      {open
        ? <div className="row between wrap"><span><strong>{monthName(open.period)}</strong> is open · {open.tapsRead} of {open.tapsTotal} taps done · D{open.ratePerUnit}/unit · due {date(open.billDueDate)}</span>
            <button className="btn secondary" onClick={() => close(false)}>Close {monthName(open.period)}</button></div>
        : <div className="row between wrap"><span>No month is open.</span><button className="btn" onClick={openNext}>Open {monthName(next)}</button></div>}
      <p className="muted small">Opening a month fixes its price per unit, so later rate changes never alter its bills.</p>
      {closedMonths.length > 0 && (
        <div className="stack">
          <strong>Closed months</strong>
          <p className="muted small">Closed a month by mistake, or need to enter late readings? Reopen it. Only one month can be open at a time, so close the open month first. A month cannot be reopened once a later month has readings.</p>
          {closedMonths.map((p) => (
            <div key={p.period} className="row between" style={{ borderTop: '1px solid #EFEBE2', paddingTop: 8 }}>
              <span>{monthName(p.period)} · {p.tapsRead} of {p.tapsTotal} taps done</span>
              <button className="chip-btn" onClick={() => reopen(p.period)}>Reopen</button>
            </div>
          ))}
        </div>
      )}
    </section>
  )
}

function Settings({ ok, fail }: Feedback) {
  const settings = useLoad(() => api<Record<string, string>>('/settings'), [])
  const [edits, setEdits] = useState<Record<string, string>>({})
  async function save(key: string) {
    try { await put('/settings', { key, value: edits[key] }); ok('Setting saved.'); settings.reload(); setEdits({ ...edits, [key]: '' }) }
    catch (e) { fail(e) }
  }
  return (
    <section className="card stack">
      <h2>Rules and prices</h2>
      {SETTINGS.map((s) => (
        <div key={s.key} className="row wrap" style={{ alignItems: 'flex-end' }}>
          <div style={{ flex: 1, minWidth: 220 }}>
            <Field label={s.label}>
              <input inputMode="numeric" placeholder={settings.data?.[s.key] ?? ''} value={edits[s.key] ?? ''}
                onChange={(e) => setEdits({ ...edits, [s.key]: e.target.value.replace(/\D/g, '') })} />
            </Field>
            <span className="muted small">Now {settings.data?.[s.key] ?? '…'}. {s.help}</span>
          </div>
          <button className="btn secondary" disabled={!edits[s.key]} onClick={() => save(s.key)}>Save</button>
        </div>
      ))}
    </section>
  )
}

interface LetterheadData { name: string; village: string; region: string; phones: string; email: string }

/** The lines printed at the top of every bill, receipt and report. */
function Letterhead({ ok, fail }: Feedback) {
  const current = useLoad(() => api<LetterheadData>('/settings/letterhead'), [])
  const [edits, setEdits] = useState<Partial<LetterheadData>>({})
  const value = (k: keyof LetterheadData) => edits[k] ?? current.data?.[k] ?? ''
  const set = (k: keyof LetterheadData) => (e: { target: { value: string } }) => setEdits({ ...edits, [k]: e.target.value })
  const changed = Object.keys(edits).length > 0

  async function save() {
    try {
      await put('/settings/letterhead', {
        name: value('name'), village: value('village'), region: value('region'),
        phones: value('phones'), email: value('email')
      })
      ok('Letterhead saved. New bills, receipts and reports use it straight away.')
      setEdits({})
      current.reload()
    } catch (e) { fail(e) }
  }

  return (
    <section className="card stack">
      <h2>Receipt letterhead</h2>
      <p className="muted">These lines print at the top of every bill, receipt and monthly report.</p>
      <Field label="Committee name"><input value={value('name')} onChange={set('name')} maxLength={120} /></Field>
      <Field label="Village and district"><input value={value('village')} onChange={set('village')} maxLength={120} /></Field>
      <Field label="Region and country"><input value={value('region')} onChange={set('region')} maxLength={120} /></Field>
      <Field label="Phone numbers"><input value={value('phones')} onChange={set('phones')} maxLength={120} placeholder="e.g. (+220) 7840096 / 2428059" /></Field>
      <Field label="Email"><input type="email" value={value('email')} onChange={set('email')} maxLength={120} /></Field>
      <div className="card" style={{ background: 'var(--sand)', textAlign: 'center' }} aria-label="Preview">
        <strong style={{ color: 'var(--water)', textTransform: 'uppercase' }}>{value('name')}</strong>
        <div className="small">{value('village')}</div>
        <div className="small">{value('region')}</div>
        <div className="small muted">Tel: {value('phones')}{value('email') ? ` · ${value('email')}` : ''}</div>
      </div>
      <button className="btn" disabled={!changed || !value('name').trim()} onClick={save}>Save letterhead</button>
    </section>
  )
}

/** Connects the committee Gmail so password reset links and emailed receipts work. */
function EmailSetup({ ok }: { ok: (t: string) => void }) {
  const status = useLoad(() => api<{ configured: boolean; fromAddress: string | null }>('/settings/email'), [])
  const [from, setFrom] = useState('')
  const [pass, setPass] = useState('')
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState<string | null>(null)

  async function save() {
    setBusy(true); setErr(null)
    try {
      await put('/settings/email', { fromAddress: from, appPassword: pass, appUrl: window.location.origin })
      ok('Email is working. A test message was sent to ' + from + '. Password reset links will now be emailed.')
      setPass(''); status.reload()
    } catch (e) { setErr((e as Error).message) } finally { setBusy(false) }
  }

  return (
    <section className="card stack">
      <h2>Email (password reset links)</h2>
      {status.data?.configured
        ? <Notice kind="ok">Email is connected: {status.data.fromAddress}. You can change it below.</Notice>
        : <Notice kind="warn">Email is not set up. Until it is, nobody can get a password reset link by email.</Notice>}
      <ol className="muted small" style={{ paddingLeft: 18, margin: 0 }}>
        <li>Sign in to the committee's Gmail. Open Google Account → Security and turn on 2-Step Verification.</li>
        <li>In Security, open <strong>App passwords</strong>, create one called "Water app", and copy the 16 letters.</li>
        <li>Type the Gmail address and the 16 letters below and press the button. A test email is sent.</li>
      </ol>
      <Field label="Gmail address"><input type="email" value={from} onChange={(e) => setFrom(e.target.value)} autoComplete="off" /></Field>
      <Field label="Gmail app password (16 letters)"><input type="password" value={pass} onChange={(e) => setPass(e.target.value)} autoComplete="new-password" /></Field>
      <Notice>{err}</Notice>
      <button className="btn" disabled={busy || !from.includes('@') || pass.replace(/\s/g, '').length < 8} onClick={save}>
        {busy ? 'Sending test…' : 'Save and send a test email'}
      </button>
    </section>
  )
}

function Users({ ok, fail }: Feedback) {
  const users = useLoad(() => api<User[]>('/users'), [])
  const kabilos = useKabilos()
  const [editing, setEditing] = useState<User | 'new' | null>(null)
  const name = (ids: number[]) => ids.length === 0 ? '— none —'
    : ids.map((id) => kabilos.data?.find((k) => k.kabiloId === id)?.name).join(', ')
  return (
    <section className="card stack">
      <div className="row between"><h2>Committee members</h2><button className="btn" onClick={() => setEditing('new')}>Add member</button></div>
      <div className="table-scroll">
        <table className="data">
          <thead><tr><th>Name</th><th>Member ID</th><th>Phone</th><th>Role</th><th>Kabilos</th><th>Disconnect</th><th>Reports</th><th>Download</th><th>Status</th><th></th></tr></thead>
          <tbody>{users.data?.map((u) => (
            <tr key={u.userId} style={u.active ? undefined : { opacity: 0.5 }}>
              <td><strong>{u.fullName}</strong></td><td className="member-id">{u.memberCode}</td><td>{u.phone}</td><td>{u.role}</td>
              <td>{name(u.kabiloIds)}</td><td>{u.canDisconnect || u.role === 'admin' ? 'Yes' : 'No'}</td>
              <td>{u.canViewReports || u.role === 'admin' ? 'Yes' : 'No'}</td><td>{u.canDownloadCollections || u.role === 'admin' ? 'Yes' : 'No'}</td>
              <td>{u.suspendedAt ? <span title={u.suspendedReason ?? ''} style={{ color: 'var(--bad)', fontWeight: 700 }}>Suspended</span>
                : u.active ? 'Active' : 'Removed'}</td>
              <td><button className="chip-btn" onClick={() => setEditing(u)}>Edit</button></td>
            </tr>))}
          </tbody>
        </table>
      </div>
      {editing && <UserSheet user={editing === 'new' ? null : editing} onClose={() => setEditing(null)}
        onSaved={(t) => { ok(t); setEditing(null); users.reload() }} onError={fail} />}
    </section>
  )
}

function UserSheet({ user, onClose, onSaved }: {
  user: User | null; onClose: () => void; onSaved: (t: string) => void; onError: (e: unknown) => void
}) {
  const kabilos = useKabilos()
  const { session } = useAuth()
  const [removing, setRemoving] = useState(false)
  const [suspending, setSuspending] = useState(false)
  const [reason, setReason] = useState('')
  const [fullName, setFullName] = useState(user?.fullName ?? '')
  const [phone, setPhone] = useState(user?.phone ?? '')
  const [role, setRole] = useState<Role>(user?.role ?? 'member')
  const [canDisconnect, setCanDisconnect] = useState(user?.canDisconnect ?? false)
  const [canViewReports, setCanViewReports] = useState(user?.canViewReports ?? false)
  const [canDownload, setCanDownload] = useState(user?.canDownloadCollections ?? false)
  const [kabiloIds, setKabiloIds] = useState<number[]>(user?.kabiloIds ?? [])
  const [password, setPassword] = useState('')
  const [email, setEmail] = useState(user?.email ?? '')
  const [phoneReason, setPhoneReason] = useState('')
  const phoneChanged = !!user && phone.trim() !== user.phone
  const history = useLoad(() => user ? api<{ oldPhone: string; newPhone: string; reason: string; changedBy: string; changedAt: string }[]>(`/users/${user.userId}/phone-history`) : Promise.resolve([]), [user?.userId])
  const [temp, setTemp] = useState<string | null>(null)
  // Errors are shown inside the pop-up, where they can be seen (the page banner is hidden behind it)
  const [err, setErr] = useState<string | null>(null)
  const showErr = (e: unknown) => setErr((e as Error).message)

  async function save() {
    setErr(null)
    const body = { fullName, phone, role, active: true, canDisconnect, kabiloIds, newPassword: password || null, email, canViewReports, canDownloadCollections: canDownload, phoneChangeReason: phoneChanged ? phoneReason : null }
    try {
      const r = user
        ? await put<{ memberCode: string }>(`/users/${user.userId}`, body)
        : await post<{ memberCode: string }>('/users', body)
      onSaved(!user
        ? `Member added. Member ID: ${r.memberCode}. Give ${fullName} this Member ID and the temporary password. They need both, and their phone number, to log in.`
        : password ? `Saved. ${fullName} must use the new temporary password and change it at the next login.` : 'Saved.')
    } catch (e) { showErr(e) }
  }

  async function resetPassword() {
    if (!user) return
    setErr(null)
    try { setTemp((await post<{ temporaryPassword: string }>(`/users/${user.userId}/reset-password`)).temporaryPassword) }
    catch (e) { showErr(e) }
  }
  async function suspend() {
    if (!user) return
    try { await post(`/users/${user.userId}/suspend`, { reason }); onSaved(`${user.fullName} is suspended. They are logged out and can't log in until you reactivate them.`) }
    catch (e) { showErr(e) }
  }
  async function reactivate() {
    if (!user) return
    try { await post(`/users/${user.userId}/reactivate`); onSaved(`${user.fullName} can log in again.`) }
    catch (e) { showErr(e) }
  }
  const toggle = (id: number) => setKabiloIds(kabiloIds.includes(id) ? kabiloIds.filter((k) => k !== id) : [...kabiloIds, id])

  return (
    <>
    <Sheet title={user ? `Edit ${user.fullName}` : 'Add committee member'} onClose={onClose}>
      <Field label="Full name"><input value={fullName} onChange={(e) => setFullName(e.target.value)} /></Field>
      <Field label="Phone (used to log in)"><input inputMode="tel" value={phone} onChange={(e) => setPhone(e.target.value)} /></Field>
      {phoneChanged && (
        <>
          <Field label="Reason for changing the phone number (required)">
            <input value={phoneReason} onChange={(e) => setPhoneReason(e.target.value)} placeholder="e.g. lost phone, new SIM card" />
          </Field>
          <p className="muted small">The member will log in with the new number from now on. The change is recorded with your name and this reason.</p>
        </>
      )}
      <Field label="Role">
        <select value={role} onChange={(e) => setRole(e.target.value as Role)}>
          <option value="member">Committee member</option><option value="admin">Administrator</option><option value="viewer">Viewer (read only)</option>
        </select>
      </Field>
      {role === 'admin'
        ? <p className="muted small">Administrators see every Kabilo, all reports and the backup options.</p>
        : <>
      <div className="stack">
        <div className="row between">
          <strong className="small">Kabilos this person may see</strong>
          <button type="button" className="chip-btn" onClick={() => setKabiloIds(kabilos.data?.map((k) => k.kabiloId) ?? [])}>Tick all</button>
        </div>
        <div className="chips">{kabilos.data?.map((k) => (
          <button key={k.kabiloId} type="button" className="chip-btn" aria-pressed={kabiloIds.includes(k.kabiloId)} onClick={() => toggle(k.kabiloId)}>{k.name}</button>))}
        </div>
        {kabiloIds.length === 0 && <Notice kind="warn">No Kabilo ticked: this person will see nothing (no households, no taps) until you tick at least one.</Notice>}
      </div>
      <label className="row"><input type="checkbox" style={{ width: 22, minHeight: 22 }} checked={canDisconnect} onChange={(e) => setCanDisconnect(e.target.checked)} /> May record disconnections and reconnections</label>
      <label className="row"><input type="checkbox" style={{ width: 22, minHeight: 22 }} checked={canViewReports} onChange={(e) => setCanViewReports(e.target.checked)} /> May view community reports (view only, only for the Kabilos ticked above)</label>
      <label className="row"><input type="checkbox" style={{ width: 22, minHeight: 22 }} checked={canDownload} onChange={(e) => setCanDownload(e.target.checked)} /> May download a read-only copy of their own collections</label>
      <p className="muted small">Backups and the Excel export are never available to committee members.</p>
        </>}
      <Field label={role === 'admin' ? 'Email (required for administrators: password resets are sent here)' : 'Email (optional, lets the member reset their own password)'}><input type="email" value={email} onChange={(e) => setEmail(e.target.value)} /></Field>
      {user && <div className="muted small">Member ID: <span className="member-id">{user.memberCode}</span> (never changes)</div>}
      <Field label={user ? 'New temporary password (leave empty to keep)' : 'Temporary password (8+ characters)'}>
        <input value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" />
      </Field>
      <p className="muted small">The member must choose their own strong password (letters and numbers) at the first login.</p>
      <Notice>{err}</Notice>
      <div className="grid-2"><button className="btn secondary" onClick={onClose}>Cancel</button>
        <button className="btn" disabled={!fullName || !phone || (phoneChanged && phoneReason.trim().length < 3) || (!user && password.length < 8) || (role === 'admin' && !email.includes('@'))} onClick={save}>Save</button></div>
      {user && user.active && user.userId !== session?.userId && user.role !== 'admin' && (
        <button className="btn secondary" onClick={resetPassword}>Make a new temporary password…</button>
      )}
      {history.data && history.data.length > 0 && (
        <div className="stack">
          <strong className="small">Phone number history</strong>
          {history.data.map((h, i) => (
            <div key={i} className="muted small">{new Date(h.changedAt).toLocaleDateString()}: {h.oldPhone} → {h.newPhone}. {h.reason} (by {h.changedBy})</div>))}
        </div>
      )}
      {user && user.role === 'admin' && (
        <p className="muted small">An administrator resets their own password by email: Forgot password on the login page sends a link to their email address.</p>
      )}
      {user && user.suspendedAt && (
        <>
          <Notice kind="warn">Suspended: {user.suspendedReason}</Notice>
          <button className="btn" onClick={reactivate}>Let {user.fullName} log in again</button>
        </>
      )}
      {user && user.active && user.userId !== session?.userId && (
        <button className="btn secondary" onClick={() => setSuspending(true)}>Suspend this member…</button>
      )}
      {user && user.active && user.userId !== session?.userId && (
        <button className="btn secondary" style={{ color: 'var(--bad)' }} onClick={() => setRemoving(true)}>Remove this user…</button>
      )}
    </Sheet>
    {temp && user && (
      <TempPasswordSheet name={user.fullName} memberCode={user.memberCode} password={temp}
        onClose={() => { setTemp(null); onSaved(`New temporary password made for ${user.fullName}.`) }} />
    )}
    {suspending && user && (
      <Sheet title={`Suspend ${user.fullName}`} onClose={() => setSuspending(false)}>
        <Notice kind="warn">{user.fullName} will be logged out straight away and can't log in until you reactivate them. Nothing they recorded is changed.</Notice>
        <Field label="Reason for the suspension (required, kept in the audit log)">
          <textarea value={reason} onChange={(e) => setReason(e.target.value)} placeholder="e.g. Phone lost, account must be blocked until a new one is set up" />
        </Field>
        <div className="grid-2">
          <button className="btn secondary" onClick={() => setSuspending(false)}>Cancel</button>
          <button className="btn" disabled={reason.trim().length < 10} onClick={suspend}>Suspend</button>
        </div>
      </Sheet>
    )}
    {removing && user && (
      <DeleteSheet type="user" reference={String(user.userId)} onClose={() => setRemoving(false)}
        onDeleted={() => onSaved(`${user.fullName} removed. They can't log in. Restore them from Deleted records if needed.`)} />
    )}
    </>
  )
}

/** Shows a new temporary password once, for the administrator to pass on in person. */
function TempPasswordSheet({ name, memberCode, password, onClose }: {
  name: string; memberCode: string; password: string; onClose: () => void
}) {
  return (
    <Sheet title={`Temporary password for ${name}`} onClose={onClose}>
      <div className="card stack" style={{ background: 'var(--water-soft)', borderColor: 'transparent' }}>
        <div className="row between"><span className="muted">Member ID</span><span className="big-number member-id">{memberCode}</span></div>
        <div className="row between"><span className="muted">Temporary password</span><span className="big-number member-id">{password}</span></div>
      </div>
      <Notice kind="warn">This password is shown only now. Give it to {name} in person or by a phone call, not in a group chat. They must choose their own password the first time they log in.</Notice>
      <div className="grid-2">
        <button className="btn secondary" onClick={() => void navigator.clipboard?.writeText(password)}>Copy password</button>
        <button className="btn" onClick={onClose}>Done</button>
      </div>
    </Sheet>
  )
}

/** Members who pressed "Forgot password?" and are waiting for the administrator. */
function ResetRequests({ fail }: { fail: (e: unknown) => void }) {
  const requests = useLoad(() => api<ResetRequest[]>('/users/reset-requests'), [])
  const [shown, setShown] = useState<{ request: ResetRequest; password: string } | null>(null)
  async function reset(r: ResetRequest) {
    try {
      const res = await post<{ temporaryPassword: string }>(`/users/${r.userId}/reset-password`)
      setShown({ request: r, password: res.temporaryPassword })
    } catch (e) { fail(e) }
  }
  if (!requests.data || requests.data.length === 0) return null
  return (
    <section className="card stack" style={{ borderColor: 'var(--bad)' }}>
      <h2>Password reset requests</h2>
      <p className="muted small">Check it is really the member (ask them in person or call them), then make a new temporary password.</p>
      {requests.data.map((r) => (
        <div key={r.resetId} className="row between wrap" style={{ borderTop: '1px solid #EFEBE2', paddingTop: 8 }}>
          <div>
            <strong>{r.fullName}</strong> <span className="muted">{r.phone} · {r.memberCode}</span>
            <div className="muted small">Asked {date(r.requestedAt)}{r.emailed ? ' · reset link also emailed' : ''}</div>
          </div>
          <button className="btn" onClick={() => reset(r)}>Reset password</button>
        </div>
      ))}
      {shown && (
        <TempPasswordSheet name={shown.request.fullName} memberCode={shown.request.memberCode} password={shown.password}
          onClose={() => { setShown(null); requests.reload() }} />
      )}
    </section>
  )
}

function Backup({ fail }: { fail: (e: unknown) => void }) {
  const [busy, setBusy] = useState<string | null>(null)
  async function get(path: string, name: string) {
    setBusy(name)
    try { await download(path, name) } catch (e) { fail(e) } finally { setBusy(null) }
  }
  const stamp = new Date().toISOString().slice(0, 10)
  return (
    <section className="card stack">
      <h2>Backups on this computer</h2>
      <p className="muted">The system makes a full backup automatically every night. Download copies here and keep them on this computer and a USB stick.</p>
      <div className="grid-2">
        <button className="btn secondary" disabled={!!busy} onClick={() => get('/backup/export.xlsx', `Sotokoi-data-${stamp}.xlsx`)}>
          {busy?.endsWith('.xlsx') ? 'Preparing…' : 'Download data (Excel)'}</button>
        <button className="btn secondary" disabled={!!busy} onClick={() => get('/backup/latest', `sotokoi-backup-${stamp}.dump`)}>
          {busy?.endsWith('.dump') ? 'Preparing…' : 'Download full backup'}</button>
      </div>
      <p className="muted small">Excel opens in any spreadsheet program. The full backup file can rebuild the whole database (see the Deployment &amp; Operations guide).</p>
    </section>
  )
}
