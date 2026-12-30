@echo off
rem TgDisk real test: bir bosishda agentni tayyor ko'rsatma bilan ochadi. Agent ruxsat so'raganda siz tasdiqlaysiz.
cd /d "%~dp0.."
git pull origin claude/brave-pasteur-5b2bsq || goto :err
set "CLAUDE=%USERPROFILE%\.local\bin\claude.exe"
if not exist "%CLAUDE%" set "CLAUDE=claude"
"%CLAUDE%" "docs/AGENT_PROMPT.md faylini o'qi va undagi ko'rsatmalarni to'liq bajar."
pause
exit /b 0
:err
echo git pull xato berdi.
pause
exit /b 1
