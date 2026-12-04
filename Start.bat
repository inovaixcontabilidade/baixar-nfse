@echo off
setlocal
cd /d "%~dp0"
if not exist "NfsePainel.exe" (
  echo NfsePainel.exe nao foi encontrado nesta pasta.
  pause
  exit /b 1
)
start "Painel NFS-e local" "%~dp0NfsePainel.exe"
