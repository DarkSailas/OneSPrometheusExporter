# PowerShell-скрипт установки/обновления службы OneSPrometheusExporter
$ErrorActionPreference = "Stop"

$serviceName = "OneSPrometheusExporter"
$displayName = "1С Мониторинг Prometheus"
$description = "Служба сбора и экспорта метрик кластера 1С:Предприятие 8.3 в систему мониторинга Prometheus."
$port = 9091
$hostName = "localhost"

# Проверка прав администратора
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "[FATAL] Запустите скрипт от имени Администратора!" -ForegroundColor Red
    exit 1
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$candidates = @(
    (Join-Path $scriptDir "OneSPrometheusExporter.Service.exe"),
    (Join-Path $scriptDir "OneSPrometheusExporter.exe"),
    (Join-Path (Split-Path -Parent $scriptDir) "OneSPrometheusExporter.Service.exe"),
    (Join-Path (Split-Path -Parent $scriptDir) "publish\Service\OneSPrometheusExporter.Service.exe")
)

$exePath = $null
foreach ($c in $candidates) {
    if (Test-Path $c) {
        $exePath = $c
        break
    }
}

if (-not $exePath) {
    Write-Host "[FATAL] Исполняемый файл службы OneSPrometheusExporter.Service.exe не найден!" -ForegroundColor Red
    exit 1
}

$exePath = [System.IO.Path]::GetFullPath($exePath)
$binPath = '"' + $exePath + '"'

# Определение параметров сервера из appsettings.json
$configCandidates = @(
    (Join-Path (Split-Path -Parent $exePath) "appsettings.json"),
    (Join-Path $scriptDir "appsettings.json")
)

$configPath = $null
foreach ($cp in $configCandidates) {
    if (Test-Path $cp) {
        $configPath = $cp
        break
    }
}

if ($configPath) {
    $rawConfig = Get-Content $configPath -Raw -Encoding UTF8
    try {
        # Очистка однострочных комментариев // ... для совместимости со встроенным ConvertFrom-Json в PowerShell 5.1
        $cleanJson = $rawConfig -replace '(?m)^\s*//.*$', '' -replace '(?m)\s+//.*$', ''
        $json = $cleanJson | ConvertFrom-Json
        if ($json.Server) {
            if ($json.Server.Port) { $port = [int]$json.Server.Port }
            if ($json.Server.Host) { $hostName = [string]$json.Server.Host }
        }
        if (($hostName -eq "localhost" -or [string]::IsNullOrWhiteSpace($hostName)) -and $json.OneS -and $json.OneS.RasHost) {
            $hostName = [string]$json.OneS.RasHost
        }
    } catch { }

    # Резервный парсинг регулярными выражениями (на случай любых синтаксических особенностей JSON)
    if ([string]::IsNullOrWhiteSpace($hostName) -or $hostName -eq "localhost") {
        if ($rawConfig -match '"Host"\s*:\s*"([^"]+)"') {
            $candHost = $matches[1].Trim()
            if ($candHost -and $candHost -ne "localhost") { $hostName = $candHost }
        }
    }
    if ([string]::IsNullOrWhiteSpace($hostName) -or $hostName -eq "localhost") {
        if ($rawConfig -match '"RasHost"\s*:\s*"([^"]+)"') {
            $candRasHost = $matches[1].Trim()
            if ($candRasHost -and $candRasHost -ne "localhost" -and $candRasHost -ne "127.0.0.1") { $hostName = $candRasHost }
        }
    }
    if ($rawConfig -match '"Port"\s*:\s*(\d+)') {
        $port = [int]$matches[1]
    }
}

if ([string]::IsNullOrWhiteSpace($hostName) -or $hostName -eq "*" -or $hostName -eq "0.0.0.0" -or $hostName -eq "+") {
    $hostName = "localhost"
}

$existingService = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existingService) {
    Write-Host "Обновление параметров службы $serviceName..." -ForegroundColor Yellow
    Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1

    $res = sc.exe config $serviceName binPath= $binPath DisplayName= $displayName start= auto 2>&1
    if ($LASTEXITCODE -ne 0 -or $res -match "отмечена для удаления") {
        Write-Host "Служба удерживается процессом mmc (services.msc). Закрываем окно Службы..." -ForegroundColor Yellow
        Stop-Process -Name mmc -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        sc.exe delete $serviceName | Out-Null
        Start-Sleep -Seconds 2
        New-Service -Name $serviceName -BinaryPathName $binPath -DisplayName $displayName -Description $description -StartupType Automatic | Out-Null
    } else {
        sc.exe description $serviceName $description | Out-Null
    }
} else {
    Write-Host "Первичная установка службы $serviceName (OneSPrometheusExporter.Service.exe)..." -ForegroundColor Yellow
    $res = New-Service -Name $serviceName -BinaryPathName $binPath -DisplayName $displayName -Description $description -StartupType Automatic 2>&1
    if ($LASTEXITCODE -ne 0 -or $res -match "отмечена для удаления") {
        Write-Host "Освобождение зависшего дескриптора службы (закрытие services.msc)..." -ForegroundColor Yellow
        Stop-Process -Name mmc -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        sc.exe delete $serviceName | Out-Null
        Start-Sleep -Seconds 2
        New-Service -Name $serviceName -BinaryPathName $binPath -DisplayName $displayName -Description $description -StartupType Automatic | Out-Null
    }
}

sc.exe failure $serviceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null

# Добавление правила в Windows Firewall
$firewallRuleName = "OneS_Prometheus_Exporter_$port"
Get-NetFirewallRule -Name $firewallRuleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
New-NetFirewallRule -Name $firewallRuleName `
    -DisplayName "$displayName (TCP $port)" `
    -Direction Inbound `
    -LocalPort $port `
    -Protocol TCP `
    -Action Allow `
    -Profile Any | Out-Null

Write-Host "Служба $serviceName успешно зарегистрирована и настроена (тип запуска: Автоматически)." -ForegroundColor Green
Write-Host "Правило брандмауэра для TCP порта $port добавлено." -ForegroundColor Green
Write-Host "Состояние службы: Остановлена (по умолчанию)." -ForegroundColor Yellow
Write-Host "Для ручного запуска службы выполните: Start-Service $serviceName" -ForegroundColor Cyan
Write-Host "  URL метрик:    http://${hostName}:$port/metrics" -ForegroundColor DarkCyan
Write-Host "  URL проверки:  http://${hostName}:$port/healthz" -ForegroundColor DarkCyan
