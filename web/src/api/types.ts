// Shapes of the data the API sends back (they match api/Models/Models.cs).

export type Role = 'admin' | 'member' | 'viewer'
export type Status =
  | 'connected' | 'payment_due' | 'overdue' | 'due_for_disconnection'
  | 'disconnected' | 'reconnection_fee_paid'

export interface Session {
  token: string
  userId: number
  fullName: string
  role: Role
  canDisconnect: boolean
  canViewReports?: boolean
  canDownloadCollections?: boolean
  mustChangePassword: boolean
  memberCode?: string
}

export interface MyCollections {
  period: string; total: number; count: number
  byMethod: { method: string; amount: number; count: number }[]
  lines: { receiptNo: number; paidOn: string; tapId: string; householdName: string; compoundName: string
    method: string; amount: number; isReversal: boolean; reversed: boolean }[]
}

export interface Kabilo { kabiloId: number; code: string; name: string }
export interface Compound { compoundId: number; compoundNo: string; compoundName: string; kabiloId: number; kabilo: string }
export interface Household {
  householdId: number; householdNo: string; compoundId: number; headName: string
  phone?: string; whatsapp?: string; email?: string; active: boolean
}

export interface TapRow {
  compoundName: string; compoundNo: string; householdName: string; householdNo: string
  kabilo: string; phone?: string; whatsapp?: string; tapNumber: string
  connectionStatus: Status; connectionDate: string
  previousUnit?: number; currentUnit?: number; unitConsumed?: number
  amountPayable?: number; amountPaid?: number; totalBalance: number
  paymentStatus?: string; lastPaymentDate?: string; lastPaymentMethod?: string
  consecutiveUnpaidMonths: number; lastDisconnectionDate?: string; lastReconnectionDate?: string
  note?: string
}

export interface Bill {
  billId: number; readingId: number; tapId: string; period: string; previousReading: number; currentReading: number
  units: number; rate: number; amount: number; amountPaid: number; balance: number
  dueDate: string; paymentStatus: string; readBy: string; readAt: string
}

export interface Payment {
  paymentId: number; receiptNo: number; tapId: string; paymentType: string; amount: number
  paidOn: string; method: string; reference?: string; receivedBy: string
  reversesPaymentId?: number; reversed: boolean
}

export interface TapEvent { kind: string; onDate: string; detail: string; recordedBy: string }

export interface TapProfile {
  summary: TapRow; email?: string; openingBalance: number; openingBalancePaid: number
  meterSerial?: string; householdId: number; compoundId: number; bills: Bill[]; payments: Payment[]; events: TapEvent[]
}

export interface NextReading {
  tapId: string; meterId: number; previousReading: number; householdName: string
  compoundNo: string; compoundName: string; kabilo: string; connectionStatus: Status
  rate: number; alreadyRead: boolean
}

export interface RoundRow {
  tapId: string; householdName: string; compoundNo: string; compoundName: string
  kabilo: string; connectionStatus: Status; read: boolean; skipped: boolean
}

export interface PaymentResult {
  paymentId: number; receiptNo: number; amount: number; appliedToOpening: number
  allocations: { period: string; amount: number }[]; balanceAfter: number
}

export interface DueRow {
  kabilo: string; compoundNo: string; compoundName: string; householdName: string
  tapNumber: string; consecutiveUnpaidMonths: number; outstanding: number; unpaidMonths: string
}

export interface Dashboard {
  period: string; kabilo?: string; tapsRegistered: number; metersRead: number; metersRemaining: number
  totalUnits: number; billed: number; collected: number; outstanding: number
  householdsPaid: number; householdsOwing: number; dueForDisconnection: number
  disconnected: number; reconnectedThisMonth: number; reconnectionFeesCollected: number
}

export interface PeriodRow {
  period: string; ratePerUnit: number; billDueDate: string; openedAt: string
  closedAt?: string; tapsTotal: number; tapsRead: number
}

export interface User {
  userId: number; fullName: string; phone: string; role: Role; active: boolean
  canDisconnect: boolean; mustChangePassword: boolean; kabiloIds: number[]
  canViewReports?: boolean; canDownloadCollections?: boolean
  email?: string; memberCode: string
  suspendedAt?: string | null; suspendedReason?: string | null
}

export interface ResetRequest {
  resetId: number; userId: number; fullName: string; phone: string
  memberCode: string; requestedAt: string; emailed: boolean
}

export interface ImportReport {
  committed: boolean; rows: number; newCompounds: number; newHouseholds: number
  newTaps: number; problems: string[]
}

export type DeleteType = 'compound' | 'household' | 'tap' | 'reading' | 'payment' | 'user'

export interface DeletePreview {
  type: DeleteType; reference: string; label: string
  households: number; taps: number; owed: number; blocked?: string
}

export interface DeletedRecord {
  deletedId: number; recordType: DeleteType; recordRef: string; label: string; reason: string
  deletedBy: string; deletedAt: string; restorable: boolean; restoredAt?: string; restoredBy?: string
}
