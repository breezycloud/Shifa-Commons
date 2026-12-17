FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props HealthMarket.slnx ./
COPY src/ src/
RUN dotnet publish src/HealthMarket.Api -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# Africa/Lagos tz data for WAT date handling; run as the image's non-root user.
RUN apt-get update && apt-get install -y --no-install-recommends tzdata && rm -rf /var/lib/apt/lists/*
COPY --from=build /app .
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
# Liveness/readiness are served by the app at /health/live and /health/ready; wire them in the orchestrator.
EXPOSE 8080
ENTRYPOINT ["dotnet", "HealthMarket.Api.dll"]
