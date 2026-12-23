# Создаёт ярлыки «Fluent Files.lnk» в корне проекта и на рабочем столе.
# Запуск:  powershell -ExecutionPolicy Bypass -File scripts\CreateShortcut.ps1
param(
    [string]$ExePath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\FluentFiles\FluentFiles.exe'),
    [switch]$NoDesktop
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $ExePath)) {
    throw "Не найден $ExePath. Сначала выполните scripts\Publish.ps1"
}

$exe = (Resolve-Path $ExePath).Path
$workDir = Split-Path $exe -Parent
$shell = New-Object -ComObject WScript.Shell

$targets = @((Join-Path (Split-Path -Parent $PSScriptRoot) 'Fluent Files.lnk'))
if (-not $NoDesktop) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    if ($desktop) { $targets += (Join-Path $desktop 'Fluent Files.lnk') }
}

foreach ($lnk in $targets) {
    $shortcut = $shell.CreateShortcut($lnk)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $workDir
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Description = 'Fluent Files — файловый менеджер для Windows 11'
    $shortcut.Save()
    Write-Host "Создан ярлык: $lnk"
}
