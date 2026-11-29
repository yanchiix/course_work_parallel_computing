# Build context: repository root (see docker-compose.yml).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo

COPY Directory.Build.props .editorconfig ./
COPY src/SearchServer/SearchServer.csproj src/SearchServer/
RUN dotnet restore src/SearchServer/SearchServer.csproj

COPY src/SearchServer/ src/SearchServer/
RUN dotnet publish src/SearchServer/SearchServer.csproj \
    --configuration Release \
    --no-restore \
    --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app ./

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

USER $APP_UID
ENTRYPOINT ["dotnet", "SearchServer.dll"]
