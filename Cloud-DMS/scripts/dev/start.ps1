param(
    # Mở solution trong Visual Studio để debug backend thay vì chạy dotnet run.
    [switch] $Debug,

    # Ép build lại image embedding/preview. Mặc định chỉ build khi image chưa tồn tại,
    # vì 'up --build' bắt BuildKit hỏi Docker Hub để phân giải tag ảnh nền mỗi lần khởi
    # động — mất DNS vài giây là đủ làm hỏng toàn bộ lệnh start.
    # Vừa sửa services\embedding hoặc services\preview thì phải chạy kèm cờ này.
    [switch] $Rebuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Repo root Cloud-DMS — 2 cấp lên từ scripts\dev
$worktreeRoot   = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$repositoryRoot = $worktreeRoot

# Frontend: dùng worktree auth-kong-client nếu tồn tại, không thì fallback về Cloud-DMS-FE gốc.
$frontendWorktree = [IO.Path]::GetFullPath((Join-Path $repositoryRoot '..\Cloud-DMS-FE\.worktrees\auth-kong-client'))
$frontendRoot = if (Test-Path -LiteralPath (Join-Path $frontendWorktree 'package.json') -PathType Leaf) {
    $frontendWorktree
} else {
    [IO.Path]::GetFullPath((Join-Path $repositoryRoot '..\Cloud-DMS-FE'))
}

$authApiProject = Join-Path $worktreeRoot 'src\CloudDms.Auth.API'
$dmsApiProject  = Join-Path $worktreeRoot 'src\CleanArchCqrs.API'
$solution       = Join-Path $worktreeRoot 'dotnet-clean-architecture-cqrs-starter.sln'
$embeddingRoot  = Join-Path $worktreeRoot 'services\embedding'

# Compose dịch vụ phụ cũ (ClamAV, embedding, preview, Qdrant, app-Redis)
$composeArguments = @(
    '--project-name', 'cloud-dms',
    '--env-file', (Join-Path $PSScriptRoot 'compose.dev.env'),
    '-f', (Join-Path $worktreeRoot 'deploy\compose.local.yml'),
    '-f', (Join-Path $PSScriptRoot 'compose.dev.yml'))
$dependencyServices = @('redis', 'clamav', 'embedding', 'preview', 'qdrant')

# Compose bảo mật (Kong gateway + MySQL x2 + security Redis)
$devEnvFile = Join-Path $worktreeRoot 'deploy\.local\dev\.env'
$devComposeArguments = @(
    '--project-name', 'cloud-dms-dev',
    '--env-file', $devEnvFile,
    '-f', (Join-Path $worktreeRoot 'deploy\compose.dev.yml'))
$securityServices = @('kong', 'dms-mysql', 'auth-mysql', 'redis')

$authPort    = 7443
$dmsPort     = 7444
$kongPort    = 8443
$frontendPort = 3000
$stateFile   = Join-Path $env:TEMP 'cloud-dms-dev.json'
$shell       = (Get-Process -Id $PID).Path

function Write-Step {
    param([Parameter(Mandatory)] [string] $Message)

    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Require-Command {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $InstallHint
    )

    if ($null -eq (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Thiếu '$Name'. $InstallHint"
    }
}

# Windows PowerShell 5.1 biến stderr của lệnh ngoài thành lỗi dừng script khi output bị chuyển hướng;
# kiểm tra kết quả bằng $LASTEXITCODE thay vì dựa vào stderr.
function Invoke-Native {
    param([Parameter(Mandatory)] [scriptblock] $Command)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Command
    }
    finally {
        $ErrorActionPreference = $previous
    }
}

function Test-NativeCommand {
    param([Parameter(Mandatory)] [scriptblock] $Command)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Command *> $null
        return $LASTEXITCODE -eq 0
    }
    finally {
        $ErrorActionPreference = $previous
    }
}

function Test-TcpPort {
    param(
        [Parameter(Mandatory)] [string] $HostName,
        [Parameter(Mandatory)] [int] $Port
    )

    try {
        $addresses = [System.Net.Dns]::GetHostAddresses($HostName)
    }
    catch {
        return $false
    }

    foreach ($address in $addresses) {
        $client = New-Object System.Net.Sockets.TcpClient ($address.AddressFamily)
        try {
            if ($client.ConnectAsync($address, $Port).Wait(2000)) {
                return $true
            }
        }
        catch {
        }
        finally {
            $client.Close()
        }
    }

    return $false
}

function Test-PortListening {
    param([Parameter(Mandatory)] [int] $Port)

    return @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue).Count -gt 0
}

function Get-UserSecrets {
    # Ép UTF-8 khi đọc: PowerShell giải mã output lệnh native theo [Console]::OutputEncoding,
    # nên ở console dùng codepage cũ thì giá trị secret chứa tiếng Việt (vd đường dẫn có
    # 'Đồ án') bị hỏng ký tự.
    $savedEncoding = $null
    try { $savedEncoding = [Console]::OutputEncoding; [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
    try {
        $lines = Invoke-Native { & dotnet user-secrets list --project $apiProject }
    }
    finally {
        if ($null -ne $savedEncoding) { try { [Console]::OutputEncoding = $savedEncoding } catch { } }
    }
    if ($LASTEXITCODE -ne 0) {
        throw 'Không đọc được User Secrets của backend.'
    }

    $secrets = @{}
    foreach ($line in $lines) {
        if ($line -match '^(?<key>[^=]+?) = (?<value>.*)$') {
            $secrets[$Matches['key']] = $Matches['value']
        }
    }

    return $secrets
}

function Set-UserSecret {
    param(
        [Parameter(Mandatory)] [string] $Key,
        [Parameter(Mandatory)] [string] $Value
    )

    Invoke-Native { & dotnet user-secrets set $Key $Value --project $apiProject | Out-Null }
    if ($LASTEXITCODE -ne 0) {
        throw "Không lưu được '$Key' vào User Secrets."
    }
}

function New-DevSecret {
    $bytes = New-Object byte[] 24
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $generator.GetBytes($bytes)
    }
    finally {
        $generator.Dispose()
    }

    return [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
}

function Get-ConnectionString {
    param([Parameter(Mandatory)] [hashtable] $Secrets)

    $key = 'ConnectionStrings:DefaultConnection'
    if ($Secrets.ContainsKey($key)) {
        return @{ Value = $Secrets[$key]; Source = 'User Secrets' }
    }

    foreach ($fileName in @('appsettings.Development.json', 'appsettings.json')) {
        $path = Join-Path $apiProject $fileName
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            continue
        }

        $settings = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        $section = $settings.PSObject.Properties['ConnectionStrings']
        if ($null -ne $section -and $null -ne $section.Value.PSObject.Properties['DefaultConnection']) {
            return @{ Value = $section.Value.DefaultConnection; Source = $fileName }
        }
    }

    throw "Backend chưa có '$key' trong User Secrets hay appsettings."
}

function Get-MySqlEndpoint {
    param([Parameter(Mandatory)] [string] $ConnectionString)

    $parts = @{}
    foreach ($segment in $ConnectionString.Split(';')) {
        $pair = $segment.Split([char[]] '=', 2)
        if ($pair.Count -eq 2) {
            $parts[$pair[0].Trim()] = $pair[1].Trim()
        }
    }

    $hostName = 'localhost'
    foreach ($name in @('Server', 'Host', 'Data Source', 'DataSource')) {
        if ($parts.ContainsKey($name)) {
            $hostName = $parts[$name]
            break
        }
    }

    $port = 3306
    if ($parts.ContainsKey('Port')) {
        $port = [int] $parts['Port']
    }

    return @{ Host = $hostName; Port = $port }
}

function Start-DockerEngine {
    if (Test-NativeCommand { docker info }) {
        return
    }

    $desktop = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
    if (-not (Test-Path -LiteralPath $desktop -PathType Leaf)) {
        throw 'Docker chưa chạy và không tìm thấy Docker Desktop. Mở Docker Desktop rồi chạy lại.'
    }

    Write-Host 'Docker chưa chạy, đang mở Docker Desktop...'
    Start-Process -FilePath $desktop
    $deadline = (Get-Date).AddMinutes(3)
    while (-not (Test-NativeCommand { docker info })) {
        if ((Get-Date) -gt $deadline) {
            throw 'Docker Desktop chưa sẵn sàng sau 3 phút. Kiểm tra Docker Desktop rồi chạy lại.'
        }

        Start-Sleep -Seconds 3
    }
}

# compose.dev.yml dùng thẻ !override, cần Docker Compose 2.24.4 trở lên.
function Assert-ComposeVersion {
    $text = (Invoke-Native { & docker compose version --short }) -replace '^v', '' -replace '[-+].*$', ''
    if ($LASTEXITCODE -ne 0 -or [version] $text -lt [version] '2.24.4') {
        throw "Cần Docker Compose 2.24.4 trở lên (hiện tại: $text). Cập nhật Docker Desktop rồi chạy lại."
    }
}

function Initialize-EmbeddingModel {
    $manifest = Get-Content -LiteralPath (Join-Path $embeddingRoot 'model-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $missing = @($manifest.PSObject.Properties.Name | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $embeddingRoot "model\$_") -PathType Leaf)
    })
    if ($missing.Count -eq 0) {
        return
    }

    Write-Step 'Lần đầu chạy: tải model embedding (~470MB)'
    Invoke-Native { & docker run --rm -v "${embeddingRoot}:/work" -w /work python:3.11.14-slim-bookworm python -I preload.py }
    if ($LASTEXITCODE -ne 0) {
        throw 'Không tải được model embedding. Kiểm tra mạng rồi chạy lại.'
    }
}

function Wait-ContainerHealthy {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [int] $TimeoutSeconds
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Invoke-Native { & docker inspect --format '{{.State.Health.Status}}' $Name }) -ne 'healthy') {
        if ((Get-Date) -gt $deadline) {
            throw "Container '$Name' chưa sẵn sàng sau $TimeoutSeconds giây. Xem log: docker logs $Name"
        }

        Start-Sleep -Seconds 1
    }
}

function Start-DevWindow {
    param(
        [Parameter(Mandatory)] [string] $Title,
        [Parameter(Mandatory)] [string] $WorkingDirectory,
        [Parameter(Mandatory)] [string] $Command
    )

    $process = Start-Process -FilePath $shell -WorkingDirectory $WorkingDirectory -PassThru `
        -ArgumentList "-NoExit -NoProfile -Command `"`$Host.UI.RawUI.WindowTitle = '$Title'; $Command`""

    return @{ Id = $process.Id; StartTicks = $process.StartTime.Ticks }
}

function Open-VisualStudio {
    $solutionName = [IO.Path]::GetFileNameWithoutExtension($solution)
    $opened = @(Get-Process -Name 'devenv' -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowTitle -like "$solutionName*" })
    if ($opened.Count -gt 0) {
        Write-Host 'Visual Studio đã mở solution: bấm F5 để debug backend.'
        return
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $devenv = $null
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $devenv = Invoke-Native { & $vswhere -latest -property productPath }
    }

    if ([string]::IsNullOrWhiteSpace($devenv)) {
        throw 'Không tìm thấy Visual Studio. Bỏ -Debug để chạy backend bằng dotnet run.'
    }

    Start-Process -FilePath $devenv -ArgumentList "`"$solution`" /Run"
    Write-Host 'Đang mở Visual Studio và bắt đầu debug backend.'
}

function Read-State {
    $state = @{}
    if (Test-Path -LiteralPath $stateFile -PathType Leaf) {
        foreach ($property in (Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json).PSObject.Properties) {
            $state[$property.Name] = $property.Value
        }
    }

    return $state
}

Require-Command -Name 'docker' -InstallHint 'Cài Docker Desktop.'
Require-Command -Name 'dotnet' -InstallHint 'Cài .NET SDK 8 trở lên.'
Require-Command -Name 'npm' -InstallHint 'Cài Node.js LTS kèm npm.'

if (-not (Test-Path -LiteralPath (Join-Path $frontendRoot 'package.json') -PathType Leaf)) {
    throw "Không tìm thấy frontend tại '$frontendRoot'. Đặt Cloud-DMS-FE cạnh Cloud-DMS."
}

Write-Step 'Kiểm tra dev secrets (Kong, cert, MySQL)'
if (-not (Test-Path -LiteralPath $devEnvFile -PathType Leaf)) {
    throw "Chưa có dev secrets. Chạy một lần: & '$(Join-Path $PSScriptRoot '..\..\scripts\New-DevSecrets.ps1')'"
}

# Đọc DEV_SECRET_DIR từ .env
$devEnvVars = @{}
Get-Content -LiteralPath $devEnvFile | ForEach-Object {
    if ($_ -match '^\s*([^#=\s][^=]*)=(.*)$') {
        $devEnvVars[$Matches[1].Trim()] = $Matches[2].Trim()
    }
}
if (-not $devEnvVars.ContainsKey('DEV_SECRET_DIR') -or [string]::IsNullOrWhiteSpace($devEnvVars['DEV_SECRET_DIR'])) {
    throw "DEV_SECRET_DIR không có trong '$devEnvFile'. Chạy lại scripts\New-DevSecrets.ps1."
}
$env:DEV_SECRET_DIR = $devEnvVars['DEV_SECRET_DIR']

Write-Step 'Chuẩn bị secret nội bộ cho embedding và preview'
$apiProject = $dmsApiProject
$secrets = Get-UserSecrets
foreach ($key in @('Embedding:SharedSecret', 'Preview:SharedSecret')) {
    if (-not $secrets.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($secrets[$key])) {
        $secrets[$key] = New-DevSecret
        Set-UserSecret -Key $key -Value $secrets[$key]
    }
}

if (-not $secrets.ContainsKey('Preview:Enabled')) {
    Set-UserSecret -Key 'Preview:Enabled' -Value 'true'
}

$env:EMBEDDING_SHARED_SECRET = $secrets['Embedding:SharedSecret']
$env:PREVIEW_SHARED_SECRET = $secrets['Preview:SharedSecret']

Write-Step 'Bật Docker: Kong gateway, MySQL, security Redis'
Start-DockerEngine
Assert-ComposeVersion
Invoke-Native { & docker compose @devComposeArguments up --detach @securityServices }
if ($LASTEXITCODE -ne 0) {
    throw 'Docker Compose không bật được Kong/MySQL/Redis bảo mật. Xem log ở trên.'
}

Write-Step 'Bật Docker: ClamAV, embedding, preview, Qdrant, app Redis'
Initialize-EmbeddingModel

# Compose đặt tên image đã build theo '<project-name>-<service>'.
$builtImages = @('cloud-dms-embedding:latest', 'cloud-dms-preview:latest')
$missingImages = @()
foreach ($image in $builtImages) {
    # 'docker images -q' trả về rỗng và vẫn exit 0 khi không có — không ghi stderr.
    $imageId = docker images -q $image | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($imageId)) {
        $missingImages += $image
    }
}

if ($Rebuild -or $missingImages.Count -gt 0) {
    if ($missingImages.Count -gt 0) {
        Write-Host ("Build image còn thiếu: {0}" -f ($missingImages -join ', '))
    }
    Invoke-Native { & docker compose @composeArguments up --build --detach @dependencyServices }
}
else {
    Write-Host 'Dùng image embedding/preview sẵn có, không build lại.'
    Write-Host 'Nếu vừa sửa services\embedding hoặc services\preview, chạy lại: .\scripts\dev\start.ps1 -Rebuild' -ForegroundColor Yellow
    Invoke-Native { & docker compose @composeArguments up --detach @dependencyServices }
}

if ($LASTEXITCODE -ne 0) {
    throw 'Docker Compose không bật được dịch vụ phụ. Xem log ở trên.'
}

Wait-ContainerHealthy -Name 'clouddms-redis' -TimeoutSeconds 60

Write-Step 'Chờ MySQL sẵn sàng (cổng 3307, 3308)'
$mysqlDeadline = (Get-Date).AddSeconds(120)
while (-not ((Test-TcpPort -HostName '127.0.0.1' -Port 3307) -and (Test-TcpPort -HostName '127.0.0.1' -Port 3308))) {
    if ((Get-Date) -gt $mysqlDeadline) {
        throw 'MySQL container chưa sẵn sàng sau 2 phút. Xem log: docker logs cloud-dms-dev-dms-mysql-1'
    }
    Start-Sleep -Seconds 3
}

if (-not (Test-Path -LiteralPath (Join-Path $frontendRoot 'node_modules') -PathType Container)) {
    Write-Step 'Cài thư viện frontend (npm install)'
    Push-Location $frontendRoot
    try {
        Invoke-Native { & npm install }
        if ($LASTEXITCODE -ne 0) {
            throw "npm install kết thúc với mã lỗi $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }
}

function Reset-AuthOutbox {
    # Root password lấy từ .env (đã load vào $devEnvVars ở trên)
    $rootPass = $devEnvVars['AUTH_MYSQL_ROOT_PASSWORD']
    if ([string]::IsNullOrWhiteSpace($rootPass)) {
        Write-Warning 'Bỏ qua reset outbox Auth: không tìm thấy AUTH_MYSQL_ROOT_PASSWORD trong .env.'
        return
    }

    $containerName = 'cloud-dms-dev-auth-mysql-1'
    $dbName        = 'cloud_dms_auth'
    # Chỉ reset message HIỆN TẠI (payload khớp với identity state) — không reset message cũ/stale
    # vì chúng có cùng version nhưng payload khác (vd: ready=false trước khi accept invitation)
    # → BuildAsync sẽ throw SecurityUnavailableException nếu message.version == identity.version mà payload không khớp
    $sql = "DELETE FROM OutboxMessages WHERE UserId NOT IN (SELECT UserId FROM Identities); UPDATE OutboxMessages m JOIN Identities i ON m.UserId = i.UserId SET m.PublishedAt = NULL WHERE m.Kind = 'IdentityProvisioned' AND m.PublishedAt IS NOT NULL AND m.Version = i.Version AND JSON_VALUE(m.Payload, '$.ready' RETURNING UNSIGNED) = i.Ready AND JSON_VALUE(m.Payload, '$.sessionGeneration' RETURNING UNSIGNED) = i.SessionGeneration; SELECT ROW_COUNT() AS reset_count;"
    $result = Invoke-Native { & docker exec $containerName mysql -u root "-p$rootPass" $dbName -e $sql 2>&1 }
    if ($LASTEXITCODE -eq 0) {
        $count = ($result | Select-String '\d+' | Select-Object -Last 1).Matches.Value
        Write-Host "Auth outbox reset: $count row(s) đã được đặt lại."
    }
    elseif ("$result" -match '42S02|Table.*doesn') {
        Write-Host 'Auth outbox: bảng chưa tồn tại (migrations chưa chạy), bỏ qua.'
    }
    else {
        Write-Warning "Không thể reset outbox Auth (tiếp tục): $result"
    }
}

Write-Step 'Reset auth outbox — đảm bảo Redis identity state được tái tạo'
Reset-AuthOutbox

$state = Read-State

Write-Step 'Bật Auth API'
if ($Debug) {
    if ((Test-PortListening -Port $authPort) -or (Test-PortListening -Port $dmsPort)) {
        Write-Warning "Cổng $authPort hoặc $dmsPort đang bị chiếm. Tắt process đó trước khi debug."
    }
    Open-VisualStudio
}
elseif (Test-PortListening -Port $authPort) {
    Write-Host "Auth API đã chạy ở cổng $authPort, bỏ qua."
}
else {
    $state['auth'] = Start-DevWindow -Title 'Cloud-DMS Auth API' -WorkingDirectory $worktreeRoot `
        -Command 'dotnet run --project src\CloudDms.Auth.API'
}

Write-Step 'Bật DMS API'
if (-not $Debug) {
    if (Test-PortListening -Port $dmsPort) {
        Write-Host "DMS API đã chạy ở cổng $dmsPort, bỏ qua."
    }
    else {
        $state['dms'] = Start-DevWindow -Title 'Cloud-DMS DMS API' -WorkingDirectory $worktreeRoot `
            -Command 'dotnet run --project src\CleanArchCqrs.API'
    }
}

Write-Step 'Bật frontend'
if (Test-PortListening -Port $frontendPort) {
    Write-Host "Frontend đã chạy ở cổng $frontendPort, bỏ qua."
}
else {
    $state['frontend'] = Start-DevWindow -Title 'Cloud-DMS Frontend' -WorkingDirectory $frontendRoot -Command 'npm run dev'
}

$state | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8

Write-Host ''
Write-Host 'Đã bật Cloud-DMS:' -ForegroundColor Green
Write-Host "  Vào ứng dụng: https://localhost:$kongPort  (qua Kong gateway)"
Write-Host "  Frontend dev: http://localhost:$frontendPort"
Write-Host "  Auth API:     https://localhost:$authPort"
Write-Host "  DMS API:      https://localhost:$dmsPort"
Write-Host "  Tắt toàn bộ: & '$(Join-Path $PSScriptRoot 'stop.ps1')'"
Write-Host '  Auth API và DMS API cần ~30 giây để build lần đầu.'
Write-Host '  ClamAV cần 1-2 phút sau khi bật mới quét được file upload.'
