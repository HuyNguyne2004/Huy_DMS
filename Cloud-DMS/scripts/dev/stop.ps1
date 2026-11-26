Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$composeProjects = @('cloud-dms', 'cloud-dms-dev')
$stateFile = Join-Path $env:TEMP 'cloud-dms-dev.json'

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))

$frontendWorktree = [IO.Path]::GetFullPath((Join-Path $repoRoot '..\Cloud-DMS-FE\.worktrees\auth-kong-client'))
$frontendRoot = if (Test-Path -LiteralPath (Join-Path $frontendWorktree 'package.json') -PathType Leaf) {
    $frontendWorktree
} else {
    [IO.Path]::GetFullPath((Join-Path $repoRoot '..\Cloud-DMS-FE'))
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

function Stop-ProcessTree {
    param([Parameter(Mandatory)] [int] $ProcessId)

    if ($null -ne (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
        Invoke-Native { & taskkill.exe /PID $ProcessId /T /F | Out-Null }
    }
}

# Cửa sổ do start.ps1 mở: so cả thời điểm khởi động để không tắt nhầm tiến trình khác dùng lại PID.
if (Test-Path -LiteralPath $stateFile -PathType Leaf) {
    foreach ($entry in (Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json).PSObject.Properties) {
        $process = Get-Process -Id $entry.Value.Id -ErrorAction SilentlyContinue
        if ($null -ne $process -and $process.StartTime.Ticks -eq [long] $entry.Value.StartTicks) {
            Write-Host "Tắt $($entry.Name)..."
            Stop-ProcessTree -ProcessId $process.Id
        }
    }

    Remove-Item -LiteralPath $stateFile
}

# Phần còn sót (ví dụ backend đang debug trong Visual Studio): chỉ tắt đúng tiến trình của Cloud-DMS.
$listeners = @(Get-NetTCPConnection -LocalPort 7443, 7444, 3000 -State Listen -ErrorAction SilentlyContinue |
    Sort-Object -Property OwningProcess -Unique)
foreach ($listener in $listeners) {
    $process = Get-CimInstance Win32_Process -Filter "ProcessId = $($listener.OwningProcess)"
    if ($null -eq $process) {
        continue
    }

    $isAuthApi = $process.Name -eq 'CloudDms.Auth.API.exe'
    $isDmsApi  = $process.Name -eq 'CleanArchCqrs.API.exe'
    $isFrontend = $process.Name -eq 'node.exe' -and $null -ne $process.CommandLine -and
        $process.CommandLine.IndexOf($frontendRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0
    if ($isAuthApi -or $isDmsApi -or $isFrontend) {
        Write-Host "Tắt $($process.Name) ở cổng $($listener.LocalPort)..."
        Stop-ProcessTree -ProcessId $process.ProcessId
    }
}

if ($null -eq (Get-Command docker -ErrorAction SilentlyContinue)) {
    Write-Output 'Không tìm thấy Docker, bỏ qua bước dừng container.'
    return
}

$allContainers = @()
foreach ($proj in $composeProjects) {
    $containers = @(Invoke-Native { & docker ps --quiet --filter "label=com.docker.compose.project=$proj" 2> $null })
    if ($LASTEXITCODE -ne 0) {
        Write-Output 'Docker chưa chạy, không có container nào cần dừng.'
        return
    }
    $allContainers += $containers
}

if ($allContainers.Count -gt 0) {
    Write-Host 'Dừng container Docker...'
    Invoke-Native { & docker stop $allContainers | Out-Null }
    if ($LASTEXITCODE -ne 0) {
        throw 'Không dừng được container Docker của Cloud-DMS.'
    }
}

Write-Output 'Đã tắt Cloud-DMS; container, volume và image được giữ nguyên.'
