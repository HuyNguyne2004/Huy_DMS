param (
    [string]$TargetUrl = "http://localhost:3000",
    [int]$ZapPort = 8090,
    [switch]$Headless,
    [switch]$SkipDocker
)

$ErrorActionPreference = "Stop"
$ContainerName = "clouddms-zap"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "   CLOUD-DMS AUTOMATED SECURITY SCAN (SELENIUM + ZAP)     " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host " Target URL   : $TargetUrl"
Write-Host " ZAP Proxy    : http://localhost:$ZapPort"
Write-Host " Headless     : $([bool]$Headless)"
Write-Host "=========================================================="

# 1. Start OWASP ZAP via Docker if requested
if (-not $SkipDocker) {
    Write-Host "[1/4] Kiem tra trang thai OWASP ZAP container..." -ForegroundColor Yellow
    
    $existing = docker ps -a --filter "name=$ContainerName" --format "{{.Names}}"
    if ($existing -eq $ContainerName) {
        $running = docker ps --filter "name=$ContainerName" --format "{{.Names}}"
        if (-not $running) {
            Write-Host "Khoi dong lai container ZAP co san: $ContainerName..." -ForegroundColor Green
            docker start $ContainerName | Out-Null
        } else {
            Write-Host "Container ZAP ($ContainerName) dang chay." -ForegroundColor Green
        }
    } else {
        Write-Host "Dang tao moi container OWASP ZAP tren port $ZapPort..." -ForegroundColor Green
        $dockerArgs = @(
            "run", "-d",
            "--name", $ContainerName,
            "-u", "zap",
            "-p", "${ZapPort}:8080",
            "-i", "zaproxy/zap-stable",
            "zap.sh", "-daemon",
            "-host", "0.0.0.0",
            "-port", "8080",
            "-config", "api.disablekey=true",
            "-config", "api.addrs.addr.name=.*",
            "-config", "api.addrs.addr.regex=true"
        )
        & docker $dockerArgs | Out-Null
    }

    # Wait for ZAP to become ready
    Write-Host "Dang cho ZAP Proxy san sang tiep nhan ket noi..." -NoNewline
    $zapReady = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $resp = Invoke-WebRequest -Uri "http://localhost:$ZapPort/JSON/core/view/version/" -Headers @{ Host = "zap" } -UseBasicParsing -TimeoutSec 2 -ErrorAction SilentlyContinue
            if ($resp.StatusCode -eq 200) {
                $zapReady = $true
                break
            }
        } catch {}
        Start-Sleep -Seconds 1
        Write-Host "." -NoNewline
    }
    Write-Host ""
    if (-not $zapReady) {
        Write-Warning "Canh bao: Chua the ket noi toi ZAP Proxy sau 30s. Tiep tuc thuc thi test..."
    } else {
        Write-Host "[OK] ZAP Proxy da san sang (ZAP 2.17)!" -ForegroundColor Green
    }
}

# 2. Configure environment variables for test
$env:ZAP_HOST = "localhost"
$env:ZAP_PORT = "$ZapPort"
$env:TARGET_URL = "$TargetUrl"
$env:SELENIUM_HEADLESS = "$Headless"

# 3. Execute test suite
Write-Host "[2/4] Chay bo kiem thu Selenium Security Tests..." -ForegroundColor Yellow
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectPath = Join-Path $scriptDir "CloudDms.SecurityTests.csproj"

try {
    dotnet test "$projectPath" --logger "console;verbosity=normal"
    Write-Host "[3/4] Hoan tat kiem thu!" -ForegroundColor Green
} catch {
    Write-Warning "Co canh bao hoac loi trong qua trinh kiem thu."
}

# 4. Check scan reports
$reportDir = Join-Path $scriptDir "bin\Debug\net8.0\TestResults"
$reportFile = Join-Path $reportDir "SecurityReport_ZAP.html"

Write-Host "[4/4] Bao cao quet bao mat:" -ForegroundColor Yellow
if (Test-Path $reportFile) {
    Write-Host "[OK] Da tao bao cao tai: $reportFile" -ForegroundColor Cyan
    Write-Host "De mo bao cao: Start-Process '$reportFile'" -ForegroundColor Gray
} else {
    Write-Host "Luu y: Bao cao ZAP chi duoc tao khi ZAP Proxy va Target $TargetUrl hoat dong." -ForegroundColor Gray
}

Write-Host ""
Write-Host "De dung container ZAP khi xong viec, chay:" -ForegroundColor DarkGray
Write-Host "docker stop $ContainerName" -ForegroundColor DarkGray
