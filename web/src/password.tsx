// The password rule, shown to the person as they type: 8+ characters with letters and numbers.
// The server checks the same rule again, so this is only a guide.

export function passwordRules(password: string, phone?: string) {
  const p = phone?.trim()
  return [
    { ok: password.length >= 8, text: 'At least 8 characters' },
    { ok: /[A-Za-z]/.test(password), text: 'At least one letter' },
    { ok: /[0-9]/.test(password), text: 'At least one number' },
    { ok: !(p && password.includes(p)), text: 'Does not contain your phone number' },
    { ok: !/password/i.test(password), text: "Does not contain the word 'password'" }
  ]
}

export const passwordIsStrong = (password: string, phone?: string) =>
  passwordRules(password, phone).every((r) => r.ok)

export function PasswordRules({ password, phone }: { password: string; phone?: string }) {
  return (
    <ul className="rules" aria-label="Password rules">
      {passwordRules(password, phone).map((r) => (
        <li key={r.text} className={r.ok ? 'ok' : 'no'}>{r.ok ? '✓' : '○'} {r.text}</li>
      ))}
    </ul>
  )
}
