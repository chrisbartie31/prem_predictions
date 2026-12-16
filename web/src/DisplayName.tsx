import { useState, type FormEvent } from 'react'
import { saveDisplayName } from './api'

export default function DisplayName({ onSaved }: { onSaved: () => void }) {
  const [name, setName] = useState('')
  const [error, setError] = useState('')

  async function submit(event: FormEvent) {
    event.preventDefault()
    try {
      await saveDisplayName(name)
      onSaved()
    } catch (e) {
      setError((e as Error).message)
    }
  }

  return (
    <form className="card" onSubmit={submit}>
      <h2>Pick a display name</h2>
      <div className="form-group">
        <label htmlFor="name">Other players will see this</label>
        <input id="name" type="text" required minLength={2} maxLength={30} value={name}
          onChange={(e) => setName(e.target.value)} />
      </div>
      {error && <p className="error-text" role="alert">{error}</p>}
      <button id="submitBtn" type="submit">Save name</button>
    </form>
  )
}
