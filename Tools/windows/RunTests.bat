@echo off
rem Runs all Camera Recorder tests and packs the recordings and logs into results.zip.
rem It starts only RecorderTest.exe from this folder. It writes next to this file, into the test
rem app's own data folder, and short videos into the folders Auto and AutoGpu in your Videos folder.
rem With the option "short" it runs only the tests 3, 5 and 13.
setlocal
cd /d "%~dp0"
if not exist "linear\RecorderTest.exe" (
  echo Please unzip the whole folder first, then start RunTests.bat again.
  pause
  exit /b 1
)
set "DATA=%USERPROFILE%\AppData\LocalLow\DefaultCompany\TestUniversalScreenRecorder"
if exist results rd /s /q results
mkdir results\shots
ver > results\summary.txt
powershell -NoProfile -Command "Get-CimInstance Win32_VideoController | Select-Object Name,DriverVersion | Format-List" >> results\summary.txt
if "%~1"=="short" goto short
echo.
echo  This takes about 23 minutes. A window opens and closes several times.
echo  Tests 4 and 5 record the room with the microphone for about one minute.
echo  Please plug in the charger, set the speakers to half volume, and do not use the PC
echo  until this window says DONE.
echo.
pause
call :run 1_h264_mic_pause   linear 60 "-sscr-record 14 -sscr-audio -sscr-mic -sscr-pause 6.5,2.3"
call :run 2_hevc_mic_pause   linear 60 "-sscr-record 14 -sscr-audio -sscr-mic -sscr-hevc -sscr-pause 6.5,2.3"
set SSCR_ANY_HEVC=1
call :run 3_hevc_any_encoder linear 60 "-sscr-record 10 -sscr-audio -sscr-hevc"
set SSCR_ANY_HEVC=
if exist "%DATA%\Auto" rd /s /q "%DATA%\Auto"
if exist "%DATA%\AutoMic" rd /s /q "%DATA%\AutoMic"
if exist "%DATA%\AutoGpu" rd /s /q "%DATA%\AutoGpu"
call :run 4_example_all      demo   240 "-sscr-demo Auto" shots
call :run 5_example_mic      demo   200 "-sscr-demo AutoMic -sscr-mic"
call :files Auto
call :files AutoMic
call :run 6_gamma_hevc       gamma  40 "-sscr-record 6 -sscr-hevc"
call :run 7_other_gpu_hevc   linear 60 "-sscr-record 8 -sscr-audio -sscr-hevc -force-device-index 1"
set SSCR_SOFTWARE_ENCODER=1
call :run 8_software_encoder linear 40 "-sscr-record 8 -sscr-audio -sscr-hevc"
set SSCR_SOFTWARE_ENCODER=
set SSCR_BFRAMES=1
call :run 9_bframes_hevc     linear 40 "-sscr-record 8 -sscr-audio -sscr-hevc"
set SSCR_BFRAMES=
call :run 10_self_test       linear 90 "-sscr-misuse"
call :run 11_memory          linear 200 "-sscr-cycles 40 -sscr-audio -sscr-mic -sscr-hevc"
call :run 12_ten_minutes     linear 660 "-sscr-record 600 -sscr-audio -sscr-mic -sscr-hevc"
call :run 13_example_other_gpu demo 240 "-sscr-demo AutoGpu -force-device-index 1"
call :files AutoGpu
:pack
if exist results.zip del results.zip
powershell -NoProfile -Command "Compress-Archive -Path 'results' -DestinationPath 'results.zip'"
echo.
if exist results.zip (echo  DONE. Please send back results.zip from this folder.) else (echo  DONE. Please send back the results folder.)
pause
exit /b 0

:short
echo.
echo  This takes about 4 minutes. A window opens and closes three times.
echo  Test 5 comes first and records the microphone for one minute. Please speak now and then
echo  while it runs. The speakers must be audible, so do not use headphones.
echo.
pause
if exist "%DATA%\AutoMic" rd /s /q "%DATA%\AutoMic"
if exist "%DATA%\AutoGpu" rd /s /q "%DATA%\AutoGpu"
call :run 5_example_mic      demo   200 "-sscr-demo AutoMic -sscr-mic"
call :files AutoMic
echo  You can stop speaking.
set SSCR_ANY_HEVC=1
call :run 3_hevc_any_encoder linear 60 "-sscr-record 10 -sscr-audio -sscr-hevc"
set SSCR_ANY_HEVC=
call :run 13_example_other_gpu demo 240 "-sscr-demo AutoGpu -force-device-index 1"
call :files AutoGpu
goto pack

rem :files FOLDER copies the recordings of the example scene to the results.
:files
if exist "%DATA%\%1" xcopy /e /i /q "%DATA%\%1" results\%1 >nul
exit /b 0

rem :run NAME FOLDER SECONDS "OPTIONS" [shots]
:run
echo  Test %1
set "SSCR_LOG=%~dp0results\%1_native.log"
set SHOTS=
if "%5"=="shots" set SHOTS=-sscr-shots "%~dp0results\shots"
start "" "%~dp0%2\RecorderTest.exe" %~4 %SHOTS% -sscr-out "%~dp0results\%1.mp4" -logFile "%~dp0results\%1.log"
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
