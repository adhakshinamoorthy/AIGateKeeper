FROM node:24-alpine AS web
WORKDIR /src/frontend
COPY frontend/package*.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY backend/AIGateKeeper.Api/AIGateKeeper.Api.csproj backend/AIGateKeeper.Api/
RUN dotnet restore backend/AIGateKeeper.Api/AIGateKeeper.Api.csproj
COPY backend/AIGateKeeper.Api/ backend/AIGateKeeper.Api/
COPY --from=web /src/backend/AIGateKeeper.Api/wwwroot backend/AIGateKeeper.Api/wwwroot
RUN dotnet publish backend/AIGateKeeper.Api/AIGateKeeper.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
WORKDIR /app
RUN addgroup -S app && adduser -S app -G app
COPY --from=build --chown=app:app /app .
USER app
ENV ASPNETCORE_URLS=http://+:8080 ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=10s --retries=3 CMD wget -q -O - http://127.0.0.1:8080/health/live || exit 1
ENTRYPOINT ["dotnet","AIGateKeeper.Api.dll"]
