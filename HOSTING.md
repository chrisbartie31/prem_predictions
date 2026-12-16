# Hosting

One container (page and API) on [Render](https://render.com), with PostgreSQL on [Neon](https://neon.com).
Both have free plans.

1. Commit and push this repository to GitHub.
2. On Neon, create a project in a Europe region. In **Connect**, choose the **.NET** connection string
   and copy it. It looks like `Host=...;Database=...;Username=...;Password=...; SSL Mode=Require;...`
3. On Render, choose **New > Blueprint** and pick the repository.
4. When asked, paste the connection string into `ConnectionStrings__League` and your football-data.org
   key into `FootballData__ApiKey`.
5. Deploy, then open the address Render gives you. The database tables are created on first start.

## What the free plans mean

Check the current limits on each site; they change.

- The app sleeps after about 15 minutes without visitors, and the next visit takes around a minute.
- Fixtures and scores only update while it is awake. They are imported again each time it wakes.
  Predictions still lock at kickoff, because that uses the server's clock.
- Render also offers a free database, but it expires after 30 days, which is why this uses Neon.

## Not done yet

- There is no password reset.
- Anyone with the address can sign up.
- .NET 9 is out of support. Upgrade to .NET 10 (the project files and the two images in `Dockerfile`).
