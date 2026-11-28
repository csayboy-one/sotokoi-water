import { getBlob, post } from './api/client'

/**
 * Opens the phone's share sheet with the PDF attached, so the member can pick WhatsApp
 * (or any other app). On a laptop without file sharing, the PDF opens in a new tab instead.
 * Returns true if the share sheet was used.
 */
export async function sharePdf(path: string, fileName: string, title: string): Promise<boolean> {
  const blob = await getBlob(path)
  const file = new File([blob], fileName, { type: 'application/pdf' })
  if (navigator.canShare?.({ files: [file] })) {
    try {
      await navigator.share({ files: [file], title })
      return true
    } catch {
      return false     // the member closed the share sheet
    }
  }
  window.open(URL.createObjectURL(file), '_blank')
  return false
}

export async function shareBillOnWhatsApp(billId: number, tapId: string, period: string) {
  const shared = await sharePdf(`/bills/${billId}/pdf`, `Bill-${tapId}-${period}.pdf`, 'Water bill')
  if (shared) await post('/messages/whatsapp', { tapId, type: 'bill', billId, paymentId: null }).catch(() => {})
}

export async function shareReceiptOnWhatsApp(paymentId: number, receiptNo: number, tapId: string) {
  const name = `Receipt-${String(receiptNo).padStart(5, '0')}-${tapId}.pdf`
  const shared = await sharePdf(`/payments/${paymentId}/receipt`, name, 'Payment receipt')
  if (shared) await post('/messages/whatsapp', { tapId, type: 'receipt', billId: null, paymentId }).catch(() => {})
}

export const emailBill = (billId: number) => post<{ sentTo: string }>(`/bills/${billId}/email`)
export const emailReceipt = (paymentId: number) => post<{ sentTo: string }>(`/payments/${paymentId}/email`)
