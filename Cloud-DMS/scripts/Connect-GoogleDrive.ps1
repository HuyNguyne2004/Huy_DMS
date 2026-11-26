#Requires -Version 5.1
<#
.SYNOPSIS
    Đăng nhập vào DMS qua Kong và kết nối Google Drive làm storage provider.
.DESCRIPTION
    Luồng xác thực:
      1. GET  $ApiBase/api/auth/csrf            → lấy CSRF token (cookie session được lưu trong WebSession)
      2. POST $ApiBase/api/auth/login            → đổi email/mật khẩu lấy accessToken JWT
      3. POST $ApiBase/api/admin/storage-providers → tạo storage provider

    Không còn tự ký JWT bằng khoá dev nữa. Yêu cầu Auth API và DMS API đều đang chạy sau Kong.
.PARAMETER ConfigJson
    Google Drive OAuth/ServiceAccount JSON dạng chuỗi.
.PARAMETER ApiBase
    Base URL của Kong gateway. Mặc định: https://localhost:8443
.EXAMPLE
    $cfg = Get-Content .\gdrive-credentials.json -Raw
    .\scripts\Connect-GoogleDrive.ps1 -ConfigJson $cfg
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ConfigJson,
    [string] $ApiBase = "https://localhost:8443"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Bỏ qua lỗi chứng chỉ tự ký (dev only)
# PS 5.1: lưu callback cũ, set { $true }, restore trong finally
# PS 6+: dùng -SkipCertificateCheck inline — không động vào ServicePointManager
$previousCallback = $null
if ($PSVersionTable.PSVersion.Major -le 5) {
    $previousCallback = [System.Net.ServicePointManager]::ServerCertificateValidationCallback
    [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
}

$skipCert = @{}
if ($PSVersionTable.PSVersion.Major -ge 6) {
    $skipCert = @{ SkipCertificateCheck = $true }
}

try {

# ── 1. Nhận thông tin đăng nhập từ người dùng ──────────────────────────────
$email = Read-Host "Email SystemAdmin"
$securePwd = Read-Host "Mật khẩu" -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePwd)
$password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)

# ── 2. Lấy CSRF token ────────────────────────────────────────────────────────
Write-Host "Lấy CSRF token từ $ApiBase/api/auth/csrf ..." -ForegroundColor Cyan

$session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$csrfResponse = Invoke-RestMethod `
    -Method Get `
    -Uri "$ApiBase/api/auth/csrf" `
    -WebSession $session `
    -Headers @{ Origin = $ApiBase } `
    @skipCert

$csrfToken = $csrfResponse.requestToken
if (-not $csrfToken) {
    throw "Không nhận được requestToken từ /api/auth/csrf. Phản hồi: $($csrfResponse | ConvertTo-Json)"
}
Write-Host "CSRF token nhận được." -ForegroundColor Green

# ── 3. Đăng nhập, lấy accessToken ───────────────────────────────────────────
Write-Host "Đăng nhập tài khoản $email ..." -ForegroundColor Cyan

$loginBody = @{
    email    = $email
    password = $password
} | ConvertTo-Json -Compress

$loginResponse = Invoke-RestMethod `
    -Method Post `
    -Uri "$ApiBase/api/auth/login" `
    -WebSession $session `
    -Headers @{
        "X-CSRF-TOKEN" = $csrfToken
        "Origin"       = $ApiBase
    } `
    -ContentType "application/json" `
    -Body $loginBody `
    @skipCert

$accessToken = $loginResponse.accessToken
if (-not $accessToken) {
    throw "Đăng nhập thất bại — không có accessToken. Phản hồi: $($loginResponse | ConvertTo-Json)"
}
Write-Host "Đăng nhập thành công." -ForegroundColor Green

# ── 4. Tạo storage provider ──────────────────────────────────────────────────
$body = @{
    name       = "Google Drive Personal"
    type       = 1
    configJson = $ConfigJson
} | ConvertTo-Json -Depth 5

Write-Host "Gọi POST $ApiBase/api/admin/storage-providers ..." -ForegroundColor Cyan

try {
    $response = Invoke-RestMethod `
        -Method Post `
        -Uri "$ApiBase/api/admin/storage-providers" `
        -Headers @{ Authorization = "Bearer $accessToken" } `
        -ContentType "application/json" `
        -Body $body `
        @skipCert

    Write-Host "THÀNH CÔNG" -ForegroundColor Green
    $response | ConvertTo-Json -Depth 5
}
catch {
    $statusCode = $_.Exception.Response.StatusCode.value__
    $detail     = $_.ErrorDetails.Message
    Write-Host "THẤT BẠI (HTTP $statusCode)" -ForegroundColor Red
    Write-Host $detail
}

} finally {
    # Khôi phục callback gốc (PS 5.1) để không làm rò rỉ ra phiên PowerShell
    if ($PSVersionTable.PSVersion.Major -le 5) {
        [System.Net.ServicePointManager]::ServerCertificateValidationCallback = $previousCallback
    }
}
