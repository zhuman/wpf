#Requires -Version 7.0
<#
.SYNOPSIS
Overlays a complete WPF transport layout onto pinned Windows Desktop framework packs.
.DESCRIPTION
Does not build WPF or publish packages. Run build.cmd -c Release -platform x64 -pack first.
BaselinePackageDirectory can supply previously downloaded, unmodified .nupkg files offline.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaselineVersion,
    [Parameter(Mandatory)][string]$PackageVersion,
    [ValidateSet('win-x64', 'win-x86', 'win-arm64')][string]$RuntimeIdentifier = 'win-x64',
    [string]$WpfArtifactsPath,
    [string]$PresentationCoreAssetsPath,
    [string]$OutputPath,
    [string]$BaselinePackageDirectory,
    [uri]$PackageSource = 'https://api.nuget.org/v3/index.json',
    [string]$Authors = 'WPF private build',
    [uri]$RepositoryUrl = 'https://github.com/zhuman/wpf'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot
[xml]$buildProps = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
$tfm = $buildProps.SelectSingleNode('/Project/PropertyGroup/TargetFramework').InnerText
if ($tfm -notmatch '^net(\d+)\.(\d+)$') {
    throw "Cannot determine WPF target framework: $tfm"
}
$frameworkVersion = "$($Matches[1]).$($Matches[2])"
$versionPattern = "^$([regex]::Escape($frameworkVersion))\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$"
if ($BaselineVersion -notmatch $versionPattern -or $PackageVersion -notmatch $versionPattern -or
    $PackageVersion -notmatch '-' -or $PackageVersion -eq $BaselineVersion) {
    throw "Use a pinned $frameworkVersion baseline and a distinct private prerelease version, e.g. $frameworkVersion.2-zhuman.1."
}
if (!$WpfArtifactsPath) {
    $WpfArtifactsPath = Join-Path $repoRoot 'artifacts\packaging\Release\Microsoft.DotNet.Wpf.GitHub'
}
$WpfArtifactsPath = (Resolve-Path -LiteralPath $WpfArtifactsPath).Path
if (!$PresentationCoreAssetsPath) {
    $PresentationCoreAssetsPath = Join-Path $repoRoot 'artifacts\obj\PresentationCore\project.assets.json'
}
if (!$OutputPath) {
    $OutputPath = Join-Path $repoRoot 'artifacts\packages\PrivateWpf'
}
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$refId = 'Microsoft.WindowsDesktop.App.Ref'
$runtimeId = "Microsoft.WindowsDesktop.App.Runtime.$RuntimeIdentifier"
$referencePackage = Join-Path $OutputPath "$refId.$PackageVersion.nupkg"
if (Test-Path -LiteralPath (Join-Path $OutputPath "$runtimeId.$PackageVersion.nupkg")) {
    throw "Package already exists: $runtimeId.$PackageVersion. Use a new version or a different output directory."
}
$revision = & git -C $repoRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine WPF source revision.' }
$changes = & git -C $repoRoot status --porcelain
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine WPF source tree status.' }

function Get-PackPath([string]$Root, [string]$RelativePath) {
    $path = [IO.Path]::GetFullPath((Join-Path $Root $RelativePath.Replace('/', '\')))
    if (!$path.StartsWith("$Root\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Package path escapes its root: $RelativePath"
    }
    return $path
}

function Get-Baseline([string]$Id, [string]$WorkPath) {
    $name = "$Id.$BaselineVersion.nupkg"
    if ($BaselinePackageDirectory) {
        return (Resolve-Path -LiteralPath (Join-Path $BaselinePackageDirectory $name)).Path
    }
    if ($PackageSource.Scheme -ne 'https') { throw 'PackageSource must be an HTTPS NuGet v3 service index.' }
    $index = Invoke-RestMethod -Uri $PackageSource
    $addresses = @($index.resources | Where-Object { $_.'@type' -eq 'PackageBaseAddress/3.0.0' })
    if ($addresses.Count -ne 1) { throw "No unique PackageBaseAddress in $PackageSource." }
    $base = $addresses[0].'@id'.TrimEnd('/')
    $url = "$base/$($Id.ToLowerInvariant())/$($BaselineVersion.ToLowerInvariant())/$($name.ToLowerInvariant())"
    $destination = Join-Path $WorkPath $name
    Invoke-WebRequest -Uri $url -OutFile $destination
    return $destination
}

function Add-Overlay([System.Collections.IDictionary]$Map, [string]$SourceRoot, [string]$DestinationRoot) {
    if (!(Test-Path -LiteralPath $SourceRoot)) { throw "Missing WPF build directory: $SourceRoot" }
    foreach ($file in Get-ChildItem -LiteralPath $SourceRoot -Recurse -File -Filter '*.dll') {
        $relative = [IO.Path]::GetRelativePath($SourceRoot, $file.FullName).Replace('\', '/')
        $destination = "$DestinationRoot/$relative"
        if ($Map.Contains($destination)) { throw "Duplicate WPF payload: $destination" }
        $Map[$destination] = $file.FullName
    }
}

function Add-WinFormsOverlay {
    if (!(Test-Path -LiteralPath $PresentationCoreAssetsPath -PathType Leaf)) {
        throw "Missing PresentationCore restore assets: $PresentationCoreAssetsPath. Build WPF before repackaging."
    }
    $assets = Get-Content -LiteralPath $PresentationCoreAssetsPath -Raw | ConvertFrom-Json -AsHashtable
    $libraries = @($assets.libraries.Keys | Where-Object { $_ -match '^Microsoft\.Private\.WinForms/' })
    if ($libraries.Count -ne 1) {
        throw "Expected one restored Microsoft.Private.WinForms dependency in $PresentationCoreAssetsPath."
    }
    $library = $assets.libraries[$libraries[0]]
    $packageRoot = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $library.path.Replace('/', '\') } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$packageRoot) {
        throw "Restored WinForms transport is missing: $($libraries[0]). Restore the WPF build inputs before repackaging."
    }

    foreach ($kind in 'ref', 'lib') {
        $prefix = "$kind/$tfm/"
        $files = @($library.files | Where-Object { $_ -like "$prefix*.dll" })
        if ("${prefix}System.Private.Windows.Core.dll" -notin $files) {
            throw "Restored WinForms transport is missing ${prefix}System.Private.Windows.Core.dll."
        }
        $overlay = if ($kind -eq 'ref') { $referenceOverlay } else { $runtimeOverlay }
        foreach ($file in $files) {
            $source = Get-PackPath $packageRoot $file
            if (!(Test-Path -LiteralPath $source -PathType Leaf)) {
                throw "Restored WinForms transport file is missing: $source."
            }
            $destination = if ($kind -eq 'ref') { $file } else { "runtimes/$RuntimeIdentifier/$file" }
            if ($overlay.Contains($destination)) {
                throw "WinForms transport overlaps WPF payload: $destination."
            }
            $overlay[$destination] = $source
            [void]$winFormsPaths.Add($destination)
        }
    }
    return ($libraries[0] -split '/', 2)[1]
}

function Assert-NativeArchitecture([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Not a PE binary: $Path" }
        $reader.BaseStream.Position = 0x3c
        $offset = $reader.ReadInt32()
        $reader.BaseStream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE header: $Path" }
        $machine = $reader.ReadUInt16()
        $expected = @{ 'win-x64' = 0x8664; 'win-x86' = 0x14c; 'win-arm64' = 0xaa64 }[$RuntimeIdentifier]
        if ($machine -ne $expected) { throw "Wrong native architecture for ${RuntimeIdentifier}: $Path" }
    }
    finally { $reader.Dispose() }
}

function Assert-SharedReferencePack {
    $zip = [IO.Compression.ZipFile]::OpenRead($referencePackage)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('data/PrivateWpf.json').Open())
        try { $provenance = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($provenance.packageId -ne $refId -or $provenance.packageVersion -ne $PackageVersion -or
            $provenance.commit -ne $revision -or $provenance.winFormsTransportVersion -ne $winFormsTransportVersion -or
            $provenance.replacements.Count -ne $referenceOverlay.Count) {
            throw 'Existing targeting pack does not match this WPF source build.'
        }
        foreach ($replacement in $provenance.replacements) {
            if (!$referenceOverlay.Contains([string]$replacement.path)) {
                throw "Existing targeting pack has a different API assembly set: $($replacement.path)"
            }
            $hash = (Get-FileHash -LiteralPath $referenceOverlay[$replacement.path] -Algorithm SHA256).Hash
            $stream = $zip.GetEntry($replacement.path).Open()
            try { $archivedHash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
            if ($hash -ne $replacement.sha256 -or $hash -ne $archivedHash) {
                throw "Reference assembly differs across architectures: $($replacement.path). Use a new package version."
            }
        }
    }
    finally { $zip.Dispose() }
    Write-Host "Reusing identical targeting pack $referencePackage"
}

function Update-Pack([string]$Id, [string]$ManifestName, [System.Collections.IDictionary]$Overlay, [string]$WorkPath) {
    $baseline = Get-Baseline $Id $WorkPath
    $root = Join-Path $WorkPath $Id
    [IO.Compression.ZipFile]::ExtractToDirectory($baseline, $root)
    $nuspecPath = Join-Path $root "$Id.nuspec"
    [xml]$nuspec = Get-Content -LiteralPath $nuspecPath -Raw
    $metadata = $nuspec.package.metadata
    if ($metadata.id -ne $Id -or $metadata.version -ne $BaselineVersion) {
        throw "Unexpected baseline identity in $baseline."
    }
    $manifestPath = Join-Path $root "data\$ManifestName"
    [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw
    if ($manifest.FileList.TargetFrameworkVersion -ne $frameworkVersion) {
        throw "Baseline framework mismatch in $manifestPath."
    }
    $entries = @{}
    foreach ($entry in $manifest.FileList.File) { $entries[$entry.Path] = $entry }

    # Never leave stock satellite resources paired with a replaced implementation.
    if ($ManifestName -eq 'RuntimeList.xml') {
        $hostPath = Join-Path $root "runtimes\$RuntimeIdentifier\native\ijwhost.dll"
        if (!(Test-Path -LiteralPath $hostPath)) {
            throw "Baseline runtime pack is missing ijwhost.dll: $baseline"
        }
        Assert-NativeArchitecture $hostPath
        foreach ($entry in $manifest.FileList.File) {
            if ($entry.Type -eq 'Resources') {
                $owner = "runtimes/$RuntimeIdentifier/lib/$tfm/$($entry.AssemblyName -replace '\.resources$', '').dll"
                if ($Overlay.Contains($owner) -and !$Overlay.Contains([string]$entry.Path)) {
                    throw "Missing locally built satellite resource: $($entry.Path)"
                }
            }
        }
    }

    $replacements = foreach ($relative in $Overlay.Keys) {
        $source = $Overlay[$relative]
        $entry = $entries[$relative]
        $isNative = $relative -like '*/native/*'
        if ($isNative) {
            Assert-NativeArchitecture $source
        }
        else {
            $identity = [Reflection.AssemblyName]::GetAssemblyName($source)
            $token = [Convert]::ToHexString($identity.GetPublicKeyToken()).ToLowerInvariant()
            if ($entry -and ($entry.AssemblyName -ne $identity.Name -or
                $entry.AssemblyVersion -ne $identity.Version.ToString() -or $entry.PublicKeyToken -ne $token)) {
                throw "Assembly identity differs from baseline: $relative. Preserve name, assembly version and public key token."
            }
        }
        if (!$entry) {
            if ($winFormsPaths.Contains($relative)) {
                throw "WinForms transport asset is missing from the baseline manifest: $relative."
            }
            $entry = $manifest.CreateElement('File')
            $entry.SetAttribute('Path', $relative)
            $entry.SetAttribute('Profile', 'WPF')
            $entry.SetAttribute('Type', $(if ($isNative) { 'Native' } elseif ($relative -like '*.resources.dll') { 'Resources' } else { 'Managed' }))
            if ($entry.GetAttribute('Type') -eq 'Resources') {
                $entry.SetAttribute('Culture', ($relative -split '/')[-2])
            }
            [void]$manifest.FileList.AppendChild($entry)
        }
        if (!$isNative) {
            $entry.SetAttribute('AssemblyName', $identity.Name)
            $entry.SetAttribute('AssemblyVersion', $identity.Version.ToString())
            $entry.SetAttribute('PublicKeyToken', $token)
        }
        $entry.SetAttribute('FileVersion', [Diagnostics.FileVersionInfo]::GetVersionInfo($source).FileVersion)
        $destination = Get-PackPath $root $relative
        [void][IO.Directory]::CreateDirectory((Split-Path $destination))
        Copy-Item -LiteralPath $source -Destination $destination
        if ($ManifestName -eq 'FrameworkList.xml') {
            $xml = [IO.Path]::ChangeExtension($source, '.xml')
            if (Test-Path -LiteralPath $xml) {
                Copy-Item -LiteralPath $xml -Destination ([IO.Path]::ChangeExtension($destination, '.xml'))
            }
        }
        [ordered]@{
            path = $relative
            sha256 = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
            assemblyVersion = $entry.GetAttribute('AssemblyVersion')
            fileVersion = $entry.GetAttribute('FileVersion')
        }
    }
    $manifest.Save($manifestPath)
    # PlatformManifest also covers non-reference assets; retain its stock entries.
    $platformPath = Join-Path $root 'data\PlatformManifest.txt'
    if (Test-Path -LiteralPath $platformPath) {
        $versions = @{}
        foreach ($entry in $manifest.FileList.File) { $versions[[IO.Path]::GetFileName($entry.Path)] = $entry }
        $lines = foreach ($line in Get-Content -LiteralPath $platformPath) {
            $fields = $line.Split('|')
            if ($fields.Count -ne 4) { throw "Unexpected PlatformManifest entry: $line" }
            if ($versions.ContainsKey($fields[0])) {
                $entry = $versions[$fields[0]]
                $fields[2] = $entry.GetAttribute('AssemblyVersion')
                $fields[3] = $entry.GetAttribute('FileVersion')
            }
            $fields -join '|'
        }
        $listed = @($lines | ForEach-Object { ($_ -split '\|')[0] })
        foreach ($name in $versions.Keys) {
            if ($name -notin $listed) {
                $entry = $versions[$name]
                $lines += "$name|$Id|$($entry.GetAttribute('AssemblyVersion'))|$($entry.GetAttribute('FileVersion'))"
            }
        }
        Set-Content -LiteralPath $platformPath -Value $lines -Encoding utf8NoBOM
    }
    $metadata.version = $PackageVersion
    $metadata.authors = $Authors
    $metadata.description = "Private WPF build $PackageVersion; Windows Desktop baseline $BaselineVersion; WPF commit $revision."
    $metadata.repository.SetAttribute('url', $RepositoryUrl.AbsoluteUri)
    $metadata.repository.SetAttribute('commit', $revision)
    $metadata.serviceable = 'false'
    foreach ($name in @('licenseUrl', 'releaseNotes')) {
        $node = $metadata.SelectSingleNode("*[local-name()='$name']")
        if ($node) { [void]$metadata.RemoveChild($node) }
    }
    $nuspec.Save($nuspecPath)
    foreach ($core in Get-ChildItem -LiteralPath $root -Recurse -Filter '*.psmdcp') {
        [xml]$properties = Get-Content -LiteralPath $core.FullName -Raw
        $properties.SelectSingleNode("//*[local-name()='creator']").InnerText = $Authors
        $properties.SelectSingleNode("//*[local-name()='description']").InnerText = $metadata.description
        $properties.SelectSingleNode("//*[local-name()='version']").InnerText = $PackageVersion
        $properties.Save($core.FullName)
    }
    $signature = Join-Path $root '.signature.p7s'
    if (Test-Path -LiteralPath $signature) { Remove-Item -LiteralPath $signature }
    # Keep upstream .versions.txt unchanged: it describes retained baseline components.
    $provenance = [ordered]@{
        packageId = $Id
        packageVersion = $PackageVersion
        baselineVersion = $BaselineVersion
        baselineSha256 = (Get-FileHash -LiteralPath $baseline -Algorithm SHA256).Hash
        winFormsTransportVersion = $winFormsTransportVersion
        repository = $RepositoryUrl.AbsoluteUri
        commit = $revision
        dirtySourceTree = [bool]$changes
        runtimeIdentifier = $(if ($ManifestName -eq 'RuntimeList.xml') { $RuntimeIdentifier } else { $null })
        replacements = @($replacements)
    }
    $provenance | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'data\PrivateWpf.json') -Encoding utf8NoBOM
    $output = Join-Path $WorkPath "$Id.$PackageVersion.nupkg"
    [IO.Compression.ZipFile]::CreateFromDirectory($root, $output)
    return $output
}

$referenceOverlay = [ordered]@{}
$runtimeOverlay = [ordered]@{}
Add-Overlay $referenceOverlay (Join-Path $WpfArtifactsPath "ref\$tfm") "ref/$tfm"
Add-Overlay $runtimeOverlay (Join-Path $WpfArtifactsPath "lib\$tfm") "runtimes/$RuntimeIdentifier/lib/$tfm"
$ridManaged = Join-Path $WpfArtifactsPath "lib\$RuntimeIdentifier"
if (Test-Path -LiteralPath $ridManaged) {
    Add-Overlay $runtimeOverlay $ridManaged "runtimes/$RuntimeIdentifier/lib/$tfm"
}
Add-Overlay $runtimeOverlay (Join-Path $WpfArtifactsPath "runtimes\$RuntimeIdentifier\native") "runtimes/$RuntimeIdentifier/native"
# ijwhost belongs to CoreCLR hosting, not WPF; keep the baseline copy and manifest entry.
[void]$runtimeOverlay.Remove("runtimes/$RuntimeIdentifier/native/ijwhost.dll")
[xml]$shipping = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WpfArcadeSdk\tools\ShippingProjects.props') -Raw
$expectedReferences = $shipping.SelectSingleNode('/Project/PropertyGroup/ExternalHandCraftedReferenceProjects').InnerText -split ';' |
    ForEach-Object { $_.Trim() -replace '-ref$', '' } | Where-Object { $_ }
foreach ($name in $expectedReferences) {
    # Fluent's build-only "Fluent" reference assembly is not a shipped targeting-pack asset.
    $needsReference = $name -ne 'PresentationFramework.Fluent'
    if (($needsReference -and !$referenceOverlay.Contains("ref/$tfm/$name.dll")) -or
        !$runtimeOverlay.Contains("runtimes/$RuntimeIdentifier/lib/$tfm/$name.dll")) {
        throw "Incomplete WPF build: missing reference or implementation for $name."
    }
}
$nativeAssets = @('wpfgfx_cor3.dll', 'PenImc_cor3.dll', 'PresentationNative_cor3.dll', 'vcruntime140_cor3.dll')
# ARM64 uses the system D3D compiler rather than the privatized redistributable.
if ($RuntimeIdentifier -ne 'win-arm64') { $nativeAssets += 'D3DCompiler_47_cor3.dll' }
foreach ($name in $nativeAssets) {
    if (!$runtimeOverlay.Contains("runtimes/$RuntimeIdentifier/native/$name")) {
        throw "Incomplete WPF build: missing native asset $name."
    }
}
if (!$runtimeOverlay.Contains("runtimes/$RuntimeIdentifier/lib/$tfm/DirectWriteForwarder.dll")) {
    throw 'Incomplete WPF build: missing DirectWriteForwarder.dll.'
}
$winFormsPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$winFormsTransportVersion = Add-WinFormsOverlay
$workPath = Join-Path ([IO.Path]::GetTempPath()) "private-wpf-$([Guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($workPath)
try {
    $packages = @(
        if (Test-Path -LiteralPath $referencePackage) {
            Assert-SharedReferencePack
        }
        else {
            Update-Pack $refId 'FrameworkList.xml' $referenceOverlay $workPath
        }
        Update-Pack $runtimeId 'RuntimeList.xml' $runtimeOverlay $workPath
    )
    [void][IO.Directory]::CreateDirectory($OutputPath)
    foreach ($package in $packages) {
        Move-Item -LiteralPath $package -Destination $OutputPath
        Write-Host "Created $(Join-Path $OutputPath (Split-Path $package -Leaf))"
    }
}
finally {
    Remove-Item -LiteralPath $workPath -Recurse -Force
}
