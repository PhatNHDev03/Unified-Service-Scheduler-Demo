# The API only (spec 002 / HLD §8). "docker compose --profile app up -d --build --wait" runs it together with PostgreSQL.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first: the restore layer is reused while only code changes.
COPY src/Keyloop.Scheduler.Domain/Keyloop.Scheduler.Domain.csproj src/Keyloop.Scheduler.Domain/
COPY src/Keyloop.Scheduler.Application/Keyloop.Scheduler.Application.csproj src/Keyloop.Scheduler.Application/
COPY src/Keyloop.Scheduler.Infrastructure/Keyloop.Scheduler.Infrastructure.csproj src/Keyloop.Scheduler.Infrastructure/
COPY src/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj src/Keyloop.Scheduler.Api/
RUN dotnet restore src/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj

COPY src/ src/
RUN dotnet publish src/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj -c Release --no-restore -o /app /p:UseAppHost=false

# Runtime only: no SDK and no sources in the final image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The non-root user that the official .NET images provide.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Keyloop.Scheduler.Api.dll"]
