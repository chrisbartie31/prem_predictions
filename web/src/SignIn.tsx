import { useState, type FormEvent } from 'react'
import { login, register } from './api'

export default function SignIn({ onSignedIn }: { onSignedIn: () => void }) {
  const [isNew, setIsNew] = useState(false)
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      if (isNew) await register(email, password)
      await login(email, password)
      onSignedIn()
    } catch (e) {
      setError((e as Error).message)
      setBusy(false)
    }
  }

  return (
    <form className="card" onSubmit={submit}>
      <h2>{isNew ? 'Create your account' : 'Sign in'}</h2>
      <div className="form-group">
        <label htmlFor="email">Email</label>
        <input id="email" type="email" autoComplete="email" required value={email}
          onChange={(e) => setEmail(e.target.value)} />
      </div>
      <div className="form-group">
        <label htmlFor="password">Password</label>
        <input id="password" type="password" autoComplete={isNew ? 'new-password' : 'current-password'} required
          value={password} onChange={(e) => setPassword(e.target.value)} />
        {isNew && <p className="hint">At least 6 characters, with a capital, a small letter, a number and a symbol.</p>}
      </div>
      {error && <p className="error-text" role="alert">{error}</p>}
      <button id="submitBtn" type="submit" disabled={busy}>{isNew ? 'Sign up' : 'Sign in'}</button>
      <p>
        <button type="button" className="link-btn" onClick={() => { setIsNew(!isNew); setError('') }}>
          {isNew ? 'I already have an account' : 'New here? Create an account'}
        </button>
      </p>
    </form>
  )
}
