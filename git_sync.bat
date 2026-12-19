@echo off
setlocal enabledelayedexpansion

:: الانتقال إلى المجلد الذي يوجد فيه ملف الـ bat لضمان عدم العمل في System32
cd /d "%~dp0"

:: منع التشغيل في مجلدات النظام الحساسة
if /i "%cd%"=="C:\Windows\System32" (
    echo [X] ERROR: You cannot run this script in System32!
    echo Please move the project folder to a safe location like Desktop.
    pause
    exit
)

set "GITHUB_USER=benharrat"
set "REPO_NAME=ShareMouse"

:: التأكد من أن المجلد هو مستودع Git
if not exist ".git" (
    echo [!] Initializing Git repository in current folder...
    git init
)

:: التحقق مما إذا كان الـ Remote مضافاً مسبقاً
git remote get-url origin >nul 2>&1
if %errorlevel% neq 0 (
    echo [!] Remote 'origin' not found. Adding it automatically...
    echo [?] Using GitHub User: !GITHUB_USER!
    git remote add origin https://github.com/!GITHUB_USER!/!REPO_NAME!.git
)

set /p commit_msg="Enter Commit Message (Press Enter for default): "
if "!commit_msg!"=="" set commit_msg="Auto-update from !COMPUTERNAME!"

echo.
echo [1/3] Adding changes...
git add .

echo [2/3] Committing changes...
git commit -m "!commit_msg!"

echo [3/3] Pushing to GitHub (Branch: main)...
git branch -M main
git push -u origin main

if %errorlevel% neq 0 (
    echo.
    echo [X] Push failed. 
    echo [!] Tip: If your GitHub username is different from your PC name '%USERNAME%',
    echo please run: git remote set-url origin https://github.com/YOUR_ACTUAL_USERNAME/!REPO_NAME!.git
) else (
    echo.
    echo [OK] Project synced successfully to https://github.com/!GITHUB_USER!/!REPO_NAME!
)

pause
