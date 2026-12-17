#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$PackageVersion
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$runtimePackage = Join-Path $PackageDirectory "Microsoft.WindowsDesktop.App.Runtime.win-x64.$PackageVersion.nupkg"
$workPath = Join-Path ([IO.Path]::GetTempPath()) "private-wpf-smoke-$([Guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($workPath)
try {
    # Keep the consumer independent of this repository's Arcade imports and package feeds.
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <UseWindowsForms>true</UseWindowsForms>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>true</SelfContained>
    <PublishSingleFile>false</PublishSingleFile>
    <RestorePackagesPath>$(MSBuildProjectDirectory)\packages</RestorePackagesPath>
  </PropertyGroup>
  <ItemGroup>
    <KnownFrameworkReference Update="Microsoft.WindowsDesktop.App"
        DefaultRuntimeFrameworkVersion="$(CustomWpfVersion)"
        LatestRuntimeFrameworkVersion="$(CustomWpfVersion)" />
    <FrameworkReference Update="Microsoft.WindowsDesktop.App"
        TargetingPackVersion="$(CustomWpfVersion)"
        RuntimeFrameworkVersion="$(CustomWpfVersion)" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $workPath 'Smoke.csproj')
    @'
<Window x:Class="SmokeWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Private WPF smoke">
  <TextBlock Text="Compiled XAML" />
</Window>
'@ | Set-Content -LiteralPath (Join-Path $workPath 'SmokeWindow.xaml')
    @'
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
public partial class SmokeWindow : Window
{
    [STAThread]
    public static void Main()
    {
        var window = new SmokeWindow();
        window.InitializeComponent();
        if (((TextBlock)window.Content).Text != "Compiled XAML")
            throw new Exception("Compiled XAML did not load.");
        var path = typeof(Window).Assembly.Location;
        if (!Path.GetFullPath(path).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            throw new Exception("WPF was loaded from outside the application.");
        Console.WriteLine(path);
        window.Close();
    }
}
'@ | Set-Content -LiteralPath (Join-Path $workPath 'SmokeWindow.xaml.cs')
    $publish = Join-Path $workPath 'publish'
    $escapedFeed = [Security.SecurityElement]::Escape($PackageDirectory)
    "<configuration><packageSources><clear/><add key=`"private`" value=`"$escapedFeed`"/><add key=`"nuget.org`" value=`"https://api.nuget.org/v3/index.json`"/></packageSources></configuration>" |
        Set-Content -LiteralPath (Join-Path $workPath 'NuGet.config')
    & dotnet restore (Join-Path $workPath 'Smoke.csproj') --configfile (Join-Path $workPath 'NuGet.config') `
        "-p:CustomWpfVersion=$PackageVersion"
    if ($LASTEXITCODE -ne 0) { throw 'Private WPF consumer restore failed.' }
    & dotnet publish (Join-Path $workPath 'Smoke.csproj') -c Release -o $publish --no-restore `
        "-p:CustomWpfVersion=$PackageVersion"
    if ($LASTEXITCODE -ne 0) { throw 'Private WPF consumer restore/build/publish failed.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($runtimePackage)
    try {
        $entry = $zip.GetEntry('data/PrivateWpf.json')
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $provenance = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    }
    finally { $zip.Dispose() }
    foreach ($replacement in $provenance.replacements) {
        $relative = $replacement.path -replace '^runtimes/win-x64/(lib/net11\.0|native)/', ''
        $published = Join-Path $publish $relative.Replace('/', '\')
        if (!(Test-Path -LiteralPath $published) -or
            (Get-FileHash -LiteralPath $published -Algorithm SHA256).Hash -ne $replacement.sha256) {
            throw "Published WPF payload differs from private package: $relative"
        }
    }
    & (Join-Path $publish 'Smoke.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Private WPF runtime/XAML smoke test failed.' }
    Write-Host 'Private WPF consumer compiled, published the expected binaries, and loaded compiled XAML.'
}
finally {
    Remove-Item -LiteralPath $workPath -Recurse -Force
}
