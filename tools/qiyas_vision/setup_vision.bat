@echo off
setlocal
cd /d "%~dp0"

echo ============================================================
echo   Qiyas Studio - Python Vision Environment Setup (v0.3)
echo ============================================================
echo.

where uv >nul 2>nul
if %errorlevel%==0 (
    echo [1/2] Creating virtual environment with uv...
    uv venv .venv --python 3.12
    if errorlevel 1 uv venv .venv
    echo [2/2] Installing Python Vision packages...
    uv pip install --python .venv\Scripts\python.exe -r requirements.txt
) else (
    where python >nul 2>nul
    if errorlevel 1 (
        echo ERROR: Python 3.10+ was not found on PATH.
        echo Please install Python from https://www.python.org/downloads/
        pause
        exit /b 1
    )
    echo [1/2] Creating virtual environment with python -m venv...
    python -m venv .venv
    echo [2/2] Installing Python Vision packages...
    .venv\Scripts\python.exe -m pip install --upgrade pip
    .venv\Scripts\python.exe -m pip install -r requirements.txt
)

if errorlevel 1 (
    echo.
    echo Setup failed. Please check the output above.
    pause
    exit /b 1
)

echo.
echo Verifying Qiyas Vision engine...
.venv\Scripts\python.exe qiyas_vision.py --check
echo.
echo Setup complete! You can now launch QiyasStudio.exe.
pause
