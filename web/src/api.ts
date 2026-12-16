export type Match = {
  id: number
  gameweek: number
  kickoffUtc: string
  status: string
  homeTeam: string
  awayTeam: string
  homeScore: number | null
  awayScore: number | null
}

export type Prediction = { matchId: number; homeGoals: number; awayGoals: number }
/** points is null until the match has a final result */
export type SavedPrediction = Prediction & { points: number | null }
export type Standing = {
  position: number
  name: string
  points: number
  exact: number
  played: number
  isYou: boolean
}
export type Profile = { email: string; displayName: string | null }
type Tokens = { accessToken: string; refreshToken: string }

const KEY = 'prem-tokens'

export class ApiError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

export const isSignedIn = () => localStorage.getItem(KEY) !== null
export const signOut = () => localStorage.removeItem(KEY)

const tokens = (): Tokens | null => JSON.parse(localStorage.getItem(KEY) ?? 'null')

function send(path: string, method: string, body?: unknown) {
  const headers: Record<string, string> = {}
  const current = tokens()
  if (current) headers.Authorization = `Bearer ${current.accessToken}`
  if (body !== undefined) headers['Content-Type'] = 'application/json'
  return fetch(`/api${path}`, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) })
}

/** Swaps the refresh token for a new pair once the access token has expired. */
async function refresh() {
  const current = tokens()
  if (!current) return false
  const response = await fetch('/api/auth/refresh', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ refreshToken: current.refreshToken }),
  })
  if (!response.ok) return false
  localStorage.setItem(KEY, JSON.stringify(await response.json()))
  return true
}

async function request<T>(path: string, method = 'GET', body?: unknown): Promise<T> {
  let response = await send(path, method, body)
  if (response.status === 401 && (await refresh())) response = await send(path, method, body)

  if (!response.ok) {
    // Sign-up errors arrive as { errors: { Code: [message] } }, others as { detail }
    const problem = await response.json().catch(() => null)
    const errors = problem?.errors ? Object.values(problem.errors).flat().join(' ') : ''
    throw new ApiError(response.status, errors || problem?.detail || 'Something went wrong. Try again.')
  }

  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}

export const register = (email: string, password: string) =>
  request<void>('/auth/register', 'POST', { email, password })

export async function login(email: string, password: string) {
  signOut()
  try {
    localStorage.setItem(KEY, JSON.stringify(await request<Tokens>('/auth/login', 'POST', { email, password })))
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) throw new ApiError(401, 'Wrong email or password.')
    throw error
  }
}

export const getProfile = () => request<Profile>('/me')
export const saveDisplayName = (displayName: string) => request<void>('/me', 'PUT', { displayName })

export const getMatches = (gameweek?: number) =>
  request<{ gameweek: number | null; matches: Match[] }>(`/matches${gameweek ? `?gameweek=${gameweek}` : ''}`)

export const getPredictions = (gameweek: number) =>
  request<{ predictions: SavedPrediction[] }>(`/me/predictions?gameweek=${gameweek}`)

/** Everyone, or only the members of one league */
export const getLeaderboard = (leagueId?: number) =>
  request<Standing[]>(leagueId ? `/leagues/${leagueId}/leaderboard` : '/leaderboard')

export type League = { id: number; name: string; joinCode: string; members: number }

export const getLeagues = () => request<League[]>('/leagues')
export const createLeague = (name: string) => request<League>('/leagues', 'POST', { name })
export const joinLeague = (code: string) => request<{ leagueId: number }>('/leagues/join', 'POST', { code })
export const leaveLeague = (id: number) => request<void>(`/leagues/${id}/membership`, 'DELETE')

export const savePrediction = ({ matchId, homeGoals, awayGoals }: Prediction) =>
  request<void>(`/me/predictions/${matchId}`, 'PUT', { homeGoals, awayGoals })
