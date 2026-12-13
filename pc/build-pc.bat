@echo off
REM HangHid PC program forditasa egyetlen .exe fajlba (nem kell hozza kulon .NET telepites a futtatashoz).
REM Forditashoz kell: .NET 8 SDK  ->  https://dotnet.microsoft.com/download/dotnet/8.0
cd /d "%~dp0"
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
if errorlevel 1 (
  echo.
  echo Forditas sikertelen.
  pause
  exit /b 1
)
echo.
echo Kesz: publish\HangHid.exe
pause
