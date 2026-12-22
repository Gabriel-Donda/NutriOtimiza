# NutriOtimiza

Aplicativo de otimização, limpeza e diagnóstico para Windows da **Nutriport**, pensado para a equipe técnica e as máquinas da empresa.

> Os projetos e namespaces do código mantêm o nome interno `OtimizaPC.*`; o nome exibido, o executável (`NutriOtimiza.exe`) e o instalador usam **NutriOtimiza**.

**Compatibilidade:** Windows 8.1, 10, 11 e Windows Server 2012 R2 ou superior, em x64 (e x86 para Windows 32 bits).
Requer o .NET Framework 4.8, que já vem no Windows 10 (1903+) e 11 e pode ser instalado no 8.1 / 2012 R2.
O instalador verifica e, se faltar, oferece o link oficial de download.

## Módulos

| Módulo | O que faz |
|---|---|
| Painel | Métricas ao vivo e nota de saúde do sistema |
| Hardware | Relatório completo, exportável em HTML |
| Sensores | Temperaturas, clocks e ventoinhas com mínimo e máximo |
| Limpeza | Temporários, Windows Update, navegadores, apps, DISM e lixeira, com análise prévia |
| Espaço em disco | Mapa de pastas e maiores arquivos |
| Otimizações | 37 ajustes curados, com desfazer e ponto de restauração |
| Inicialização | Ativar/desativar programas como o Gerenciador de Tarefas |
| Apps pré-instalados | Remoção de bloatware com reinstalação |
| Desinstalador | Desinstala programas e move as sobras para uma quarentena de 7 dias, com restauração |
| Reparo | SFC, DISM, CHKDSK, rede, Windows Update, erros do sistema, telas azuis e drivers |
| Configurações | Tema, atualização automática, limpeza semanal agendada, driver de sensores e histórico |

## Estrutura

```
src/
├── OtimizaPC.Core      → modelos, log, histórico, configurações, atualização, exportação de relatório
├── OtimizaPC.Hardware  → WMI, registro, Win32, sensores (LibreHardwareMonitor), verificações de saúde
├── OtimizaPC.Cleaning  → motor de limpeza, limpeza agendada e analisador de disco
├── OtimizaPC.Tweaks    → otimizações reversíveis, ponto de restauração, inicialização, apps, desinstalador
├── OtimizaPC.Repair    → ferramentas de reparo com saída ao vivo, eventos, telas azuis e drivers
└── OtimizaPC.App       → interface WPF (WPF-UI, MVVM com CommunityToolkit.Mvvm)
tests/OtimizaPC.Tests   → testes automatizados (xUnit)
installer/              → script e imagens do instalador (Inno Setup 6)
tools/                  → build dos pacotes e geração dos recursos da marca
branding/               → logo original da Nutriport
```

## Regras de segurança da limpeza

- Só remove arquivos dentro de pastas de cache/temporários conhecidas (`CleanupCatalog`).
- `SafePath` recusa raiz de unidade, pastas do sistema e pastas pessoais (Documentos, Desktop, Downloads…), mesmo se um alvo for configurado errado.
- Nunca segue junctions/links simbólicos.
- Arquivos em uso são mantidos, nunca forçados. Temporários com menos de 24 h são preservados.
- Caches de apps (navegadores, Discord…) só são limpos com o app fechado.
- Sempre há análise prévia e confirmação antes de apagar. A limpeza agendada usa só itens seguros e recomendados.

## Regras das otimizações

- Antes de alterar qualquer valor, o original é salvo em `%ProgramData%\NutriOtimiza\Undo\{SID do usuário}\tweaks-undo.json` (gravação atômica). Só administradores acessam a pasta; o arquivo antigo, em `%LocalAppData%`, é importado uma vez.
- Reverter restaura o valor original; se o app criou a chave, remove só o que ficou vazio (preserva valores de outros programas).
- Sem registro de desfazer (ajuste feito fora do app), reverter volta ao padrão do Windows.
- Cada otimização declara risco, versões do Windows suportadas e se exige reiniciar.
- Todo o histórico de alterações fica em `%LocalAppData%\NutriOtimiza\history.log` e aparece em Configurações.

## Identidade visual (Nutriport)

| Cor | Hex | Uso |
|---|---|---|
| Grafite | `#202020` | Fundo do tema escuro (padrão) e do ícone |
| Dourado | `#D2C068` | Títulos no tema escuro, "Nutri" da marca |
| Laranja | `#F58634` | Cor de destaque: botões, seleção, gráficos |

O ícone do app e as imagens do instalador são gerados a partir de `branding/nutriport-logo.png`:

```bash
pwsh tools/generate-brand-assets.ps1
```

## Desenvolvimento

Requer o .NET SDK 8 ou superior.

```bash
dotnet build
```

```bash
dotnet test
```

O executável de desenvolvimento fica em `src/OtimizaPC.App/bin/Debug/net48/win-x64/NutriOtimiza.exe`.

- **Debug** roda sem pedir administrador. Temperaturas e itens do sistema ficam indisponíveis.
- **Release** pede elevação (UAC), necessária para limpeza do sistema, otimizações e reparos.

A CI do GitHub Actions roda em Windows a cada pull request, push na `main` ou execução manual.
Ela restaura as dependências, compila em Release e executa os testes xUnit.
Depois, gera os instaladores e ZIPs portáteis x64 e x86 e valida os quatro checksums SHA-256.
Os pacotes e checksums ficam disponíveis apenas nos artefatos da execução, por 7 dias.

## Gerar os pacotes de distribuição

Requer também o [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).

```bash
pwsh tools/build.ps1
```

Roda os testes e gera em `artifacts/`, para x64 e x86:

- `NutriOtimiza-Setup-{versão}-{arq}.exe`: instalador (Program Files, menu Iniciar, desinstalação).
- `NutriOtimiza-Portable-{versão}-{arq}.zip`: versão portátil para pendrive de técnico.
- Um `.sha256` para cada arquivo.

A versão vem de `<Version>` em `Directory.Build.props`.

## Publicar uma versão (atualização automática)

As máquinas com o app instalado verificam o GitHub Releases ao abrir e a cada 6 horas. Quando há versão nova, o app baixa o instalador em segundo plano, confere o SHA-256 e instala ao fechar.

Para publicar:

1. Aumente `<Version>` em `Directory.Build.props`.
2. Faça commit e push.
3. Para releases após a 1.6.0, disponibilize um certificado de assinatura de código do publicador em `Cert:\CurrentUser\My` no Windows. Use o certificado criado por `tools/new-signing-certificate.ps1` (veja [Assinatura do instalador](#assinatura-do-instalador)), com acesso à chave privada.
4. Rode `pwsh tools/release.ps1 -SigningCertificateThumbprint <thumbprint> -TimestampUrl <url-rfc3161> -SignToolPath <caminho-signtool.exe>`. Use `-DryRun` para simular ou `-Notes "texto"` para informar as notas.

O empacotamento registra no aplicativo a impressão SHA-256 do certificado selecionado e gera os arquivos `.sha256` depois de assinar os instaladores. O atualizador confere a assinatura e o certificado esperado para versões posteriores à 1.6.0. Antes de trocar o certificado, planeje a distribuição de uma atualização de transição para as instalações que ainda confiam no certificado anterior.

O teste de atualização da CI roda em uma máquina Windows descartável. Ele instala a 1.5.0, grava uma preferência, instala o pacote x64 gerado pelo build sobre a instalação anterior e verifica a abertura do aplicativo e a preferência gravada.

O script roda o build, valida os `.sha256`, cria a tag `v{versão}` e a release com os instaladores, portáteis e checksums. O repositório precisa ser **público** para a atualização funcionar sem senha.

### Assinatura do instalador

O publicador usa um certificado de assinatura de código **autoassinado**. Para criá-lo uma única vez no Windows do desenvolvedor:

```powershell
powershell -File tools\new-signing-certificate.ps1 -BackupPath D:\cofre\nutriotimiza-assinatura.pfx
```

O script cria o certificado em `Cert:\CurrentUser\My` (RSA 3072, SHA-256, validade de 10 anos), pede uma senha e exporta o backup `.pfx` e o `.cer` público. No fim mostra o Thumbprint (usado em `-SigningCertificateThumbprint`), o SHA-256 (embutido no app pelo build) e o comando de release pronto, com `-TimestampUrl http://timestamp.digicert.com`. Se já existir um certificado com o mesmo nome, ele mostra o Thumbprint existente e não cria outro (a menos que receba `-Force`).

Como o certificado não vem de uma autoridade confiável, o Windows responde "raiz não confiável" ao verificá-lo. O atualizador aceita esse caso **somente** quando o certificado do signatário tem exatamente o SHA-256 embutido no app; qualquer outra falha (arquivo alterado, sem assinatura, expirado, revogado) continua sendo recusada. Não instale o certificado como raiz confiável nas máquinas dos usuários.

**Guarde o `.pfx` e a senha fora do PC** (cofre de senhas, pendrive guardado). Se o certificado for perdido, as instalações a partir da 1.6.1 não aceitarão mais atualizações automáticas, e será preciso reinstalar o app manualmente com a nova versão.

## Observações

- **Assinatura digital:** o procedimento acima assina os instaladores. A edição portátil ainda pode exibir um aviso do Windows SmartScreen na primeira execução.
- **Temperatura da CPU:** exige executar como administrador **e** ter o driver [PawnIO](https://pawnio.eu). Use **Instalar PawnIO** no Painel ou **Configurações → Sensores → Instalar driver**. O app instala pelo winget, acompanha a conclusão e reabre os sensores sem fechar o aplicativo. A solicitação de administrador do Windows pode aparecer. Sem winget, use **Site oficial do PawnIO**, instale o driver e clique em **Verificar sensores**. Driver instalado sem leitura gera um aviso específico: alguns equipamentos não expõem a temperatura e podem exigir reiniciar o Windows.
- **Driver no instalador:** o PawnIO é um driver de kernel de terceiros e vem desmarcado no instalador. Para instalação silenciosa com o driver, use `/MERGETASKS="pawnio"`.
- **Conta usada na elevação:** se o Windows pedir a senha de outra conta, os itens por usuário (temporários, navegadores, inicialização, apps e parte das otimizações) são os dessa conta, e não os de quem está conectado. O app mostra um aviso.
- **Limpeza semanal:** só pode ser agendada com o app em uma pasta que usuários comuns não alteram, como Arquivos de Programas. A versão portátil em outras pastas não agenda.
- **Versão x86:** só é instalada em Windows 32 bits. Em Windows 64 bits, os sensores exigem o processo 64 bits.
- **Logs:** ficam em `%LocalAppData%\NutriOtimiza\logs` e são apagados depois de 30 dias.
