#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    if (git status --porcelain) { throw 'Pack from a clean committed checkout.' }
    if (Test-Path -LiteralPath $output) { throw "The output must be a new directory: $output" }

    $commit = git rev-parse HEAD
    $branch = git branch --show-current
    $repository = 'https://github.com/galenblakeman/WinMon'
    $sdk = dotnet --version
    $nuget = (dotnet nuget --version | Select-Object -Last 1).Trim()
    $platform = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    $architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    $version = ([xml](Get-Content -Raw src/SharedMonCore.Pack.props)).Project.PropertyGroup.SharedMonCoreVersion
    $publishedManifest = "handoff/shared-moncore/$version/shared-packages.json"
    if (git log -1 --all --format=%H -- $publishedManifest) {
        throw "Version $version already has canonical archives. Retrieve $publishedManifest and its archives, or assign a new version."
    }

    $ids = @('MonCore', 'MonCore.Headless', 'MonCore.Terminal', 'MonCore.Mcp', 'MonCore.Ai')

    $scratch = Join-Path (Join-Path $PWD 'artifacts') "shared-pack-$([Guid]::NewGuid())"
    $feed = Join-Path $scratch 'feed'
    New-Item -ItemType Directory -Path $feed | Out-Null

    $config = Join-Path $scratch 'NuGet.Config'
    @"
<configuration>
  <packageSources>
    <clear />
    <add key="canonical" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="canonical">
      <package pattern="MonCore" />
      <package pattern="MonCore.*" />
    </packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config

    $options = @('-m:1', '-p:UseSharedCompilation=false', '-p:SharedPackageBuild=true',
        "-p:RepositoryCommit=$commit", "-p:ArtifactsPath=$scratch/build")

    $packages = foreach ($id in $ids) {
        $project = "src/$id/$id.csproj"
        dotnet restore $project @options --configfile $config | Out-Host
        dotnet pack $project @options -c Release --no-restore -o $feed | Out-Host
        $name = "$id.$version.nupkg"
        $path = Join-Path $feed $name
        $archive = [IO.Compression.ZipFile]::OpenRead($path)
        try {
            $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
            try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata }
            finally { $reader.Dispose() }
        }
        finally { $archive.Dispose() }

        if ($metadata.id -cne $id -or $metadata.version -cne $version -or
            $metadata.repository.commit -cne $commit -or $metadata.repository.url -cne $repository) {
            throw "Unexpected package identity or source metadata: $name"
        }

        $dependencies = [ordered]@{}
        foreach ($dependency in $metadata.dependencies.group.dependency) {
            $dependencies[$dependency.id] = $dependency.version
        }
        $expected = switch ($id) {
            'MonCore.Headless' { 'MonCore' }
            'MonCore.Terminal' { 'MonCore' }
            'MonCore.Mcp' { 'MonCore.Headless' }
            'MonCore.Ai' { 'MonCore' }
        }
        $shared = @($dependencies.Keys | Where-Object { $_ -in $ids })
        if ($shared.Count -ne @($expected | Where-Object { $_ }).Count -or
            ($expected -and $dependencies[$expected] -cne "[$version]")) {
            throw "Unexpected shared dependency range: $name"
        }

        [ordered]@{
            id = $id
            version = $version
            file = $name
            sourceCommit = $commit
            targetFramework = $metadata.dependencies.group.targetFramework
            dependencies = $dependencies
            sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
            contentHash = [Convert]::ToBase64String(
                [Security.Cryptography.SHA512]::HashData([IO.File]::ReadAllBytes($path)))
        }
    }

    [ordered]@{
        repository = $repository
        branch = $branch
        sourceCommit = $commit
        sdk = $sdk
        nuget = $nuget
        powershell = $PSVersionTable.PSVersion.ToString()
        git = git --version
        buildPlatform = "$platform, $architecture"
        packages = @($packages)
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $feed 'shared-packages.json')

    New-Item -ItemType Directory -Force -Path (Split-Path $output -Parent) | Out-Null
    Move-Item -LiteralPath $feed -Destination $output
    Write-Host "Canonical packages and hashes: $output"
}
finally {
    Pop-Location
}
