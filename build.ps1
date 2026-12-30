# Збірка MyLauncher на Windows. Потрібно: .NET SDK 10, для інсталяторів - Inno Setup 6.
param([string]$UpdateRepo = "", [string]$Version = "", [switch]$SkipInstaller)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
if (-not $Version) { $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Версія має бути у форматі 3.0.1 (тег v3.0.1), а не '$Version'" }

# без адреси репозиторію зібраний лаунчер ніколи не знайде оновлень: пробуємо взяти її з git
if (-not $UpdateRepo) { $UpdateRepo = "$(([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.UpdateRepo)".Trim() }
if (-not $UpdateRepo -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $ErrorActionPreference = "Continue"
    $origin = git remote get-url origin 2>$null
    $ErrorActionPreference = "Stop"
    if ("$origin" -match 'github\.com[:/]([\w.\-]+/[\w.\-]+?)(\.git)?/?$') { $UpdateRepo = $Matches[1] }
}
if ($UpdateRepo) { Write-Host "Репозиторій оновлень: $UpdateRepo" }
else { Write-Warning "UpdateRepo не задано: ця збірка НЕ зможе перевіряти оновлення. Запустіть: build.ps1 -UpdateRepo власник/репозиторій" }

# порожнє значення не передаємо: воно перекрило б UpdateRepo з Directory.Build.props
$repo = @(); if ($UpdateRepo) { $repo = @("-p:UpdateRepo=$UpdateRepo") }

function Run($exe) {
    & $exe @args
    if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
}

Remove-Item publish, release -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory release | Out-Null

Run dotnet run --project tests\MyLauncher.Tests -c Release -f net10.0
Run dotnet run --project tests\MyLauncher.Tests -c Release -f net46

Run dotnet publish src\MyLauncher.App -c Release -f net46 -o publish\Legacy @repo "-p:Version=$Version"
Run dotnet publish src\MyLauncher.App -c Release -f net10.0-windows -r win-x64 --self-contained true `
    "-p:PublishSingleFile=true" "-p:IncludeNativeLibrariesForSelfExtract=true" "-p:PublishReadyToRun=true" -o publish\Modern @repo "-p:Version=$Version"

# самоперевірка: кожна сторінка в кожній темі та мові
foreach ($edition in "Legacy", "Modern") {
    $started = Get-Date
    $p = Start-Process "publish\$edition\MyLauncher.exe" --selftest -PassThru -WorkingDirectory $PSScriptRoot
    $null = $p.Handle
    if (-not $p.WaitForExit(600000)) { $p.Kill(); throw "$edition self-test timeout" }
    if ($p.ExitCode -ne 0) {
        Write-Host "Exit code: $($p.ExitCode)"
        if (Test-Path selftest-error.txt) { Get-Content selftest-error.txt | Out-Host }
        else {
            # аварія до запуску самоперевірки: подробиці є лише в журналі Windows
            Start-Sleep 5
            Get-WinEvent -FilterHashtable @{ LogName = "Application"; StartTime = $started; Level = 1, 2 } -ErrorAction SilentlyContinue |
                ForEach-Object { Write-Host $_.ProviderName; Write-Host $_.Message }
        }
        throw "$edition self-test failed"
    }
    if (Test-Path selftest-bindings.txt) {
        Write-Warning "$edition binding messages:"
        Get-Content selftest-bindings.txt
        Remove-Item selftest-bindings.txt
    }

    # portable: та сама програма плюс portable.flag (дані поруч із EXE)
    New-Item -ItemType Directory "publish\Portable-$edition" -Force | Out-Null
    Copy-Item "publish\$edition" "publish\Portable-$edition\MyLauncher" -Recurse
    New-Item -ItemType File "publish\Portable-$edition\MyLauncher\portable.flag" | Out-Null
    Compress-Archive "publish\Portable-$edition\MyLauncher" "release\MyLauncher-$edition-Portable.zip"
}

if (-not $SkipInstaller) {
    $iscc = @(${env:ProgramFiles(x86)}, $env:ProgramFiles) |
        ForEach-Object { "$_\Inno Setup 6\ISCC.exe"; "$_\Inno Setup 7\ISCC.exe" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup не знайдено (або запустіть із -SkipInstaller)" }
    Run $iscc /DEdition=Legacy "/DAppVersion=$Version" installer\MyLauncher.iss
    Run $iscc /DEdition=Modern "/DAppVersion=$Version" installer\MyLauncher.iss
}

# контрольні суми: лаунчер перевіряє їх перед оновленням
Get-ChildItem release -File | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower()
    Set-Content "$($_.FullName).sha256" "$hash  $($_.Name)" -Encoding ascii
}
Get-ChildItem release
