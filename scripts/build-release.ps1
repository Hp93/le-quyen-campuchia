param(
    [ValidateSet('linux/amd64', 'linux/arm64')]
    [string]$Platform = 'linux/amd64'
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $repositoryRoot
try {
    $changes = git status --porcelain
    if ($LASTEXITCODE -ne 0) { throw 'Cannot check the Git repository.' }
    if ($changes) { throw ('Commit or resolve the listed changes before building: ' + ($changes -join ', ')) }

    $dockerOs = docker info --format '{{.OSType}}'
    if ($LASTEXITCODE -ne 0 -or $dockerOs -ne 'linux') { throw 'Start Docker Desktop with the Linux engine.' }

    dotnet test Campuchia.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    $releaseTag = git rev-parse --short=12 HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the release commit.' }
    $imageRef = "campuchia:${releaseTag}"

    docker buildx build --platform $Platform --provenance=false --load --tag $imageRef .
    if ($LASTEXITCODE -ne 0) { throw 'Image build failed. Check Docker and NAS platform support.' }

    $imageDetails = docker image inspect $imageRef --format '{{.Os}}/{{.Architecture}} user={{.Config.User}}'
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect the image.' }

    New-Item -ItemType Directory -Force -Path artifacts | Out-Null
    $archivePath = "artifacts/campuchia-${releaseTag}.tar"
    docker save --output $archivePath $imageRef
    if ($LASTEXITCODE -ne 0) { throw 'Image export failed.' }

    Write-Host "Image: $imageRef"
    Write-Host "Platform and user: $imageDetails"
    Write-Host "Archive: $((Resolve-Path $archivePath).Path)"
}
finally {
    Pop-Location
}
