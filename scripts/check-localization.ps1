#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'localization.ps1')
$catalog = Get-HarborCatalog $repo 'en-US'
$languages = Get-HarborLanguages $repo
foreach ($language in $languages) {
    $translation = Get-HarborCatalog $repo $language.id
    $difference = Compare-Object @($catalog.Keys | Sort-Object) @($translation.Keys | Sort-Object)
    if ($difference) { throw "Translation keys differ: $($language.id)" }
}
$references = 0
$sources = [Text.StringBuilder]::new()
foreach ($file in @(git -C $repo ls-files 'src/Harbor/*.cs' 'src/Harbor/*.xaml' 'src/HarborSetup/*.cs' 'core/*.go')) {
    $source = [IO.File]::ReadAllText((Join-Path $repo $file))
    [void]$sources.Append($source)
    foreach ($match in [regex]::Matches($source, '(?:Strings\.(?:Get|Format)|localization\.Text)\("(?<key>[\w.]+)"|\{loc:Localize Key=(?<key>[\w.]+)\}')) {
        $key = $match.Groups['key'].Value
        if (!$catalog.ContainsKey($key)) { throw "Unknown localization key in ${file}: $key" }
        $references++
    }
}
# Keys also reach Strings.Get through helpers, so a key counts as used wherever its literal appears.
$all = $sources.ToString()
$unused = @($catalog.Keys | Where-Object { !$all.Contains("`"$_`"") -and !$all.Contains("Key=$_}") } | Sort-Object)
if ($unused) { throw "Unused localization keys: $($unused -join ', ')" }
Write-Host "Localization source references verified: $references; no unused keys"
