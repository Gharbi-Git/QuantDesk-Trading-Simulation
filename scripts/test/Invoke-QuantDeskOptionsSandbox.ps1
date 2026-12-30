[CmdletBinding()]
param(
    [string]$RepoRoot = (Join-Path $PSScriptRoot '../..'),
    [switch]$ConfirmStoppedWriters,
    [ValidateSet('Call','Put')][string]$Kind = 'Call',
    [decimal]$StartingCash = 10000,
    [long]$Quantity = 2,
    [long]$SellQuantity = 1,
    [int]$Multiplier = 100,
    [decimal]$Strike = 100,
    [decimal]$LimitPremium = 4,
    [decimal]$Premium = 3,
    [decimal]$Mark = 4.5,
    [decimal]$SalePremium = 5,
    [decimal]$SettlementPrice = 110,
    [switch]$OpenReport
)
$ErrorActionPreference = 'Stop'
if (-not $ConfirmStoppedWriters) { throw 'Stop API, Vite and native Arena/trading writers first.' }
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
if (-not (Test-Path -LiteralPath (Join-Path $repo 'apps/api/QuantDesk.sln') -PathType Leaf)) { throw 'Invalid repository root.' }
& (Join-Path $PSScriptRoot 'Assert-QuantDeskWritersStopped.ps1')
if ($Quantity -lt 2 -or $Quantity -gt 100 -or $SellQuantity -lt 1 -or $SellQuantity -ge $Quantity -or $Multiplier -lt 1 -or $Multiplier -gt 1000 -or $StartingCash -le 0 -or $StartingCash -gt 100000000 -or [Math]::Round($StartingCash,2) -ne $StartingCash -or $LimitPremium -lt $Premium -or $Quantity*$Multiplier*$LimitPremium -gt $StartingCash) { throw 'Invalid quantity, funding or limit premium.' }
foreach ($price in @($Strike,$LimitPremium,$Premium,$SalePremium)) { if ($price -le 0 -or $price -gt 100000 -or [Math]::Round($price,4) -ne $price) { throw 'Prices must be positive and have at most four decimal places.' } }
foreach ($price in @($Mark,$SettlementPrice)) { if ($price -lt 0 -or $price -gt 100000 -or [Math]::Round($price,4) -ne $price) { throw 'Marks and settlement prices must be nonnegative with at most four decimal places.' } }
$names = @('QD_TEST_CONNECTION_STRING','QD_OPTIONS_SANDBOX_INPUT','QD_OPTIONS_SANDBOX_REPORT')
$old = @{}
foreach ($name in $names) { $old[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
$out = Join-Path ([IO.Path]::GetTempPath()) ('QuantDesk-OptionsSandbox-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$json = Join-Path $out 'accounting-results.json'
$html = Join-Path $out 'accounting-report.html'
Push-Location $repo
try {
    $lines = Get-Content -LiteralPath (Join-Path $repo 'infra/compose/.env')
    $passwordLine = $lines | Where-Object { $_ -match '^\s*QD_APP_DB_PASSWORD=' } | Select-Object -First 1
    if (-not $passwordLine) { throw 'QD_APP_DB_PASSWORD missing from local compose .env.' }
    $password = $passwordLine.Substring($passwordLine.IndexOf('=')+1).Trim().Trim('"').Trim("'")
    if ([string]::IsNullOrWhiteSpace($password)) { throw 'Local database password is empty.' }
    $portLine = $lines | Where-Object { $_ -match '^\s*QD_PG_PORT=' } | Select-Object -First 1
    $port = 5433
    if ($portLine) {
        $portValue = $portLine.Substring($portLine.IndexOf('=')+1).Trim().Trim('"').Trim("'")
        if (-not [int]::TryParse($portValue,[ref]$port) -or $port -lt 1 -or $port -gt 65535) { throw 'Invalid QD_PG_PORT.' }
    }
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    $builder['Host'] = '127.0.0.1'
    $builder['Port'] = $port
    $builder['Database'] = 'quantdesk_test'
    $builder['Username'] = 'qd_app'
    $builder['Password'] = $password
    $env:QD_TEST_CONNECTION_STRING = $builder.ConnectionString
    Remove-Variable password, passwordLine, lines, builder
    $env:QD_OPTIONS_SANDBOX_INPUT = ([ordered]@{
        Kind=$Kind; StartingCash=$StartingCash; Quantity=$Quantity; SellQuantity=$SellQuantity;
        Multiplier=$Multiplier; Strike=$Strike; LimitPremium=$LimitPremium; Premium=$Premium;
        Mark=$Mark; SalePremium=$SalePremium; SettlementPrice=$SettlementPrice
    } | ConvertTo-Json -Compress)
    $env:QD_OPTIONS_SANDBOX_REPORT = $json
    Write-Host 'Using local quantdesk_test only. No running application or live market is needed.'
    & dotnet test 'apps/api/tests/QuantDesk.IntegrationTests/QuantDesk.IntegrationTests.csproj' --filter 'FullyQualifiedName~OptionAccountingPersistenceTests.Configurable_sandbox_accounting_scenario' --logger 'console;verbosity=normal'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $json -PathType Leaf)) { throw 'Sandbox failed or did not execute. No successful report generated.' }
    $result = Get-Content -LiteralPath $json -Raw | ConvertFrom-Json
    if (-not $result.CleanupCompleted -or -not $result.PersonalIsolationPassed -or -not $result.JournalReconciled -or @($result.Rows).Count -ne 7) { throw 'Incomplete sandbox result.' }
    $rows = @($result.Rows | ForEach-Object {
        [pscustomobject]@{
            Stage=$_.Stage; Cash=$_.Cash; Reserved=$_.ReservedCash; Available=$_.AvailableCash;
            Contracts=$_.Contracts; 'Reserved contracts'=$_.ReservedContracts; Basis=$_.CostBasis;
            Mark=$(if ($null -eq $_.Mark) {'Unavailable'} else {$_.Mark});
            'Option value'=$(if ($null -eq $_.OptionValue) {'Unavailable'} else {$_.OptionValue});
            Equity=$(if ($null -eq $_.Equity) {'Unavailable'} else {$_.Equity});
            'Realized P&L'=$_.RealizedPnl;
            'Unrealized P&L'=$(if ($null -eq $_.UnrealizedPnl) {'Unavailable'} else {$_.UnrealizedPnl});
            Expired=$_.Expired
        }
    })
    $rows | Format-Table Stage,Cash,Reserved,Contracts,Equity,'Realized P&L','Unrealized P&L' -AutoSize | Out-Host
    $inputRows = @($result.Input.PSObject.Properties | ForEach-Object { [pscustomobject]@{Parameter=$_.Name; Value=$_.Value} })
    $inputTable = $inputRows | ConvertTo-Html -Fragment
    $ledgerTable = $rows | ConvertTo-Html -Fragment
    $summary = @([pscustomobject]@{'Final cash'=$result.FinalCash;'Realized P&L'=$result.RealizedPnl;'Personal account isolated'='PASS';'Cash journal reconciled'='PASS';'Fixture cleanup'='PASS'}) | ConvertTo-Html -Fragment
    @"
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>QuantDesk Options Accounting | Test report</title>
<style>body{font:15px system-ui,sans-serif;background:#151418;color:#eae7e1;margin:0;padding:32px}main{max-width:1500px;margin:auto}h1{font-size:30px;margin:10px 0}h2{font-size:20px;margin:30px 0 10px}p{color:#bdb8c2;line-height:1.6}small{color:#d6b77f;font-weight:700;letter-spacing:.12em}.table{overflow-x:auto;border:1px solid #39353c;border-radius:8px}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}th,td{padding:10px 12px;text-align:left;border-bottom:1px solid #39353c;white-space:nowrap}th{background:#262329;color:#d6b77f}tr:nth-child(even){background:#1e1c22}.ok{color:#85c7a6}footer{margin-top:32px;color:#a9a4ae}</style></head><body><main>
<small>QUANTDESK / ISOLATED TEST REPORT</small><h1>Options accounting lifecycle</h1><p>Actual snapshots returned by the accounting backend and local PostgreSQL test database. Controlled fixture inputs, not market quotes or a personal portfolio.</p><p class="ok">Scenario assertions, account isolation, journal reconciliation and fixture cleanup passed.</p>
<h2>Outcome (USD)</h2><div class="table">$summary</div>
<h2>Scenario inputs</h2><div class="table">$inputTable</div>
<h2>Portfolio snapshots (USD)</h2><div class="table">$ledgerTable</div>
<footer>Read-only report. Run the sandbox command again with different inputs to create a new scenario. No trade endpoints or live data provider were enabled.</footer></main></body></html>
"@ | Set-Content -LiteralPath $html -Encoding UTF8
    Write-Host 'OPTIONS ACCOUNTING SANDBOX PASSED' -ForegroundColor Green
    Write-Host "Report: $html"
    Write-Host "JSON: $json"
    if ($OpenReport) { Invoke-Item -LiteralPath $html }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$old[$name],'Process') }
    Pop-Location
}
