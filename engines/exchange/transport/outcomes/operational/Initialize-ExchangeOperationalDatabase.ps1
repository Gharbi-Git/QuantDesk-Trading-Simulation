param([Parameter(Mandatory=$true)][int]$Port,[Parameter(Mandatory=$true)][Guid]$JournalEpoch,[Parameter(Mandatory=$true)][string]$TlsDirectory,[switch]$ConfirmStoppedWriters)
$ErrorActionPreference = 'Stop'
if (!$ConfirmStoppedWriters) { throw 'Stop all API, trading, recovery and portfolio writers; only the authenticated empty engine should run. Explicit confirmation required.' }
$tls = (Resolve-Path -LiteralPath $TlsDirectory).Path
if (-not $env:QD_TEST_CONNECTION_STRING) {
    $secure = Read-Host 'Password for qd_app in local quantdesk_test' -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    $restore = $true
    try {
        $builder['Host'] = '127.0.0.1'
        $builder['Port'] = 5433
        $builder['Database'] = 'quantdesk_test'
        $builder['Username'] = 'qd_app'
        $builder['Password'] = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
        $env:QD_TEST_CONNECTION_STRING = $builder.ConnectionString
    } finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
        $builder.Clear()
    }
} else { $restore = $false }
try {
    dotnet run --project "$PSScriptRoot\provisioning\QuantDesk.Exchange.Provisioning.csproj" --configuration Debug -- $tls $Port ($JournalEpoch.ToString('D')) "$PSScriptRoot\migrations\0001_exchange_v4.sql" "$PSScriptRoot\migrations\0002_multi_epoch_review.sql"
    if ($LASTEXITCODE -ne 0) { throw 'Provisioning failed. Inspect existing state before retrying; never delete a schema to force provisioning.' }
} finally { if ($restore) { Remove-Item Env:\QD_TEST_CONNECTION_STRING -ErrorAction SilentlyContinue } }
