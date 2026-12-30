# Local tests only. The secret is never echoed, persisted or committed.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Push-Location $root
$secure = $null
$ptr = [IntPtr]::Zero
try {
    if (-not (Test-Path '.\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj')) {
        throw 'Run this from the QuantDesk monorepo. Test project not found.'
    }
    $secure = Read-Host 'Current qd_app password for the isolated quantdesk_test database' -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    $password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
    $env:QD_TEST_CONNECTION_STRING = "Host=127.0.0.1;Port=5433;Database=quantdesk_test;Username=qd_app;Password=$password"
    Remove-Variable password -ErrorAction SilentlyContinue

    dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj
    if ($LASTEXITCODE -ne 0) { throw 'The .NET test suite failed. Do not push yet.' }

    npm --prefix .\apps\web run build
    if ($LASTEXITCODE -ne 0) { throw 'The React production build failed. Do not push yet.' }

    Write-Host 'Build and tests passed. Review API behavior in browser, then commit.' -ForegroundColor Green
}
finally {
    Remove-Item Env:\QD_TEST_CONNECTION_STRING -ErrorAction SilentlyContinue
    Remove-Variable secure,password -ErrorAction SilentlyContinue
    if ($ptr -ne [IntPtr]::Zero) {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
    }
    Pop-Location
}
