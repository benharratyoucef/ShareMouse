@echo off
setlocal
cd /d "%~dp0"

echo [1/2] Starting file server for downloading...
echo [!] الحاسوب الثاني يمكنه تحميل الملف عبر الرابط:
echo     http://%COMPUTERNAME%:8080/ShareMouseApp.exe
echo.
start "" powershell -Command "Add-Type -AssemblyName System.Web; $server = [System.Net.HttpListener]::new(); $server.Prefixes.Add('http://+:8080/'); $server.Start(); while($server.IsListening) { $ctx = $server.GetContext(); $file = 'bin\Release\net8.0-windows\win-x64\publish\ShareMouseApp.exe'; if(Test-Path $file) { $bytes = [System.IO.File]::ReadAllBytes($file); $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length); } $ctx.Response.Close(); }"

echo [2/2] Launching ShareMouseApp...
start "" "bin\Release\net8.0-windows\win-x64\publish\ShareMouseApp.exe"

echo.
echo [OK] البرنامج يعمل ومشاركة الملف جاهزة.
echo يمكنك الآن الذهاب للحاسوب الثاني وفتح الرابط في المتصفح.
pause
