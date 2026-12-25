@echo off
rem Runs all Camera Recorder tests and packs the recordings and logs into results.zip.
rem It starts only RecorderTest.exe from this folder and writes only next to this file
rem and into the test app's own data folder.
setlocal
cd /d "%~dp0"
if not exist "linear\RecorderTest.exe" (
  echo Please unzip the whole folder first, then start RunTests.bat again.
  pause
  exit /b 1
)
if exist results rd /s /q results
mkdir results
ver > results\summary.txt
echo.
echo  This takes about 9 minutes. A window opens and closes several times.
echo  Please do not use the PC until this window says DONE.
echo.
call :run 1_video_and_sound  linear 60 "-sscr-record 30 -sscr-audio"
call :run 2_pause            linear 40 "-sscr-record 12 -sscr-audio -sscr-pause 4,3"
call :run 3_gamma            gamma  30 "-sscr-record 6"
set SSCR_SOFTWARE_ENCODER=1
call :run 4_software_encoder linear 40 "-sscr-record 10 -sscr-audio"
set SSCR_SOFTWARE_ENCODER=
call :run 5_720p             linear 30 "-sscr-record 6 -sscr-size 1280,720"
call :run 6_self_test        linear 90 "-sscr-misuse"
set SSCR_BFRAMES=1
call :run 7_bframes          linear 40 "-sscr-record 10 -sscr-audio"
set SSCR_BFRAMES=
call :run 9_memory_audio     linear 180 "-sscr-cycles 40 -sscr-audio"
call :run 9_memory_video     linear 180 "-sscr-cycles 40"
set SSCR_SOFTWARE_ENCODER=1
call :run 9_memory_software  linear 180 "-sscr-cycles 40"
set SSCR_SOFTWARE_ENCODER=
call :run 9_memory_idle      linear 100 "-sscr-cycles 20 -sscr-idle"
call :run 8_direct3d12_error linear 30 "-sscr-record 3 -force-d3d12"
if exist results.zip del results.zip
powershell -NoProfile -Command "Compress-Archive -Path 'results' -DestinationPath 'results.zip'"
echo.
if exist results.zip (echo  DONE. Please send back results.zip from this folder.) else (echo  DONE. Please send back the results folder.)
pause
exit /b 0

rem :run NAME FOLDER SECONDS "OPTIONS"
:run
echo  Test %1
set "SSCR_LOG=%~dp0results\%1_native.log"
start "" "%~dp0%2\RecorderTest.exe" %~4 -sscr-out "%~dp0results\%1.mp4" -logFile "%~dp0results\%1.log"
set /a left=%3
:wait
ping -n 2 127.0.0.1 >nul
tasklist /fi "imagename eq RecorderTest.exe" 2>nul | find /i "RecorderTest.exe" >nul
if errorlevel 1 (
  echo %1 finished with %left% seconds left >> results\summary.txt
  exit /b 0
)
set /a left-=1
if %left% gtr 0 goto wait
echo %1 TIMED OUT >> results\summary.txt
taskkill /f /im RecorderTest.exe >nul 2>&1
exit /b 0
