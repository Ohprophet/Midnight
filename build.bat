@echo off
cd /d "%~dp0"
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WM=C:\Windows\System32\WinMetadata
set ICON=
if exist Midnight.ico set ICON=/win32icon:Midnight.ico
%FW%\csc.exe /nologo /target:winexe /optimize /out:Midnight.exe %ICON% ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll ^
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:%FW%\System.Runtime.dll ^
  /r:C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll ^
  /r:%WM%\Windows.Foundation.winmd /r:%WM%\Windows.Media.winmd /r:%WM%\Windows.Graphics.winmd ^
  /r:%WM%\Windows.Storage.winmd /r:%WM%\Windows.Globalization.winmd /r:%WM%\Windows.Security.winmd ^
  Midnight.cs Extras.cs
