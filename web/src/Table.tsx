import { useEffect, useState } from 'react'
import { getLeaderboard, type Standing } from './api'

export default function Table({ title, leagueId }: { title: string; leagueId?: number }) {
  const [rows, setRows] = useState<Standing[] | null>(null)
  const [error, setError] = useState('')

  // Reloads each minute, so results appear shortly after they're imported
  useEffect(() => {
    let stale = false
    const load = () =>
      getLeaderboard(leagueId).then(
        (data) => { if (!stale) { setRows(data); setError('') } },
        (e: Error) => { if (!stale) setError(e.message) },
      )
    load()
    const timer = setInterval(load, 60_000)
    return () => { stale = true; clearInterval(timer) }
  }, [leagueId])

  if (!rows) return <p role="status">{error || 'Loading the table...'}</p>

  return (
    <div className="card">
      <h2>{title}</h2>
      <table className="standings">
        <thead>
          <tr><th>#</th><th>Player</th><th title="Matches scored">P</th><th title="Exact scores">Exact</th><th>Pts</th></tr>
        </thead>
        <tbody>
          {rows.map((row, index) => (
            // Display names can repeat, and the list is replaced whole on every load
            <tr key={index} className={row.isYou ? 'you' : undefined}>
              <td>{row.position}</td><td>{row.name}</td><td>{row.played}</td><td>{row.exact}</td><td>{row.points}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="hint">3 points for the exact score, 1 for the right result.</p>
      {error && <p className="error-text" role="alert">{error}</p>}
    </div>
  )
}
