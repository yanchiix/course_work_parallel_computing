# Build context: repository root (see docker-compose.yml).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo

COPY Directory.Build.props .editorconfig ./
COPY src/DatasetGenerator/DatasetGenerator.csproj src/DatasetGenerator/
RUN dotnet restore src/DatasetGenerator/DatasetGenerator.csproj

COPY src/DatasetGenerator/ src/DatasetGenerator/
RUN dotnet publish src/DatasetGenerator/DatasetGenerator.csproj \
    --configuration Release \
    --no-restore \
    --output /app

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

COPY --from=build /app ./

# An empty named volume mounted here inherits this ownership, so the non-root user can write to it.
RUN mkdir -p /data/dataset && chown "$APP_UID:$APP_UID" /data/dataset

ENV DATASET_PATH=/data/dataset

USER $APP_UID
ENTRYPOINT ["dotnet", "DatasetGenerator.dll"]
