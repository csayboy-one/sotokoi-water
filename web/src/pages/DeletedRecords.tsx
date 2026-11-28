import { useState } from 'react'
import { api, post } from '../api/client'
import type { DeletedRecord, DeleteType } from '../api/types'
import { Layout, Loading, Notice, Sheet, useLoad } from '../components'
import { date } from '../format'

const typeName: Record<DeleteType, string> = {
  tap: 'Tap', household: 'Household', compound: 'Compound',
  reading: 'Meter reading', payment: 'Payment', user: 'User'
}
const filters: { value: DeleteType | null; label: string }[] = [
  { value: null, label: 'All' }, { value: 'tap', label: 'Taps' }, { value: 'household', label: 'Households' },
  { value: 'compound', label: 'Compounds' }, { value: 'reading', label: 'Readings' },
  { value: 'payment', label: 'Payments' }, { value: 'user', label: 'Users' }
]

/** Every deleted or cancelled record: what, who, when and why. Restore mistakes from here. */
export function DeletedRecords() {
  const [type, setType] = useState<DeleteType | null>(null)
  const [showRestored, setShowRestored] = useState(false)
  const list = useLoad(
    () => api<DeletedRecord[]>(`/deletions?includeRestored=${showRestored}${type ? `&type=${type}` : ''}`),
    [type, showRestored])
  const [restoring, setRestoring] = useState<DeletedRecord | null>(null)
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null)

  async function restore(r: DeletedRecord) {
    try {
      await post(`/deletions/${r.deletedId}/restore`)
      setMessage({ kind: 'ok', text: `Restored: ${r.label}` })
      list.reload()
    } catch (e) { setMessage({ kind: 'error', text: (e as Error).message }) }
    setRestoring(null)
  }

  const status = (r: DeletedRecord) =>
    r.restoredAt ? `Restored ${date(r.restoredAt)} by ${r.restoredBy}`
      : r.recordType === 'payment' ? 'Cancelled by reversal' : 'Deleted'

  return (
    <Layout sub="Administrator" title="Deleted records">
      <div className="stack">
        <p className="muted">Nothing is lost: every deletion is listed here with the reason, the person and the time. Deleted records are hidden from normal lists and reports.</p>
        <div className="chips" role="group" aria-label="Type">
          {filters.map((f) => (
            <button key={f.label} className="chip-btn" aria-pressed={type === f.value} onClick={() => setType(f.value)}>{f.label}</button>
          ))}
        </div>
        <label className="row small">
          <input type="checkbox" style={{ width: 22, minHeight: 22 }} checked={showRestored} onChange={(e) => setShowRestored(e.target.checked)} />
          Also show records that were restored
        </label>
        {message && <Notice kind={message.kind}>{message.text}</Notice>}
        <Notice>{list.error}</Notice>
        {list.loading && !list.data && <Loading />}
        {list.data?.length === 0 && <p className="muted">Nothing has been deleted.</p>}
        {list.data && list.data.length > 0 && (
          <section className="card">
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th>When</th><th>Type</th><th>Record</th><th>Reason</th><th>By</th><th>Status</th><th></th></tr></thead>
                <tbody>
                  {list.data.map((r) => (
                    <tr key={r.deletedId} style={r.restoredAt ? { opacity: 0.6 } : undefined}>
                      <td>{date(r.deletedAt)}</td>
                      <td>{typeName[r.recordType]}</td>
                      <td><strong>{r.label}</strong></td>
                      <td style={{ minWidth: 200 }}>{r.reason}</td>
                      <td>{r.deletedBy}</td>
                      <td className="small">{status(r)}</td>
                      <td>{r.restorable && !r.restoredAt &&
                        <button className="chip-btn" onClick={() => setRestoring(r)}>Restore</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        )}
      </div>
      {restoring && (
        <Sheet title="Restore this record?" onClose={() => setRestoring(null)}>
          <p><strong>{restoring.label}</strong></p>
          <p className="muted">It returns to the normal lists. Anything deleted separately earlier stays deleted.</p>
          <div className="grid-2">
            <button className="btn secondary" onClick={() => setRestoring(null)}>Cancel</button>
            <button className="btn" onClick={() => restore(restoring)}>Restore</button>
          </div>
        </Sheet>
      )}
    </Layout>
  )
}
