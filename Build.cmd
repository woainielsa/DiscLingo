@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSCOMPILER=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSCOMPILER%" set "CSCOMPILER=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSCOMPILER%" (
    echo Microsoft .NET Framework 4.8 is required.
    exit /b 1
)
set "CSFLAGS=/nologo /optimize+ /codepage:65001 /platform:anycpu /warn:4 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll"
if not exist bin mkdir bin
"%CSCOMPILER%" %CSFLAGS% /target:winexe /win32icon:assets\disclingo.ico /win32manifest:src\DiscLingo.manifest /out:bin\DiscLingo.exe src\*.cs
if errorlevel 1 exit /b 1
echo Built bin\DiscLingo.exe
if /i "%~1"=="test" goto tests
popd
exit /b 0

:tests
set "TESTRUN=bin\test-%RANDOM%-%RANDOM%"
mkdir "%TESTRUN%" || exit /b 1
"%CSCOMPILER%" %CSFLAGS% /target:exe /main:DiscLingoTests /out:"%TESTRUN%\Tests.exe" src\*.cs tests\*.cs
if errorlevel 1 exit /b 1
"%TESTRUN%\Tests.exe"
set "RESULT=%ERRORLEVEL%"
popd
exit /b %RESULT%
