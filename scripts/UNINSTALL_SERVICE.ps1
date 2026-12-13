# PowerShell-скрипт корректной остановки и удаления службы OneSPrometheusExporter
$ErrorActionPreference = "Stop"

$serviceName = "OneSPrometheusExporter"
$port = 9091

# Проверка прав администратора
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "[FATAL] Запустите скрипт от имени Администратора!" -ForegroundColor Red
    exit 1
}

$existingService = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existingService) {
    Write-Host "Остановка службы $serviceName..." -ForegroundColor Yellow
    Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1

    Write-Host "Удаление службы $serviceName..." -ForegroundColor Yellow
    sc.exe delete $serviceName | Out-Null
    Start-Sleep -Seconds 1
    Write-Host "Служба $serviceName успешно удалена." -ForegroundColor Green
} else {
    Write-Host "Служба $serviceName не найдена в системе." -ForegroundColor Gray
}

# Очистка правила брандмауэра
$firewallRuleName = "OneS_Prometheus_Exporter_$port"
$rule = Get-NetFirewallRule -Name $firewallRuleName -ErrorAction SilentlyContinue
if ($rule) {
    $rule | Remove-NetFirewallRule
    Write-Host "Правило брандмауэра $firewallRuleName удалено." -ForegroundColor Green
}

Write-Host "Операция завершена." -ForegroundColor Green
