# Защита кода Планера: прогоняет собранный CodeWalker.exe через ConfuserEx.
# Обфусцируется ТОЛЬКО CodeWalker.exe (твой код). Ядро CodeWalker (Core/WinForms, MIT) не трогаем.
# Запуск:  powershell -ExecutionPolicy Bypass -File installer\obfuscate.ps1 -Cli <путь к Confuser.CLI.exe> [-Bin <папка сборки>]
# По умолчанию папка сборки — CodeWalker\bin\Release\net48 рядом со скриптом.
# Результат: CodeWalker.exe в папке сборки заменён на защищённый (оригинал сохранён как CodeWalker.exe.plain).
#
# ВАЖНО: ConfuserEx не открывает файлы с путём длиннее 260 символов (предел Windows), а папка
# сессии очень длинная. Поэтому работаем в короткой папке C:\po-obf и копируем результат обратно.
param(
    [Parameter(Mandatory = $true)][string]$Cli,
    [string]$Bin
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Bin) { $Bin = Join-Path $root 'CodeWalker\bin\Release\net48' }
$exe = Join-Path $Bin 'CodeWalker.exe'
if (-not (Test-Path $Cli)) { throw ("Net Confuser.CLI.exe: " + $Cli) }
if (-not (Test-Path $exe)) { throw ("Net CodeWalker.exe, sobery snachala: " + $exe) }

$work = 'C:\po-obf'
$wbin = Join-Path $work 'bin'
$wout = Join-Path $work 'out'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $wbin, $wout | Out-Null

Write-Host '[1/4] kopiruyu sborku v korotkuyu papku...'
Copy-Item (Join-Path $Bin '*') -Destination $wbin -Recurse -Force

$proj = Get-Content (Join-Path $PSScriptRoot 'Planer.crproj') -Raw
$proj = $proj.Replace('{BASE}', $wbin).Replace('{OUT}', $wout)
$projPath = Join-Path $work 'Planer.crproj'
Set-Content -Path $projPath -Value $proj -Encoding UTF8

Write-Host '[2/4] ConfuserEx zashchishchaet CodeWalker.exe...'
& $Cli -n $projPath
if ($LASTEXITCODE -ne 0) { throw ("ConfuserEx oshibka " + $LASTEXITCODE) }

$protected = Join-Path $wout 'CodeWalker.exe'
if (-not (Test-Path $protected)) { throw 'ConfuserEx ne sozdal zashchishchennyy CodeWalker.exe' }

Write-Host '[3/4] proverka: validnaya sborka .NET...'
$asm = [System.Reflection.AssemblyName]::GetAssemblyName($protected)
Write-Host ('    versiya ' + $asm.Version + ', razmer ' + [int]((Get-Item $protected).Length / 1MB) + ' MB')

Write-Host '[4/4] zamena v papke sborki (original -> CodeWalker.exe.plain)...'
Copy-Item $exe (Join-Path $Bin 'CodeWalker.exe.plain') -Force
Copy-Item $protected $exe -Force
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
Write-Host ('Gotovo: ' + $exe + ' zashchishchen.')
