@echo off
rem Збирання MyLauncher у Windows. Потрібні: Python 3.10+ та Inno Setup 6.
cd /d "%~dp0"
py -3 -m venv .venv || goto :error
call .venv\Scripts\activate.bat || goto :error
python -m pip install -r requirements.txt "pyinstaller>=6" || goto :error
python -m unittest discover tests || goto :error
pyinstaller --noconfirm --clean MyLauncher.spec || goto :error
start /wait "" dist\MyLauncher\MyLauncher.exe --selftest
if errorlevel 1 (type selftest.log & goto :error)
set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (echo Inno Setup 6 not found: https://jrsoftware.org/isdl.php & goto :error)
"%ISCC%" installer\MyLauncher.iss || goto :error
echo.
echo OK: dist\MyLauncher\MyLauncher.exe  and  "release\MyLauncher Setup.exe"
pause
exit /b 0
:error
echo BUILD FAILED
pause
exit /b 1
