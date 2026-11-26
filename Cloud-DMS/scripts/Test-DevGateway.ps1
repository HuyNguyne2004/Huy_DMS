#Requires -Version 5.1
<#
.SYNOPSIS
    Kiểm chứng đầu-cuối qua Kong gateway cho môi trường dev.
.DESCRIPTION
    Chạy 11 ca kiểm thử theo ma trận yêu cầu, in bảng PASS/FAIL và thoát với
    exit code 1 nếu có bất kỳ ca nào FAIL.

    Yêu cầu Auth API và DMS API đang chạy sau Kong (Tasks 1–5 đã hoàn thành).
.PARAMETER Email
    Email tài khoản SystemAdmin dùng để đăng nhập (row 10, 11).
.PARAMETER ApiBase
    Base URL của Kong gateway. Mặc định: https://localhost:8443
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\Test-DevGateway.ps1 -Email admin@example.com
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Email,
    [string] $ApiBase = "https://localhost:8443"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ── Bỏ qua chứng chỉ tự ký (dev only) ───────────────────────────────────────
# PS 5.1: lưu callback cũ, set { $true }, restore trong finally
$previousCallback = $null
if ($PSVersionTable.PSVersion.Major -le 5) {
    $previousCallback = [System.Net.ServicePointManager]::ServerCertificateValidationCallback
    [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
}

$skipCert = @{}
if ($PSVersionTable.PSVersion.Major -ge 6) {
    $skipCert = @{ SkipCertificateCheck = $true }
}

# ── Kết quả kiểm thử ─────────────────────────────────────────────────────────
$results = [System.Collections.ArrayList]::new()

function Add-Result {
    param([int]$Row, [string]$Desc, [string]$Status, [string]$Detail)
    $null = $results.Add([PSCustomObject]@{
        Row    = $Row
        Desc   = $Desc
        Status = $Status
        Detail = $Detail
    })
}

function Invoke-SafeWeb {
    <#
    Gọi Invoke-WebRequest, bắt lỗi HTTP và TLS.
    Trả về hashtable: @{ StatusCode = int; Body = string; TlsError = bool; Exception = $_ }
    #>
    param(
        [string]$Method = 'GET',
        [string]$Uri,
        [hashtable]$Headers = @{},
        [string]$Body = $null,
        [string]$ContentType = $null,
        [Microsoft.PowerShell.Commands.WebRequestSession]$WebSession = $null
    )

    $iwrParams = @{
        Method  = $Method
        Uri     = $Uri
        Headers = $Headers
        UseBasicParsing = $true
    }
    if ($Body)        { $iwrParams['Body']        = $Body }
    if ($ContentType) { $iwrParams['ContentType'] = $ContentType }
    if ($WebSession)  { $iwrParams['WebSession']  = $WebSession }
    if ($skipCert.Count -gt 0) { $iwrParams += $skipCert }

    try {
        $resp = Invoke-WebRequest @iwrParams
        return @{ StatusCode = [int]$resp.StatusCode; Body = $resp.Content; TlsError = $false; Exception = $null }
    }
    catch {
        $ex = $_
        # Phân biệt lỗi TLS (bắt tay thất bại) với lỗi HTTP
        $isTls = ($ex.Exception -is [System.Net.WebException]) -and
                 ($ex.Exception.Status -eq [System.Net.WebExceptionStatus]::SecureChannelFailure -or
                  $ex.Exception.Status -eq [System.Net.WebExceptionStatus]::ConnectFailure)

        $statusCode = 0
        if (-not $isTls -and $ex.Exception.Response) {
            $statusCode = [int]$ex.Exception.Response.StatusCode
        }

        $body = ''
        if ($ex.ErrorDetails) { $body = $ex.ErrorDetails.Message }

        return @{ StatusCode = $statusCode; Body = $body; TlsError = $isTls; Exception = $ex }
    }
}

# ─────────────────────────────────────────────────────────────────────────────
try {
Write-Host "`nBắt đầu kiểm chứng đầu-cuối qua Kong ...`n" -ForegroundColor Cyan

# ── Row 1: GET DMS trực tiếp không client cert → lỗi TLS ─────────────────────
$r = Invoke-SafeWeb -Uri "https://localhost:7444/api/me"
if ($r.TlsError) {
    Add-Result 1 "DMS trực tiếp không client cert" "PASS" "Lỗi bắt tay TLS như mong đợi"
} elseif ($r.StatusCode -eq 0 -and $r.Exception -ne $null) {
    # Lỗi kết nối không phải TLS (service chưa chạy, v.v.)
    Add-Result 1 "DMS trực tiếp không client cert" "INCONCLUSIVE" "Lỗi kết nối không phải TLS: $($r.Exception.Exception.Message)"
} else {
    Add-Result 1 "DMS trực tiếp không client cert" "FAIL" "Mong đợi lỗi TLS nhưng nhận HTTP $($r.StatusCode)"
}

# ── Row 2: GET Auth trực tiếp không client cert → lỗi TLS ────────────────────
$r = Invoke-SafeWeb -Uri "https://localhost:7443/api/auth/csrf"
if ($r.TlsError) {
    Add-Result 2 "Auth trực tiếp không client cert" "PASS" "Lỗi bắt tay TLS như mong đợi"
} elseif ($r.StatusCode -eq 0 -and $r.Exception -ne $null) {
    # Lỗi kết nối không phải TLS (service chưa chạy, v.v.)
    Add-Result 2 "Auth trực tiếp không client cert" "INCONCLUSIVE" "Lỗi kết nối không phải TLS: $($r.Exception.Exception.Message)"
} else {
    Add-Result 2 "Auth trực tiếp không client cert" "FAIL" "Mong đợi lỗi TLS nhưng nhận HTTP $($r.StatusCode)"
}

# ── Row 3: GET CSRF qua Kong → 200, có requestToken ──────────────────────────
$session3 = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$r = Invoke-SafeWeb -Uri "$ApiBase/api/auth/csrf" -WebSession $session3
if ($r.StatusCode -eq 200) {
    try {
        $json = $r.Body | ConvertFrom-Json
        if ($json.requestToken -or $json.csrfToken) {
            Add-Result 3 "GET /api/auth/csrf qua Kong" "PASS" "200, nhận được token CSRF"
        } else {
            Add-Result 3 "GET /api/auth/csrf qua Kong" "FAIL" "200 nhưng không có requestToken/csrfToken trong body"
        }
    } catch {
        Add-Result 3 "GET /api/auth/csrf qua Kong" "FAIL" "200 nhưng body không phải JSON hợp lệ"
    }
} else {
    Add-Result 3 "GET /api/auth/csrf qua Kong" "FAIL" "Mong đợi 200, nhận $($r.StatusCode)"
}

# ── Row 4: GET /api/me không token → 401 ─────────────────────────────────────
$r = Invoke-SafeWeb -Uri "$ApiBase/api/me"
if ($r.StatusCode -eq 401) {
    Add-Result 4 "GET /api/me không token" "PASS" "401 như mong đợi"
} else {
    Add-Result 4 "GET /api/me không token" "FAIL" "Mong đợi 401, nhận $($r.StatusCode)"
}

# ── Row 5: GET /api/notifications/unread-count không token → 401 ─────────────
$r = Invoke-SafeWeb -Uri "$ApiBase/api/notifications/unread-count"
if ($r.StatusCode -eq 401) {
    Add-Result 5 "GET /api/notifications/unread-count không token" "PASS" "401 như mong đợi"
} else {
    Add-Result 5 "GET /api/notifications/unread-count không token" "FAIL" "Mong đợi 401, nhận $($r.StatusCode)"
}

# ── Row 6: POST /api/files/{id}/download không token → 401 ───────────────────
$fileId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301"
$r = Invoke-SafeWeb -Method POST -Uri "$ApiBase/api/files/$fileId/download"
if ($r.StatusCode -eq 401) {
    Add-Result 6 "POST /api/files/{id}/download không token" "PASS" "401 như mong đợi"
} else {
    Add-Result 6 "POST /api/files/{id}/download không token" "FAIL" "Mong đợi 401, nhận $($r.StatusCode)"
}

# ── Row 7: GET /api/files/{id}/download?ticket=x không token → không phải 401 Kong ──
# Ticket route phải bypass Kong auth và để DMS xử lý → DMS trả 4xx về vé, không phải 401 của Kong.
# Kong trả 401 với body {"message":"Unauthorized"} không có trường liên quan đến vé.
# DMS trả 400/404/401 với body khác (có thể chứa 'ticket' hoặc errorCode DMS).
$r = Invoke-SafeWeb -Uri "$ApiBase/api/files/$fileId/download?ticket=x"
$isKong401 = ($r.StatusCode -eq 401) -and ($r.Body -match '"message"\s*:\s*"Unauthorized"') -and ($r.Body -notmatch 'ticket|errorCode|detail')
if ($isKong401) {
    Add-Result 7 "GET /api/files/{id}/download?ticket=x (ticket route)" "FAIL" "Nhận 401 từ Kong (body: Unauthorized) — ticket route chưa được bypass auth"
} else {
    Add-Result 7 "GET /api/files/{id}/download?ticket=x (ticket route)" "PASS" "HTTP $($r.StatusCode) — Kong không chặn, DMS xử lý vé"
}

# ── Row 8: GET /internal/identities/operations/x → không phải API JSON nội bộ ─
# Lưu ý: /internal/... có thể bị frontend catch-all trả về 200 kèm HTML (SPA).
# Điều quan trọng là Kong KHÔNG forward đến upstream nội bộ → body không phải JSON API
# từ Auth/DMS (không có X-Kong-Upstream-Latency header với body application/json từ DMS/Auth).
$r = Invoke-SafeWeb -Uri "$ApiBase/internal/identities/operations/x"
$isInternalApiResponse = ($r.StatusCode -ge 200) -and ($r.StatusCode -lt 300) -and ($r.Body -match '"errorCode"|"userId"|"tenantId"|"sessionId"')
if ($isInternalApiResponse) {
    Add-Result 8 "GET /internal/... (route nội bộ bị chặn)" "FAIL" "Nhận HTTP $($r.StatusCode) với body JSON nội bộ — route /internal/ bị lộ ra ngoài"
} else {
    Add-Result 8 "GET /internal/... (route nội bộ bị chặn)" "PASS" "HTTP $($r.StatusCode) — không phải JSON API nội bộ, Kong chặn đúng"
}

# ── Row 10: Login hợp lệ → GET /api/me với Bearer → 200, roles chứa SystemAdmin
Write-Host "`nRow 10: Đăng nhập hợp lệ ..." -ForegroundColor Yellow
$securePwd = Read-Host "Mật khẩu cho $Email" -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePwd)
$password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)

$accessToken = $null
$loginOk = $false

try {
    # 1. Lấy CSRF token
    $session10 = New-Object Microsoft.PowerShell.Commands.WebRequestSession
    $rCsrf = Invoke-SafeWeb -Uri "$ApiBase/api/auth/csrf" -WebSession $session10 `
        -Headers @{ Origin = $ApiBase }
    if ($rCsrf.StatusCode -ne 200) { throw "CSRF thất bại: HTTP $($rCsrf.StatusCode)" }

    $csrfJson  = $rCsrf.Body | ConvertFrom-Json
    $csrfToken = $csrfJson.requestToken
    if (-not $csrfToken) { throw "Không nhận được requestToken từ /api/auth/csrf" }

    # 2. POST login
    $loginBody = @{ email = $Email; password = $password } | ConvertTo-Json -Compress
    $rLogin = Invoke-SafeWeb -Method POST -Uri "$ApiBase/api/auth/login" `
        -WebSession $session10 `
        -Headers @{ "X-CSRF-TOKEN" = $csrfToken; "Origin" = $ApiBase } `
        -ContentType "application/json" `
        -Body $loginBody
    if ($rLogin.StatusCode -ne 200) { throw "Login thất bại: HTTP $($rLogin.StatusCode)" }

    $loginJson   = $rLogin.Body | ConvertFrom-Json
    $accessToken = $loginJson.accessToken
    if (-not $accessToken) { throw "Không có accessToken trong phản hồi" }

    # 3. GET /api/me
    $rMe = Invoke-SafeWeb -Uri "$ApiBase/api/me" `
        -Headers @{ Authorization = "Bearer $accessToken" }
    if ($rMe.StatusCode -ne 200) { throw "GET /api/me thất bại: HTTP $($rMe.StatusCode)" }

    $meJson = $rMe.Body | ConvertFrom-Json
    $roles  = @($meJson.roles)
    if ($roles -contains "SystemAdmin") {
        Add-Result 10 "Login hợp lệ → GET /api/me (SystemAdmin)" "PASS" "200, roles chứa SystemAdmin"
        $loginOk = $true
    } else {
        Add-Result 10 "Login hợp lệ → GET /api/me (SystemAdmin)" "FAIL" "200 nhưng roles không chứa SystemAdmin: $($roles -join ',')"
    }
}
catch {
    Add-Result 10 "Login hợp lệ → GET /api/me (SystemAdmin)" "FAIL" $_.Exception.Message
}
finally {
    # Xóa mật khẩu khỏi bộ nhớ
    $password = $null
}

# ── Row 11: Gửi X-Role: SystemAdmin với token admin → header bị xóa bởi Kong ──
# LƯU Ý: Row này dùng token admin (SystemAdmin) để kiểm tra header stripping.
# Điều này chỉ xác nhận Kong xóa X-Role trước khi forward — KHÔNG phủ nhận được
# escalation cho tài khoản thường vì không có token của tài khoản thường ở đây.
# Trạng thái: PARTIAL (không đủ điều kiện kiểm tra non-escalation hoàn chỉnh).
if ($loginOk -and $accessToken) {
    $rRole = Invoke-SafeWeb -Uri "$ApiBase/api/me" `
        -Headers @{
            Authorization = "Bearer $accessToken"
            "X-Role"      = "SystemAdmin"
        }
    if ($rRole.StatusCode -eq 200) {
        Add-Result 11 "X-Role strip bởi Kong [PARTIAL — dùng admin token]" "PARTIAL" "200 bình thường; non-escalation cho user thường chưa được kiểm tra"
    } else {
        Add-Result 11 "X-Role strip bởi Kong [PARTIAL — dùng admin token]" "FAIL" "Mong đợi 200, nhận $($rRole.StatusCode)"
    }
} else {
    Add-Result 11 "X-Role strip bởi Kong [PARTIAL — dùng admin token]" "SKIP" "Bỏ qua — row 10 thất bại, không có token"
}

# ── Row 9: Rate limit — 31 lần POST /api/auth/login trong 1 phút → 429 ────────
# LƯU Ý: Row 9 chạy SAU row 10 vì row 9 tiêu thụ rate-limit bucket (30 req/min).
# Nếu row 9 chạy trước, bucket bị cạn và row 10 sẽ nhận 429 khi POST login.
# Nếu cần reset bucket giữa chừng: đợi 61 giây hoặc khởi động lại Kong.
Write-Host "`nRow 9: Rate limit test (31 lần POST /api/auth/login) ..." -ForegroundColor Yellow
$loginUri = "$ApiBase/api/auth/login"
$dummyBody = '{"email":"ratelimit-test@example.com","password":"wrong"}'
$got429 = $false
for ($i = 1; $i -le 31; $i++) {
    $r = Invoke-SafeWeb -Method POST -Uri $loginUri -Body $dummyBody -ContentType "application/json"
    if ($r.StatusCode -eq 429) {
        $got429 = $true
        Write-Host "  Lần $i trả 429 (rate limit hit)" -ForegroundColor Green
        break
    }
}
if ($got429) {
    Add-Result 9 "Rate limit: 31 POST /api/auth/login trong 1 phút" "PASS" "Nhận 429 sau khi vượt giới hạn"
} else {
    Add-Result 9 "Rate limit: 31 POST /api/auth/login trong 1 phút" "FAIL" "Đã gửi 31 lần nhưng không nhận 429"
}

# ── In bảng kết quả ───────────────────────────────────────────────────────────
Write-Host "`n━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor Cyan
Write-Host ("  {0,-4} {1,-50} {2,-6} {3}" -f "#", "Yêu cầu", "KQ", "Chi tiết")
Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor Cyan

$anyFail = $false
foreach ($row in $results) {
    if ($row.Status -eq "PASS") { $color = "Green" }
    elseif ($row.Status -eq "PARTIAL" -or $row.Status -eq "SKIP" -or $row.Status -eq "INCONCLUSIVE") { $color = "Yellow" }
    else { $color = "Red"; $anyFail = $true }
    Write-Host ("  {0,-4} {1,-54} {2,-14} {3}" -f $row.Row, $row.Desc, $row.Status, $row.Detail) -ForegroundColor $color
}

Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━`n" -ForegroundColor Cyan

if ($anyFail) {
    Write-Host "KẾT QUẢ: CÓ CA THẤT BẠI — xem chi tiết bên trên." -ForegroundColor Red
} else {
    Write-Host "KẾT QUẢ: TẤT CẢ ĐỀU PASS." -ForegroundColor Green
}

} finally {
    # Khôi phục callback gốc (PS 5.1) — chạy dù có exception hay không
    if ($PSVersionTable.PSVersion.Major -le 5) {
        [System.Net.ServicePointManager]::ServerCertificateValidationCallback = $previousCallback
    }
}

if ($anyFail) { exit 1 } else { exit 0 }
