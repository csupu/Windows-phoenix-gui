@echo off
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo C# compiler not found: %CSC%
  exit /b 1
)
"%CSC%" /nologo /optimize+ /warn:4 /out:"%~dp0PhoenixEvalPatch.exe" "%~dp0PhoenixEvalPatch.cs"
if errorlevel 1 exit /b 1
"%CSC%" /nologo /optimize+ /warn:4 /main:PhoenixReady /out:"%~dp0PhoenixReady.exe" "%~dp0PhoenixReady.cs" "%~dp0PhoenixEvalPatch.cs"
if errorlevel 1 exit /b 1
echo Built PhoenixEvalPatch.exe and PhoenixReady.exe
