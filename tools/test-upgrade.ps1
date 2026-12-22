# Executado em um runner Windows descartável. Instala duas versões e abre a janela do aplicativo.
$ErrorActionPreference = 'Stop'

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ARCH -ne 'X64') {
    throw 'Execute este teste de instalação apenas em um runner Windows descartável do GitHub Actions.'
}

$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
$candidate = Join-Path $root "artifacts\NutriOtimiza-Setup-$version-x64.exe"
if (-not (Test-Path -LiteralPath $candidate -PathType Leaf) -or [version]$version -le [version]'1.5.0') {
    throw "O teste precisa de um instalador x64 compilado com versão posterior à 1.5.0."
}

$workspace = Join-Path $env:RUNNER_TEMP ('NutriOtimiza-upgrade-' + [guid]::NewGuid().ToString('N'))
$installDir = Join-Path $workspace 'App'
$previousName = 'NutriOtimiza-Setup-1.5.0-x64.exe'
$previous = Join-Path $workspace $previousName
$settingsPath = Join-Path $env:LOCALAPPDATA 'NutriOtimiza\settings.json'
New-Item -ItemType Directory -Path $workspace | Out-Null
if (Test-Path -LiteralPath $settingsPath) { throw 'O runner já contém preferências do NutriOtimiza.' }

gh release download v1.5.0 --repo Gabriel-Donda/NutriOtimiza --pattern $previousName --dir $workspace
$downloadExitCode = $LASTEXITCODE
Remove-Item Env:GH_TOKEN -ErrorAction SilentlyContinue
if ($downloadExitCode -ne 0) { throw 'Falha ao baixar o instalador da versão 1.5.0.' }
# Hash conferido com o .sha256 publicado com a versão de referência.
$expected = '64d3f271ebb527b42d4b603d829b7aaf3d65b094e20647a93dab39b724e1f1b0'
if ((Get-FileHash -LiteralPath $previous -Algorithm SHA256).Hash -ne $expected) {
    throw 'O instalador da versão 1.5.0 tem um hash diferente do esperado.'
}

function Install-Package([string]$Package, [string]$SetupLog, [string]$DirectoryArgument) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOLAUNCH', '/CLOSEAPPLICATIONS',
        '/TASKS=""', "/LOG=`"$SetupLog`"")
    if ($DirectoryArgument) { $arguments += "/DIR=`"$DirectoryArgument`"" }
    $process = Start-Process -FilePath $Package -ArgumentList $arguments -PassThru -Wait
    if ($process.ExitCode -ne 0) { throw "O instalador retornou $($process.ExitCode). Log: $SetupLog" }
}

function Assert-Version([string]$Executable, [version]$Expected) {
    $installed = [System.Reflection.AssemblyName]::GetAssemblyName($Executable).Version
    if ($installed.ToString(3) -ne $Expected.ToString(3)) { throw "Versão esperada: $Expected. Instalada: $installed." }
}

$executable = Join-Path $installDir 'NutriOtimiza.exe'
Install-Package $previous (Join-Path $workspace 'previous.log') $installDir
Assert-Version $executable '1.5.0'

# Tema claro. Desativa a busca automática para o teste usar somente os pacotes escolhidos.
New-Item -ItemType Directory -Path (Split-Path -Parent $settingsPath) -Force | Out-Null
'{"Theme":1,"CheckUpdatesOnStartup":false,"AutoInstallUpdates":false}' |
    Set-Content -LiteralPath $settingsPath -Encoding ascii

# Sem /DIR: o instalador precisa encontrar a instalação anterior pelo AppId.
Install-Package $candidate (Join-Path $workspace 'candidate.log')
Assert-Version $executable $version

$app = Start-Process -FilePath $executable -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $app.Refresh()
        if ($app.HasExited) { throw "O aplicativo saiu antes de abrir a janela. Código: $($app.ExitCode)." }
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($app.MainWindowHandle -eq [IntPtr]::Zero) { throw 'A janela do NutriOtimiza não abriu em 60 segundos.' }

    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    if ($settings.Theme -ne 1 -or $settings.CheckUpdatesOnStartup -ne $false -or $settings.AutoInstallUpdates -ne $false) {
        throw 'As preferências da instalação anterior não foram preservadas.'
    }
    Write-Host "Atualizado da 1.5.0 para $version. Janela aberta e preferências preservadas."
} finally {
    if (-not $app.HasExited) {
        if (-not $app.CloseMainWindow() -or -not $app.WaitForExit(5000)) { Stop-Process -Id $app.Id -Force }
    }
    $app.Dispose()
}
