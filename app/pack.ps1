# Builds the my space installer and update packages with Velopack.
#
#   cd app; .\pack.ps1                 # -> app\releases\ (Setup.exe, full/delta packages, releases.win.json)
#   .\pack.ps1 -Version 2.0.1          # a different version than the project's <Version>
#
# Publishing (needs a GitHub token with access to Endermost/Animee-space):
#   dotnet vpk upload github --outputDir releases --repoUrl https://github.com/Endermost/Animee-space `
#     --token (gh auth token) --pre --tag "app-v<version>" --releaseName "my space <version> (Windows app)" --publish
# Releases go out as pre-releases: the old Electron app only reads the release GitHub marks
# "latest" (its latest.yml), so it is untouched; the new app reads pre-releases (Services/Updates.cs).

param(
    [string]$Version,
    [string]$Runtime = "win-x64"
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not $Version) {
    $Version = ([xml](Get-Content "MySpace\MySpace.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if (-not $Version) { throw "No <Version> in MySpace\MySpace.csproj" }

$publish = Join-Path $PSScriptRoot "artifacts\publish-$Runtime"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

dotnet publish "MySpace\MySpace.csproj" -c Release -r $Runtime --self-contained true `
    -p:Platform=$($Runtime.Split('-')[1]) -p:PublishSingleFile=false -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

dotnet tool restore | Out-Null
# packId MySpaceApp: Velopack installs to %LOCALAPPDATA%\MySpaceApp, apart from the app's data in
# %LOCALAPPDATA%\MySpace, which an uninstall must not touch.
# packTitle: the Start menu name. "(new)" while the Electron app (its own "my space" shortcut) is
# still installed; drop it when Electron is retired.
dotnet vpk pack --packId MySpaceApp --packVersion $Version --packDir $publish --mainExe MySpace.exe `
    --packTitle "my space (new)" --packAuthors "3ellwa" --icon "MySpace\Assets\AppIcon.ico" --outputDir releases
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

Write-Host "Done: $(Join-Path $PSScriptRoot 'releases')"
