@echo off
rem Builds QuickDeck.exe into the dist folder,
rem with the C# compiler that is included in Windows.
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "OPTS=/nologo /target:winexe /optimize+ /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll"
if not exist dist mkdir dist
"%CSC%" %OPTS% /out:dist\QuickDeck.exe src\QuickDeck.cs
if errorlevel 1 goto failed
echo Done. QuickDeck.exe is in the dist folder.
if not defined CI pause
exit /b 0

:failed
echo.
echo The build failed. If Quick Deck is running from there, right-click it, choose Exit and try again.
if not defined CI pause
exit /b 1
