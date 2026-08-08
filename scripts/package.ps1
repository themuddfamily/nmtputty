[CmdletBinding()]
param(
    [Parameter()]
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')]
    [string] $Version,

    [Parameter()]
    [string] $InstallerSignParameters = $env:NMT_VELOPACK_SIGN_PARAMS
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing.Common

function Get-IconPixelHash {
    param(
        [Parameter(Mandatory)]
        $Icon
    )

    $bitmap = $Icon.ToBitmap()
    try {
        $bytes = [byte[]]::new($bitmap.Width * $bitmap.Height * 4)
        $offset = 0
        for ($y = 0; $y -lt $bitmap.Height; $y++) {
            for ($x = 0; $x -lt $bitmap.Width; $x++) {
                $pixel = $bitmap.GetPixel($x, $y)
                $bytes[$offset++] = $pixel.A
                $bytes[$offset++] = $pixel.R
                $bytes[$offset++] = $pixel.G
                $bytes[$offset++] = $pixel.B
            }
        }

        return [Convert]::ToHexString(
            [System.Security.Cryptography.SHA256]::HashData($bytes))
    }
    finally {
        $bitmap.Dispose()
    }
}

function Get-IcoPixelHash {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    $icon = [System.Drawing.Icon]::new($Path, 32, 32)
    try {
        return Get-IconPixelHash -Icon $icon
    }
    finally {
        $icon.Dispose()
    }
}

function Get-ExecutableIconPixelHash {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    $icon = [System.Drawing.Icon]::ExtractAssociatedIcon($Path)
    if ($null -eq $icon) {
        throw "Executable has no associated icon: $Path"
    }

    try {
        return Get-IconPixelHash -Icon $icon
    }
    finally {
        $icon.Dispose()
    }
}

function Get-ReleaseInputFingerprint {
    param(
        [Parameter(Mandatory)]
        [string] $Root
    )

    $inputPaths = @(
        (Join-Path $Root 'global.json'),
        (Join-Path $Root 'Directory.Build.props'),
        (Join-Path $Root 'LICENSE'),
        (Join-Path $Root '.config\dotnet-tools.json'),
        (Join-Path $Root 'scripts\package.ps1'),
        (Join-Path $Root 'src\NmTputty.Core'),
        (Join-Path $Root 'src\NmTputty.App')
    )
    $files = foreach ($inputPath in $inputPaths) {
        if (Test-Path -LiteralPath $inputPath -PathType Leaf) {
            Get-Item -LiteralPath $inputPath
            continue
        }

        Get-ChildItem -LiteralPath $inputPath -File -Recurse |
            Where-Object {
                $_.FullName -notmatch '[\\/](?:bin|obj)[\\/]'
            }
    }
    $entries = $files |
        Sort-Object FullName |
        ForEach-Object {
            $relative = [System.IO.Path]::GetRelativePath(
                $Root,
                $_.FullName).Replace('\', '/')
            $hash = (Get-FileHash `
                -LiteralPath $_.FullName `
                -Algorithm SHA256).Hash.ToLowerInvariant()
            "$relative  $hash"
        }
    $encoded = [System.Text.Encoding]::UTF8.GetBytes(
        [string]::Join("`n", $entries))
    return [Convert]::ToHexString(
        [System.Security.Cryptography.SHA256]::HashData($encoded)
    ).ToLowerInvariant()
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$requiredSdk = [string]((
    Get-Content `
        -LiteralPath (Join-Path $repositoryRoot 'global.json') `
        -Raw |
        ConvertFrom-Json
).sdk.version)
$resolvedSdk = (& dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $resolvedSdk -ne $requiredSdk) {
    throw "Packaging requires .NET SDK $requiredSdk; resolved $resolvedSdk."
}
$applicationProject = Join-Path `
    $repositoryRoot `
    'src\NmTputty.App\NmTputty.App.csproj'
$applicationProjectXml = [xml](
    Get-Content -LiteralPath $applicationProject -Raw)
$declaredVersion = [string](@(
    $applicationProjectXml.Project.PropertyGroup.Version
)[0])
if ([string]::IsNullOrWhiteSpace($declaredVersion) -or
    $declaredVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw 'The application project must declare one three-part release version.'
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $declaredVersion
}
$versionBase = $Version.Split('-', 2)[0]
if ($versionBase -ne $declaredVersion) {
    throw "Package version $Version does not match project version $declaredVersion."
}

$releaseInputFingerprint = Get-ReleaseInputFingerprint -Root $repositoryRoot
$distributionRoot = Join-Path $repositoryRoot 'dist'
$existingReleaseIndex = Join-Path $distributionRoot 'releases.win.json'
if (Test-Path -LiteralPath $existingReleaseIndex -PathType Leaf) {
    $existingIndex = Get-Content -LiteralPath $existingReleaseIndex -Raw |
        ConvertFrom-Json
    $existingAssets = @($existingIndex.Assets)
    if ($existingAssets.Count -eq 1) {
        $existingVersion = [string]$existingAssets[0].Version
        $existingVersionBase = $existingVersion.Split('-', 2)[0]
        if ([version]$versionBase -lt [version]$existingVersionBase) {
            throw "Package version $Version is older than existing distribution $existingVersion."
        }
    }

    if ($existingAssets.Count -eq 1 -and
        $existingVersion -eq $Version) {
        $existingFingerprintPath = Join-Path `
            $distributionRoot `
            'BUILD-INPUTS.sha256'
        if (-not (Test-Path `
                -LiteralPath $existingFingerprintPath `
                -PathType Leaf)) {
            throw "Version $Version already exists without input identity evidence. Increment the project version."
        }

        $existingFingerprint = (
            Get-Content -LiteralPath $existingFingerprintPath -Raw
        ).Trim()
        if ($existingFingerprint -ne $releaseInputFingerprint) {
            throw "Version $Version already identifies different release inputs. Increment the project version."
        }
    }
}

$stagingRoot = Join-Path `
    ([System.IO.Path]::GetTempPath()) `
    "nmtputty-package-$Version-$([Guid]::NewGuid().ToString('N'))"
$releaseRoot = Join-Path $stagingRoot 'dist'
$portableOutput = Join-Path $releaseRoot 'nmtputty-portable-win-x64'
$frameworkOutput = Join-Path $releaseRoot 'nmtputty-framework-dependent'
$installerPublish = Join-Path $stagingRoot '.installer-publish'
$installerOutput = Join-Path $stagingRoot '.installer-output'
$installerIcon = Join-Path `
    $repositoryRoot `
    'src\NmTputty.App\Assets\nmtputty.ico'
$portableArchive = Join-Path $releaseRoot "nmtputty-$Version-portable-win-x64.zip"
$manifestPath = Join-Path $releaseRoot 'SHA256SUMS.txt'

if (-not (Test-Path -LiteralPath $installerIcon -PathType Leaf)) {
    throw "Installer icon is missing: $installerIcon. Run scripts\build-icon.ps1."
}
$expectedIconHash = Get-IcoPixelHash -Path $installerIcon

try {
    New-Item -ItemType Directory -Path $releaseRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $portableOutput -Force | Out-Null
    New-Item -ItemType Directory -Path $frameworkOutput -Force | Out-Null
    New-Item -ItemType Directory -Path $installerPublish -Force | Out-Null
    New-Item -ItemType Directory -Path $installerOutput -Force | Out-Null

    dotnet publish "$repositoryRoot\src\NmTputty.App\NmTputty.App.csproj" `
        -p:PublishProfile=Portable-x64 `
        -p:Version=$Version `
        --output $portableOutput
    if ($LASTEXITCODE -ne 0) {
        throw 'Portable publish failed.'
    }

    dotnet publish "$repositoryRoot\src\NmTputty.App\NmTputty.App.csproj" `
        -p:PublishProfile=FrameworkDependent `
        -p:Version=$Version `
        --output $frameworkOutput
    if ($LASTEXITCODE -ne 0) {
        throw 'Framework-dependent publish failed.'
    }

    dotnet publish "$repositoryRoot\src\NmTputty.App\NmTputty.App.csproj" `
        -p:PublishProfile=Installed-x64 `
        -p:Version=$Version `
        --output $installerPublish
    if ($LASTEXITCODE -ne 0) {
        throw 'Installed publish failed.'
    }

    $portableExecutable = Join-Path $portableOutput 'nmtputty.exe'
    $portableMarker = Join-Path $portableOutput 'portable.marker'
    $portableLicense = Join-Path $portableOutput 'LICENSE.txt'
    $frameworkExecutable = Join-Path $frameworkOutput 'nmtputty.exe'
    $frameworkLicense = Join-Path $frameworkOutput 'LICENSE.txt'
    $installedExecutable = Join-Path $installerPublish 'nmtputty.exe'
    $installedLicense = Join-Path $installerPublish 'LICENSE.txt'
    foreach ($requiredPath in @(
        $portableExecutable,
        $portableMarker,
        $portableLicense,
        $frameworkExecutable,
        $frameworkLicense,
        $installedExecutable,
        $installedLicense
    )) {
        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            throw "Required package file is missing: $requiredPath"
        }
    }
    foreach ($brandedExecutable in @(
        $portableExecutable,
        $frameworkExecutable,
        $installedExecutable
    )) {
        $actualIconHash = Get-ExecutableIconPixelHash `
            -Path $brandedExecutable
        if ($actualIconHash -ne $expectedIconHash) {
            throw "Application branding icon mismatch: $brandedExecutable"
        }
    }

    $portableRoot = (Resolve-Path -LiteralPath $portableOutput).Path
    $portableFiles = Get-ChildItem -LiteralPath $portableRoot -File -Recurse |
        ForEach-Object {
            $_.FullName.Substring($portableRoot.Length + 1).Replace('\', '/')
        } |
        Sort-Object
    $expectedPortableFiles = @(
        'LICENSE.txt',
        'nmtputty.exe',
        'portable.marker'
    ) | Sort-Object
    if (Compare-Object $expectedPortableFiles $portableFiles) {
        throw 'Portable output must contain only nmtputty.exe, portable.marker, and LICENSE.txt.'
    }

    $installedRoot = (Resolve-Path -LiteralPath $installerPublish).Path
    $installedFiles = Get-ChildItem -LiteralPath $installedRoot -File -Recurse |
        ForEach-Object {
            $_.FullName.Substring($installedRoot.Length + 1).Replace('\', '/')
        } |
        Sort-Object
    $expectedInstalledFiles = @(
        'LICENSE.txt',
        'nmtputty.exe'
    ) | Sort-Object
    if (Compare-Object $expectedInstalledFiles $installedFiles) {
        throw 'Installed input must contain only nmtputty.exe and LICENSE.txt.'
    }

    dotnet tool restore
    if ($LASTEXITCODE -ne 0) {
        throw 'Installer tool restore failed.'
    }

    $installerArguments = @(
        'tool',
        'run',
        'vpk',
        '--',
        'pack',
        '--packId',
        'NmTputty',
        '--packVersion',
        $Version,
        '--packDir',
        $installerPublish,
        '--mainExe',
        'nmtputty.exe',
        '--runtime',
        'win-x64',
        '--packTitle',
        'NMT PuTTY',
        '--packAuthors',
        'NMT PuTTY contributors',
        '--icon',
        $installerIcon,
        '--outputDir',
        $installerOutput,
        '--noPortable',
        '--shortcuts',
        'StartMenuRoot'
    )
    if (-not [string]::IsNullOrWhiteSpace($InstallerSignParameters)) {
        $installerArguments += @(
            '--signParams',
            $InstallerSignParameters
        )
    }

    dotnet @installerArguments
    if ($LASTEXITCODE -ne 0) {
        throw 'Installer packaging failed.'
    }

    $installerPackageName = "NmTputty-$Version-full.nupkg"
    $installerSetupName = 'NmTputty-win-Setup.exe'
    $expectedInstallerFiles = @(
        'assets.win.json',
        $installerPackageName,
        $installerSetupName,
        'RELEASES',
        'releases.win.json'
    ) | Sort-Object
    $installerFiles = Get-ChildItem -LiteralPath $installerOutput -File |
        Sort-Object Name
    if (Compare-Object $expectedInstallerFiles $installerFiles.Name) {
        throw 'Installer output inventory is not the pinned five-file release set.'
    }

    $installerSetup = Join-Path $installerOutput $installerSetupName
    $installerPackage = Join-Path $installerOutput $installerPackageName
    $installerIndex = Join-Path $installerOutput 'releases.win.json'
    $setupStream = [System.IO.File]::OpenRead($installerSetup)
    try {
        $firstByte = $setupStream.ReadByte()
        $secondByte = $setupStream.ReadByte()
    }
    finally {
        $setupStream.Dispose()
    }

    if ($firstByte -ne 0x4D -or $secondByte -ne 0x5A) {
        throw 'Installer executable does not have a PE MZ signature.'
    }
    $setupIconHash = Get-ExecutableIconPixelHash -Path $installerSetup
    if ($setupIconHash -ne $expectedIconHash) {
        throw 'Installer branding icon does not match the application icon.'
    }

    $index = Get-Content -LiteralPath $installerIndex -Raw |
        ConvertFrom-Json
    $assets = @($index.Assets)
    $installerPackageFile = Get-Item -LiteralPath $installerPackage
    $installerPackageHash = (
        Get-FileHash -LiteralPath $installerPackage -Algorithm SHA256
    ).Hash
    if ($assets.Count -ne 1 -or
        $assets[0].PackageId -ne 'NmTputty' -or
        $assets[0].Version -ne $Version -or
        $assets[0].Type -ne 'Full' -or
        $assets[0].FileName -ne $installerPackageName -or
        [long]$assets[0].Size -ne $installerPackageFile.Length -or
        $assets[0].SHA256 -ne $installerPackageHash) {
        throw 'Installer release index does not match its full package.'
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $installerArchive = [System.IO.Compression.ZipFile]::OpenRead(
        $installerPackage)
    try {
        $archiveNames = @(
            $installerArchive.Entries |
                ForEach-Object FullName
        )
        foreach ($requiredEntry in @(
            'lib/app/LICENSE.txt',
            'lib/app/nmtputty.exe',
            'lib/app/nmtputty_ExecutionStub.exe',
            'lib/app/sq.version'
        )) {
            if ($requiredEntry -notin $archiveNames) {
                throw "Installer package is missing $requiredEntry."
            }
        }

        if ('lib/app/portable.marker' -in $archiveNames) {
            throw 'The installed package must not enable portable storage.'
        }

        $versionEntry = $installerArchive.GetEntry('lib/app/sq.version')
        $versionReader = [System.IO.StreamReader]::new(
            $versionEntry.Open())
        try {
            $versionMetadata = $versionReader.ReadToEnd()
        }
        finally {
            $versionReader.Dispose()
        }

        if ($versionMetadata -notmatch
                '<shortcutLocations>StartMenuRoot</shortcutLocations>' -or
            $versionMetadata -notmatch
                '<shortcutAumid>velopack\.NmTputty</shortcutAumid>' -or
            $versionMetadata -notmatch
                '<machineArchitecture>x64</machineArchitecture>') {
            throw 'Installer metadata lost its pinned shortcut, AUMID, or architecture.'
        }
    }
    finally {
        $installerArchive.Dispose()
    }

    Remove-Item -LiteralPath $installerPublish -Recurse -Force

    Compress-Archive `
        -Path (Join-Path $portableOutput '*') `
        -DestinationPath $portableArchive

    Get-ChildItem -LiteralPath $installerOutput -File |
        Move-Item -Destination $releaseRoot

    [System.IO.File]::WriteAllText(
        (Join-Path $releaseRoot 'BUILD-INPUTS.sha256'),
        "$releaseInputFingerprint`n",
        [System.Text.UTF8Encoding]::new($false))

    $manifestEntries = @(
        Get-ChildItem -LiteralPath $releaseRoot -File -Recurse
    ) |
        Sort-Object FullName |
        ForEach-Object {
            $relative = [System.IO.Path]::GetRelativePath(
                $releaseRoot,
                $_.FullName).Replace('\', '/')
            $hash = (Get-FileHash `
                -LiteralPath $_.FullName `
                -Algorithm SHA256).Hash.ToLowerInvariant()
            "$hash  $($_.Length)  $relative"
        }
    [System.IO.File]::WriteAllLines(
        $manifestPath,
        $manifestEntries,
        [System.Text.UTF8Encoding]::new($false))

    $stagedPayloads = @(
        Get-ChildItem -LiteralPath $releaseRoot -File -Recurse |
            Where-Object FullName -ne $manifestPath
    )
    if ($manifestEntries.Count -ne $stagedPayloads.Count) {
        throw 'Package manifest does not cover every staged payload exactly once.'
    }

    $previousDistribution = Join-Path $stagingRoot '.previous-dist'
    $hadPreviousDistribution = Test-Path -LiteralPath $distributionRoot
    if ($hadPreviousDistribution) {
        Move-Item `
            -LiteralPath $distributionRoot `
            -Destination $previousDistribution
    }

    try {
        Move-Item -LiteralPath $releaseRoot -Destination $distributionRoot
    }
    catch {
        if ($hadPreviousDistribution -and
            -not (Test-Path -LiteralPath $distributionRoot) -and
            (Test-Path -LiteralPath $previousDistribution)) {
            Move-Item `
                -LiteralPath $previousDistribution `
                -Destination $distributionRoot
        }

        throw
    }

    if (Test-Path -LiteralPath $previousDistribution) {
        Remove-Item -LiteralPath $previousDistribution -Recurse -Force
    }
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force

    $finalPortableExecutable = Join-Path `
        $distributionRoot `
        'nmtputty-portable-win-x64\nmtputty.exe'
    $finalFrameworkExecutable = Join-Path `
        $distributionRoot `
        'nmtputty-framework-dependent\nmtputty.exe'
    $finalInstallerExecutable = Join-Path `
        $distributionRoot `
        $installerSetupName
    $finalPortableArchive = Join-Path `
        $distributionRoot `
        "nmtputty-$Version-portable-win-x64.zip"
    $finalManifest = Join-Path $distributionRoot 'SHA256SUMS.txt'
    Get-Item -LiteralPath `
        $finalPortableExecutable, `
        $finalPortableArchive, `
        $finalFrameworkExecutable, `
        $finalInstallerExecutable, `
        $finalManifest |
        Select-Object FullName, Length, LastWriteTime
}
catch {
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }

    throw
}
