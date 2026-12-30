@setlocal
@set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
@cd /d "%~dp0"
@"%FW%\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:WheelGesture.exe /win32manifest:app.manifest /resource:Flyout.xaml,Flyout.xaml /lib:"%FW%\WPF" /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:"%FW%\System.Xaml.dll" WheelGesture.cs Flyout.cs
