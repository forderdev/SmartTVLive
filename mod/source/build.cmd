@echo off
rem Builds Runtime\yt-dlp.exe with the C# compiler that is part of Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /warn:4 /out:..\Runtime\yt-dlp.exe /r:System.Web.Extensions.dll *.cs
