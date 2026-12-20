# Load test

Runs the real server on this machine against a throwaway database, with every outside feed faked, so
nothing live is touched. It reports speed, processor time per request and how often each feed was asked.

```sh
docker run -d --rm --name topcorner-lt-db -e POSTGRES_PASSWORD=loadtest -e POSTGRES_DB=premleague -p 127.0.0.1:5439:5432 postgres:17-alpine
dotnet build FakeUpstream -c Release -o out/fake
dotnet publish ../../src/PremLeague.Api -c Release -o out/api
node load.mjs out/api out/fake/FakeUpstream.dll        # or add one of: cold steady signedin slow
docker stop topcorner-lt-db
```

It uses `psql` inside that container, so keep the name. Start with an empty database for each run.

To judge a small host, use the processor time: a server with a tenth of a processor (Render's free plan)
has 100 ms of it a second, so a 2 ms request means about 50 requests a second.
