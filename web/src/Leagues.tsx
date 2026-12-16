import { useEffect, useState, type FormEvent } from 'react'
import { createLeague, getLeagues, joinLeague, leaveLeague, type League } from './api'
import Table from './Table'

export default function Leagues() {
  const [leagues, setLeagues] = useState<League[]>([])
  const [selected, setSelected] = useState<number>()
  const [name, setName] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    getLeagues().then(setLeagues, (e: Error) => setError(e.message))
  }, [])

  const league = leagues.find((l) => l.id === selected)

  /** Runs a change, reloads the list, then shows the league it returns (or everyone) */
  async function change(action: () => Promise<number | undefined>) {
    setBusy(true)
    setError('')
    try {
      const next = await action()
      setLeagues(await getLeagues())
      setSelected(next)
    } catch (e) {
      setError((e as Error).message)
    }
    setBusy(false)
  }

  function create(event: FormEvent) {
    event.preventDefault()
    change(async () => {
      const created = await createLeague(name)
      setName('')
      return created.id
    })
  }

  function join(event: FormEvent) {
    event.preventDefault()
    change(async () => {
      const { leagueId } = await joinLeague(code)
      setCode('')
      return leagueId
    })
  }

  function leave(current: League) {
    const warning = current.members === 1 ? ' You are the only member, so it will be deleted.' : ''
    if (!window.confirm(`Leave ${current.name}?${warning}`)) return
    change(async () => {
      await leaveLeague(current.id)
      return undefined
    })
  }

  return (
    <>
      <div className="card">
        <h2>Leagues</h2>
        <select aria-label="Show league" value={selected ?? ''}
          onChange={(e) => setSelected(Number(e.target.value) || undefined)}>
          <option value="">Everyone</option>
          {leagues.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
        </select>

        {league && (
          <p>
            Invite code: <strong className="code">{league.joinCode}</strong>
            <button type="button" className="link-btn" disabled={busy} onClick={() => leave(league)}>Leave league</button>
          </p>
        )}

        <form className="inline-form" onSubmit={join}>
          <input type="text" aria-label="Invite code" placeholder="Invite code" required maxLength={20}
            value={code} onChange={(e) => setCode(e.target.value)} />
          <button type="submit" disabled={busy}>Join</button>
        </form>
        <form className="inline-form" onSubmit={create}>
          <input type="text" aria-label="New league name" placeholder="New league name" required
            minLength={2} maxLength={40} value={name} onChange={(e) => setName(e.target.value)} />
          <button type="submit" disabled={busy}>Create</button>
        </form>
        {error && <p className="error-text" role="alert">{error}</p>}
      </div>

      {/* The key starts the table afresh, so one league's rows never show under another's name */}
      <Table key={selected ?? 0} leagueId={selected} title={league?.name ?? 'Everyone'} />
    </>
  )
}
