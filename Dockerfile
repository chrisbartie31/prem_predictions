# Builds the web page and the API into one image
FROM node:24-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS api
WORKDIR /src
COPY api/src/PremLeague.Api/ ./PremLeague.Api/
COPY --from=web /src/api/src/PremLeague.Api/wwwroot ./PremLeague.Api/wwwroot
RUN dotnet publish PremLeague.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=api /app ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PremLeague.Api.dll"]
