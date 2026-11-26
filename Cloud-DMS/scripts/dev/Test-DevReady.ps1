#Requires -Version 5.1
<#
.SYNOPSIS
    Chẩn đoán vì sao môi trường dev chưa đăng nhập được.

.DESCRIPTION
    Đăng nhập báo "hệ thống xác thực chưa sẵn sàng" (HTTP 503) có ít nhất bốn nguyên nhân khác
    nhau, và cả bốn đều hiện ra đúng một thông báo đó. Script kiểm tra từng tiền đề theo thứ tự
    phụ thuộc và in ra chính xác cái nào hỏng kèm cách chữa, thay vì bắt người dùng dò tay.

    Chỉ đọc: không sửa dữ liệu, không khởi động/tắt dịch vụ nào.

.EXAMPLE
    .\scripts\dev\Test-DevReady.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$authApiProject = Join-Path $repositoryRoot 'src\CloudDms.Auth.API'
$dmsApiProject  = Join-Path $repositoryRoot 'src\CleanArchCqrs.API'
$devEnvFile     = Join-Path $repositoryRoot 'deploy\.local\dev\.env'

$script:Problems = @()

function Write-Check {
    param([string] $Name, [bool] $Ok, [string] $Detail = '', [string] $Fix = '')
    $mark = if ($Ok) { 'OK  ' } else { 'LỖI ' }
    $color = if ($Ok) { 'Green' } else { 'Red' }
    Write-Host ("{0} {1}" -f $mark, $Name) -ForegroundColor $color
    if ($Detail) { Write-Host ("      {0}" -f $Detail) -ForegroundColor DarkGray }
    if (-not $Ok -and $Fix) { $script:Problems += [pscustomobject]@{ Name = $Name; Fix = $Fix } }
}

function Write-Section { param([string] $Title) Write-Host ''; Write-Host "— $Title" -ForegroundColor Cyan }

function Invoke-Mysql {
    param([string] $Container, [string] $Password, [string] $Database, [string] $Query)
    $out = & docker exec $Container mysql -u root "-p$Password" $Database -N -e $Query 2>&1
    if ($LASTEXITCODE -ne 0) { return $null }
    return ($out | Where-Object { $_ -notmatch 'Warning|insecure' })
}

function Invoke-Redis {
    param([string] $Password, [string[]] $Arguments)
    $out = & docker exec cloud-dms-dev-redis-1 redis-cli -p 6379 --tls --insecure --user security -a $Password @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { return $null }
    return ($out | Where-Object { $_ -notmatch 'Warning' })
}

function Get-Secrets {
    param([string] $Project)
    # 'dotnet user-secrets list' ghi stdout bằng UTF-8, nhưng PowerShell giải mã output
    # của lệnh native theo [Console]::OutputEncoding. Ở console dùng codepage cũ (437,
    # 1258...) đường dẫn chứa tiếng Việt bị hỏng — 'Đồ án' thành '─Éß╗ô ├ín' — khiến mọi
    # Test-Path trên đường dẫn đó báo sai, và cert hiện có bị kết luận là thiếu.
    $savedEncoding = $null
    try { $savedEncoding = [Console]::OutputEncoding; [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
    try {
        $lines = & dotnet user-secrets list --project $Project 2>&1
    }
    finally {
        if ($null -ne $savedEncoding) { try { [Console]::OutputEncoding = $savedEncoding } catch { } }
    }
    if ($LASTEXITCODE -ne 0) { return $null }
    $map = @{}
    foreach ($line in $lines) { if ($line -match '^(?<k>[^=]+?) = (?<v>.*)$') { $map[$Matches['k'].Trim()] = $Matches['v'] } }
    return $map
}

function Test-Port { param([int] $Port) return (netstat -ano | Select-String 'LISTENING' | Select-String ":$Port ") -ne $null }

Write-Host 'Chẩn đoán môi trường dev Cloud-DMS' -ForegroundColor White

# ── 1. Dev secrets ──────────────────────────────────────────────────────────────
Write-Section 'Dev secrets'
$envOk = Test-Path -LiteralPath $devEnvFile -PathType Leaf
Write-Check 'deploy/.local/dev/.env tồn tại' $envOk '' 'Chạy một lần: .\scripts\New-DevSecrets.ps1'
if (-not $envOk) {
    Write-Host ''
    Write-Host 'Dừng ở đây: chưa sinh dev secrets thì các bước sau không kiểm tra được.' -ForegroundColor Yellow
    exit 1
}

$devEnv = @{}
Get-Content -LiteralPath $devEnvFile | ForEach-Object {
    if ($_ -match '^\s*([^#=\s][^=]*)=(.*)$') { $devEnv[$Matches[1].Trim()] = $Matches[2].Trim() }
}
$dmsDbPass  = $devEnv['DMS_MYSQL_ROOT_PASSWORD']
$authDbPass = $devEnv['AUTH_MYSQL_ROOT_PASSWORD']
$redisPass  = ''   # lấy từ SecurityRedis:ConnectionString trong user-secrets, xem bên dưới

# ── 2. Container ────────────────────────────────────────────────────────────────
Write-Section 'Container Docker'
$running = @(& docker ps --format '{{.Names}}' 2>$null)
foreach ($name in @('cloud-dms-dev-kong-1', 'cloud-dms-dev-dms-mysql-1', 'cloud-dms-dev-auth-mysql-1', 'cloud-dms-dev-redis-1')) {
    Write-Check "container $name" ($running -contains $name) '' 'Chạy: .\scripts\dev\start.ps1'
}

# ── 3. Migration ────────────────────────────────────────────────────────────────
# Auth API KHÔNG tự migrate (khác DMS API vốn có Database:InitializeOnStartup).
# Đây là bẫy phổ biến nhất khi người mới clone: DMS tự dựng, Auth thì không.
Write-Section 'Migration cơ sở dữ liệu'
foreach ($db in @(
    @{ Name = 'DMS';  Container = 'cloud-dms-dev-dms-mysql-1';  Pass = $dmsDbPass;  Schema = 'cloud_dms';      Dir = 'src\CleanArchCqrs.Infrastructure\Migrations' },
    @{ Name = 'Auth'; Container = 'cloud-dms-dev-auth-mysql-1'; Pass = $authDbPass; Schema = 'cloud_dms_auth'; Dir = 'src\CloudDms.Auth.Infrastructure\Migrations' })) {

    $applied = Invoke-Mysql -Container $db.Container -Password $db.Pass -Database $db.Schema `
        -Query 'SELECT COUNT(*) FROM __EFMigrationsHistory;'
    $onDisk = @(Get-ChildItem (Join-Path $repositoryRoot $db.Dir) -Filter '*.cs' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike '*.Designer.cs' -and $_.Name -notlike '*ModelSnapshot.cs' }).Count

    if ($null -eq $applied) {
        Write-Check "$($db.Name): schema đã tạo" $false 'Không đọc được __EFMigrationsHistory (bảng chưa tồn tại?)' `
            'Chạy migration — xem scripts/dev/README.md mục "Cài đặt một lần" bước 3'
    }
    else {
        $n = [int]($applied | Select-Object -First 1)
        Write-Check "$($db.Name): migration đã áp" ($n -ge $onDisk) "đã áp $n / có $onDisk trên đĩa" `
            'Migration lệch — chạy lại bước 3 trong scripts/dev/README.md'
    }
}

# ── 4. User secrets + mTLS ──────────────────────────────────────────────────────
Write-Section 'User secrets và tin cậy mTLS'
$authSecrets = Get-Secrets $authApiProject
$dmsSecrets  = Get-Secrets $dmsApiProject
Write-Check 'đọc được user-secrets của Auth API' ($null -ne $authSecrets) '' 'Chạy: .\scripts\New-DevSecrets.ps1'
Write-Check 'đọc được user-secrets của DMS API'  ($null -ne $dmsSecrets)  '' 'Chạy: .\scripts\New-DevSecrets.ps1'

# Mật khẩu Redis bảo mật chỉ có trong connection string của user-secrets, không có trong .env.
if ($dmsSecrets -and $dmsSecrets['SecurityRedis:ConnectionString'] -match 'password=(?<p>[^,]+)') {
    $redisPass = $Matches['p']
}

if ($authSecrets -and $dmsSecrets) {
    foreach ($key in @('ConnectionStrings:Auth', 'SecurityRedis:ConnectionString', 'InternalTls:CertificatePath')) {
        Write-Check "Auth secret '$key'" ($authSecrets.ContainsKey($key)) '' 'Chạy: .\scripts\New-DevSecrets.ps1'
    }
    foreach ($key in @('ConnectionStrings:DefaultConnection', 'SecurityRedis:ConnectionString', 'AuthService:ClientCertificatePath')) {
        Write-Check "DMS secret '$key'" ($dmsSecrets.ContainsKey($key)) '' 'Chạy: .\scripts\New-DevSecrets.ps1'
    }

    # DMS gọi Auth qua mTLS để mở recovery. Auth ghim vân tay SHA256 của dms-client.pfx trong
    # AllowedClients; lệch vân tay thì prepare trả 403 và security:meta kẹt "closed" vĩnh viễn.
    $hasRecoveryService = $authSecrets.Keys | Where-Object { $_ -like 'ServiceCertificates:RecoveryServices:*' }
    Write-Check "Auth cho phép 'dms' chạy recovery" ([bool]$hasRecoveryService) '' 'Chạy: .\scripts\New-DevSecrets.ps1'

    $certPath = $dmsSecrets['AuthService:ClientCertificatePath']
    $certOk = $certPath -and (Test-Path -LiteralPath $certPath -PathType Leaf)
    Write-Check 'file dms-client.pfx tồn tại' $certOk $certPath 'Cert thiếu hoặc sai đường dẫn — chạy: .\scripts\New-DevSecrets.ps1 -Force'

    if ($certOk) {
        try {
            $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($certPath, '')
            $sha = [Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData)
            $pin = ([BitConverter]::ToString($sha) -replace '-', '')
            $pinned = $authSecrets.ContainsKey("ServiceCertificates:AllowedClients:$pin")
            Write-Check 'vân tay dms-client khớp AllowedClients của Auth' $pinned "SHA256=$pin" `
                'Cert và vân tay ghim lệch nhau — chạy: .\scripts\New-DevSecrets.ps1 -Force'
            if ($cert.NotAfter -lt (Get-Date)) {
                Write-Check 'cert còn hạn' $false "hết hạn $($cert.NotAfter)" 'Chạy: .\scripts\New-DevSecrets.ps1 -Force'
            }
        }
        catch { Write-Check 'đọc được dms-client.pfx' $false $_.Exception.Message 'Chạy: .\scripts\New-DevSecrets.ps1 -Force' }
    }
}

# ── 5. Tiến trình ───────────────────────────────────────────────────────────────
Write-Section 'Dịch vụ đang chạy'
Write-Check 'Auth API (7443)'  (Test-Port 7443) '' 'Chạy: .\scripts\dev\start.ps1'
Write-Check 'DMS API (7444)'   (Test-Port 7444) '' 'Chạy: .\scripts\dev\start.ps1'
Write-Check 'Frontend (3000)'  (Test-Port 3000) '' 'Chạy: .\scripts\dev\start.ps1'
Write-Check 'Kong (8443)'      (Test-Port 8443) '' 'Chạy: .\scripts\dev\start.ps1'

# ── 6. Trạng thái bảo mật ───────────────────────────────────────────────────────
Write-Section 'Trạng thái security:meta'
$meta = Invoke-Redis -Password $redisPass -Arguments @('GET', 'security:meta')
$metaText = "$meta"
$ready = $metaText -match '"state":"ready"'
Write-Check 'security:meta = ready' $ready $metaText `
    'Recovery chưa mở — xem phần chẩn đoán bên dưới; mọi đăng nhập sẽ trả 503.'

if (-not $ready) {
    Write-Section 'Vì sao recovery chưa mở'

    # (a) Message IdentityProvisioned trùng Version: nhận lời mời / đặt lại mật khẩu ghi message
    #     mới ở cùng Version do DMS cấp, message cũ thành lệch trạng thái.
    $dup = Invoke-Mysql -Container 'cloud-dms-dev-auth-mysql-1' -Password $authDbPass -Database 'cloud_dms_auth' -Query @'
SELECT COUNT(*) FROM (SELECT UserId, Version FROM OutboxMessages
WHERE Kind='IdentityProvisioned' GROUP BY UserId, Version HAVING COUNT(*)>1) t;
'@
    if ($null -ne $dup) {
        $n = [int]($dup | Select-Object -First 1)
        Write-Check 'không có IdentityProvisioned trùng Version' ($n -eq 0) "$n nhóm trùng" @'
Chạy trên cloud_dms_auth:
  DELETE o1 FROM OutboxMessages o1
  JOIN OutboxMessages o2 ON o1.UserId=o2.UserId AND o1.Version=o2.Version AND o1.Kind=o2.Kind
  WHERE o1.Kind='IdentityProvisioned' AND o1.PublishedAt IS NOT NULL AND o2.PublishedAt IS NULL;
'@
    }

    # (b) Identity không có message nào ở Version hiện hành phản chiếu đúng trạng thái.
    $mismatch = Invoke-Mysql -Container 'cloud-dms-dev-auth-mysql-1' -Password $authDbPass -Database 'cloud_dms_auth' -Query @'
SELECT COUNT(*) FROM Identities i WHERE NOT EXISTS (
  SELECT 1 FROM OutboxMessages o WHERE o.Kind='IdentityProvisioned' AND o.UserId=i.UserId AND o.Version=i.Version
    AND JSON_UNQUOTE(JSON_EXTRACT(o.Payload,'$.active')) = IF(i.IsActive=1,'true','false')
    AND JSON_UNQUOTE(JSON_EXTRACT(o.Payload,'$.ready'))  = IF(i.Ready=1,'true','false')
    AND CAST(JSON_EXTRACT(o.Payload,'$.sessionGeneration') AS SIGNED) = i.SessionGeneration);
'@
    if ($null -ne $mismatch) {
        $n = [int]($mismatch | Select-Object -First 1)
        Write-Check 'mọi identity có message khớp trạng thái' ($n -eq 0) "$n identity không khớp" `
            'Dữ liệu Auth lệch — bản ghi outbox không phản chiếu identity; cần xem lại thủ công.'
    }

    # (c) Manifest projection mồ côi: header còn nhưng shard đã mất thì recovery chết ở bước đọc
    #     manifest CŨ, trước khi kịp ghi manifest mới, nên không bao giờ tự sửa được.
    $header = Invoke-Redis -Password $redisPass -Arguments @('GET', 'dms:projection:manifest:global')
    if ("$header" -match '"hash":"(?<h>[0-9a-f]{64})"' -and "$header" -match '"count":(?<c>\d+)') {
        $hash = $Matches['h']
        $count = [int]((("$header" | Select-String '"count":(\d+)').Matches[0].Groups[1].Value))
        if ($count -gt 0) {
            $shard = Invoke-Redis -Password $redisPass -Arguments @('EXISTS', "dms:projection:manifest:global:shard:${hash}:0")
            Write-Check 'manifest projection còn đủ shard' (("$shard").Trim() -eq '1') "count=$count hash=$hash" @'
Header manifest trỏ tới shard không tồn tại. Xóa header để recovery ghi lại bản mới:
  redis-cli ... DEL "dms:projection:manifest:global"
'@
        }
    }

    # (d) serverRunId trong meta phải khớp run_id hiện tại của Redis.
    $info = Invoke-Redis -Password $redisPass -Arguments @('INFO', 'server')
    if ("$info" -match 'run_id:(?<r>[0-9a-f]+)' ) {
        $runId = $Matches['r']
        $metaRun = if ($metaText -match '"serverRunId":"(?<s>[0-9a-f]+)"') { $Matches['s'] } else { '' }
        Write-Check 'serverRunId khớp Redis hiện tại' ($metaRun -eq $runId) "meta=$metaRun redis=$runId" `
            'Redis đã khởi động lại; recovery sẽ tự chạy lại sau vài giây — chờ rồi chạy lại script này.'
    }
}

# ── Tổng kết ────────────────────────────────────────────────────────────────────
Write-Host ''
if ($script:Problems.Count -eq 0) {
    Write-Host 'Mọi kiểm tra đều đạt. Nếu vẫn không đăng nhập được, vấn đề nằm ở tài khoản/mật khẩu chứ không phải môi trường.' -ForegroundColor Green
    exit 0
}

Write-Host "Có $($script:Problems.Count) vấn đề cần xử lý:" -ForegroundColor Yellow
$i = 1
foreach ($p in $script:Problems) {
    Write-Host ''
    Write-Host "$i. $($p.Name)" -ForegroundColor Yellow
    Write-Host "   $($p.Fix)"
    $i++
}
exit 1
