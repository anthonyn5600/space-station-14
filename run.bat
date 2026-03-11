@echo off
setlocal EnableDelayedExpansion

set "OLLAMA_ARGS="

REM Check if Ollama is running
powershell -NoProfile -Command "try { $r = Invoke-WebRequest -Uri 'http://localhost:11434/api/tags' -UseBasicParsing -TimeoutSec 3; exit 0 } catch { exit 1 }" >nul 2>&1
if not %errorlevel%==0 (
    echo Ollama not detected, skipping LLM setup.
    goto start_server
)

echo Ollama is running. Fetching installed models...
echo.

REM List models and save to temp file
powershell -NoProfile -Command "$r = Invoke-WebRequest -Uri 'http://localhost:11434/api/tags' -UseBasicParsing -TimeoutSec 5; $json = $r.Content | ConvertFrom-Json; $i = 1; foreach ($m in $json.models) { Write-Host \"  [$i] $($m.name)\"; $i++ }; $json.models.name -join ',' | Out-File -Encoding ascii -NoNewline '%TEMP%\ollama_models.txt'"

echo.
set /p "ENABLE_LLM=Enable Ollama LLM for NPC dialogue? (y/n): "
if /i not "!ENABLE_LLM!"=="y" (
    echo Ollama LLM disabled.
    goto start_server
)

set /p "MODEL_CHOICE=Select model number: "

REM Pick the chosen model
powershell -NoProfile -Command "$models = (Get-Content '%TEMP%\ollama_models.txt') -split ','; $idx = [int]'!MODEL_CHOICE!' - 1; if ($idx -ge 0 -and $idx -lt $models.Length) { $models[$idx] | Out-File -Encoding ascii -NoNewline '%TEMP%\ollama_pick.txt' } else { Write-Host 'Invalid selection'; exit 1 }"
if not %errorlevel%==0 (
    echo Skipping Ollama integration.
    goto start_server
)

for /f "usebackq delims=" %%M in ("%TEMP%\ollama_pick.txt") do set "PICKED_MODEL=%%M"
echo Using model: !PICKED_MODEL!
set "OLLAMA_ARGS=--cvar npc.llm_enabled=true --cvar npc.llm_model=!PICKED_MODEL!"

:start_server
echo.
echo Starting server...
start "SS14 Server" dotnet run --project Content.Server -- %OLLAMA_ARGS%

echo Waiting for server to be ready...
set /a TIMEOUT=120
set /a ELAPSED=0

:poll
if %ELAPSED% geq %TIMEOUT% (
    echo ERROR: Server did not become ready within %TIMEOUT% seconds.
    pause
    exit /b 1
)
powershell -NoProfile -Command "try { $r = Invoke-WebRequest -Uri 'http://localhost:1212/status' -UseBasicParsing -TimeoutSec 2; exit 0 } catch { exit 1 }" >nul 2>&1
if %errorlevel%==0 goto ready
set /a ELAPSED+=2
timeout /t 2 /nobreak >nul
goto poll

:ready
echo Server is ready! Launching client...
dotnet run --project Content.Client
pause
