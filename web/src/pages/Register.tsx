import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api, post } from '../api/client'
import type { Compound, Household, ImportReport } from '../api/types'
import { Field, Layout, Notice, useKabilos, useLoad } from '../components'
import { today } from '../format'

export function Register() {
  const [mode, setMode] = useState<'form' | 'import'>('form')
  return (
    <Layout sub="Kabilo › compound › household › tap" title="Register a tap">
      <div className="stack" style={{ maxWidth: 640 }}>
        <div className="chips" role="group" aria-label="Register mode">
          <button className="chip-btn" aria-pressed={mode === 'form'} onClick={() => setMode('form')}>One tap</button>
          <button className="chip-btn" aria-pressed={mode === 'import'} onClick={() => setMode('import')}>Import paper register (CSV)</button>
        </div>
        {mode === 'form' ? <RegisterForm /> : <ImportCsv />}
      </div>
    </Layout>
  )
}

function RegisterForm() {
  const kabilos = useKabilos()
  const [kabiloId, setKabiloId] = useState<number | null>(null)
  const [compoundId, setCompoundId] = useState<string>('new')
  // 'new' = a new household (numbered automatically); otherwise the id of an existing household
  const [householdId, setHouseholdId] = useState<string>('new')
  const [paperNo, setPaperNo] = useState(false)
  const [f, setF] = useState({
    compoundName: '', compoundNo: '', headName: '', phone: '', whatsapp: '', email: '',
    meterSerial: '', startReading: '0', connectionDate: today(), openingBalance: '0', note: ''
  })
  const [error, setError] = useState<string | null>(null)
  const [created, setCreated] = useState<string | null>(null)
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })

  const compounds = useLoad(() => kabiloId ? api<Compound[]>(`/compounds?kabiloId=${kabiloId}`) : Promise.resolve([]), [kabiloId])
  const households = useLoad(
    () => compoundId !== 'new' ? api<Household[]>(`/households?compoundId=${compoundId}`) : Promise.resolve([]), [compoundId])

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(null)
    if (!kabiloId) return setError('Choose the Kabilo.')
    try {
      const r = await post<{ tapId: string }>('/register', {
        kabiloId,
        compoundId: compoundId === 'new' ? null : Number(compoundId),
        compoundName: f.compoundName, compoundNo: compoundId === 'new' && paperNo && f.compoundNo.trim() ? f.compoundNo.trim() : null,
        householdId: householdId === 'new' ? null : Number(householdId),
        headName: f.headName, phone: f.phone, whatsapp: f.whatsapp, email: f.email,
        meterSerial: f.meterSerial, startReading: Number(f.startReading), connectionDate: f.connectionDate,
        openingBalance: Number(f.openingBalance), note: f.note
      })
      setCreated(r.tapId)
      const wasNew = compoundId === 'new'
      const name = f.compoundName.trim().toLowerCase()
      setF({ ...f, compoundNo: '', headName: '', phone: '', whatsapp: '', email: '', meterSerial: '', startReading: '0', openingBalance: '0', note: '' })
      setPaperNo(false)
      setHouseholdId('new')
      // Stay on this compound so the next household can be added straight away
      const list = await api<Compound[]>(`/compounds?kabiloId=${kabiloId}`)
      if (wasNew) {
        const match = list.find((c) => c.compoundName.trim().toLowerCase() === name)
        if (match) setCompoundId(String(match.compoundId)); else setCompoundId('new')
        setF((cur) => ({ ...cur, compoundName: match ? '' : cur.compoundName }))
      }
      compounds.reload()
    } catch (err) { setError((err as Error).message) }
  }

  return (
    <form onSubmit={submit} className="stack">
      {created && <Notice kind="ok">Registered. The new tap ID is <Link to={`/taps/${created}`}><strong>{created}</strong></Link>. It never changes.</Notice>}
      <section className="card stack">
        <h2>Kabilo</h2>
        <div className="chips" role="group" aria-label="Kabilo">
          {kabilos.data?.map((k) => (
            <button key={k.kabiloId} type="button" className="chip-btn" aria-pressed={kabiloId === k.kabiloId}
              onClick={() => { setKabiloId(k.kabiloId); setCompoundId('new'); setHouseholdId('new') }}>{k.name} ({k.code})</button>
          ))}
        </div>
      </section>
      <section className="card stack">
        <h2>Compound</h2>
        <Field label="Compound">
          <select value={compoundId} onChange={(e) => { setCompoundId(e.target.value); setHouseholdId('new') }} disabled={!kabiloId}>
            <option value="new">＋ New compound (numbered automatically)</option>
            {compounds.data?.map((c) => <option key={c.compoundId} value={c.compoundId}>{c.compoundNo} · {c.compoundName}</option>)}
          </select>
        </Field>
        {compoundId === 'new' && (
          <>
            <Field label="Compound name"><input value={f.compoundName} onChange={set('compoundName')} placeholder="e.g. Samateh Kunda" /></Field>
            <p className="muted">The compound gets the next number in this Kabilo by itself (for example BD-001, then BD-002). Its first household becomes -01.</p>
            <label className="check">
              <input type="checkbox" checked={paperNo} onChange={(e) => setPaperNo(e.target.checked)} />
              {' '}This compound already has a number in the paper register
            </label>
            {paperNo && (
              <Field label="Paper-register compound number">
                <input value={f.compoundNo} onChange={set('compoundNo')} placeholder="e.g. 14 or BD-014" />
              </Field>
            )}
          </>
        )}
      </section>
      <section className="card stack">
        <h2>Household</h2>
        {compoundId !== 'new' && (
          <div className="chips" role="group" aria-label="Household choice">
            <button type="button" className="chip-btn" aria-pressed={householdId === 'new'} onClick={() => setHouseholdId('new')}>＋ New household in this compound</button>
            {(households.data?.length ?? 0) > 0 && (
              <button type="button" className="chip-btn" aria-pressed={householdId !== 'new'}
                onClick={() => setHouseholdId(String(households.data![0].householdId))}>Add a tap to an existing household</button>
            )}
          </div>
        )}
        {compoundId !== 'new' && householdId !== 'new' && (
          <Field label="Which household?">
            <select value={householdId} onChange={(e) => setHouseholdId(e.target.value)}>
              {households.data?.map((h) => <option key={h.householdId} value={h.householdId}>{h.householdNo} · {h.headName}</option>)}
            </select>
          </Field>
        )}
        {householdId === 'new' && (
          <>
            {compoundId !== 'new' && (
              <p className="muted">This household will be numbered after the {households.data?.length ?? 0} already in the compound.</p>
            )}
            <Field label="Head of household"><input value={f.headName} onChange={set('headName')} /></Field>
            <div className="grid-2">
              <Field label="Phone"><input inputMode="tel" value={f.phone} onChange={set('phone')} /></Field>
              <Field label="WhatsApp"><input inputMode="tel" value={f.whatsapp} onChange={set('whatsapp')} /></Field>
            </div>
            <Field label="Email (optional, for emailed bills and receipts)"><input type="email" value={f.email} onChange={set('email')} /></Field>
          </>
        )}
      </section>
      <section className="card stack">
        <h2>Tap and meter</h2>
        <div className="grid-2">
          <Field label="Meter serial"><input value={f.meterSerial} onChange={set('meterSerial')} /></Field>
          <Field label="Start reading"><input inputMode="numeric" value={f.startReading} onChange={set('startReading')} /></Field>
          <Field label="Connection date"><input type="date" value={f.connectionDate} max={today()} onChange={set('connectionDate')} /></Field>
          <Field label="Owed from paper book (D)"><input inputMode="decimal" value={f.openingBalance} onChange={set('openingBalance')} /></Field>
        </div>
        <Field label="Note"><textarea value={f.note} onChange={set('note')} /></Field>
      </section>
      <Notice>{error}</Notice>
      <button className="btn full">Register tap</button>
    </form>
  )
}

// ---------- Bulk import ----------

const COLUMNS = ['kabilo', 'compound_no', 'compound_name', 'household_head', 'phone', 'whatsapp', 'email',
  'meter_serial', 'start_reading', 'connection_date', 'opening_balance'] as const

/** Splits CSV text into rows, handling quoted values that contain commas. */
function parseCsv(text: string): string[][] {
  const rows: string[][] = []
  let row: string[] = [], cell = '', quoted = false
  for (let i = 0; i < text.length; i++) {
    const ch = text[i]
    if (quoted) {
      if (ch === '"' && text[i + 1] === '"') { cell += '"'; i++ }
      else if (ch === '"') quoted = false
      else cell += ch
    } else if (ch === '"') quoted = true
    else if (ch === ',') { row.push(cell.trim()); cell = '' }
    else if (ch === '\n' || ch === '\r') {
      if (ch === '\r' && text[i + 1] === '\n') i++
      row.push(cell.trim()); cell = ''
      if (row.some((c) => c)) rows.push(row)
      row = []
    } else cell += ch
  }
  row.push(cell.trim())
  if (row.some((c) => c)) rows.push(row)
  return rows
}

function ImportCsv() {
  const [rows, setRows] = useState<Record<string, string>[]>([])
  const [report, setReport] = useState<ImportReport | null>(null)
  const [error, setError] = useState<string | null>(null)

  async function readFile(file: File) {
    setReport(null); setError(null)
    const table = parseCsv(await file.text())
    const header = table[0]?.map((h) => h.toLowerCase().replace(/\s+/g, '_')) ?? []
    const missing = COLUMNS.filter((c) => !header.includes(c))
    if (missing.length) return setError(`The first row must name these columns: ${missing.join(', ')}.`)
    setRows(table.slice(1).map((r) => Object.fromEntries(header.map((h, i) => [h, r[i] ?? '']))))
  }

  async function send(commit: boolean) {
    setError(null)
    try {
      setReport(await post<ImportReport>('/register/import', {
        commit,
        rows: rows.map((r) => ({
          kabilo: r.kabilo, compoundNo: r.compound_no || null, compoundName: r.compound_name,
          householdHead: r.household_head, phone: r.phone, whatsapp: r.whatsapp, email: r.email,
          meterSerial: r.meter_serial, startReading: Number(r.start_reading || 0),
          connectionDate: r.connection_date || today(), openingBalance: Number(r.opening_balance || 0)
        }))
      }))
    } catch (e) { setError((e as Error).message) }
  }

  return (
    <section className="card stack">
      <p>Type the paper register into a spreadsheet with these columns, save it as CSV, then choose the file:</p>
      <code className="small" style={{ overflowWrap: 'anywhere' }}>{COLUMNS.join(', ')}</code>
      <p className="muted">Kabilo is Baduma, Central or Forest. Dates look like 2026-03-15. Rows with the same compound name share one compound; rows with the same household head share one household.</p>
      <input type="file" accept=".csv,text/csv" onChange={(e) => e.target.files?.[0] && readFile(e.target.files[0])} />
      {rows.length > 0 && <p><strong>{rows.length}</strong> rows read from the file.</p>}
      <Notice>{error}</Notice>
      {report && (
        <Notice kind={report.problems.length ? 'error' : 'ok'}>
          {report.problems.length
            ? <>Fix these rows and choose the file again:<ul>{report.problems.map((p) => <li key={p}>{p}</li>)}</ul></>
            : report.committed
              ? `Imported: ${report.newCompounds} compounds, ${report.newHouseholds} households, ${report.newTaps} taps.`
              : `Check passed: ${report.newCompounds} compounds, ${report.newHouseholds} households and ${report.newTaps} taps will be created. Nothing is saved yet.`}
        </Notice>
      )}
      <div className="grid-2">
        <button className="btn secondary" disabled={!rows.length} onClick={() => send(false)}>Check file</button>
        <button className="btn" disabled={!report || report.committed || report.problems.length > 0} onClick={() => send(true)}>Import now</button>
      </div>
    </section>
  )
}
