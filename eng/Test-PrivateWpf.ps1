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
    <UseIJWHost>true</UseIJWHost>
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
using System.Reflection;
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
        // Resolve all types in both assemblies, including implementations of shared OLE interfaces.
        Assembly.Load("PresentationCore").GetTypes();
        Assembly.Load("System.Windows.Forms").GetTypes();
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
    $hostSource = & dotnet msbuild (Join-Path $workPath 'Smoke.csproj') -nologo -v:quiet `
        -t:_GetIjwHostPaths -getProperty:IjwHostSourcePath "-p:CustomWpfVersion=$PackageVersion"
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the SDK C++/CLI host.' }
    $hostSource = "$hostSource".Trim()
    if (!(Test-Path -LiteralPath $hostSource)) { throw "SDK C++/CLI host not found: $hostSource" }
    $hostHash = (Get-FileHash -LiteralPath $hostSource -Algorithm SHA256).Hash
    $zip = [IO.Compression.ZipFile]::OpenRead($runtimePackage)
    try {
        $hostEntry = $zip.GetEntry('runtimes/win-x64/native/ijwhost.dll')
        $stream = $hostEntry.Open()
        try { $packHostHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
    }
    finally { $zip.Dispose() }
    if ($hostHash -ne $packHostHash) {
        throw "Baseline ijwhost.dll differs from the SDK-selected host ($hostSource). Use an SDK/host pack aligned with the baseline before publishing C++/CLI consumers."
    }
    & dotnet publish (Join-Path $workPath 'Smoke.csproj') -c Release -o $publish --no-restore `
        "-p:CustomWpfVersion=$PackageVersion"
    if ($LASTEXITCODE -ne 0) { throw 'Private WPF consumer restore/build/publish failed.' }
    if ((Get-FileHash -LiteralPath (Join-Path $publish 'ijwhost.dll') -Algorithm SHA256).Hash -ne $hostHash) {
        throw 'Published ijwhost.dll differs from the aligned baseline and SDK hosts.'
    }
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
    if ($LASTEXITCODE -ne 0) { throw 'Private Desktop runtime reflection/XAML smoke test failed.' }
    Write-Host 'Private Desktop consumer verified published binaries, the SDK host, WPF and WinForms type loading, and compiled XAML.'
}
finally {
    Remove-Item -LiteralPath $workPath -Recurse -Force
}
