import { useCallback, useEffect, useState } from 'react'
import { ApiError, getProfile, isSignedIn, signOut, type Profile } from './api'
import DisplayName from './DisplayName'
import Gameweek from './Gameweek'
import Leagues from './Leagues'
import SignIn from './SignIn'

export default function App() {
  const [signedIn, setSignedIn] = useState(isSignedIn)
  const [profile, setProfile] = useState<Profile | null>(null)
  const [error, setError] = useState('')
  const [tab, setTab] = useState<'predictions' | 'table'>('predictions')

  const leave = useCallback(() => {
    signOut()
    setProfile(null)
    setTab('predictions')
    setSignedIn(false)
  }, [])

  const load = useCallback(() => {
    getProfile().then(setProfile).catch((e: unknown) => {
      if (e instanceof ApiError && e.status === 401) leave()
      else setError('Could not reach the server. Refresh to try again.')
    })
  }, [leave])

  useEffect(() => {
    if (signedIn) load()
  }, [signedIn, load])

  return (
    <div className="container">
      <div className="header">
        <h1>26/27 Predictions</h1>
        <p>Prem Predictions</p>
      </div>

      {!signedIn ? (
        <SignIn onSignedIn={() => { setError(''); setSignedIn(true) }} />
      ) : !profile ? (
        <p role="status">{error || 'Loading...'}</p>
      ) : (
        <>
          <div className="bar">
            <span>{profile.displayName}</span>
            <button type="button" className="link-btn" onClick={leave}>Sign out</button>
          </div>
          {!profile.displayName ? (
            <DisplayName onSaved={load} />
          ) : (
            <>
              <nav className="tabs">
                <button type="button" aria-pressed={tab === 'predictions'} onClick={() => setTab('predictions')}>My picks</button>
                <button type="button" aria-pressed={tab === 'table'} onClick={() => setTab('table')}>Leaderboard</button>
              </nav>
              {/* Hidden rather than removed, so unsaved scores survive a look at the table */}
              <div hidden={tab !== 'predictions'}><Gameweek /></div>
              {tab === 'table' && <Leagues />}
            </>
          )}
        </>
      )}
    </div>
  )
}
