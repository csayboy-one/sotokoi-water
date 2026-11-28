import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { api, post, put } from '../api/client'
import type { Bill, DeleteType, Payment, TapProfile } from '../api/types'
import { useAuth } from '../auth'
import { DeleteSheet } from '../delete'
import { Field, Layout, Loading, Notice, Sheet, StatusChip, useLoad } from '../components'
import { date, methodName, money, monthName, today } from '../format'
import { emailBill, emailReceipt, shareBillOnWhatsApp, shareReceiptOnWhatsApp } from '../share'

type Action =
  | { kind: 'reverse'; payment: Payment }
  | { kind: 'correct'; bill: Bill }
  | { kind: 'transfer' }
  | { kind: 'meter' }
  | { kind: 'edit' }
  | { kind: 'delete'; type: DeleteType; reference: string; after: 'leave' | 'reload' }

export function TapProfilePage() {
  const { tapId = '' } = useParams()
  const navigate = useNavigate()
  const { session } = useAuth()
  const isAdmin = session?.role === 'admin'
  const canWrite = session?.role !== 'viewer'
  const profile = useLoad(() => api<TapProfile>(`/taps/${tapId}`), [tapId])
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null)
  const [action, setAction] = useState<Action | null>(null)

  async function run(work: () => Promise<unknown>, done: string) {
    setMessage(null)
    try {
      await work()
      setMessage({ kind: 'ok', text: done })
      setAction(null)
      profile.reload()
    } catch (e) {
      setMessage({ kind: 'error', text: (e as Error).message })
    }
  }

  const p = profile.data
  const s = p?.summary
  const hasEmail = !!p?.email

  return (
    <Layout sub={`Tap ${tapId}`} title={s?.householdName ?? 'Tap'} back="/taps">
      <Notice>{profile.error}</Notice>
      {!p && !profile.error && <Loading />}
      {p && s && (
        <div className="stack">
          {message && <Notice kind={message.kind}>{message.text}</Notice>}

          <section className="card stack" aria-label="Tap details">
            <span className="muted">Sotokoi › {s.kabilo} › {s.compoundNo} {s.compoundName} › Household {s.householdNo.slice(-2)}</span>
            <div className="row between wrap"><StatusChip status={s.connectionStatus} />
              <span className="muted">Connected since {date(s.connectionDate)}</span></div>
            <div className="grid-2 small">
              <div><div className="muted">Phone</div><strong>{s.phone ?? '—'}</strong></div>
              <div><div className="muted">WhatsApp</div><strong>{s.whatsapp ?? '—'}</strong></div>
              <div><div className="muted">Email</div><strong>{p.email ?? '—'}</strong></div>
              <div><div className="muted">Meter serial</div><strong>{p.meterSerial ?? '—'}</strong></div>
            </div>
          </section>

          <section className="card row between wrap" aria-label="Balance"
            style={{ background: s.totalBalance > 0 ? 'var(--bad-bg)' : 'var(--ok-bg)', borderColor: 'transparent' }}>
            <div>
              <div className="small">{s.totalBalance > 0
                ? `Owed${s.consecutiveUnpaidMonths ? ` · ${s.consecutiveUnpaidMonths} unpaid month${s.consecutiveUnpaidMonths > 1 ? 's' : ''}` : ''}`
                : 'Nothing owed'}</div>
              <div className="big-number" style={{ fontSize: 30 }}>{money(s.totalBalance)}</div>
              {p.openingBalance > p.openingBalancePaid &&
                <div className="small">Includes {money(p.openingBalance - p.openingBalancePaid)} from the paper book</div>}
            </div>
            {canWrite && s.totalBalance > 0 && <Link to={`/taps/${tapId}/pay`} className="btn">Record payment</Link>}
          </section>

          {canWrite && (
            <div className="grid-2">
              <Link to={`/read/${tapId}`} className="btn secondary">Enter reading</Link>
              <Link to="/disconnections" className="btn secondary">Disconnection…</Link>
            </div>
          )}

          <section className="card stack" aria-label="Monthly bills">
            <h2>Monthly bills</h2>
            {p.bills.length === 0 && <p className="muted">No bills yet.</p>}
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th>Month</th><th>Prev.</th><th>Current</th><th>Units</th><th>Bill</th><th>Balance</th><th>Send</th></tr></thead>
                <tbody>
                  {p.bills.map((b, i) => (
                    <tr key={b.billId}>
                      <td><strong>{monthName(b.period)}</strong></td>
                      <td>{b.previousReading}</td><td>{b.currentReading}</td><td>{b.units}</td>
                      <td>{money(b.amount)}</td>
                      <td style={{ color: b.balance > 0 ? 'var(--bad)' : 'var(--ok)', fontWeight: 700 }}>
                        {b.balance > 0 ? money(b.balance) : 'Paid'}</td>
                      <td>
                        <div className="row">
                          <button className="chip-btn" onClick={() => shareBillOnWhatsApp(b.billId, tapId, b.period)}>WhatsApp</button>
                          {hasEmail && canWrite && <button className="chip-btn"
                            onClick={() => run(() => emailBill(b.billId), `Bill emailed to ${p.email}.`)}>Email</button>}
                          {isAdmin && i === 0 && <button className="chip-btn" onClick={() => setAction({ kind: 'correct', bill: b })}>Correct</button>}
                          {isAdmin && i === 0 && <button className="chip-btn" onClick={() => setAction({ kind: 'delete', type: 'reading', reference: String(b.readingId), after: 'reload' })}>Delete</button>}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          <section className="card stack" aria-label="Payments">
            <h2>Payments</h2>
            {p.payments.length === 0 && <p className="muted">No payments yet.</p>}
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th>Receipt</th><th>Date</th><th>Type</th><th>Amount</th><th>By</th><th>Send</th></tr></thead>
                <tbody>
                  {p.payments.map((pm) => (
                    <tr key={pm.paymentId} style={pm.reversed || pm.reversesPaymentId ? { opacity: 0.6 } : undefined}>
                      <td>{String(pm.receiptNo).padStart(5, '0')}</td>
                      <td>{date(pm.paidOn)}</td>
                      <td>{pm.reversesPaymentId ? 'Reversal' : pm.paymentType === 'reconnection_fee' ? 'Reconnection fee' : 'Water bill'}
                        {pm.reversed && ' (reversed)'} · {methodName[pm.method] ?? pm.method}</td>
                      <td><strong>{pm.reversesPaymentId ? '−' : ''}{money(pm.amount)}</strong></td>
                      <td>{pm.receivedBy}</td>
                      <td>
                        {!pm.reversesPaymentId && (
                          <div className="row">
                            <button className="chip-btn" onClick={() => shareReceiptOnWhatsApp(pm.paymentId, pm.receiptNo, tapId)}>WhatsApp</button>
                            {hasEmail && canWrite && <button className="chip-btn"
                              onClick={() => run(() => emailReceipt(pm.paymentId), `Receipt emailed to ${p.email}.`)}>Email</button>}
                            {isAdmin && !pm.reversed && <button className="chip-btn"
                              onClick={() => setAction({ kind: 'reverse', payment: pm })}>Reverse</button>}
                          </div>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          {p.events.length > 0 && (
            <section className="card stack" aria-label="History">
              <h2>Disconnections, reconnections and changes</h2>
              {p.events.map((e, i) => (
                <div key={i} className="row between wrap small" style={{ borderTop: i ? '1px solid #EFEBE2' : undefined, paddingTop: i ? 8 : 0 }}>
                  <strong style={{ textTransform: 'capitalize' }}>{e.kind.replace('_', ' ')}</strong>
                  <span>{date(e.onDate)}</span>
                  <span className="muted" style={{ flexBasis: '100%' }}>{e.detail}{e.recordedBy ? ` · ${e.recordedBy}` : ''}</span>
                </div>
              ))}
            </section>
          )}

          {isAdmin && (
            <section className="card stack" aria-label="Administrator tools">
              <h2>Administrator</h2>
              <div className="grid-2">
                <button className="btn secondary" onClick={() => setAction({ kind: 'edit' })}>Edit details</button>
                <button className="btn secondary" onClick={() => setAction({ kind: 'transfer' })}>Transfer tap</button>
                <button className="btn secondary" onClick={() => setAction({ kind: 'meter' })}>Replace meter</button>
              </div>
              <div className="grid-3">
                <button className="btn secondary" style={{ color: 'var(--bad)' }}
                  onClick={() => setAction({ kind: 'delete', type: 'tap', reference: tapId, after: 'leave' })}>Delete tap</button>
                <button className="btn secondary" style={{ color: 'var(--bad)' }}
                  onClick={() => setAction({ kind: 'delete', type: 'household', reference: s.householdNo, after: 'leave' })}>Delete household</button>
                <button className="btn secondary" style={{ color: 'var(--bad)' }}
                  onClick={() => setAction({ kind: 'delete', type: 'compound', reference: s.compoundNo, after: 'leave' })}>Delete compound</button>
              </div>
              <span className="muted small">Deleting asks for a written reason and is listed under Deleted records, where it can be restored.</span>
            </section>
          )}
        </div>
      )}

      {action?.kind === 'reverse' && (
        <ReverseSheet payment={action.payment} onClose={() => setAction(null)}
          onConfirm={(reason) => run(() => post(`/payments/${action.payment.paymentId}/reverse`, { reason }), 'Payment reversed.')} />
      )}
      {action?.kind === 'correct' && (
        <CorrectSheet bill={action.bill} tapId={tapId} onClose={() => setAction(null)} onDone={(text) => { setMessage({ kind: 'ok', text }); setAction(null); profile.reload() }} />
      )}
      {action?.kind === 'transfer' && (
        <TransferSheet tapId={tapId} onClose={() => setAction(null)}
          onConfirm={(body) => run(() => post(`/taps/${tapId}/transfer`, body), 'Tap transferred. Its ID and history are unchanged.')} />
      )}
      {action?.kind === 'edit' && p && (
        <EditSheet profile={p} tapId={tapId} onClose={() => setAction(null)}
          onDone={(text) => { setMessage({ kind: 'ok', text }); setAction(null); profile.reload() }} />
      )}
      {action?.kind === 'delete' && (
        <DeleteSheet type={action.type} reference={action.reference} onClose={() => setAction(null)}
          onDeleted={() => {
            if (action.after === 'leave') navigate('/taps', { replace: true })
            else { setMessage({ kind: 'ok', text: 'Deleted. It is listed under Deleted records.' }); setAction(null); profile.reload() }
          }} />
      )}
      {action?.kind === 'meter' && (
        <MeterSheet onClose={() => setAction(null)}
          onConfirm={(body) => run(() => post(`/taps/${tapId}/replace-meter`, body), 'Meter replaced.')} />
      )}
      {message?.kind === 'error' && (
        // shown above any open pop-up so a failed action is never silent
        <div role="alert" onClick={() => setMessage(null)}
          style={{ position: 'fixed', top: 16, left: 16, right: 16, zIndex: 40, maxWidth: 560, margin: '0 auto', cursor: 'pointer' }}>
          <Notice kind="error">{message.text} <span className="small">(tap to close)</span></Notice>
        </div>
      )}
    </Layout>
  )
}

function ReverseSheet({ payment, onClose, onConfirm }: { payment: Payment; onClose: () => void; onConfirm: (reason: string) => void }) {
  const [reason, setReason] = useState('')
  return (
    <Sheet title="Reverse this payment?" onClose={onClose}>
      <p>Receipt {String(payment.receiptNo).padStart(5, '0')} for {money(payment.amount)} will be cancelled by an opposite entry. Nothing is deleted.</p>
      <Field label="Reason"><input value={reason} onChange={(e) => setReason(e.target.value)} placeholder="e.g. entered on the wrong tap" /></Field>
      <div className="grid-2">
        <button className="btn secondary" onClick={onClose}>Keep payment</button>
        <button className="btn danger" disabled={!reason.trim()} onClick={() => onConfirm(reason)}>Reverse payment</button>
      </div>
    </Sheet>
  )
}

function CorrectSheet({ bill, onClose, onDone }: { bill: Bill; tapId: string; onClose: () => void; onDone: (t: string) => void }) {
  const [reading, setReading] = useState(String(bill.currentReading))
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string | null>(null)
  async function save() {
    try {
      const fixed = await put<Bill>(`/readings/by-bill/${bill.billId}`, { currentReading: Number(reading), reason })
      onDone(`Reading corrected. New bill ${money(fixed.amount)}.`)
    } catch (e) { setError((e as Error).message) }
  }
  return (
    <Sheet title={`Correct ${monthName(bill.period)} reading`} onClose={onClose}>
      <p className="muted">Previous reading {bill.previousReading}. Only the most recent reading can be corrected.</p>
      <Field label="Correct current reading"><input className="reading" inputMode="numeric" value={reading} onChange={(e) => setReading(e.target.value.replace(/\D/g, ''))} /></Field>
      <Field label="Reason"><input value={reason} onChange={(e) => setReason(e.target.value)} placeholder="e.g. digits misread" /></Field>
      <Notice>{error}</Notice>
      <div className="grid-2">
        <button className="btn secondary" onClick={onClose}>Cancel</button>
        <button className="btn" disabled={!reason.trim() || reading === ''} onClick={save}>Save correction</button>
      </div>
    </Sheet>
  )
}

function TransferSheet({ tapId, onClose, onConfirm }: { tapId: string; onClose: () => void; onConfirm: (b: object) => void }) {
  const [householdNo, setHouseholdNo] = useState('')
  const [reason, setReason] = useState('')
  return (
    <Sheet title={`Transfer ${tapId}`} onClose={onClose}>
      <p className="muted">The tap keeps its ID and full history; only the household changes.</p>
      <Field label="Receiving household number"><input value={householdNo} placeholder="e.g. BD-014-03" onChange={(e) => setHouseholdNo(e.target.value.toUpperCase())} /></Field>
      <Field label="Reason"><input value={reason} onChange={(e) => setReason(e.target.value)} /></Field>
      <div className="grid-2">
        <button className="btn secondary" onClick={onClose}>Cancel</button>
        <button className="btn" disabled={!householdNo} onClick={() => onConfirm({ toHouseholdNo: householdNo, transferDate: today(), reason })}>Transfer</button>
      </div>
    </Sheet>
  )
}

function MeterSheet({ onClose, onConfirm }: { onClose: () => void; onConfirm: (b: object) => void }) {
  const [finalReading, setFinal] = useState('')
  const [serial, setSerial] = useState('')
  const [start, setStart] = useState('0')
  const [reason, setReason] = useState('')
  return (
    <Sheet title="Replace meter" onClose={onClose}>
      <Field label="Old meter's final reading"><input inputMode="numeric" value={finalReading} onChange={(e) => setFinal(e.target.value.replace(/\D/g, ''))} /></Field>
      <Field label="New meter serial"><input value={serial} onChange={(e) => setSerial(e.target.value)} /></Field>
      <Field label="New meter start reading"><input inputMode="numeric" value={start} onChange={(e) => setStart(e.target.value.replace(/\D/g, ''))} /></Field>
      <Field label="Reason"><input value={reason} onChange={(e) => setReason(e.target.value)} placeholder="e.g. old meter broken" /></Field>
      <div className="grid-2">
        <button className="btn secondary" onClick={onClose}>Cancel</button>
        <button className="btn" disabled={!finalReading} onClick={() => onConfirm({
          finalReading: Number(finalReading), newSerial: serial, startReading: Number(start), changedOn: today(), reason })}>Save</button>
      </div>
    </Sheet>
  )
}

/** Edits household contact details, the compound name and the tap note. IDs never change. */
function EditSheet({ profile, tapId, onClose, onDone }: {
  profile: TapProfile; tapId: string; onClose: () => void; onDone: (text: string) => void
}) {
  const s = profile.summary
  const [f, setF] = useState({
    headName: s.householdName, phone: s.phone ?? '', whatsapp: s.whatsapp ?? '', email: profile.email ?? '',
    compoundName: s.compoundName, note: s.note ?? ''
  })
  const [error, setError] = useState<string | null>(null)
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })

  async function save() {
    setError(null)
    try {
      await put(`/households/${profile.householdId}`, {
        headName: f.headName, phone: f.phone, whatsapp: f.whatsapp, email: f.email, active: true })
      if (f.compoundName !== s.compoundName) await put(`/compounds/${profile.compoundId}`, { compoundName: f.compoundName })
      if (f.note !== (s.note ?? '')) await put(`/taps/${tapId}`, { note: f.note })
      onDone('Details saved.')
    } catch (e) { setError((e as Error).message) }
  }

  return (
    <Sheet title="Edit details" onClose={onClose}>
      <p className="muted small">Tap, household and compound numbers never change.</p>
      <Field label="Head of household"><input value={f.headName} onChange={set('headName')} /></Field>
      <div className="grid-2">
        <Field label="Phone"><input inputMode="tel" value={f.phone} onChange={set('phone')} /></Field>
        <Field label="WhatsApp"><input inputMode="tel" value={f.whatsapp} onChange={set('whatsapp')} /></Field>
      </div>
      <Field label="Email"><input type="email" value={f.email} onChange={set('email')} /></Field>
      <Field label="Compound name"><input value={f.compoundName} onChange={set('compoundName')} /></Field>
      <Field label="Note on this tap"><textarea value={f.note} onChange={set('note')} /></Field>
      <Notice>{error}</Notice>
      <div className="grid-2">
        <button className="btn secondary" onClick={onClose}>Cancel</button>
        <button className="btn" disabled={!f.headName.trim() || !f.compoundName.trim()} onClick={save}>Save</button>
      </div>
    </Sheet>
  )
}
