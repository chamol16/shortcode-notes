@echo off
rem Builds ShortcodeNotes.exe with the C# compiler that ships with Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /out:"%~dp0ShortcodeNotes.exe" "%~dp0*.cs"
