param(
    [Parameter(Mandatory=$true)][string]$PublicKeyPath,
    [Parameter(Mandatory=$true)][string]$CredentialSelector,
    [Parameter(Mandatory=$true)][string]$UpstreamCaPath,
    [string]$DmsUrl = 'https://dms:7443',
    [string]$AuthUrl = 'https://auth:7443',
    [Parameter(Mandatory=$true)][string]$FrontendUrl,
    [string]$OutputPath = (Join-Path $PSScriptRoot '.local/kong.yml'),
    [string]$PreviousPublicKeyPath,
    [string]$PreviousCredentialSelector,
    [Nullable[DateTimeOffset]]$RotationStartedAt
)
$ErrorActionPreference = 'Stop'
function Read-PublicKey([string]$path) {
    $pem = [IO.File]::ReadAllText([IO.Path]::GetFullPath($path))
    if ($pem -match 'PRIVATE KEY' -or $pem -notmatch '-----BEGIN (RSA )?PUBLIC KEY-----') { throw 'Only a PEM public key is permitted.' }
    return $pem
}
function Check-Selector([string]$selector) {
    if ($selector -notmatch '^[A-Za-z0-9_-]{1,128}$') { throw 'An explicit credential selector is required.' }
}
Check-Selector $CredentialSelector
foreach ($address in @($DmsUrl, $AuthUrl)) {
    $parsed = [Uri]$address
    if (!$parsed.IsAbsoluteUri -or $parsed.Scheme -ne 'https' -or $parsed.UserInfo -or $parsed.Query -or $parsed.Fragment -or $parsed.AbsolutePath -ne '/') { throw 'Upstreams require an HTTPS origin without credentials or path.' }
}
$parsedFrontend = [Uri]$FrontendUrl
if (!$parsedFrontend.IsAbsoluteUri -or ($parsedFrontend.Scheme -ne 'http' -and $parsedFrontend.Scheme -ne 'https') -or $parsedFrontend.UserInfo -or $parsedFrontend.Query -or $parsedFrontend.Fragment -or $parsedFrontend.AbsolutePath -ne '/') { throw 'FrontendUrl requires an HTTP(S) origin without credentials or path.' }
$credentials = @(@{key=$CredentialSelector;algorithm='RS256';rsa_public_key=(Read-PublicKey $PublicKeyPath)})
$retirement = $null
if ($PreviousPublicKeyPath -or $PreviousCredentialSelector -or $RotationStartedAt) {
    if (!$PreviousPublicKeyPath -or !$PreviousCredentialSelector -or !$RotationStartedAt) { throw 'Previous key, selector and rotation start are required together.' }
    Check-Selector $PreviousCredentialSelector
    if ($PreviousCredentialSelector -eq $CredentialSelector) { throw 'Rotation requires distinct credential selectors.' }
    $elapsed = [DateTimeOffset]::UtcNow - $RotationStartedAt
    if ($elapsed.TotalSeconds -lt 0) { throw 'Rotation cannot start in the future.' }
    if ($elapsed.TotalSeconds -lt 300) {
        $credentials += @{key=$PreviousCredentialSelector;algorithm='RS256';rsa_public_key=(Read-PublicKey $PreviousPublicKeyPath)}
        $deadline = $RotationStartedAt.AddSeconds(300).ToUnixTimeSeconds()
        # Chạy sau JWT plugin; chỉ đọc token đã được Kong xác minh, không thay Authorization.
        $retirement = "local credential = kong.client.get_credential(); if credential and credential.key == '$PreviousCredentialSelector' and ngx.now() >= $deadline then return kong.response.exit(401, {message = 'Retired signing key'}) end"
    }
}
$ca = [IO.File]::ReadAllText([IO.Path]::GetFullPath($UpstreamCaPath))
if ($ca -notmatch '-----BEGIN CERTIFICATE-----' -or $ca -match 'PRIVATE KEY') { throw 'Upstream CA certificate is required.' }
$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'kong.yml.template'))
$rendered = $template.Replace('__UPSTREAM_CA__', (ConvertTo-Json -InputObject $ca -Compress)).Replace('__JWT_CREDENTIALS__', (ConvertTo-Json -InputObject $credentials -Depth 8 -Compress)).Replace('__DMS_URL__', (ConvertTo-Json -InputObject $DmsUrl -Compress)).Replace('__AUTH_URL__', (ConvertTo-Json -InputObject $AuthUrl -Compress)).Replace('__FRONTEND_URL__', (ConvertTo-Json -InputObject $FrontendUrl -Compress))
$configuration = ConvertFrom-Json $rendered
if ($retirement) {
    $configuration.services[0].plugins += @{name='post-function';config=@{access=@($retirement)}}
    $rendered = ConvertTo-Json -InputObject $configuration -Depth 32
}
$target = [IO.Path]::GetFullPath($OutputPath)
if ($target.Replace('\','/') -notmatch '/\.local/') { throw 'Rendered config must be written under an ignored .local directory.' }
$null = New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($target))
[IO.File]::WriteAllText($target, $rendered, (New-Object Text.UTF8Encoding $false))
