# 预发布包依赖钉扎：alpha 包的 nuspec 中，对稳定包（nuget.slnx 名单）的依赖版本
# 从预发布号改写为已发布稳定版，保证安装时 restore 指向真实在架版本。
# 用法: pwsh scripts/pin-prerelease-deps.ps1 -ArtifactsDir ./artifacts -StableVersion 0.2.0
param(
  [Parameter(Mandatory)][string]$ArtifactsDir,
  [Parameter(Mandatory)][string]$StableVersion
)
$ErrorActionPreference = 'Stop'

# 稳定包名单 = nuget.slnx 内全部工程名
[xml]$slnx = Get-Content 'nuget.slnx' -Raw
$stableIds = @{}
foreach ($p in $slnx.Solution.Folder.Project) {
  if ($p.Path) { $stableIds[[IO.Path]::GetFileNameWithoutExtension($p.Path)] = $true }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$pkgs = Get-ChildItem $ArtifactsDir -Filter '*.nupkg' -File
foreach ($pkg in $pkgs) {
  $zip = [IO.Compression.ZipFile]::Open($pkg.FullName, 'Update')
  try {
    $entry = $zip.Entries | Where-Object { $_.FullName -like '*.nuspec' } | Select-Object -First 1
    $reader = New-Object IO.StreamReader($entry.Open())
    $xmlText = $reader.ReadToEnd(); $reader.Close()
    [xml]$nuspec = $xmlText
    $changed = $false
    foreach ($dep in $nuspec.SelectNodes('//*[local-name()="dependency"]')) {
      $id = $dep.GetAttribute('id')
      if ($stableIds.ContainsKey($id) -and $dep.GetAttribute('version') -ne $StableVersion) {
        $dep.SetAttribute('version', $StableVersion)
        $changed = $true
      }
    }
    if ($changed) {
      $entry.Delete()
      $newEntry = $zip.CreateEntry($entry.FullName)
      $writer = New-Object IO.StreamWriter($newEntry.Open())
      $writer.Write($nuspec.OuterXml); $writer.Close()
      Write-Host "Pinned stable deps in $($pkg.Name) -> $StableVersion"
    }
  } finally { $zip.Dispose() }
}
