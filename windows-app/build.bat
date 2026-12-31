@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo C# compiler not found: %CSC%
  exit /b 1
)
set "OPTS=/nologo /optimize+ /warn:4 /platform:x64 /r:System.Web.Extensions.dll"
if not exist dist mkdir dist
"%CSC%" %OPTS% /target:exe /main:Tests /out:dist\Tests.exe src\*.cs tests\Tests.cs || exit /b 1
"%~dp0dist\Tests.exe" || exit /b 1
"%CSC%" %OPTS% /target:exe /main:RealBuild /out:dist\RealBuild.exe src\*.cs tests\RealBuild.cs || exit /b 1
"%CSC%" %OPTS% /target:winexe /win32icon:src\app.ico /win32manifest:src\app.manifest /out:dist\PhoenixReadyApp.exe src\*.cs || exit /b 1
echo Built dist\PhoenixReadyApp.exe
