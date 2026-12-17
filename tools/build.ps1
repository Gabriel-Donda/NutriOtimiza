# Gera os pacotes de distribuição do NutriOtimiza em artifacts\:
#   NutriOtimiza-Setup-{versão}-{x64|x86}.exe (+ .sha256) e NutriOtimiza-Portable-{versão}-{x64|x86}.zip (+ .sha256)
# Uso: pwsh tools\build.ps1 [-SkipTests] [-Arch x64,x86]
param(
    [switch]$SkipTests,
    [string[]]$Arch = @('x64', 'x86'),
    [ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$SigningCertificateThumbprint,
    [string]$TimestampUrl,
    [string]$SignToolPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 não encontrado. Instale com: winget install JRSoftware.InnoSetup' }

$publishOptions = @()
if ($SigningCertificateThumbprint) {
    if (-not $TimestampUrl -or -not $SignToolPath -or -not (Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
        throw 'Informe -TimestampUrl e o caminho de signtool.exe em -SignToolPath.'
    }

    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$SigningCertificateThumbprint"
    if (-not $certificate.HasPrivateKey) { throw 'O certificado selecionado não tem chave de assinatura disponível.' }
    $fingerprint = $certificate.GetCertHashString([System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $publishOptions += "-p:NutriOtimizaPublisherSha256=$fingerprint"
}

Write-Host "NutriOtimiza $version" -ForegroundColor Cyan
if (Test-Path $artifacts) { Remove-Item -Recurse -Force $artifacts }
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

if (-not $SkipTests) {
    Write-Host '== Testes' -ForegroundColor Cyan
    dotnet test (Join-Path $root 'tests\OtimizaPC.Tests') -c Release -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Testes falharam.' }
}

function Write-Checksum([string]$file) {
    $hash = (Get-FileHash -Algorithm SHA256 $file).Hash.ToLowerInvariant()
    # Formato do sha256sum, verificado pelo atualizador do app
    "$hash  $(Split-Path -Leaf $file)" | Set-Content -NoNewline -Encoding ascii "$file.sha256"
}

foreach ($a in $Arch) {
    $publish = Join-Path $artifacts "publish\$a"
    Write-Host "== Publicando $a" -ForegroundColor Cyan
    dotnet publish (Join-Path $root 'src\OtimizaPC.App') -c Release -r "win-$a" -o $publish -nologo -v q @publishOptions
    if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar $a." }
    # Símbolos e documentação XML não vão para o usuário
    Get-ChildItem $publish -Recurse -Include *.pdb, *.xml | Remove-Item -Force

    Write-Host "== Instalador $a" -ForegroundColor Cyan
    & $iscc /Q "/DAppVersion=$version" "/DArch=$a" "/DSourceDir=$publish" (Join-Path $root 'installer\NutriOtimiza.iss')
    if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar o instalador $a." }
    $setup = Join-Path $artifacts "NutriOtimiza-Setup-$version-$a.exe"
    if ($SigningCertificateThumbprint) {
        & $SignToolPath sign /sha1 $SigningCertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $setup
        if ($LASTEXITCODE -ne 0) { throw "Falha ao assinar o instalador $a." }

        $signature = Get-AuthenticodeSignature -LiteralPath $setup
        # Certificado autoassinado: o Windows não confia na raiz (UnknownError); o app confere o pin SHA-256.
        $selfSigned = $signature.Status -eq 'UnknownError' -and $signature.SignerCertificate -and $signature.SignerCertificate.Subject -eq $signature.SignerCertificate.Issuer
        if (($signature.Status -ne 'Valid' -and -not $selfSigned) -or $signature.SignerCertificate.Thumbprint -ne $SigningCertificateThumbprint) {
            throw "A assinatura do instalador $a não confere com o certificado selecionado."
        }
    }
    Write-Checksum $setup

    Write-Host "== Portátil $a" -ForegroundColor Cyan
    $zip = Join-Path $artifacts "NutriOtimiza-Portable-$version-$a.zip"
    Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
    Write-Checksum $zip
}

Write-Host "`nPacotes gerados:" -ForegroundColor Green
Get-ChildItem $artifacts -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize
