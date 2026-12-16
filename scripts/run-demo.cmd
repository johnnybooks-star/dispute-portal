@echo off
setlocal
title Dispute Portal demo
rem Builds and starts the one-container demo on Windows, the same as the README's docker build and docker run.
rem Double-click it, or run it from any folder. It needs Docker Desktop; it starts it and waits if it isn't running.
rem Leave this window open while you use the app. Close it, or press Ctrl+C, to stop.

rem The repository root is the folder above this script.
cd /d "%~dp0.."

echo.
echo [1/3] Checking that Docker is running...
docker version >nul 2>&1
if not errorlevel 1 goto docker_ready
if exist "%ProgramFiles%\Docker\Docker\Docker Desktop.exe" (
  echo Starting Docker Desktop. The first start can take a few minutes...
  start "" "%ProgramFiles%\Docker\Docker\Docker Desktop.exe"
)
rem Wait up to five minutes for the engine.
for /l %%i in (1,1,60) do (
  timeout /t 5 /nobreak >nul
  docker version >nul 2>&1 && goto docker_ready
)
echo Docker is not running. Install Docker Desktop (with WSL 2), start it, then run this again.
pause
exit /b 1
:docker_ready

echo [2/3] Building the demo image. The first time takes several minutes...
docker build -t dispute-portal .
if errorlevel 1 (
  echo The build failed. The messages above say why.
  pause
  exit /b 1
)

rem An earlier demo still running would hold port 8080, so stop it first. Only the container this script names is
rem touched; anything else using the port is left alone, and docker run then says the port is taken.
docker rm -f dispute-portal-demo >nul 2>&1
rem A demo started before containers were named is found by the label only the demo image carries.
for /f %%c in ('docker ps -q --filter "label=org.opencontainers.image.description=Dispute Portal demo: fictional data, not a Capitec product"') do docker stop %%c >nul

echo [3/3] Starting the demo. Your browser opens http://localhost:8080 in about 20 seconds.
start "" /min cmd /c "timeout /t 20 >nul & start http://localhost:8080"
docker run --rm --name dispute-portal-demo -p 127.0.0.1:8080:8080 dispute-portal
echo.
echo The demo has stopped.
pause
