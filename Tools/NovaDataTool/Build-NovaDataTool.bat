@echo off
setlocal
set "ROOT=%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework C# compiler was not found.
  exit /b 1
)
if not exist "%ROOT%bin" mkdir "%ROOT%bin"
copy /Y "%ROOT%lib\ExcelDataReader.dll" "%ROOT%bin\ExcelDataReader.dll" >nul
if errorlevel 1 exit /b 1
"%CSC%" /nologo /optimize+ /target:exe /reference:System.Data.dll /reference:"%ROOT%lib\ExcelDataReader.dll" /out:"%ROOT%bin\NovaDataTool.exe" "%ROOT%Program.cs" "%ROOT%WorkbookInput.cs"
if errorlevel 1 exit /b %errorlevel%
echo Built %ROOT%bin\NovaDataTool.exe
exit /b 0
