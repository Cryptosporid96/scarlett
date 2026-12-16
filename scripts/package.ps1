# Builds a release of Scarlett: dist\ScarlettSetup-<version>-<arch>.exe, one file that installs everything.
# Inside it: signed MSIX packages for the app and the Command Center widget, their framework dependencies and the
# public signing certificate (see Installer\).
#
#   powershell -ExecutionPolicy Bypass -File scripts\package.ps1 [-Platform x64]
#
# Needs Windows with the .NET 9 SDK and Visual Studio (or Build Tools) with the UWP workload and, for the frame
# limiter library, the C++ build tools and a Windows SDK.
# Signing uses a self-signed code-signing certificate "CN=ScarlettDev" (the Publisher in both manifests)
# from your user certificate store; it is created on first run. Keep it: back it up with
#   Export-PfxCertificate -Cert Cert:\CurrentUser\My\<thumbprint> -FilePath ScarlettDev.pfx -Password (Read-Host -AsSecureString)
# and never commit the .pfx. Users trust only the public .cer that ships inside the installer.
param(
    [ValidateSet('x64', 'ARM64')] [string]$Platform = 'x64'
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$publisher = 'CN=ScarlettDev'

# ── Version (from the app manifest) ─────────────────────────────────────────
[xml]$manifest = Get-Content (Join-Path $root 'Scarlett\Package.appxmanifest')
$version = $manifest.Package.Identity.Version
[xml]$widgetManifest = Get-Content (Join-Path $root 'ScarlettWidget\Package.appxmanifest')
if ($widgetManifest.Package.Identity.Version -ne $version) {
    throw "Version mismatch: app $version, widget $($widgetManifest.Package.Identity.Version). Keep both manifests on the same version."
}
# Version scheme (the in-app update check reads the tags; Scarlett/Services/UpdateCheck.Releases.cs):
#   stable release      package X.Y.Z.0, tag vX.Y.Z, a full GitHub release (the Stable channel only sees these)
#   experimental build  package X.Y.Z.N with N from 1 up, tag vX.Y.Z.N, published as a GitHub *pre-release*
# Experimental builds are numbered under the next stable release: after 0.2.8 (0.2.8.0) come 0.2.8.1, 0.2.8.2 and so
# on, and 0.2.9 (0.2.9.0) is higher than all of them, so it updates over them. Windows can't install an older version,
# so someone who goes back to Stable keeps their experimental build until a higher stable release is out.
$packageVersion = [version]$version
$experimental = $packageVersion.Revision -ne 0
$short = if ($experimental) { $packageVersion.ToString(4) } else { $packageVersion.ToString(3) }
$arch = $Platform.ToLower()
if ($experimental) {
    Write-Host "==> Scarlett $short ($Platform), an experimental build: publish it as a GitHub pre-release tagged v$short"
} else {
    Write-Host "==> Scarlett $short ($Platform)"
}

# ── Tools ───────────────────────────────────────────────────────────────────
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path $msbuild)) { throw 'MSBuild not found. Install Visual Studio or Build Tools.' }

# ── Signing certificate ─────────────────────────────────────────────────────
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $publisher -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
    Sort-Object NotAfter | Select-Object -Last 1
if (-not $cert -and $env:CI) {
    # A new certificate would change the publisher, and Windows couldn't update existing installs.
    throw "No $publisher signing certificate in Cert:\CurrentUser\My. Releases built on GitHub import it from the SIGNING_PFX_BASE64 secret."
}
if (-not $cert) {
    Write-Host "==> Creating signing certificate $publisher (back it up, see the top of this script)"
    $cert = New-SelfSignedCertificate -Type Custom -Subject $publisher -FriendlyName 'Scarlett package signing' `
        -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(5) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
}
Write-Host "    signing with $($cert.Thumbprint), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))"

# ── Output folders ──────────────────────────────────────────────────────────
$dist = Join-Path $root 'dist'
$work = Join-Path $dist 'build'
$out = Join-Path $work 'payload'
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out, (Join-Path $out 'Dependencies'), $work | Out-Null

function Invoke-Build([string]$project, [string]$packageDir, [string[]]$extra) {
    $msbuildArgs = @($project, '/restore', '/m', '/v:minimal', '/nologo',
        '/p:Configuration=Release', "/p:Platform=$Platform",
        '/p:GenerateAppxPackageOnBuild=true', '/p:AppxBundle=Never', '/p:UapAppxPackageBuildMode=SideloadOnly',
        '/p:AppxPackageSigningEnabled=true', "/p:PackageCertificateThumbprint=$($cert.Thumbprint)",
        "/p:AppxPackageDir=$packageDir\") + $extra
    & $msbuild @msbuildArgs
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
}

# ── Frame limiter library (native, x64 only) ────────────────────────────────
# Built before the app, which packs it when it is there (Scarlett.csproj). An ARM64 release has none.
if ($Platform -eq 'x64') {
    Write-Host '==> Building the frame limiter library'
    & $msbuild (Join-Path $root 'ScarlettLimiter\ScarlettLimiter.vcxproj') '/m' '/v:minimal' '/nologo' '/p:Configuration=Release' '/p:Platform=x64'
    if ($LASTEXITCODE -ne 0) { throw 'Build failed: ScarlettLimiter\ScarlettLimiter.vcxproj (needs the C++ build tools and a Windows SDK)' }
    $limiter = Join-Path $root 'ScarlettLimiter\bin\x64\Release\ScarlettLimiter64.dll'
    # Signed with the release certificate too: the copy Scarlett loads into a game lives outside the package.
    $signtool = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\*\x64\signtool.exe') -ErrorAction SilentlyContinue |
        Sort-Object FullName | Select-Object -Last 1
    if ($signtool) {
        & $signtool.FullName sign /sha1 $cert.Thumbprint /s My /fd SHA256 $limiter
        if ($LASTEXITCODE -ne 0) { throw 'Signing the frame limiter library failed' }
    } else {
        Write-Warning 'signtool.exe not found: the frame limiter library is packed unsigned.'
    }
}

# ── App ─────────────────────────────────────────────────────────────────────
Write-Host '==> Building the app'
Invoke-Build (Join-Path $root 'Scarlett\Scarlett.csproj') (Join-Path $work 'app') @("/p:RuntimeIdentifier=win-$arch")

# ── Widget ──────────────────────────────────────────────────────────────────
Write-Host '==> Building the Command Center widget'
Invoke-Build (Join-Path $root 'ScarlettWidget\ScarlettWidget.csproj') (Join-Path $work 'widget') @()

# ── Collect ─────────────────────────────────────────────────────────────────
function Find-Package([string]$dir, [string]$pattern) {
    $found = Get-ChildItem $dir -Recurse -Filter $pattern | Where-Object { $_.FullName -notmatch '\\Dependencies\\' } |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $found) { throw "No package matching $pattern in $dir" }
    $found
}
Copy-Item (Find-Package (Join-Path $work 'app') "Scarlett_*_$arch.msix").FullName (Join-Path $out "Scarlett_${short}_$arch.msix")
Copy-Item (Find-Package (Join-Path $work 'widget') "ScarlettWidget_*_$arch.msix").FullName (Join-Path $out "ScarlettWidget_${short}_$arch.msix")

# Framework packages both need (Windows App Runtime, VC libs, .NET Native): only this architecture.
Get-ChildItem $work -Recurse -Include *.appx, *.msix |
    Where-Object { $_.FullName -match "\\Dependencies\\$arch\\" } |
    Sort-Object Name -Unique |
    ForEach-Object { Copy-Item $_.FullName (Join-Path $out 'Dependencies') -Force }

Export-Certificate -Cert $cert -FilePath (Join-Path $out 'Scarlett.cer') | Out-Null

# ── Installer exe ───────────────────────────────────────────────────────────
Write-Host '==> Building ScarlettSetup.exe'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$payload = Join-Path $work 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($out, $payload, [IO.Compression.CompressionLevel]::Fastest, $false)
$setupOut = Join-Path $work 'setup'
& dotnet build (Join-Path $root 'Installer\ScarlettSetup.csproj') -c Release -nologo -v:minimal "-p:Payload=$payload" "-p:Version=$short" -o $setupOut
if ($LASTEXITCODE -ne 0) { throw 'Build failed: Installer\ScarlettSetup.csproj' }
$exe = Join-Path $dist "ScarlettSetup-$short-$arch.exe"
Remove-Item $exe -ErrorAction SilentlyContinue
Copy-Item (Join-Path $setupOut 'ScarlettSetup.exe') $exe

# The app package on its own too, for reinstalling just Scarlett while testing (leaves the widget and its Game Bar pin alone).
Copy-Item (Join-Path $out "Scarlett_${short}_$arch.msix") (Join-Path $dist "Scarlett_${short}_$arch.msix") -Force

Remove-Item $work -Recurse -Force
Write-Host ("==> Done: $exe ({0:N0} MB)" -f ((Get-Item $exe).Length / 1MB))
