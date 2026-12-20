@echo off
rem Local preview server for this static site.
rem Opening index.html by double-click uses file://, where browsers block
rem fetch('assets/data/apps.json') by CORS - the page would silently show the
rem built-in fallback list instead of your config. Use this instead.
setlocal
set "PORT=8080"
cd /d "%~dp0.."

echo Starting local preview: http://127.0.0.1:%PORT%/
echo Keep this window open while browsing. Close it to stop the server.
start "" "http://127.0.0.1:%PORT%/"

where py.exe >nul 2>nul
if %errorlevel%==0 (
    py -3 -m http.server %PORT%
    goto :end
)

where python.exe >nul 2>nul
if %errorlevel%==0 (
    python -m http.server %PORT%
    goto :end
)

echo [ERROR] Python not found. Install Python 3, or use any static file server
echo          (VS Code Live Server, npx serve, etc.) in this folder.
pause

:end
