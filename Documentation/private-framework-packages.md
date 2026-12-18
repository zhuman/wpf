# Private WPF framework packages

The `user/zhuman/develop` branch is based on `release/11.0`. It retains the normal
WPF assembly names, public keys and assembly versions. Private NuGet versions
identify the fork; consumers do not need a modified .NET SDK or CoreCLR.

Upstream's `azure-pipelines.yml` publishes codeflow information; official asset
builds run in the .NET VMR. `azure-pipelines-pr.yml` still describes Azure DevOps
validation builds. The private workflow below is independent of that infrastructure.

## Build locally

Use Windows, PowerShell 7, and the SDK pinned by `global.json`. Native builds on
this branch require **Visual Studio 2026's v145 C++ toolset**, C++/CLI, ATL/MFC,
and **Windows SDK 10.0.26100.0** (see `eng\WpfArcadeSdk\tools\Wpf.Cpp.props`).
The older Visual Studio configuration in the developer guide is not sufficient.

From the repository root:

```powershell
.\build.cmd -c Release -platform x64 -pack -ci -bl /p:BuildWithNetFrameworkHostedCompiler=false
if ($LASTEXITCODE -ne 0) { throw 'WPF build failed.' }

.\eng\Repackage-Wpf.ps1 `
    -BaselineVersion 11.0.1 `
    -PackageVersion 11.0.2-zhuman.1

.\eng\Test-PrivateWpf.ps1 `
    -PackageDirectory .\artifacts\packages\PrivateWpf `
    -PackageVersion 11.0.2-zhuman.1
```

The baseline/version numbers are examples, not automatic compatibility decisions.
Pin a published Windows Desktop baseline compatible with your source changes and
its retained dependencies. This source branch is preparing 11.0.2; until matching
packs are published, using 11.0.1 requires checking compatibility with the retained
11.0.1 components. Matching major/minor and assembly identities are necessary but
do not establish binary or behavioral compatibility.

The compiler property uses the SDK compiler integration rather than the
.NET Framework-hosted compiler integration, avoiding mismatches with newer Visual
Studio compiler targets. `-ci` also skips the development Git-hook installation,
which assumes `.git` is a directory rather than a worktree file.

Output:

```text
artifacts\packages\PrivateWpf\
  Microsoft.WindowsDesktop.App.Ref.11.0.2-zhuman.1.nupkg
  Microsoft.WindowsDesktop.App.Runtime.win-x64.11.0.2-zhuman.1.nupkg
```

The repackager downloads the exact official packs from NuGet.org, overlays the
complete WPF transport layout, updates framework/SDK manifests and package
metadata, and removes invalidated NuGet signatures. It also overlays the WinForms
reference assemblies, runtime assemblies and satellites from the exact
`Microsoft.Private.WinForms` transport in `PresentationCore`'s restore assets.
WPF and WinForms share internal APIs in `System.Private.Windows.Core`, so taking
WinForms from an older baseline can fail at type load even when assembly versions
match. Other baseline dependencies and licenses are retained.
`PresentationNative_cor3.dll` is supplied by the build's pinned internal WPF
transport dependency, not compiled from this public repository; the staged copy
is included in the overlay.

`ijwhost.dll` is a CoreCLR C++/CLI hosting component, not a WPF binary.
The repackager always retains the baseline runtime pack's copy and manifest entry,
ignoring any staged copy. The consumer smoke test also includes the SDK-selected
C++/CLI host and requires its bytes to match the baseline before publishing.
Use a consumer SDK/host pack aligned with the baseline; changing only the private
WPF version does not change the host selected by C++/CLI projects. Do not disable
duplicate-output errors to hide incompatible hosts.

Each package contains `data\PrivateWpf.json` recording the source commit, dirty
tree status, baseline hash, WinForms transport version and hashes of replaced
files. The original `Microsoft.WindowsDesktop.App.versions.txt` remains baseline
provenance. These packages are not Microsoft-signed.

The script rejects incomplete builds, missing stock satellite replacements,
changed assembly identities, mismatched native architectures, and existing runtime
package versions. An existing reference package is reused only when its source
revision, assembly set, and assembly hashes match, allowing several runtime
architectures to share one immutable targeting pack. It supports API additions to existing assemblies and adding
assemblies; new manifest entries default to the WPF profile. Changes requiring
different profile/dependency semantics need corresponding packaging work.

Optional inputs:

* `-WpfArtifactsPath`: the complete transport directory containing `ref\net11.0`,
  `lib\net11.0`, and `runtimes\<rid>\native`. Defaults to
  `artifacts\packaging\Release\Microsoft.DotNet.Wpf.GitHub`.
* `-PresentationCoreAssetsPath`: defaults to `artifacts\obj\PresentationCore\project.assets.json`.
  If using a separate build layout, point to its restore assets and keep the
  referenced WinForms package available on disk.
* `-RuntimeIdentifier`: `win-x64` (default), `win-x86`, or `win-arm64`.
  Use a separate staging directory for each architecture; move the transport
  directory aside after packaging, before building the next architecture.
* `-BaselinePackageDirectory`: directory containing both unmodified baseline
  `.nupkg` files, for offline or separately authenticated downloads.
* `-PackageSource`: another HTTPS NuGet v3 service index for baseline downloads.
* `-OutputPath`, `-Authors`, `-RepositoryUrl`: output location and private provenance.

Do not rebuild and republish the same package version with different contents.
NuGet caches and installed targeting packs may otherwise hide changes. The
architecture-neutral reference package is shared across the runtime architectures.
Reference assembly differences cause packaging to fail rather than overwrite it.

## Build in GitHub Actions

`.github\workflows\private-wpf.yml` is a manually dispatched workflow using
`windows-2025-vs2026`. It builds Release x64, x86 and ARM64 sequentially, produces
three runtime packs and one shared targeting pack, restores and
publishes an independent WPF/WinForms consumer, checks published payload hashes,
reflects over `PresentationCore` and `System.Windows.Forms` to verify type loading,
and runs compiled XAML against the private x64 runtime. Packages are uploaded only after the
consumer succeeds. No feed credentials are required and nothing is pushed to a feed.
The workflow also runs the repackager regressions, including preservation of the
baseline host when a different staged host is present or the staged host is absent.

Push this branch and make the workflow available on the fork's default branch to
use the Actions **Run workflow** UI. Select `user/zhuman/develop` and supply
`baseline_version` and a unique `package_version`. The first workflow run must
confirm the hosted runner has all prerequisites; failed runs upload build logs.
An ordinary clone on an equivalently provisioned Azure DevOps Windows agent can
run the same three commands above and publish the output directory as an artifact.

Download and extract the `private-wpf-all-architectures` artifact into a local package
directory, or publish the four `.nupkg` files to your chosen authenticated feed.
Feed publication and credentials are intentionally not configured yet.

## Consume from an application

Add your local directory/feed to the consumer's `NuGet.config` alongside the normal
package sources. No framework packages need to be copied into an installed SDK.

```powershell
dotnet nuget add source C:\Packages\PrivateWpf --name PrivateWpf
```

For a WPF-only application:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net11.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>true</SelfContained>
    <PublishSingleFile>false</PublishSingleFile>
    <CustomWpfVersion>11.0.2-zhuman.1</CustomWpfVersion>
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
```

Publish with `dotnet publish -c Release`. Do not set `RuntimeFrameworkVersion`
globally: base .NET must remain an official version. The non-profile
`KnownFrameworkReference` override is required to select the Windows Desktop
runtime pack; setting metadata only on `.WPF` is insufficient in the .NET 11 SDK.
For projects also using WinForms, apply the `FrameworkReference` metadata to
`Microsoft.WindowsDesktop.App` instead. Limit overrides to .NET 11 when multitargeting.

Libraries using private APIs also need the private targeting pack override.
These packs are framework packs, not ordinary `PackageReference` dependencies.
Keep the selected private version consistent across the solution.

For public API changes, update the checked-in reference sources as described in
[GenAPI usage](gen-api.md), then rebuild both packs. The fixture test can be run with:

```powershell
.\eng\Test-Repackage-Wpf.ps1 -BaselinePackageDirectory C:\Packages\OfficialBaselines
```

That test synthesizes a transport layout from the two official 11.0.1 packs,
checks failure cases and preservation of non-WPF payload, and verifies a newly
added public API is consumable through a private reference pack. It does not
replace testing the actual WPF modifications.

PresentationBuildTasks and the Windows Desktop SDK remain the consumer SDK's
versions. Changes to XAML/BAML compiler semantics need a separate tooling package.
ReadyToRun, trimming and single-file publication are not covered by this workflow.
Self-contained applications must be republished to receive security/servicing fixes.
