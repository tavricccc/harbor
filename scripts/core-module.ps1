# Shared source and version information for build/package scripts.
function Get-GopeedModule {
    param([string]$Repository)
    Push-Location $Repository
    try {
        $module = go list -m -json github.com/GopeedLab/gopeed | ConvertFrom-Json
        if ($LASTEXITCODE) { throw 'Cannot resolve the Gopeed module' }
        if ($module.Replace) { throw 'Release builds require the official Gopeed module; remove the local replace directive' }
        $source = go mod download -json "$($module.Path)@$($module.Version)" | ConvertFrom-Json
        if ($LASTEXITCODE) { throw 'Cannot download the Gopeed source' }
        $release = [IO.File]::ReadAllText((Join-Path $Repository 'core/upstream.json')) | ConvertFrom-Json
        if ($release.moduleVersion -ne $module.Version) { throw 'Run scripts/update-core.ps1 to synchronize the Gopeed release metadata' }
        [pscustomobject]@{
            Release = $release.release
            Version = $module.Version
            Directory = $source.Dir
            Zip = $source.Zip
            Sum = $source.Sum
        }
    } finally { Pop-Location }
}

# Harbor-local fixes in core/patches apply to a copy of the locked module under
# work/, never to the module cache, and a generated workspace points Go at it.
# go.mod keeps naming the official module. Without patches this turns the
# workspace off.
function Use-PatchedGopeed {
    param([string]$Repository, $Module)
    $patches = @(Get-ChildItem -LiteralPath (Join-Path $Repository 'core/patches') -Filter '*.patch' -File -ErrorAction SilentlyContinue | Sort-Object Name)
    if (!$patches.Count) {
        $env:GOWORK = 'off'
        return $null
    }
    $work = Join-Path $Repository 'work'
    $identity = $Module.Version + "`n" + (($patches | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join "`n")
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity))).Substring(0, 12).ToLowerInvariant()
    $name = "gopeed-$hash"
    $target = Join-Path $work $name
    if (!(Test-Path -LiteralPath (Join-Path $target 'go.mod'))) {
        $stage = "$target.tmp"
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
        Copy-Item -LiteralPath $Module.Directory -Destination $stage -Recurse
        Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { $_.IsReadOnly = $false }
        foreach ($patch in $patches) {
            git -C $Repository apply --whitespace=nowarn "--directory=work/$name.tmp" $patch.FullName
            if ($LASTEXITCODE) { throw "core/patches/$($patch.Name) no longer applies to Gopeed $($Module.Version); refresh or remove it" }
        }
        Move-Item -LiteralPath $stage -Destination $target
    }
    Get-ChildItem -LiteralPath $work -Directory -Filter 'gopeed-*' | Where-Object Name -ne $name | Remove-Item -Recurse -Force
    $goVersion = (Select-String -LiteralPath (Join-Path $Repository 'go.mod') -Pattern '^go\s+(\S+)').Matches[0].Groups[1].Value
    $workspace = Join-Path $work 'gopeed.work'
    [IO.File]::WriteAllText($workspace, "go $goVersion`n`nuse ..`n`nreplace github.com/GopeedLab/gopeed => ./$name`n")
    $env:GOWORK = $workspace
    [pscustomobject]@{ Directory = $target; Patches = $patches.Name }
}
