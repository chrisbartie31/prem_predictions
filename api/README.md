# Predictions league API

Imports Premier League fixtures and scores, and takes players' score predictions until kickoff.

## Run it

Needs the .NET 9 SDK and Docker Desktop. Run these from this `api` folder.

1. Get a free API key from [football-data.org](https://www.football-data.org/client/register).
2. Store it outside the repo:
   `dotnet user-secrets set "FootballData:ApiKey" "<your key>" --project src/PremLeague.Api`
3. Start the database: `docker compose up -d`
4. Build the web page: `npm install` then `npm run build` in the `web` folder.
5. Start the API: `dotnet run --project src/PremLeague.Api --launch-profile http`
6. Open the address it prints.

Without a key the API still starts, but the match list stays empty.

## Neon

If a `.env.local` with Neon credentials is in the project root (`neon env pull`), `dotnet run` uses
Neon's database instead of the local Docker one, and saves a copy of the fixtures to the `uploads`
bucket after each import. **That is the production branch**, so local changes are real ones.

## Endpoints

| Method and path | What it does |
|---|---|
| `GET /api/matches` | Matches for the current gameweek (`?gameweek=5` for another) |
| `GET /api/table` | The league table, cached for five minutes |
| `GET /api/players` | Player stats and pictures for this season, cached for 30 minutes |
| `GET /api/history/table?season=2003` | Final table for a past season, back to 1992-93 |
| `GET /api/history/head-to-head?first=…&second=…` | Past meetings of two clubs |
| `GET /api/competitions/{code}/matches` | Another league's current round (`?round=5` or `?round=LAST_16`), cached for five minutes |
| `GET /api/competitions/{code}/table` | Its table. Codes: `ELC PD BL1 SA FL1 DED PPL BSA CL`; none of these can be predicted |
| `GET /api/badges` | Club crests (`?competition=PD` for another league), cached for a day |
| `POST /api/auth/register` | Sign up with `email` and `password` |
| `POST /api/auth/login` | Returns an `accessToken`; send it as `Authorization: Bearer <token>` |
| `GET /api/me`, `PUT /api/me` | Your profile; set your `displayName` |
| `GET /api/me/predictions` | Your predictions for a gameweek |
| `GET /api/leaderboard` | Season standings (`?gameweek=16` for one week) |
| `GET /api/leagues`, `POST /api/leagues` | Your leagues; create one with a `name` |
| `POST /api/leagues/join` | Join with a `code` |
| `GET /api/leagues/{id}/leaderboard` | A league's standings (members only) |
| `DELETE /api/leagues/{id}/membership` | Leave a league |
| `PUT /api/me/predictions/{matchId}` | Save `homeGoals` and `awayGoals`; returns 409 once the match has started |
| `GET /api/leagues/{id}/last-one-standing` | The league's Last one standing game (members only) |
| `PUT /api/leagues/{id}/last-one-standing/pick` | Pick a `team` for a `gameweek`; returns 409 once picks close |

Scoring: 3 points for the exact score, 1 for the right result.

### Last one standing

Each private league plays its own knockout.

- Pick one team a week. Only a win keeps you in; a draw, a loss or no pick puts you out.
- No team twice in a round.
- Picks can change until the gameweek's first kickoff, and others see them only after it.
- A postponed or rearranged match keeps you in and gives you the team back.
- The last one in wins the round. If everyone left goes out in the same week, they all stay in.
- A new round starts the next week with at least two picks. Someone who joins mid-round waits for it.
- A round nobody picks in for three weeks is dropped.

Rounds and results are worked out from the saved picks and the match scores whenever they're asked for.

Email confirmation and password reset emails are not set up yet.

## Player pictures

`photo` on each player is chosen by the `PlayerPhotos` setting:

- `official` (the default): the Premier League's own photos. They are **not licensed to this app**.
  Some players have none, so show something else when the picture fails to load.
- `wikimedia`: freely licensed pictures from Wikimedia Commons, with an `author`, `license` and `page`
  to display. The list is `src/PremLeague.Api/Football/player-photos.json`; rebuild it after a transfer
  window with `node scripts/update-player-photos.mjs`.
- `off`: no pictures.

Change it with the environment variable `PlayerPhotos` and restart.

## Club badges

`/api/badges` passes on the crest addresses from football-data.org. Crests are the clubs' trademarks.
To turn them off, set the environment variable `ClubBadges=false` and restart.

## Test it

`dotnet test`
