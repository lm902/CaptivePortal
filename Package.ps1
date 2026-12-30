# PowerShell 7 on Windows. Private signing material stays outside the source tree.
[CmdletBinding()]
param(
    [string]$BuildTools = 'C:\Program Files (x86)\Android\android-sdk\build-tools\37.0.0',
    [string]$KeyDir = "$env:LOCALAPPDATA\HotspotCheckin\Signing"
)
$ErrorActionPreference='Stop'
function Assert-CommandSuccess {
    if ($LASTEXITCODE -ne 0) { throw "Process exited with code $LASTEXITCODE" }
}
Push-Location $PSScriptRoot
try {
    dotnet run -c Release --project Checks
    Assert-CommandSuccess
    node Checks/sample.mjs
    Assert-CommandSuccess
    dotnet build App -c Release
    Assert-CommandSuccess
    $out = Join-Path $PSScriptRoot 'artifacts'
    New-Item -ItemType Directory -Force $out,$KeyDir | Out-Null
    $key = Join-Path $KeyDir 'cn.lm902.captiveportal.p12'
    $secret = Join-Path $KeyDir 'password.dpapi'
    $unsigned = 'App/bin/Release/net11.0-android/android-arm64/cn.lm902.captiveportal.apk'
    $signed = Join-Path $out 'HotspotCheckin-1.0.2-arm64.apk'
    $tool = Join-Path $BuildTools 'apksigner.bat'
    $scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
    if (!(Test-Path $secret)) {
        if (Test-Path $key) { throw "Missing DPAPI sidecar for existing signing key" }
        $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        [IO.File]::WriteAllBytes($secret,[Security.Cryptography.ProtectedData]::Protect($bytes,$null,$scope))
    }
    $env:CHECKIN_APK_PASSWORD = [Convert]::ToHexString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,$scope))
    if (!(Test-Path $key)) {
        keytool.exe -genkeypair -keystore $key -storetype PKCS12 -storepass:env CHECKIN_APK_PASSWORD -alias checkin -keyalg RSA -keysize 3072 -validity 10000 -dname 'CN=Hotspot Checkin'
        Assert-CommandSuccess
    }
    & $tool sign --ks $key --ks-key-alias checkin --ks-pass env:CHECKIN_APK_PASSWORD --v4-signing-enabled false --out $signed $unsigned
    Assert-CommandSuccess
    & $tool verify --verbose --print-certs $signed
    Assert-CommandSuccess
    & (Join-Path $BuildTools 'zipalign.exe') -c -P 16 4 $signed
    Assert-CommandSuccess
    Get-FileHash $signed | Format-List
} finally {
    Remove-Item Env:CHECKIN_APK_PASSWORD -ErrorAction SilentlyContinue
    Pop-Location
}
