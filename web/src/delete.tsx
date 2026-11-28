import { useState } from 'react'
import { api, post } from './api/client'
import type { DeletePreview, DeleteType } from './api/types'
import { Field, Loading, Notice, Sheet, useLoad } from './components'
import { money } from './format'

const MIN_REASON = 10

const effect: Record<DeleteType, string> = {
  tap: 'The tap is hidden from every list and report. Its payment history is kept.',
  household: 'The household and all its taps are hidden from every list and report. Payment history is kept.',
  compound: 'The compound, its households and all their taps are hidden from every list and report. Payment history is kept.',
  reading: 'The reading and its bill are removed. They are saved in Deleted records so they can be put back.',
  payment: '',
  user: 'This person can no longer log in. Everything they recorded in the past stays.'
}

/**
 * The deletion pop-up. Nothing is deleted until the administrator writes a reason
 * (at least 10 characters) and ticks the box. The reason is saved with who and when.
 */
export function DeleteSheet({ type, reference, onClose, onDeleted }: {
  type: DeleteType; reference: string; onClose: () => void; onDeleted: () => void
}) {
  const preview = useLoad(
    () => api<DeletePreview>(`/deletions/preview?type=${type}&reference=${encodeURIComponent(reference)}`),
    [type, reference])
  const [reason, setReason] = useState('')
  const [sure, setSure] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const p = preview.data
  const enough = reason.trim().length >= MIN_REASON
  const canDelete = !!p && !p.blocked && enough && sure && !busy

  async function confirm() {
    setBusy(true)
    setError(null)
    try {
      await post('/deletions', { type, reference, reason: reason.trim() })
      onDeleted()
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  return (
    <Sheet title="Delete this record?" onClose={onClose}>
      <Notice>{preview.error}</Notice>
      {preview.loading && !p && <Loading />}
      {p && (
        <>
          <div className="card stack" style={{ background: 'var(--bad-bg)', borderColor: 'transparent' }}>
            <strong>{p.label}</strong>
            <span className="small">{effect[type]}</span>
            {(type === 'compound') && <span className="small">{p.households} household(s) and {p.taps} tap(s) will be hidden.</span>}
            {(type === 'household') && <span className="small">{p.taps} tap(s) will be hidden.</span>}
            {p.owed > 0 && <span className="small"><strong>{money(p.owed)} is still owed</strong> and will no longer appear in Outstanding balances or alerts.</span>}
          </div>
          {p.blocked && <Notice kind="warn">{p.blocked}</Notice>}
          {!p.blocked && (
            <>
              <Field label="Reason for deleting (required)">
                <textarea value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500}
                  placeholder="e.g. Registered twice by mistake; household moved out and tap removed" />
              </Field>
              <span className="muted small">{reason.trim().length} characters · at least {MIN_REASON} needed. Saved with your name and the time.</span>
              <label className="row small">
                <input type="checkbox" style={{ width: 22, minHeight: 22 }} checked={sure} onChange={(e) => setSure(e.target.checked)} />
                I understand this record disappears from normal lists. It stays in Deleted records.
              </label>
            </>
          )}
          <Notice>{error}</Notice>
          <div className="grid-2">
            <button className="btn secondary" onClick={onClose}>Keep it</button>
            <button className="btn danger" disabled={!canDelete} onClick={confirm}>Delete</button>
          </div>
        </>
      )}
    </Sheet>
  )
}
