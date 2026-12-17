# Hosting

One container (page and API) on [Render](https://render.com), with PostgreSQL on [Neon](https://neon.com).
Both have free plans.

1. Commit and push this repository to GitHub.
2. The Neon project is already set up (`neon.ts`). Run `neon env pull` to write its credentials to
   `.env.local`. That file is ignored by git.
3. On Render, choose **New > Blueprint** and pick the repository.
4. When asked, copy `DATABASE_URL`, `DATABASE_URL_UNPOOLED` and the four `AWS_` values from
   `.env.local`, and put your football-data.org key into `FootballData__ApiKey`.
5. Deploy, then open the address Render gives you. The database tables are created on first start.

## Password reset email

Password reset emails are sent through [Resend](https://resend.com) (free plan is enough). Create an API key, verify
a sending domain (or use Resend's test sender while trying it out), then set these on the Render service
(**Environment**). Without them the app still works, but no email is sent: it logs "Email not configured" and the
reset link is never shown in production logs.

| Variable | Value |
| --- | --- |
| `Email__ApiKey` | The Resend API key (secret) |
| `Email__From` | The sender, for example `TopCorner <noreply@your-domain.com>` (an address on a domain verified in Resend) |
| `App__Url` | The address of the TopCorner app, without a trailing slash. Reset links are `<App__Url>/reset-password?token=...` |

Never commit these. Locally, leave them unset: in Development the reset link is written to the console instead.

## What the free plans mean

Check the current limits on each site; they change.

- The app sleeps after about 15 minutes without visitors, and the next visit takes around a minute.
- Fixtures and scores only update while it is awake. They are imported again each time it wakes.
  Predictions still lock at kickoff, because that uses the server's clock.
- Render also offers a free database, but it expires after 30 days, which is why this uses Neon.

## Not done yet

- Anyone with the address can sign up.
- .NET 9 is out of support. Upgrade to .NET 10 (the project files and the two images in `Dockerfile`).
