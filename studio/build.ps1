$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
 $fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
 $refs=@('System.Web.Extensions','System.Windows.Forms','System.Drawing','System.Xaml','System.Net.Http') | ForEach-Object {"/r:$_.dll"}
 $refs+=@('PresentationCore','PresentationFramework','WindowsBase','WindowsFormsIntegration') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
 & "$fx\csc.exe" /nologo /unsafe /r:System.Security.dll /platform:x64 /codepage:65001 /optimize+ /target:winexe /out:SelfStream.exe /resource:Studio.xaml,Studio.xaml @refs Native.cs Engine.cs Room.cs Lan.cs Seal.cs Cast.cs Studio.cs
 if ($LASTEXITCODE) {throw "Compile failed"}
}finally{Pop-Location}
