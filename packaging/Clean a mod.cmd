@echo off
setlocal
rem Clean a mod: drop ONE plugin (.esm, .esp, .esl) or ONE mod zip on this file.
rem It runs "sf-mod-check.exe clean" on it, writes the cleaned copy and the report
rem beside the input (or into your Documents folder\sf-mod-check cleaned when the
rem input is in the game's Data folder), and opens clean-report.html.
rem Nothing is changed in place and nothing is sent anywhere: the tool makes no network calls.
rem Every way out is a plain "exit" that closes the window, never a return to the caller: Windows quotes a
rem dropped name only when it has a space, so the part of a name after an ampersand would otherwise run as
rem a command once this file ends.
set "EXE=%~dp0sf-mod-check.exe"
if not exist "%EXE%" (
  echo sf-mod-check.exe is not beside this file. Keep both files in the same folder.
  goto :fail
)
if "%~1"=="" (
  echo Drop one plugin or one mod zip on this file to clean it.
  goto :fail
)
if not "%~2"=="" (
  echo Please drop only one file at a time. You dropped more than one.
  goto :fail
)
if not exist "%~1" (
  echo Cannot find "%~1".
  goto :fail
)
rem The tool writes UTF-8. Code page 65001 lets this window read the report path back from it when the
rem path has letters outside plain ASCII (a Windows user name like Jose with an accent).
chcp 65001 >nul
set "OUT=%TEMP%\sf-mod-check-clean-%RANDOM%.txt"
"%EXE%" clean "%~1" > "%OUT%"
set "RC=%ERRORLEVEL%"
type "%OUT%"
set "REST="
for /f "usebackq tokens=1* delims= " %%a in (`findstr /b /c:"report: " "%OUT%"`) do set "REST=%%b"
del "%OUT%" >nul 2>&1
if not "%RC%"=="0" (
  echo.
  echo sf-mod-check stopped with code %RC%. Read the lines above.
)
if not defined REST goto :opened
set "REST=%REST:.html (and=.html|%"
for /f "delims=|" %%p in ("%REST%") do start "" "%%p"
:opened
if not "%RC%"=="0" goto :fail
echo.
pause
exit 0
:fail
echo.
pause
exit 1
