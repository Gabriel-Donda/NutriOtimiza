# Cria o certificado autoassinado de assinatura de código do NutriOtimiza (roda no Windows do desenvolvedor).
# Gera em Cert:\CurrentUser\My, exporta backup .pfx (com senha) e o .cer público ao lado.
# Uso: powershell -File tools\new-signing-certificate.ps1 -BackupPath D:\cofre\nutriotimiza-assinatura.pfx [-Force]
#   -BackupPath  caminho do .pfx de backup (não pode existir); o .cer é gravado ao lado com o mesmo nome
#   -Force       cria outro certificado mesmo que já exista um com o mesmo Subject
#Requires -Version 5.1
param(
    [Parameter(Mandatory = $true)][string]$BackupPath,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$subject = 'CN=Gabriel Donda (NutriOtimiza)'
$store = 'Cert:\CurrentUser\My'

$command = Get-Command New-SelfSignedCertificate -ErrorAction SilentlyContinue
if (-not $command -or -not $command.Parameters.ContainsKey('KeyLength') -or -not $command.Parameters.ContainsKey('NotAfter')) {
    throw 'New-SelfSignedCertificate sem suporte a -KeyLength/-NotAfter. Rode este script no Windows 10/11 (módulo PKI).'
}

$pfxPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BackupPath)
if ([System.IO.Path]::GetExtension($pfxPath) -ne '.pfx') { $pfxPath = "$pfxPath.pfx" }
$cerPath = [System.IO.Path]::ChangeExtension($pfxPath, '.cer')
$folder = Split-Path -Parent $pfxPath
if (-not (Test-Path -LiteralPath $folder -PathType Container)) { throw "A pasta do backup não existe: $folder" }
if (Test-Path -LiteralPath $pfxPath) { throw "O arquivo de backup já existe e não será sobrescrito: $pfxPath" }
if (Test-Path -LiteralPath $cerPath) { throw "O certificado público já existe e não será sobrescrito: $cerPath" }

$existing = @(Get-ChildItem -Path $store | Where-Object { $_.Subject -eq $subject })
if ($existing.Count -gt 0 -and -not $Force) {
    Write-Host "Já existe certificado com o Subject `"$subject`" em $store`:" -ForegroundColor Yellow
    $existing | ForEach-Object { Write-Host "  Thumbprint: $($_.Thumbprint)  (válido até $($_.NotAfter.ToString('dd/MM/yyyy')))" }
    Write-Host 'Nenhum certificado foi criado. Use -Force só se quiser realmente um novo certificado:' -ForegroundColor Yellow
    Write-Host 'instalações que confiam no certificado atual NÃO aceitarão atualizações assinadas pelo novo.' -ForegroundColor Yellow
    exit 1
}

$password = Read-Host -AsSecureString 'Senha para proteger o backup .pfx'
$confirmation = Read-Host -AsSecureString 'Confirme a senha'
$plain = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
$plainConfirmation = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($confirmation)
try {
    $first = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($plain)
    $second = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($plainConfirmation)
    if ([string]::IsNullOrEmpty($first)) { throw 'A senha do backup não pode ser vazia.' }
    if ($first -cne $second) { throw 'As senhas não conferem.' }
}
finally {
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($plain)
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($plainConfirmation)
    $first = $null
    $second = $null
}

Write-Host "Criando certificado `"$subject`" em $store..." -ForegroundColor Cyan
$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation $store `
    -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -NotAfter (Get-Date).AddYears(10)

try {
    Export-PfxCertificate -Cert $certificate -FilePath $pfxPath -Password $password | Out-Null
    Export-Certificate -Cert $certificate -FilePath $cerPath -Type CERT | Out-Null
}
catch {
    # Sem backup o certificado não deve ser usado: remove o que acabou de ser criado e os arquivos parciais.
    Remove-Item -LiteralPath "$store\$($certificate.Thumbprint)" -DeleteKey -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $pfxPath, $cerPath -Force -ErrorAction SilentlyContinue
    throw "Falha ao exportar o backup; o certificado criado foi removido. $($_.Exception.Message)"
}

# Mesmo cálculo do aplicativo (SHA-256 do certificado DER) e do tools\build.ps1.
$sha = [System.Security.Cryptography.SHA256]::Create()
try { $sha256 = [System.BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-', '') }
finally { $sha.Dispose() }

$signTool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
if (-not $signTool) { $signTool = 'C:\Program Files (x86)\Windows Kits\10\bin\<versão>\x64\signtool.exe' }

Write-Host ''
Write-Host 'Certificado criado.' -ForegroundColor Green
Write-Host "  Thumbprint (SHA-1): $($certificate.Thumbprint)"
Write-Host "  SHA-256:            $sha256"
Write-Host "  Válido até:         $($certificate.NotAfter.ToString('dd/MM/yyyy'))"
Write-Host "  Backup .pfx:        $pfxPath"
Write-Host "  Certificado .cer:   $cerPath"
Write-Host ''
Write-Host 'ATENÇÃO: guarde o .pfx e a senha FORA deste PC (ex.: cofre de senhas, pendrive guardado).' -ForegroundColor Yellow
Write-Host 'Se o certificado for perdido, quem instalou a 1.6.1 ou posterior não receberá mais' -ForegroundColor Yellow
Write-Host 'atualizações automáticas: o app só aceita instaladores assinados por este certificado.' -ForegroundColor Yellow
Write-Host 'Não instale este certificado como raiz confiável nas máquinas dos usuários.' -ForegroundColor Yellow
Write-Host ''
Write-Host 'Para publicar uma versão:'
Write-Host "  pwsh tools\release.ps1 -SigningCertificateThumbprint $($certificate.Thumbprint) -TimestampUrl http://timestamp.digicert.com -SignToolPath `"$signTool`""
