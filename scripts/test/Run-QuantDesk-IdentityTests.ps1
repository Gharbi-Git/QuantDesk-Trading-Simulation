# Run all .NET tests with a dedicated test database, never the live QuantDesk DB.
[CmdletBinding()]
param([string]$TestDatabase='quantdesk_test')
$ErrorActionPreference='Stop'
if ($TestDatabase -ne 'quantdesk_test') { throw 'Refusing non-test database. Use quantdesk_test.' }
$secure=Read-Host 'Current qd_app PostgreSQL password' -AsSecureString
$ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
 $password=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
 $env:QD_TEST_CONNECTION_STRING="Host=127.0.0.1;Port=5433;Database=quantdesk_test;Username=qd_app;Password=$password"
 dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj
 if ($LASTEXITCODE -ne 0) { throw 'One or more .NET tests failed; do not push yet.' }
 npm --prefix .\apps\web run build
 if ($LASTEXITCODE -ne 0) { throw 'React build failed; do not push yet.' }
 git diff --check
 Write-Host 'Local test/build commands completed. Browser role/access checks are still required.'
}
finally {
 Remove-Item Env:\QD_TEST_CONNECTION_STRING -ErrorAction SilentlyContinue
 Remove-Variable password,secure -ErrorAction SilentlyContinue
 [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
}
