// Every call to the API goes through these helpers. They add the login token,
// turn API errors into readable messages, and send the user to login when the token expires.

const TOKEN_KEY = 'sotokoi.session'

export class ApiError extends Error {
  status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

function token(): string | null {
  try {
    const raw = localStorage.getItem(TOKEN_KEY)
    return raw ? (JSON.parse(raw).token as string) : null
  } catch {
    return null
  }
}

async function send(path: string, options: RequestInit = {}): Promise<Response> {
  const t = token()
  let res: Response
  try {
    res = await fetch(`/api${path}`, {
      ...options,
      headers: {
        ...(options.body ? { 'Content-Type': 'application/json' } : {}),
        ...(t ? { Authorization: `Bearer ${t}` } : {}),
        ...options.headers
      }
    })
  } catch {
    // fetch only throws when there is no connection at all
    throw new ApiError(0, 'No connection. Check the phone has signal or Wi-Fi.')
  }
  if (res.status === 401 && !path.startsWith('/auth/login')) {
    localStorage.removeItem(TOKEN_KEY)
    window.location.href = '/login'
  }
  if (!res.ok) {
    let message = `Request failed (${res.status}).`
    try {
      const body = await res.json()
      if (body?.error) message = body.error
      else if (body?.title) message = body.title
    } catch { /* not JSON */ }
    throw new ApiError(res.status, message)
  }
  return res
}

export async function api<T>(path: string, options: RequestInit = {}): Promise<T> {
  const res = await send(path, options)
  if (res.status === 204) return undefined as T
  return (await res.json()) as T
}

export const post = <T>(path: string, body?: unknown) =>
  api<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })

export const put = <T>(path: string, body: unknown) =>
  api<T>(path, { method: 'PUT', body: JSON.stringify(body) })

/** Gets a file (PDF, Excel, backup) as a Blob. */
export async function getBlob(path: string): Promise<Blob> {
  const res = await send(path)
  return res.blob()
}

/** Downloads a file to the computer's Downloads folder (or asks where, if Chrome is set to ask). */
export async function download(path: string, fileName: string) {
  const blob = await getBlob(path)
  const url = URL.createObjectURL(blob)
  const a = Object.assign(document.createElement('a'), { href: url, download: fileName })
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 2000)
}

export const sessionKey = TOKEN_KEY
