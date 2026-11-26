#Requires -Version 5.1
<#
.SYNOPSIS
    In trạng thái thật của một tài khoản test (theo alias) ở cả hai database.

.DESCRIPTION
    Giao diện nói "đã gửi lời mời" không có nghĩa là hệ thống đã làm xong việc. Script này
    đọc thẳng từ hai database để trả lời ba câu hỏi mà giao diện không trả lời được:

      1. DMS đã tạo user chưa, vai trò gì, ProvisioningState ra sao?
      2. Auth đã có identity chưa — đã đặt mật khẩu, đã chấp nhận lời mời, đã đăng nhập chưa?
      3. Có bản ghi outbox nào chưa publish không? (tồn đọng ở đây là nguyên nhân gốc của
         HTTP 503 xuất hiện muộn — xem mục 5.3 thiết kế 2026-11-12)

    Chỉ đọc: không sửa dữ liệu, không khởi động hay tắt dịch vụ nào.

.PARAMETER Alias
    Phần sau dấu cộng trong địa chỉ email, không gồm dấu cộng.
    Ví dụ: với hộp thư 'ban+r1ta@gmail.com' thì truyền 'r1ta'.

.PARAMETER All
    Bỏ qua lọc theo alias, liệt kê mọi tài khoản có dấu cộng trong email.

.EXAMPLE
    .\scripts\dev\Show-TestState.ps1 -Alias r1ta

.EXAMPLE
    .\scripts\dev\Show-TestState.ps1 -All
#>
[CmdletBinding(DefaultParameterSetName = 'ByAlias')]
param(
    [Parameter(ParameterSetName = 'ByAlias', Mandatory = $true, Position = 0)]
    [string] $Alias,

    [Parameter(ParameterSetName = 'All', Mandatory = $true)]
    [switch] $All
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$envFile        = Join-Path $repositoryRoot 'deploy\.local\dev\.env'

$DmsContainer   = 'cloud-dms-dev-dms-mysql-1'
$AuthContainer  = 'cloud-dms-dev-auth-mysql-1'
$DmsDatabase    = 'cloud_dms'
$AuthDatabase   = 'cloud_dms_auth'

function Write-Section {
    param([string] $Title)
    Write-Host ''
    Write-Host "— $Title" -ForegroundColor Cyan
}

function Read-DevEnv {
    param([string] $Path)
    if (-not (Test-Path $Path)) {
        throw "Không tìm thấy $Path. Chạy scripts\dev\start.ps1 trước, hoặc scripts\New-DevSecrets.ps1."
    }
    $map = @{}
    foreach ($line in Get-Content $Path) {
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$') {
            $map[$Matches[1]] = $Matches[2].Trim().Trim('"')
        }
    }
    return $map
}

function Invoke-Mysql {
    param(
        [string] $Container,
        [string] $Password,
        [string] $Database,
        [string] $Query
    )
    $output = docker exec -e "MYSQL_PWD=$Password" $Container mysql -uroot -D $Database --table -e $Query 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Truy vấn '$Database' trên container '$Container' thất bại. Container còn chạy không? (docker ps)`n$output"
    }
    return $output
}

# --- Tiền đề ---------------------------------------------------------------

try { docker version --format '{{.Server.Version}}' > $null 2>&1 } catch { }
if ($LASTEXITCODE -ne 0) { throw 'Docker chưa chạy. Bật Docker Desktop rồi thử lại.' }

foreach ($c in @($DmsContainer, $AuthContainer)) {
    $state = docker ps --filter "name=$c" --format '{{.Names}}'
    if (-not $state) { throw "Container '$c' không chạy. Chạy scripts\dev\start.ps1." }
}

$devEnv = Read-DevEnv -Path $envFile
foreach ($key in @('DMS_MYSQL_ROOT_PASSWORD', 'AUTH_MYSQL_ROOT_PASSWORD')) {
    if (-not $devEnv.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($devEnv[$key])) {
        throw "Thiếu '$key' trong $envFile."
    }
}

# Lọc: theo alias, hoặc mọi địa chỉ có dấu cộng.
if ($PSCmdlet.ParameterSetName -eq 'All') {
    $pattern = '%+%'
    $heading = 'mọi tài khoản có alias'
} else {
    $clean = $Alias.Trim().TrimStart('+')
    if ($clean -notmatch '^[A-Za-z0-9._-]+$') {
        throw "Alias '$Alias' không hợp lệ. Chỉ dùng chữ, số, dấu chấm, gạch ngang, gạch dưới."
    }
    $pattern = "%+$clean@%"
    $heading = "alias '+$clean'"
}

Write-Host ''
Write-Host "Trạng thái test — $heading" -ForegroundColor White

# --- 1. Phía DMS -----------------------------------------------------------

Write-Section 'DMS — Users và vai trò'

$dmsQuery = @"
SELECT u.Email AS email,
       u.IsActive AS con_hoat_dong,
       u.ProvisioningState AS trang_thai_cap_phat,
       COALESCE(GROUP_CONCAT(r.Name ORDER BY r.Name SEPARATOR ', '), '(chua co vai)') AS vai_tro,
       u.CreatedAt AS tao_luc
FROM Users u
LEFT JOIN UserRoles ur ON ur.UserId = u.Id
LEFT JOIN Roles r ON r.Id = ur.RoleId
WHERE u.Email LIKE '$pattern'
GROUP BY u.Id, u.Email, u.IsActive, u.ProvisioningState, u.CreatedAt
ORDER BY u.CreatedAt;
"@

$dmsRows = Invoke-Mysql -Container $DmsContainer -Password $devEnv['DMS_MYSQL_ROOT_PASSWORD'] -Database $DmsDatabase -Query $dmsQuery
$dmsText = ($dmsRows | Out-String)
if ($dmsText -match '\|') {
    Write-Host $dmsText.TrimEnd()
} else {
    Write-Host '      (khong co ban ghi - alias con trong, hoac loi moi chua duoc tao)' -ForegroundColor DarkGray
}

# --- 2. Phía Auth ----------------------------------------------------------

Write-Section 'Auth — Identities: đã đặt mật khẩu / đã nhận lời mời / đã đăng nhập chưa'

$authQuery = @"
SELECT NormalizedEmail AS email,
       IsActive AS con_hoat_dong,
       Ready AS san_sang,
       (PasswordHash IS NOT NULL) AS co_mat_khau,
       (InvitationAcceptedAt IS NOT NULL) AS da_nhan_loi_moi,
       (CredentialVerifiedAt IS NOT NULL) AS da_dang_nhap
FROM Identities
WHERE NormalizedEmail LIKE UPPER('$pattern')
ORDER BY NormalizedEmail;
"@

$authRows = Invoke-Mysql -Container $AuthContainer -Password $devEnv['AUTH_MYSQL_ROOT_PASSWORD'] -Database $AuthDatabase -Query $authQuery
$authText = ($authRows | Out-String)
if ($authText -match '\|') {
    Write-Host $authText.TrimEnd()
} else {
    Write-Host '      (khong co identity - DMS chua cap phat sang Auth, hoac alias con trong)' -ForegroundColor DarkGray
}

# --- 3. Tồn đọng outbox ----------------------------------------------------

Write-Section 'Tồn đọng Outbox (toàn hệ thống, không lọc theo alias)'

$outboxQuery = "SELECT COUNT(*) AS tong, SUM(PublishedAt IS NULL) AS chua_publish FROM OutboxMessages;"
$outboxRows = Invoke-Mysql -Container $DmsContainer -Password $devEnv['DMS_MYSQL_ROOT_PASSWORD'] -Database $DmsDatabase -Query $outboxQuery
$outboxRows | Write-Host

$pendingQuery = "SELECT COALESCE(SUM(PublishedAt IS NULL), 0) FROM OutboxMessages;"
$pendingRaw = docker exec -e "MYSQL_PWD=$($devEnv['DMS_MYSQL_ROOT_PASSWORD'])" $DmsContainer mysql -uroot -N -D $DmsDatabase -e $pendingQuery 2>$null
$pending = 0
if ($pendingRaw) { [void][int]::TryParse(($pendingRaw | Select-Object -First 1).ToString().Trim(), [ref] $pending) }

Write-Host ''
if ($pending -eq 0) {
    Write-Host 'ĐẠT: không có bản ghi outbox nào chưa publish.' -ForegroundColor Green
} else {
    Write-Host "CẢNH BÁO: $pending bản ghi outbox chưa publish." -ForegroundColor Red
    Write-Host 'Tồn đọng ở đây là nguyên nhân gốc của HTTP 503 xuất hiện muộn. Dừng lượt test và tìm hiểu trước khi đi tiếp.' -ForegroundColor Red
}

Write-Host ''
Write-Host 'Cách đọc: một tài khoản dùng được phải có san_sang=1, co_mat_khau=1, da_nhan_loi_moi=1, da_dang_nhap=1.' -ForegroundColor DarkGray
Write-Host 'Chỉ có bản ghi mà cả ba cột sau đều 0 nghĩa là: đã mời, chưa ai bấm link.' -ForegroundColor DarkGray
