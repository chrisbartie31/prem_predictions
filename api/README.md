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
| `GET /api/push/key` | The VAPID public key for `pushManager.subscribe` (503 `push-not-configured` if unset) |
| `POST /api/push/subscribe` | Save a PushSubscription and what to follow (see Notifications) |
| `POST /api/push/unsubscribe` | Remove one by `endpoint` |
| `GET /api/leagues/{id}/last-one-standing` | The league's Last one standing game (members only) |
| `PUT /api/leagues/{id}/last-one-standing/pick` | Pick a `team` for a `gameweek`; returns 409 once picks close |

Scoring: 3 points for the exact score, 1 for the right result.

### Notifications (Web Push)

Followers of a team get a notification when the line-ups are named, at kick-off, on each goal and at full time (Premier League only for now;
`IPushCompetition` is the hook for other leagues). No sign-in: the app keeps favourites on the device and sends them here.

```
POST /api/push/subscribe
{ "endpoint": "https://fcm.googleapis.com/...", "keys": { "p256dh": "...", "auth": "..." },
  "teams": ["Arsenal FC", "Chelsea FC"],                       // names as the API writes them
  "events": { "kickoff": true, "goal": true, "fullTime": true } }   // optional, all default to true
-> 200 { "created": true, "teams": [...], "events": { ... } }     // calling again for the same endpoint updates it
-> 400 { "code": "invalid-subscription", "message": "..." } | 429 { "code": "rate-limited" } | 503 { "code": "push-not-configured" }
POST /api/push/unsubscribe  { "endpoint": "..." }  -> 200 { "removed": true|false }
```

The service worker receives `{ title, body, url: "/", tag: "<matchId>-<event>", matchId, teams: [home, away], competition }`.
Endpoints must be https and from a known push service (Chrome/Edge/Android `fcm.googleapis.com`, Firefox
`push.services.mozilla.com`, Apple `push.apple.com`, Windows `notify.windows.com`); set `Push__AllowAnyHost=true` to
accept others. At most 30 subscribe calls per address per hour (`Push__MaxSubscribesPerIpPerHour`), 30 teams each, 5000 in total.
Subscriptions the push service reports as 404/410 are deleted. On an iPhone, web push only works once the site has been
added to the Home Screen.

Set `Push__PublicKey`, `Push__PrivateKey` and `Push__Subject` (a `mailto:` or `https://` address). Make a key pair with:

```
dotnet run --project api/src/PremLeague.Api -- generate-vapid-keys
```

How it works: the sender reads the matches `FixtureSyncService` already stores, and every minute while a match is live (or
due to have started) it asks the same importer for fresh scores: one football-data.org request a minute. Otherwise it only
wakes before the next kick-off (at most every 3 hours, or when someone subscribes), so the database can sleep. Every event is written to `SentNotifications` before it is sent, so
a restart or deploy never repeats one, and the first pass after deploy records matches already underway or finished without
notifying. Goal notifications name the scoring side, not the player: football-data's match list has no scorers.

### Live scores

football-data.org's free tier sends scores late, so from kickoff until it says a match is over, the status and score are
read from ESPN's scoreboard instead (`LiveScores`), at most every 30 seconds for each league. Nothing from ESPN is stored:
predictions are settled from football-data.org's results. `FixtureSyncService` imports every `FootballData:SyncMinutes`
while a match is near, and otherwise every 3 hours.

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
