# Builds one plugin's package into out\ and writes its size and checksum into plugins.json, the list the manager reads.
#   powershell -File build.ps1 efmi-to-eff
param([Parameter(Mandatory)][string]$Plugin)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$project = @(Get-ChildItem "$Plugin\src\*.csproj")[0].FullName
$utf8 = New-Object Text.UTF8Encoding $false
$about = [IO.File]::ReadAllText("$PSScriptRoot\$Plugin\plugin.json", $utf8)
$version = ($about | ConvertFrom-Json).version
$folder = "$PSScriptRoot\out\$Plugin"
$package = "$PSScriptRoot\out\$Plugin-$version.zip"
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force -Confirm:$false }
if (Test-Path $package) { Remove-Item $package -Force -Confirm:$false }
dotnet publish $project -c Release -o $folder --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The plugin was not built.' }
Get-ChildItem $folder -Filter *.pdb | Remove-Item -Confirm:$false
Copy-Item "$PSScriptRoot\$Plugin\plugin.json", "$PSScriptRoot\LICENSE" $folder
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $package)

# The entry is the plugin's own plugin.json with the file added; other plugins' entries stay as they are.
$file = [ordered]@{
    url = "https://github.com/uyujkk/Integrated_Mod_Manager_Plugins/releases/download/$Plugin-$version/$Plugin-$version.zip"
    size = (Get-Item $package).Length
    sha256 = (Get-FileHash $package -Algorithm SHA256).Hash.ToLowerInvariant()
}
$list = "$PSScriptRoot\plugins.json"
$others = @()
if (Test-Path $list) { $others = @(([IO.File]::ReadAllText($list, $utf8) | ConvertFrom-Json).plugins | Where-Object { $_.id -ne $Plugin }) }
$entry = $about | ConvertFrom-Json | Add-Member -NotePropertyName file -NotePropertyValue $file -PassThru
$json = [ordered]@{ plugins = @($others) + @($entry) } | ConvertTo-Json -Depth 12
[IO.File]::WriteAllText($list, ($json -replace "`r`n", "`n") + "`n", $utf8)
"$package  $($file.size) bytes  $($file.sha256)"
