# Code-signing helpers for Qalam. Dot-source this file from the build and
# release scripts. A certificate must carry the Code Signing EKU
# (1.3.6.1.5.5.7.3.3) and have a private key. Secret values are never written
# to the repository; read the README section "Code signing" for setup steps.

$script:QalamCodeSigningEku = '1.3.6.1.5.5.7.3.3'
$script:QalamDefaultTimestampUrl = 'http://timestamp.digicert.com'

function Test-QalamCodeSigningCertificate {
    param(
        [Parameter(Mandatory = $true)]$Certificate
    )

    if ($null -eq $Certificate) { return $false }
    if (-not $Certificate.HasPrivateKey) { return $false }
    $now = Get-Date
    if ($Certificate.NotBefore -gt $now -or $Certificate.NotAfter -lt $now) { return $false }

    $extensions = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
    foreach ($extension in $extensions) {
        foreach ($usage in $extension.EnhancedKeyUsages) {
            if ($usage.Value -eq $script:QalamCodeSigningEku) { return $true }
        }
    }
    return $false
}

function Get-QalamSigningCertificate {
    param(
        [string]$Root = $PSScriptRoot,
        [string]$Thumbprint = '',
        [string]$PfxPath = '',
        [string]$PfxPassword = '',
        [string]$TimestampUrl = ''
    )

    $config = $null
    $configPath = Join-Path $Root '.signing.json'
    if (Test-Path -LiteralPath $configPath) {
        try {
            $config = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
        } catch {
            throw ('Could not read signing config ' + $configPath + ': ' + $_.Exception.Message)
        }
    }

    if ([string]::IsNullOrWhiteSpace($Thumbprint) -and $env:QALAM_SIGN_THUMBPRINT) {
        $Thumbprint = $env:QALAM_SIGN_THUMBPRINT
    }
    if ([string]::IsNullOrWhiteSpace($Thumbprint) -and $config -and $config.thumbprint) {
        $Thumbprint = [string]$config.thumbprint
    }
    if ([string]::IsNullOrWhiteSpace($PfxPath) -and $env:QALAM_SIGN_PFX) {
        $PfxPath = $env:QALAM_SIGN_PFX
    }
    if ([string]::IsNullOrWhiteSpace($PfxPath) -and $config -and $config.pfx) {
        $PfxPath = [string]$config.pfx
    }
    if ([string]::IsNullOrWhiteSpace($PfxPassword) -and $env:QALAM_SIGN_PFX_PASSWORD) {
        $PfxPassword = $env:QALAM_SIGN_PFX_PASSWORD
    }
    if ([string]::IsNullOrWhiteSpace($TimestampUrl) -and $env:QALAM_SIGN_TIMESTAMP) {
        $TimestampUrl = $env:QALAM_SIGN_TIMESTAMP
    }
    if ([string]::IsNullOrWhiteSpace($TimestampUrl) -and $config -and $config.timestampUrl) {
        $TimestampUrl = [string]$config.timestampUrl
    }
    if ([string]::IsNullOrWhiteSpace($TimestampUrl)) {
        $TimestampUrl = $script:QalamDefaultTimestampUrl
    }
    if ($TimestampUrl -eq 'none') { $TimestampUrl = '' }

    if (-not [string]::IsNullOrWhiteSpace($Thumbprint)) {
        $normalized = ($Thumbprint -replace '\s', '').ToUpperInvariant()
        $certificate = $null
        foreach ($store in @('Cert:\CurrentUser\My', 'Cert:\LocalMachine\My')) {
            $certificate = Get-ChildItem -Path $store -ErrorAction SilentlyContinue |
                Where-Object { $_.Thumbprint -eq $normalized } |
                Select-Object -First 1
            if ($certificate) { break }
        }
        if (-not $certificate) {
            throw ('Code-signing certificate ' + $normalized + ' was not found in CurrentUser\My or LocalMachine\My.')
        }
        if (-not (Test-QalamCodeSigningCertificate -Certificate $certificate)) {
            throw ('Certificate ' + $normalized + ' needs a private key, a current validity date, and the Code Signing EKU.')
        }
        return [pscustomobject]@{
            Certificate = $certificate
            Thumbprint = $certificate.Thumbprint
            Subject = $certificate.Subject
            TimestampUrl = $TimestampUrl
            Source = 'thumbprint'
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        if (-not [System.IO.Path]::IsPathRooted($PfxPath)) {
            $PfxPath = Join-Path $Root $PfxPath
        }
        if (-not (Test-Path -LiteralPath $PfxPath)) {
            throw ('Code-signing PFX was not found: ' + $PfxPath)
        }
        $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
        $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2(
            $PfxPath, $PfxPassword, $flags)
        if (-not (Test-QalamCodeSigningCertificate -Certificate $certificate)) {
            throw ('Certificate in ' + $PfxPath + ' needs a private key, a current validity date, and the Code Signing EKU.')
        }
        return [pscustomobject]@{
            Certificate = $certificate
            Thumbprint = $certificate.Thumbprint
            Subject = $certificate.Subject
            TimestampUrl = $TimestampUrl
            Source = 'pfx'
        }
    }

    $now = Get-Date
    $candidates = @()
    foreach ($store in @('Cert:\CurrentUser\My', 'Cert:\LocalMachine\My')) {
        $candidates += @(Get-ChildItem -Path $store -ErrorAction SilentlyContinue |
            Where-Object { Test-QalamCodeSigningCertificate -Certificate $_ })
    }
    $unique = @($candidates | Sort-Object Thumbprint -Unique)
    if ($unique.Count -eq 0) { return $null }
    if ($unique.Count -gt 1) {
        throw ('Multiple code-signing certificates were found. Set QALAM_SIGN_THUMBPRINT to choose one: ' +
            (($unique | ForEach-Object { $_.Thumbprint }) -join ', '))
    }
    return [pscustomobject]@{
        Certificate = $unique[0]
        Thumbprint = $unique[0].Thumbprint
        Subject = $unique[0].Subject
        TimestampUrl = $TimestampUrl
        Source = 'detected'
    }
}

function Invoke-QalamSignFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)]$Certificate,
        [string]$TimestampUrl = $script:QalamDefaultTimestampUrl
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw ('File to sign was not found: ' + $Path)
    }
    if ($TimestampUrl -eq 'none') { $TimestampUrl = '' }
    $parameters = @{
        FilePath = $Path
        Certificate = $Certificate
        HashAlgorithm = 'SHA256'
    }
    if (-not [string]::IsNullOrWhiteSpace($TimestampUrl)) {
        $parameters.TimestampServer = $TimestampUrl
    }
    $result = Set-AuthenticodeSignature @parameters
    if ($result.Status -ne 'Valid' -or $null -eq $result.SignerCertificate) {
        throw ('Code signing failed for ' + $Path + ' (' + $result.Status + '): ' + $result.StatusMessage)
    }
    if ($result.SignerCertificate.Thumbprint -ne $Certificate.Thumbprint) {
        throw ('Code signing used the wrong certificate for ' + $Path + '.')
    }
    return $result
}

function Assert-QalamSignedFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Label,
        [switch]$RequireTimestamp
    )

    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate) {
        throw ($Label + ' does not have a valid code signature (' + $signature.Status + '): ' +
            $signature.StatusMessage + '. Build with a code-signing certificate before publishing.')
    }
    if ($RequireTimestamp -and $null -eq $signature.TimeStamperCertificate) {
        throw ($Label + ' is signed but not timestamped. Set a working timestamp server and rebuild.')
    }
    return $signature
}
