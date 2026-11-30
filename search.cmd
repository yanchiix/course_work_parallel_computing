@echo off
rem CLI for the search server, runs in Docker (no .NET needed): search "football match"
rem The server must be running: docker compose up
docker compose --progress quiet -f "%~dp0docker-compose.yml" run --rm --quiet-pull cli %*
exit /b %ERRORLEVEL%
