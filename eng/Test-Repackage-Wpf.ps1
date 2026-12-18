#Requires -Version 7.0
<#
.SYNOPSIS
Exercises repackaging with a synthetic transport layout made from official packs.
This tests the packager, not the WPF source build.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaselinePackageDirectory,
    [string]$BaselineVersion = '11.0.1'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$BaselinePackageDirectory = (Resolve-Path -LiteralPath $BaselinePackageDirectory).Path
$workPath = Join-Path ([IO.Path]::GetTempPath()) "private-wpf-tests-$([Guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($workPath)
$packager = Join-Path $PSScriptRoot 'Repackage-Wpf.ps1'

function Assert([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

function Expect-Failure([scriptblock]$Action, [string]$Pattern) {
    try { & $Action } catch {
        if ($_.Exception.Message -notlike $Pattern) { throw }
        return
    }
    throw "Expected failure: $Pattern"
}

try {
    $ref = Join-Path $workPath 'refpack'
    $runtime = Join-Path $workPath 'runtimepack'
    [IO.Compression.ZipFile]::ExtractToDirectory(
        (Join-Path $BaselinePackageDirectory "Microsoft.WindowsDesktop.App.Ref.$BaselineVersion.nupkg"), $ref)
    [IO.Compression.ZipFile]::ExtractToDirectory(
        (Join-Path $BaselinePackageDirectory "Microsoft.WindowsDesktop.App.Runtime.win-x64.$BaselineVersion.nupkg"), $runtime)
    $layout = Join-Path $workPath 'transport'
    $refs = Join-Path $layout 'ref\net11.0'
    $libs = Join-Path $layout 'lib\net11.0'
    $native = Join-Path $layout 'runtimes\win-x64\native'
    foreach ($directory in @($refs, $libs, $native)) { [void][IO.Directory]::CreateDirectory($directory) }
    [xml]$shipping = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WpfArcadeSdk\tools\ShippingProjects.props') -Raw
    $names = $shipping.SelectSingleNode('/Project/PropertyGroup/ExternalHandCraftedReferenceProjects').InnerText -split ';' |
        ForEach-Object { $_.Trim() -replace '-ref$', '' } | Where-Object { $_ }
    foreach ($name in $names) {
        if ($name -eq 'PresentationFramework.Fluent') { continue }
        $reference = Join-Path $ref "ref\net11.0\$name.dll"
        Copy-Item -LiteralPath $reference -Destination $refs
    }
    $ownedNames = @($names) + @('DirectWriteForwarder')
    $runtimeLib = Join-Path $runtime 'runtimes\win-x64\lib\net11.0'
    $winFormsNames = @('System.Private.Windows.Core', 'System.Windows.Forms')
    $winFormsVersion = "$BaselineVersion-fixture"
    $packageCache = Join-Path $workPath 'packages'
    $winFormsPath = "microsoft.private.winforms/$winFormsVersion"
    $winForms = Join-Path $packageCache $winFormsPath.Replace('/', '\')
    [void][IO.Directory]::CreateDirectory((Join-Path $winForms 'ref\net11.0'))
    $winFormsFiles = @(
        foreach ($name in $winFormsNames) {
            $relative = "ref/net11.0/$name.dll"
            Copy-Item -LiteralPath (Join-Path $ref $relative) -Destination (Join-Path $winForms $relative)
            $relative
        }
    )
    foreach ($file in Get-ChildItem $runtimeLib -Recurse -Filter '*.dll') {
        $owner = $file.BaseName -replace '\.resources$', ''
        $relative = [IO.Path]::GetRelativePath($runtimeLib, $file.FullName)
        if ($owner -in $ownedNames) {
            $destination = Join-Path $libs $relative
            [void][IO.Directory]::CreateDirectory((Split-Path $destination))
            Copy-Item -LiteralPath $file.FullName -Destination $destination
        } elseif ($owner -in $winFormsNames) {
            $transportRelative = "lib/net11.0/$($relative.Replace('\', '/'))"
            $destination = Join-Path $winForms $transportRelative
            [void][IO.Directory]::CreateDirectory((Split-Path $destination))
            Copy-Item -LiteralPath $file.FullName -Destination $destination
            $winFormsFiles += $transportRelative
        }
    }
    $assetsPath = Join-Path $workPath 'project.assets.json'
    @{
        libraries = @{ "Microsoft.Private.WinForms/$winFormsVersion" = @{ path = $winFormsPath; files = $winFormsFiles } }
        packageFolders = @{ $packageCache = @{} }
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $assetsPath
    Copy-Item (Join-Path $runtime 'runtimes\win-x64\native\*.dll') $native
    $probe = Join-Path $workPath 'probe'
    [void][IO.Directory]::CreateDirectory($probe)
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><AssemblyName>PrivateWpf.ApiProbe</AssemblyName></PropertyGroup></Project>' |
        Set-Content (Join-Path $probe 'Probe.csproj')
    'namespace PrivateWpf { public static class ApiProbe { public static string AddedApi() => "private-api"; } }' |
        Set-Content (Join-Path $probe 'ApiProbe.cs')
    & dotnet build (Join-Path $probe 'Probe.csproj') -o (Join-Path $probe 'output') --source 'https://api.nuget.org/v3/index.json'
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the new-API test fixture.' }
    Copy-Item (Join-Path $probe 'output\PrivateWpf.ApiProbe.dll') $libs
    Copy-Item (Join-Path $libs 'PrivateWpf.ApiProbe.dll') $refs
    $version = "11.0.2-zhuman.test.$([Guid]::NewGuid().ToString('N'))"
    $arguments = @{
        BaselineVersion = $BaselineVersion
        PackageVersion = $version
        BaselinePackageDirectory = $BaselinePackageDirectory
        WpfArtifactsPath = $layout
        PresentationCoreAssetsPath = $assetsPath
        OutputPath = Join-Path $workPath 'feed'
    }
    $missingRef = Join-Path $refs 'PresentationCore.dll'
    Move-Item $missingRef "$missingRef.bak"
    Expect-Failure { & $packager @arguments } '*missing reference or implementation for PresentationCore*'
    Move-Item "$missingRef.bak" $missingRef

    Move-Item $missingRef "$missingRef.bak"
    Copy-Item (Join-Path $refs 'WindowsBase.dll') $missingRef
    Expect-Failure { & $packager @arguments } '*Assembly identity differs from baseline*'
    Remove-Item $missingRef
    Move-Item "$missingRef.bak" $missingRef

    $satellite = Get-ChildItem $libs -Recurse -Filter 'PresentationCore.resources.dll' | Select-Object -First 1
    Move-Item $satellite.FullName "$($satellite.FullName).bak"
    Expect-Failure { & $packager @arguments } '*Missing locally built satellite resource*'
    Move-Item "$($satellite.FullName).bak" $satellite.FullName

    $nativeFile = Join-Path $native 'wpfgfx_cor3.dll'
    Move-Item $nativeFile "$nativeFile.bak"
    Copy-Item (Join-Path $refs 'PresentationCore.dll') $nativeFile
    Expect-Failure { & $packager @arguments } '*Wrong native architecture*'
    Remove-Item $nativeFile
    Move-Item "$nativeFile.bak" $nativeFile

    $winFormsCore = Join-Path $winForms 'lib\net11.0\System.Private.Windows.Core.dll'
    Move-Item -LiteralPath $winFormsCore -Destination "$winFormsCore.bak"
    Expect-Failure { & $packager @arguments } '*Restored WinForms transport file is missing:*System.Private.Windows.Core.dll*'
    Move-Item -LiteralPath "$winFormsCore.bak" -Destination $winFormsCore
    Assert (!(Test-Path $arguments.OutputPath)) 'Failed packaging must not emit success-shaped output.'

    $hostFile = Join-Path $native 'ijwhost.dll'
    Copy-Item $nativeFile $hostFile -Force
    & $packager @arguments
    Expect-Failure { & $packager @arguments } '*Package already exists*'
    $sharedReference = "Microsoft.WindowsDesktop.App.Ref.$version.nupkg"
    $reuseFeed = Join-Path $workPath 'reuse-feed'
    [void][IO.Directory]::CreateDirectory($reuseFeed)
    Copy-Item (Join-Path $arguments.OutputPath $sharedReference) $reuseFeed
    $arguments.OutputPath = $reuseFeed
    $apiReference = Join-Path $refs 'PrivateWpf.ApiProbe.dll'
    Move-Item $apiReference "$apiReference.bak"
    Copy-Item (Join-Path $refs 'WindowsBase.dll') $apiReference
    Expect-Failure { & $packager @arguments } '*Reference assembly differs across architectures*'
    Remove-Item $apiReference
    Move-Item "$apiReference.bak" $apiReference
    Remove-Item $hostFile
    & $packager @arguments
    $originalResult = Join-Path $workPath 'original-result'
    [IO.Compression.ZipFile]::ExtractToDirectory(
        (Join-Path $workPath "feed\Microsoft.WindowsDesktop.App.Runtime.win-x64.$version.nupkg"), $originalResult)
    $hostRelativePath = 'runtimes\win-x64\native\ijwhost.dll'
    $stockHostHash = (Get-FileHash (Join-Path $runtime $hostRelativePath)).Hash
    Assert ((Get-FileHash (Join-Path $originalResult $hostRelativePath)).Hash -eq $stockHostHash) `
        'Staged ijwhost.dll replaced the baseline host.'
    $unpacked = Join-Path $workPath 'result'
    [IO.Compression.ZipFile]::ExtractToDirectory(
        (Join-Path $arguments.OutputPath "Microsoft.WindowsDesktop.App.Runtime.win-x64.$version.nupkg"), $unpacked)
    Assert (!(Test-Path (Join-Path $unpacked '.signature.p7s'))) 'Invalidated NuGet signature was retained.'
    $systemEventsPath = 'runtimes\win-x64\lib\net11.0\Microsoft.Win32.SystemEvents.dll'
    Assert ((Get-FileHash (Join-Path $runtime $systemEventsPath)).Hash -eq (Get-FileHash (Join-Path $unpacked $systemEventsPath)).Hash) `
        'A baseline assembly outside the WinForms transport changed.'
    Assert ((Get-FileHash (Join-Path $unpacked $hostRelativePath)).Hash -eq $stockHostHash) `
        'Baseline ijwhost.dll was not retained when absent from the transport.'
    [xml]$manifest = Get-Content (Join-Path $unpacked 'data\RuntimeList.xml') -Raw
    [xml]$stockManifest = Get-Content (Join-Path $runtime 'data\RuntimeList.xml') -Raw
    $hostEntry = $manifest.FileList.File | Where-Object { $_.Path -ieq $hostRelativePath.Replace('\', '/') }
    $stockHostEntry = $stockManifest.FileList.File | Where-Object { $_.Path -ieq $hostRelativePath.Replace('\', '/') }
    Assert ($hostEntry.OuterXml -eq $stockHostEntry.OuterXml) 'Baseline host manifest entry changed.'
    $entry = @($manifest.FileList.File | Where-Object { $_.GetAttribute('AssemblyName') -eq 'PrivateWpf.ApiProbe' })
    Assert ($entry.Count -eq 1 -and $entry[0].Profile -eq 'WPF') 'New assembly is missing its WPF manifest entry.'
    $provenance = Get-Content (Join-Path $unpacked 'data\PrivateWpf.json') -Raw | ConvertFrom-Json
    Assert ($provenance.packageVersion -eq $version) 'Private version missing from provenance.'
    Assert ($provenance.winFormsTransportVersion -eq $winFormsVersion) 'WinForms transport version missing from provenance.'
    foreach ($file in $winFormsFiles | Where-Object { $_ -like 'lib/*' }) {
        $replacement = $provenance.replacements | Where-Object { $_.path -eq "runtimes/win-x64/$file" }
        Assert ($replacement.sha256 -eq (Get-FileHash -LiteralPath (Join-Path $winForms $file)).Hash) `
            "Runtime pack did not use the restored WinForms transport for $file."
    }
    Assert (@($provenance.replacements | Where-Object { $_.path -ilike '*/ijwhost.dll' }).Count -eq 0) `
        'Baseline host was recorded as a WPF replacement.'
    foreach ($replacement in $provenance.replacements) {
        Assert ((Get-FileHash (Join-Path $unpacked $replacement.path.Replace('/', '\'))).Hash -eq $replacement.sha256) `
            "Provenance hash mismatch for $($replacement.path)."
    }
    & (Join-Path $PSScriptRoot 'Test-PrivateWpf.ps1') -PackageDirectory $arguments.OutputPath -PackageVersion $version

    # Compile a new public API through the SDK-resolved private reference pack.
    $consumer = Join-Path $workPath 'api-consumer'
    [void][IO.Directory]::CreateDirectory($consumer)
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>true</SelfContained>
    <RestorePackagesPath>$(MSBuildProjectDirectory)\packages</RestorePackagesPath>
  </PropertyGroup>
  <ItemGroup>
    <KnownFrameworkReference Update="Microsoft.WindowsDesktop.App"
        DefaultRuntimeFrameworkVersion="$(CustomWpfVersion)"
        LatestRuntimeFrameworkVersion="$(CustomWpfVersion)" />
    <FrameworkReference Update="Microsoft.WindowsDesktop.App.WPF"
        TargetingPackVersion="$(CustomWpfVersion)"
        RuntimeFrameworkVersion="$(CustomWpfVersion)" />
  </ItemGroup>
</Project>
'@ | Set-Content (Join-Path $consumer 'ApiConsumer.csproj')
    'public class Consumer { public static void Main() { if (PrivateWpf.ApiProbe.AddedApi() != "private-api") throw new System.Exception("Private API failed."); } }' |
        Set-Content (Join-Path $consumer 'Consumer.cs')
    $escapedFeed = [Security.SecurityElement]::Escape($arguments.OutputPath)
    "<configuration><packageSources><clear/><add key=`"private`" value=`"$escapedFeed`"/><add key=`"nuget.org`" value=`"https://api.nuget.org/v3/index.json`"/></packageSources></configuration>" |
        Set-Content (Join-Path $consumer 'NuGet.config')
    & dotnet restore (Join-Path $consumer 'ApiConsumer.csproj') --configfile (Join-Path $consumer 'NuGet.config') "-p:CustomWpfVersion=$version"
    if ($LASTEXITCODE -ne 0) { throw 'New-API consumer restore failed.' }
    & dotnet publish (Join-Path $consumer 'ApiConsumer.csproj') --no-restore -o (Join-Path $consumer 'publish') "-p:CustomWpfVersion=$version"
    if ($LASTEXITCODE -ne 0) { throw 'New API was not consumable through the private targeting pack.' }
    & (Join-Path $consumer 'publish\ApiConsumer.exe')
    if ($LASTEXITCODE -ne 0) { throw 'New API was not executable through the WPF-profile private runtime pack.' }
    Write-Host 'Repackaging failure cases, metadata, payload preservation, XAML publish/run, and new API consumption passed.'
}
finally {
    Remove-Item -LiteralPath $workPath -Recurse -Force
}
