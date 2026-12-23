# The API with the demo UI (specs 002, 012). "docker compose --profile app up -d --build --wait" runs it with PostgreSQL.

# 1. The React UI. Node exists only in this stage: neither the final image nor the host needs it.
FROM node:24-alpine AS ui
WORKDIR /ui
# Package files first: the install layer is reused while only code changes.
COPY src/frontend/package.json src/frontend/package-lock.json ./
RUN npm ci
COPY src/frontend/ ./
# In the repository Vite writes into the API's wwwroot; here it writes to /ui/dist, which the next stage copies there.
RUN npm run build -- --outDir dist

# 2. The API.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Project files first: the restore layer is reused while only code changes.
COPY src/backend/Keyloop.Scheduler.Domain/Keyloop.Scheduler.Domain.csproj src/backend/Keyloop.Scheduler.Domain/
COPY src/backend/Keyloop.Scheduler.Application/Keyloop.Scheduler.Application.csproj src/backend/Keyloop.Scheduler.Application/
COPY src/backend/Keyloop.Scheduler.Infrastructure/Keyloop.Scheduler.Infrastructure.csproj src/backend/Keyloop.Scheduler.Infrastructure/
COPY src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj src/backend/Keyloop.Scheduler.Api/
RUN dotnet restore src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj

COPY src/backend/ src/backend/
COPY --from=ui /ui/dist/ src/backend/Keyloop.Scheduler.Api/wwwroot/
RUN dotnet publish src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj -c Release --no-restore -o /app /p:UseAppHost=false

# 3. Runtime only: no SDK, no Node and no sources in the final image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The non-root user that the official .NET images provide.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Keyloop.Scheduler.Api.dll"]
