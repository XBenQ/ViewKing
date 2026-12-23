@echo off
setlocal
set "FX=C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
set "WPF=%FX%\WPF"
set "SRC=src\FolderGalleryFx"

if not exist "%FX%\csc.exe" (
  echo [ERROR] .NET Framework 4.8 compiler not found at %FX%\csc.exe
  exit /b 1
)

powershell -NoProfile -Command "$in=[IO.File]::ReadAllBytes('%SRC%\wwwroot\index.html'); $out=[IO.File]::Create('%SRC%\index.html.gz'); $gz=New-Object IO.Compression.GZipStream($out,[IO.Compression.CompressionLevel]::Optimal); $gz.Write($in,0,$in.Length); $gz.Close(); $out.Close();"
if errorlevel 1 exit /b 1

"%FX%\csc.exe" /nologo /target:winexe /optimize+ /platform:anycpu ^
  /win32icon:"%SRC%\app.ico" ^
  /out:"ViewKing.exe" ^
  /resource:"%SRC%\index.html.gz,FolderGallery.index.html.gz" ^
  /resource:"%SRC%\app.ico,FolderGallery.app.ico" ^
  /r:"%FX%\System.Drawing.dll" ^
  /r:"%FX%\System.Windows.Forms.dll" ^
  /r:"%FX%\System.Web.Extensions.dll" ^
  /r:"%FX%\System.IO.Compression.dll" ^
  /r:"%FX%\Microsoft.VisualBasic.dll" ^
  /r:"%WPF%\PresentationCore.dll" ^
  /r:"%WPF%\WindowsBase.dll" ^
  /r:"%WPF%\PresentationFramework.dll" ^
  /r:"%FX%\System.Xaml.dll" ^
  "%SRC%\GalleryModels.cs" "%SRC%\ThumbnailService.cs" "%SRC%\GalleryEngine.cs" "%SRC%\Program.cs"

if errorlevel 1 exit /b 1
echo [OK] Built ViewKing.exe
