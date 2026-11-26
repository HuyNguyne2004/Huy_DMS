param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../deploy/.local/dev'),
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$directory = [IO.Path]::GetFullPath($OutputDirectory)
$certsDir = Join-Path $directory 'certs'

if ((Test-Path (Join-Path $certsDir 'ca.crt')) -and -not $Force) {
    Write-Error "Dev secrets already exist in '$directory'. Use -Force to regenerate (this will invalidate existing certificates)."
    exit 1
}

New-Item -ItemType Directory -Force -Path $certsDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $directory 'runtime/kong') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $directory 'runtime/dms') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $directory 'runtime/auth') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $directory 'runtime/redis') | Out-Null

function New-RandomSecret {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
}

# Khi -Force được dùng, chỉ tái sinh chứng chỉ TLS — giữ nguyên mật khẩu DB/Redis
# để Docker volumes không bị mất đồng bộ. Nếu cần đổi mật khẩu DB, chạy:
#   docker compose -p cloud-dms-dev down -v
# trước khi chạy New-DevSecrets.ps1 -Force.
$envFile = Join-Path $directory '.env'
$existingEnv = @{}
if ($Force -and (Test-Path $envFile)) {
    # Parse .env file hiện tại để lấy lại mật khẩu
    Get-Content $envFile | ForEach-Object {
        if ($_ -match '^\s*([^#=\s][^=]*)=(.*)$') {
            $existingEnv[$Matches[1].Trim()] = $Matches[2].Trim()
        }
    }
}

function Get-OrNew([string]$key) {
    if ($existingEnv.ContainsKey($key)) { return $existingEnv[$key] }
    return New-RandomSecret
}

$dmsMysqlRootSecret  = Get-OrNew 'DMS_MYSQL_ROOT_PASSWORD'
$dmsMysqlSecret      = Get-OrNew 'DMS_MYSQL_PASSWORD'
$authMysqlRootSecret = Get-OrNew 'AUTH_MYSQL_ROOT_PASSWORD'
$authMysqlSecret     = Get-OrNew 'AUTH_MYSQL_PASSWORD'

# Redis ACL password và signing keys đều liên kết với chứng chỉ → tái sinh cùng cert
$redisSecret         = New-RandomSecret
$loginKey            = New-RandomSecret
$mutationKey         = New-RandomSecret
$selector            = 'dev-' + (New-RandomSecret).Substring(0, 16)

if ($Force -and $existingEnv.Count -gt 0) {
    Write-Host 'THÔNG BÁO: Mật khẩu DB được GIỮ NGUYÊN từ .env cũ.' -ForegroundColor Yellow
    Write-Host '  Nếu cần mật khẩu DB mới: docker compose -p cloud-dms-dev down -v, rồi chạy lại script không có -Force.' -ForegroundColor Yellow
}

$utf8 = New-Object Text.UTF8Encoding $false
$mountPath = $directory.Replace('\', '/')

# redis.acl
[IO.File]::WriteAllText(
    (Join-Path $directory 'redis.acl'),
    "user default off`nuser security on >$redisSecret ~* &* +@all`n",
    $utf8
)

# .env (for docker compose)
[IO.File]::WriteAllText(
    (Join-Path $directory '.env'),
    "DEV_SECRET_DIR=$mountPath`nDMS_MYSQL_ROOT_PASSWORD=$dmsMysqlRootSecret`nDMS_MYSQL_PASSWORD=$dmsMysqlSecret`nAUTH_MYSQL_ROOT_PASSWORD=$authMysqlRootSecret`nAUTH_MYSQL_PASSWORD=$authMysqlSecret`n",
    $utf8
)

# Generate certificates via Docker
$certCommands = @'
set -eu
cd /work/certs
# CA
openssl req -x509 -newkey rsa:2048 -nodes -keyout ca.key -out ca.crt -days 90 -subj /CN=CloudDmsDevCA >/dev/null 2>&1
# Server certs: proxy, dms (upstream), auth (internal)
for name in proxy dms auth; do
  openssl req -newkey rsa:2048 -nodes -keyout "$name.key" -out "$name.csr" -subj "/CN=$name" >/dev/null 2>&1
  printf 'subjectAltName=DNS:localhost,DNS:host.docker.internal,DNS:%s\nextendedKeyUsage=serverAuth\n' "$name" > "$name.ext"
  openssl x509 -req -in "$name.csr" -CA ca.crt -CAkey ca.key -CAcreateserial -out "$name.crt" -days 90 -extfile "$name.ext" >/dev/null 2>&1
  openssl pkcs12 -export -out "$name.pfx" -inkey "$name.key" -in "$name.crt" -certfile ca.crt -passout pass: >/dev/null 2>&1
done
# Redis TLS cert
openssl req -newkey rsa:2048 -nodes -keyout redis.key -out redis.csr -subj /CN=localhost >/dev/null 2>&1
printf 'subjectAltName=DNS:localhost,IP:127.0.0.1\nextendedKeyUsage=serverAuth\n' > redis.ext
openssl x509 -req -in redis.csr -CA ca.crt -CAkey ca.key -CAcreateserial -out redis.crt -days 90 -extfile redis.ext >/dev/null 2>&1
# Client certs: kong, dms-client (used for both provisioning and recovery)
for name in kong dms-client; do
  openssl req -newkey rsa:2048 -nodes -keyout "$name.key" -out "$name.csr" -subj "/CN=$name" >/dev/null 2>&1
  printf 'extendedKeyUsage=clientAuth\n' > "$name.ext"
  openssl x509 -req -in "$name.csr" -CA ca.crt -CAkey ca.key -CAcreateserial -out "$name.crt" -days 90 -extfile "$name.ext" >/dev/null 2>&1
  openssl pkcs12 -export -out "$name.pfx" -inkey "$name.key" -in "$name.crt" -certfile ca.crt -passout pass: >/dev/null 2>&1
done
# Access token signing key
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out access.key >/dev/null 2>&1
openssl pkey -in access.key -pubout -out access.pub >/dev/null 2>&1
chmod 644 proxy.key kong.key redis.key
'@

& docker run --rm --volume "${mountPath}:/work" --entrypoint sh mcr.microsoft.com/dotnet/sdk:8.0 -c $certCommands.Replace("`r`n", "`n")
if ($LASTEXITCODE -ne 0) { throw 'Cannot generate dev certificates.' }

# Copy runtime files per service (allowlist)
$runtimeFiles = @{
    kong  = @('ca.crt', 'proxy.crt', 'proxy.key', 'kong.crt', 'kong.key')
    dms   = @('ca.crt', 'dms.pfx', 'dms-client.pfx')
    auth  = @('ca.crt', 'auth.pfx', 'access.key')
    redis = @('ca.crt', 'redis.crt', 'redis.key')
}
foreach ($service in $runtimeFiles.Keys) {
    $runtimeDirectory = Join-Path $directory "runtime/$service"
    $null = New-Item -ItemType Directory -Force -Path $runtimeDirectory
    foreach ($name in $runtimeFiles[$service]) {
        Copy-Item -LiteralPath (Join-Path $certsDir $name) -Destination (Join-Path $runtimeDirectory $name) -Force
    }
}

# Compute fingerprints
function Fingerprint([string]$name) {
    $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (Join-Path $certsDir "$name.crt")
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-', '') }
    finally { $sha.Dispose(); $cert.Dispose() }
}
$kongPin = Fingerprint 'kong'
$dmsPin  = Fingerprint 'dms-client'

# Read access key PEM
$accessKeyPem = [IO.File]::ReadAllText((Join-Path $certsDir 'access.key'))

# Render kong.yml
& (Join-Path $PSScriptRoot '../Gateway/render-config.ps1') `
    -DmsUrl      'https://host.docker.internal:7444' `
    -AuthUrl     'https://host.docker.internal:7443' `
    -FrontendUrl 'http://host.docker.internal:3000' `
    -PublicKeyPath    (Join-Path $certsDir 'access.pub') `
    -CredentialSelector $selector `
    -UpstreamCaPath   (Join-Path $certsDir 'ca.crt') `
    -OutputPath       (Join-Path $directory 'kong.yml')
if ($LASTEXITCODE -ne 0) { throw 'render-config.ps1 failed.' }

# bootstrap.env (no admin email/password)
[IO.File]::WriteAllText(
    (Join-Path $directory 'bootstrap.env'),
    "ConnectionStrings__DMS=Server=127.0.0.1;Port=3307;Database=cloud_dms;User=dms_service;Password=$dmsMysqlSecret;SslMode=Required;CharSet=utf8mb4`nConnectionStrings__Auth=Server=127.0.0.1;Port=3308;Database=cloud_dms_auth;User=auth_service;Password=$authMysqlSecret;SslMode=Required`nPasswordHashOptions__WorkFactor=12`n",
    $utf8
)

# Locate project files relative to script location
$repoRoot   = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$authCsproj = Join-Path $repoRoot 'src/CloudDms.Auth.API/CloudDms.Auth.API.csproj'
$dmsCsproj  = Join-Path $repoRoot 'src/CleanArchCqrs.API/CleanArchCqrs.API.csproj'

# User-secrets — Auth
$authConn = "Server=127.0.0.1;Port=3308;Database=cloud_dms_auth;User=auth_service;Password=$authMysqlSecret;SslMode=Required"
$redisConn = "127.0.0.1:6380,user=security,password=$redisSecret,ssl=true,sslHost=localhost,abortConnect=false"
$caAbsPath = (Join-Path $certsDir 'ca.crt')

& dotnet user-secrets set --project $authCsproj 'ConnectionStrings:Auth'                              $authConn
& dotnet user-secrets set --project $authCsproj 'SecurityRedis:ConnectionString'                      $redisConn
& dotnet user-secrets set --project $authCsproj 'Passwords:LoginKeySecret'                            $loginKey
& dotnet user-secrets set --project $authCsproj 'Passwords:MutationKeySecret'                        $mutationKey
& dotnet user-secrets set --project $authCsproj 'AccessTokens:CredentialSelector'                     $selector
& dotnet user-secrets set --project $authCsproj 'AccessTokens:PrivateKeyPem'                          $accessKeyPem
& dotnet user-secrets set --project $authCsproj 'InternalTls:CertificatePath'                         (Join-Path $certsDir 'auth.pfx')
& dotnet user-secrets set --project $authCsproj 'ServiceCertificates:TrustedRootPaths:0'              $caAbsPath
& dotnet user-secrets set --project $authCsproj "ServiceCertificates:AllowedClients:$kongPin"         'kong'
& dotnet user-secrets set --project $authCsproj "ServiceCertificates:AllowedClients:$dmsPin"          'dms'
& dotnet user-secrets set --project $authCsproj 'ServiceCertificates:RecoveryServices:0'              'dms'
& dotnet user-secrets set --project $authCsproj 'ServiceCertificates:CheckRevocation'                 'false'

# User-secrets — DMS
$dmsConn = "Server=127.0.0.1;Port=3307;Database=cloud_dms;User=dms_service;Password=$dmsMysqlSecret;SslMode=Required;CharSet=utf8mb4"
& dotnet user-secrets set --project $dmsCsproj 'ConnectionStrings:DefaultConnection'                  $dmsConn
& dotnet user-secrets set --project $dmsCsproj 'SecurityRedis:ConnectionString'                       $redisConn
& dotnet user-secrets set --project $dmsCsproj 'UpstreamTls:CertificatePath'                          (Join-Path $certsDir 'dms.pfx')
& dotnet user-secrets set --project $dmsCsproj 'GatewayIdentity:TrustedRootPaths:0'                  $caAbsPath
& dotnet user-secrets set --project $dmsCsproj "GatewayIdentity:KongCertificateFingerprints:0"        $kongPin
& dotnet user-secrets set --project $dmsCsproj 'GatewayIdentity:SigningKeyPaths:0'                    (Join-Path $certsDir 'access.pub')
& dotnet user-secrets set --project $dmsCsproj 'AuthService:BaseUrl'                                  'https://localhost:7443'
& dotnet user-secrets set --project $dmsCsproj 'AuthService:ClientCertificatePath'                    (Join-Path $certsDir 'dms-client.pfx')
& dotnet user-secrets set --project $dmsCsproj 'AuthService:TrustedRootPaths:0'                       $caAbsPath
& dotnet user-secrets set --project $dmsCsproj 'AuthService:CheckRevocation'                          'false'

# Import CA into Windows certificate store (triggers GUI confirmation dialog)
Write-Host 'Importing CA certificate into Cert:\CurrentUser\Root — Windows will show a confirmation dialog.'
Import-Certificate -FilePath (Join-Path $certsDir 'ca.crt') -CertStoreLocation 'Cert:\CurrentUser\Root' | Out-Null

# Print certificate expiry (no secrets printed)
$ca = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (Join-Path $certsDir 'ca.crt')
Write-Host "Dev CA expires: $($ca.NotAfter.ToString('yyyy-MM-dd'))"
$ca.Dispose()

Write-Host 'Dev secrets generated successfully.'
Write-Host "Secret directory: $directory"
Write-Host "Set DEV_SECRET_DIR=$mountPath before running docker compose."
