# Сборка планировщика (CodeWalker, .NET Framework 4.8) через MSBuild из Build Tools 2022
# и .NET SDK 8, установленный в %LOCALAPPDATA%\Microsoft\dotnet-sdk.
param([string]$Configuration = "Release")
$sdk = "$env:LOCALAPPDATA\Microsoft\dotnet-sdk"
$sdkVer = (Get-ChildItem "$sdk\sdk" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
$env:PATH = "$sdk;$env:PATH"
$env:DOTNET_ROOT = $sdk
$env:DOTNET_MULTILEVEL_LOOKUP = 0
$env:MSBuildSDKsPath = "$sdk\sdk\$sdkVer\Sdks"
$env:MSBuildEnableWorkloadResolver = "false"
$msbuild = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild "$PSScriptRoot\CodeWalker\CodeWalker.csproj" -restore "-p:Configuration=$Configuration" -nologo -v:m -m
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# CodeWalker loads its compiled shaders and map icons from folders next to the exe.
$out = "$PSScriptRoot\CodeWalker\bin\$Configuration\net48"
foreach ($dir in "Shaders", "icons", "Data") {
    robocopy "$PSScriptRoot\$dir" "$out\$dir" /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Error "copy $dir failed"; exit 1 }
}
Copy-Item "$PSScriptRoot\Notice.txt" $out -Force
exit 0
