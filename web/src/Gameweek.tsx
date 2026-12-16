import { useEffect, useState } from 'react'
import { getMatches, getPredictions, savePrediction, type Match } from './api'

type Draft = { home: string; away: string }
const empty: Draft = { home: '', away: '' }

const shortName = (team: string) => team.replace(/^AFC | A?FC$/g, '')

const kickoff = new Intl.DateTimeFormat(undefined, {
  weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit',
})

// Only for display: the server makes the real decision when a prediction is saved
const isOpen = (match: Match, now: number) =>
  (match.status === 'SCHEDULED' || match.status === 'TIMED') && now < Date.parse(match.kickoffUtc)

export default function Gameweek() {
  const [wanted, setWanted] = useState<number>()
  const [gameweek, setGameweek] = useState<number | null>(null)
  const [matches, setMatches] = useState<Match[] | null>(null)
  const [drafts, setDrafts] = useState<Record<number, Draft>>({})
  const [points, setPoints] = useState<Record<number, number | null>>({})
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [now, setNow] = useState(Date.now)

  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 15_000)
    return () => clearInterval(timer)
  }, [])

  useEffect(() => {
    let stale = false
    async function load() {
      try {
        const data = await getMatches(wanted)
        const saved = data.gameweek ? (await getPredictions(data.gameweek)).predictions : []
        if (stale) return
        setGameweek(data.gameweek)
        setMatches(data.matches)
        setPoints(Object.fromEntries(saved.map((p) => [p.matchId, p.points])))
        setDrafts(Object.fromEntries(
          saved.map((p) => [p.matchId, { home: String(p.homeGoals), away: String(p.awayGoals) }])))
      } catch (e) {
        if (!stale) setError((e as Error).message)
      }
    }
    load()
    return () => { stale = true }
  }, [wanted])

  function go(to: number) {
    setMatches(null)
    setMessage('')
    setError('')
    setWanted(to)
  }

  function change(id: number, side: keyof Draft, value: string) {
    const digits = value.replace(/\D/g, '').slice(0, 2)
    setDrafts((all) => ({ ...all, [id]: { ...(all[id] ?? empty), [side]: digits } }))
    setMessage('')
  }

  async function save() {
    setBusy(true)
    setMessage('')
    setError('')
    let saved = 0
    const problems: string[] = []

    for (const match of matches ?? []) {
      const { home, away } = drafts[match.id] ?? empty
      if (!isOpen(match, Date.now()) || (home === '' && away === '')) continue
      const name = `${shortName(match.homeTeam)} v ${shortName(match.awayTeam)}`
      if (home === '' || away === '') {
        problems.push(`${name}: enter both scores.`)
        continue
      }
      try {
        await savePrediction({ matchId: match.id, homeGoals: Number(home), awayGoals: Number(away) })
        saved++
      } catch (e) {
        problems.push(`${name}: ${(e as Error).message}`)
      }
    }

    setMessage(`Saved ${saved} prediction${saved === 1 ? '' : 's'}.`)
    setError(problems.join(' '))
    setBusy(false)
  }

  if (!matches) return <p role="status">{error || 'Loading matches...'}</p>
  if (!gameweek) return <p>No fixtures yet. Check that the API has imported them.</p>

  return (
    <div className="card">
      <div className="bar">
        <button type="button" className="link-btn" disabled={gameweek <= 1} onClick={() => go(gameweek - 1)}>← Previous</button>
        <strong>Gameweek {gameweek}</strong>
        <button type="button" className="link-btn" disabled={gameweek >= 38} onClick={() => go(gameweek + 1)}>Next →</button>
      </div>

      {matches.map((match) => {
        const draft = drafts[match.id] ?? empty
        const open = isOpen(match, now)
        const input = (side: keyof Draft, team: string) => (
          <input inputMode="numeric" aria-label={`${shortName(team)} goals`} disabled={!open || busy}
            value={draft[side]} onChange={(e) => change(match.id, side, e.target.value)} />
        )
        return (
          <div className="match" key={match.id}>
            <div className="match-row">
              <span className="home">{shortName(match.homeTeam)}</span>
              <span className="scores">{input('home', match.homeTeam)}–{input('away', match.awayTeam)}</span>
              <span>{shortName(match.awayTeam)}</span>
            </div>
            <div className="match-info">
              {kickoff.format(new Date(match.kickoffUtc))}
              {!open && ' · Locked'}
              {match.homeScore !== null && ` · Score ${match.homeScore}–${match.awayScore}`}
              {points[match.id] != null && (
                <strong className="points"> · {points[match.id]} {points[match.id] === 1 ? 'point' : 'points'}</strong>
              )}
            </div>
          </div>
        )
      })}

      {message && <p role="status">{message}</p>}
      {error && <p className="error-text" role="alert">{error}</p>}
      {matches.some((m) => isOpen(m, now)) && (
        <button id="submitBtn" type="button" disabled={busy} onClick={save}>
          {busy ? 'Saving...' : 'Save predictions'}
        </button>
      )}
    </div>
  )
}
