[CmdletBinding()]
param(
    [string]$KeycloakUrl = 'http://127.0.0.1:8180',
    [string]$RealmName = 'quantdesk',
    [switch]$ConfigureGoogle
)
$ErrorActionPreference = 'Stop'
$KeycloakUrl = $KeycloakUrl.TrimEnd('/')
if (
    $KeycloakUrl -notmatch '^https://[^/]+$' -and
    $KeycloakUrl -notmatch '^http://(localhost|127\.0\.0\.1)(:\d+)?$'
) {
    throw 'Keycloak requires HTTPS or local HTTP.'
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$envPath = Join-Path $repoRoot 'infra/compose/.env'

if (-not (Test-Path -LiteralPath $envPath)) {
    throw "Environment file not found: $envPath"
}

function Read-LocalEnvValue {
    param([string]$Key)

    $line = Get-Content -LiteralPath $envPath |
        Where-Object {
            $_ -match "^\s*$([regex]::Escape($Key))="
        } |
        Select-Object -Last 1

    if ($null -eq $line) {
        return $null
    }

    $value = ($line -split '=', 2)[1].Trim()

    if (
        $value.Length -ge 2 -and
        (
            ($value.StartsWith('"') -and $value.EndsWith('"')) -or
            ($value.StartsWith("'") -and $value.EndsWith("'"))
        )
    ) {
        return $value.Substring(1, $value.Length - 2)
    }

    return $value
}

$adminUser = Read-LocalEnvValue 'QD_KC_ADMIN_USERNAME'
$adminPassword = Read-LocalEnvValue 'QD_KC_ADMIN_PASSWORD'

if ([string]::IsNullOrWhiteSpace($adminUser)) {
    $adminUser = 'admin'
}

if ([string]::IsNullOrWhiteSpace($adminPassword)) {
    $secure = Read-Host 'Keycloak master admin password' -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)

    try {
        $adminPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
    }
}

try {
    $tokenResponse = Invoke-RestMethod `
        -Method Post `
        -Uri "$KeycloakUrl/realms/master/protocol/openid-connect/token" `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{
            grant_type = 'password'
            client_id = 'admin-cli'
            username = $adminUser
            password = $adminPassword
        }
}
finally {
    $adminPassword = $null
}

if ([string]::IsNullOrWhiteSpace([string]$tokenResponse.access_token)) {
    throw 'Keycloak authentication failed.'
}

$headers = @{
    Authorization = "Bearer $($tokenResponse.access_token)"
}

$tokenResponse = $null

$encodedRealm = [uri]::EscapeDataString($RealmName)
$api = "$KeycloakUrl/admin/realms/$encodedRealm"

# Do not alter an existing custom policy, identity flow, role or account.
$policy = 'length(12) and upperCase(1) and lowerCase(1) and digits(1) and specialChars(1)'
$realmInfo = Invoke-RestMethod -Method Get -Uri $api -Headers $headers
if (-not $realmInfo.registrationAllowed) { throw 'Self-registration is not enabled. Run the existing Configure-QuantDesk-SelfRegistration script first.' }
$old = [string]$realmInfo.passwordPolicy
if (-not [string]::IsNullOrWhiteSpace($old) -and $old -ne $policy) {
    throw 'An existing custom password policy was found. Review it in Keycloak Authentication > Policies before applying the QuantDesk theme. No changes were made.'
}
# Verify the new theme is visible before updating the existing realm.
$serverInfo = Invoke-RestMethod -Method Get -Uri "$KeycloakUrl/admin/serverinfo" -Headers $headers
if (-not ($serverInfo.themes.login | Where-Object { $_.name -eq 'quantdesk' })) {
    throw 'QuantDesk login theme is not mounted. Recreate only the Keycloak container with the updated Compose file first.'
}
Invoke-RestMethod -Method Put -Uri $api -Headers $headers -ContentType 'application/json' -Body (@{
    realm = $RealmName; loginTheme = 'quantdesk'; passwordPolicy = $policy
} | ConvertTo-Json -Compress) | Out-Null
$verified = Invoke-RestMethod -Method Get -Uri $api -Headers $headers
if ($verified.loginTheme -ne 'quantdesk' -or [string]$verified.passwordPolicy -ne $policy) { throw 'Theme or policy verification failed.' }
Write-Host 'QuantDesk login theme and 12-character password policy enabled.'
Write-Host 'Existing passwords are not forcibly reset. Keycloak enforces the policy on new or changed passwords.'
if ($ConfigureGoogle) {
    $providers = @(Invoke-RestMethod -Method Get -Uri "$api/identity-provider/instances" -Headers $headers)
    if ($providers | Where-Object { $_.alias -eq 'google' }) { throw 'A Google identity provider already exists. Review it in the Keycloak admin console; it was not overwritten.' }
    Write-Host "Google authorized redirect URI: $KeycloakUrl/realms/$encodedRealm/broker/google/endpoint"
    $googleId = Read-Host 'Google OAuth web client ID'
    if ([string]::IsNullOrWhiteSpace($googleId)) { throw 'Google client ID is required.' }
    $secret = Read-Host 'Google OAuth client secret' -AsSecureString
    $plain = [System.Net.NetworkCredential]::new('', $secret).Password
    try {
        if ([string]::IsNullOrWhiteSpace($plain)) { throw 'Google client secret is required.' }
        $body = @{ alias = 'google'; providerId = 'google'; enabled = $true; trustEmail = $false; storeToken = $false; linkOnly = $false; hideOnLogin = $false; firstBrokerLoginFlowAlias = 'first broker login'; config = @{ clientId = $googleId; clientSecret = $plain; defaultScope = 'openid profile email'; useJwksUrl = 'true'; syncMode = 'IMPORT' } } | ConvertTo-Json -Depth 6 -Compress
        try { Invoke-RestMethod -Method Post -Uri "$api/identity-provider/instances" -Headers $headers -ContentType 'application/json' -Body $body | Out-Null }
        catch { throw 'Google provider creation failed. Check OAuth credentials and Keycloak configuration in the admin console.' }
    } finally { $plain = $null; $body = $null; $secret = $null }
    Write-Host 'Google provider created. Test new account creation and existing-account linking in a separate browser profile.'
}
else { Write-Host 'Google is optional. Re-run with -ConfigureGoogle after creating your Google OAuth client.' }
