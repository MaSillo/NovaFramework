@echo off
setlocal
call "%~dp0Build-NovaDataTool.bat"
if errorlevel 1 exit /b 1

rem The Unicode file name supplies the command, independent of cmd.exe's code page.
if not "%~1"=="" goto custom
"%~dp0bin\NovaDataTool.exe" "%~n0" --list-file "%~dp0client_csv_list_csharp.txt" --code-out "%~dp0..\..\Assets\Nova\Runtime\Business\Generated\ConfigTables" --data-out "%~dp0..\..\Assets\Resources\Nova\ConfigTables" --filter c --unique-index-tables AppSetting
exit /b %errorlevel%

:custom
"%~dp0bin\NovaDataTool.exe" "%~n0" %*
exit /b %errorlevel%
