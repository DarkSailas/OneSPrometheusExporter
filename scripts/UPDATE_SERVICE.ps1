# PowerShell-скрипт горячего обновления исполняемых файлов службы OneSPrometheusExporter
$ErrorActionPreference = "Stop"

$serviceName = "OneSPrometheusExporter"

# Проверка прав администратора
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "[FATAL] Запустите скрипт от имени Администратора!" -ForegroundColor Red
    exit 1
}

Write-Host "Остановка службы $serviceName для обновления..." -ForegroundColor Yellow
Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

Write-Host "Служба остановлена. Замените бинарные файлы и нажмите Enter для запуска..." -ForegroundColor Cyan
Read-Host "Нажмите Enter для старта службы..."

Write-Host "Запуск обновленной службы $serviceName..." -ForegroundColor Green
Start-Service -Name $serviceName

$running = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($running -and $running.Status -eq 'Running') {
    Write-Host "Служба $serviceName успешно обновлена и запущена!" -ForegroundColor Green
} else {
    Write-Host "Внимание: служба в состоянии $($running.Status)" -ForegroundColor Yellow
}
