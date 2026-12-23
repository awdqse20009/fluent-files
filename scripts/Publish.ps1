# Публикация Fluent Files в автономную папку (self-contained: .NET 8 + Windows App SDK внутри).
# Требуется .NET 8 SDK. Запуск:  powershell -ExecutionPolicy Bypass -File scripts\Publish.ps1
param(
    [string]$Configuration = 'Release',
    [string]$Output = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\FluentFiles')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\FluentFiles.App\FluentFiles.App.csproj'

& dotnet publish $project -c $Configuration -p:Platform=x64 -r win-x64 --self-contained true -o $Output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }

# dotnet publish для WinUI 3 unpackaged не копирует скомпилированные XAML-ресурсы (.xbf) и PRI-файл.
# Копируем их из обычного вывода сборки, иначе опубликованное приложение падает при старте.
$buildDir = Join-Path $root "src\FluentFiles.App\bin\x64\$Configuration\net8.0-windows10.0.19041.0\win-x64"
Copy-Item (Join-Path $buildDir 'FluentFiles.pri') (Join-Path $Output 'FluentFiles.pri') -Force
Get-ChildItem $buildDir -Recurse -Filter '*.xbf' | ForEach-Object {
    $relative = $_.FullName.Substring($buildDir.Length + 1)
    $target = Join-Path $Output $relative
    New-Item -ItemType Directory -Force -Path (Split-Path $target) | Out-Null
    Copy-Item $_.FullName $target -Force
}

Write-Host "Готово: $Output"
Write-Host "Запуск:  $(Join-Path $Output 'FluentFiles.exe')"
