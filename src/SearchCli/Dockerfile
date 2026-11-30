# Build context: repository root (see docker-compose.yml).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo

COPY Directory.Build.props .editorconfig ./
COPY src/SearchCli/SearchCli.csproj src/SearchCli/
RUN dotnet restore src/SearchCli/SearchCli.csproj

COPY src/SearchCli/ src/SearchCli/
RUN dotnet publish src/SearchCli/SearchCli.csproj \
    --configuration Release \
    --no-restore \
    --output /app

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

COPY --from=build /app ./

USER $APP_UID
ENTRYPOINT ["dotnet", "SearchCli.dll"]
