# GameSir Macros

Macros nos botões traseiros (**L4, L5, R4, R5**) do **GameSir G7 Pro (Xbox)** no Windows, com uma interface no estilo do GameSir Nexus.

Ao apertar um botão traseiro, o app executa uma sequência de botões, gatilhos e analógicos num **controle Xbox virtual** (ViGEmBus), somada ao que você faz no controle físico.

> Projeto pessoal, sem vínculo com a GameSir. Nenhum arquivo do GameSir Nexus/Connect está neste repositório: a arte do controle é lida da instalação local do Nexus quando o app abre (sem o Nexus, o app desenha o controle).

## Recursos

- **4 botões traseiros, 4 perfis**, com troca pela bandeja ou por `Ctrl+1…4`.
- **Editor de macros**: tocar, segurar ou soltar botões, esperas, gatilhos (**total ou parcial**, 1–99%) e analógicos. Também grava o que você faz no controle.
- **Modos**: uma vez, **manter** (o que a sequência aperta fica pressionado enquanto você segura o botão traseiro, ex.: RT + ← → solta ← → B), repetir, liga/desliga, turbo e **remapear** (o botão traseiro vira um ou mais botões juntos, ex.: L4 = RT + B). Cada passo mostra o que está pressionado naquele momento.
- **Duas formas de reconhecer os botões traseiros**:
  - teclas atribuídas no Nexus (padrão: `Num /`, `Num *`, `Num -`, `Num +`), que o app "engole" para o jogo não as receber;
  - leitura nativa das pás (Paddle1–4) quando o controle está no modo Xbox.
- **Visual ao vivo**: o controle mostra em tempo real o que é físico (branco) e o que vem da macro (vermelho).
- **Painel de Status** com controle, controle virtual, botões traseiros, motor de macros e HidHide.
- **Ocultação automática (HidHide)**: enquanto o app está ativo, os jogos veem só o controle virtual, sem entrada duplicada. Não há nada para clicar: o serviço *GameSir Macros Helper* liga a ocultação com o app aberto e as macros ligadas. Ele desliga na hora ao pausar (`Ctrl+M`), ao fechar o app ou se ele travar, ao sair da conta ou desligar o Windows, e também quando o próprio serviço para.
- **Logs completos** em `%LOCALAPPDATA%\GameSirMacros\logs`, com visualizador no app e exportação de diagnóstico.

## Instalação

1. Baixe `GameSirMacros-Setup-x.y.z.exe` em [Releases](https://github.com/luismarcondesmed-art/gamesir-macros/releases) e execute. O Windows pede permissão uma vez.
   - Se o **.NET 8 Desktop Runtime** não estiver instalado, o Setup baixa o instalador oficial da Microsoft (o SHA-512 é conferido) e instala antes.
   - O app vai para `C:\Program Files\GameSir Macros` e o serviço *GameSir Macros Helper* é registrado pelo próprio Windows Installer.
   - Também há o `GameSirMacros-x.y.z.msi` para quem já tem o .NET 8.
2. Na primeira abertura, o assistente:
   - instala o **ViGEmBus** (obrigatório). O instalador oficial é baixado do GitHub da Nefarius e tem a assinatura conferida;
   - ajuda a configurar as teclas no Nexus;
   - oferece o **HidHide** (opcional).
3. Para remover, use *Configurações → GameSir Macros → Desinstalar* no app, ou *Configurações do Windows → Apps instalados → GameSir Macros*.
   - O serviço é parado e removido e a ocultação do HidHide é desligada.
   - Seus perfis e logs só são apagados se você marcar a opção no app.
   - Os drivers (ViGEmBus, HidHide) continuam instalados, a menos que você marque para removê-los.

Requisitos: Windows 10 2004 (19041) ou mais novo, x64.

### Atualizações

*Configurações → Atualizações* tem **Verificar agora** e a opção de verificar ao iniciar (ligada por padrão; o agente olha uma vez, 1 minuto depois de começar).

- O app lê `update.json` da última versão publicada em [gamesir-macros](https://github.com/luismarcondesmed-art/gamesir-macros). O endereço pode ser trocado em `UpdateFeedUrl` no `settings.json`; só `https` é aceito.
- O instalador baixado tem tamanho e **SHA-256** conferidos com o manifesto. Se não bater, nada é instalado.
- Só instala depois que você confirma. O agente e a janela fecham, o Setup roda e a última página reabre o app.

Formato do manifesto:

```json
{
  "Version": "2.6.0",
  "MinVersion": "2.6.0",
  "Notes": "…",
  "Published": "2026-12-07",
  "Bundle": { "Url": "https://…/GameSirMacros-Setup-2.6.0.exe", "Sha256": "…", "Size": 0 },
  "Msi":    { "Url": "https://…/GameSirMacros-2.6.0.msi",       "Sha256": "…", "Size": 0 }
}
```

### Como o app roda

São três programas em `C:\Program Files\GameSir Macros`:

| Programa | Papel |
|---|---|
| `GameSirMacros.Agent.exe` | Agente leve na bandeja. Inicia com o Windows (`HKCU\…\Run`), roda as macros, lê o controle e mantém o controle virtual. Cerca de 18–20 MB de memória privada. |
| `GameSirMacros.exe` | A janela. Só abre quando você pede (atalho, bandeja) e fecha de verdade ao clicar no X. Conversa com o agente por um *named pipe* restrito ao seu usuário. |
| `GameSirMacros.Helper.exe` | Serviço *GameSir Macros Helper* (LocalSystem) que liga e desliga a ocultação do HidHide. |

Configurações ficam em `%APPDATA%\GameSirMacros` e logs em `%LOCALAPPDATA%\GameSirMacros\logs`.

### Como funciona a ocultação automática

- **Ao iniciar:** o serviço desliga qualquer ocultação que tenha ficado presa, libera no HidHide só o agente instalado (removendo cópias antigas) e marca para ocultação só a interface de gamepad do G7 Pro (nunca o teclado usado pelo Nexus).
- **Comunicação:** o agente conversa com o serviço por um *named pipe* e só o executável instalado é aceito. A ocultação fica ligada enquanto essa conexão estiver aberta e o agente pedir; se ele fechar ou travar, a conexão cai e a ocultação desliga.
- **Registro:** `%ProgramData%\GameSirMacros\helper.log`.

## Compilar

Requer o .NET 8 SDK. O instalador usa WiX 5 (baixado pelo NuGet na compilação).

```powershell
dotnet build GameSirMacros.sln
dotnet test tests/GameSirMacros.Core.Tests
dotnet build installer/bundle/GameSirMacros.Bundle.wixproj -c Release
```

A última linha publica os três programas em `dist/stage` (dependentes do .NET 8, ReadyToRun) e gera:

- `installer/bin/x64/Release/pt-BR/GameSirMacros-<versão>.msi`
- `installer/bundle/bin/x64/Release/GameSirMacros-Setup-<versão>.exe`

Opções úteis:

| Programa | Argumento | Efeito |
|---|---|---|
| Agente | `--readonly` | Não salva configurações nem liga a ocultação (testes) |
| Agente | `--open` | Abre a janela depois de iniciar |
| Janela | `--page <status\|logs\|update>` | Abre direto numa página |
| Janela | `--screenshots <pasta>` | Gera capturas de tela de teste |
| Helper | `--console` / `--cleanup` | Roda fora do serviço / desfaz a ocultação (usado ao desinstalar) |

## Estrutura

```
src/GameSirMacros.Core            Domínio, motor de macros, mixer, gravador (sem dependências de Windows)
src/GameSirMacros.Infrastructure  XInput, Windows.Gaming.Input, hook de teclado, ViGEm, HidHide, drivers, logs, IPC, atualizações
src/GameSirMacros.Agent           Agente na bandeja (WinForms, sem janela)
src/GameSirMacros.App             Janela WPF (WPF-UI), MVVM
src/GameSirMacros.Helper          Serviço do Windows para o HidHide
installer/                        MSI (Package.wxs) e Setup.exe com .NET 8 (bundle/)
tests/GameSirMacros.Core.Tests    xUnit
legacy/v1                         Primeira versão (WinForms), só como referência
```

## Desempenho (v2.6)

Medido neste PC, memória privada:

| | v2.4 | v2.5 | v2.6 |
|---|---|---|---|
| Em segundo plano (só bandeja) | 195 MB | 111 MB | **18–20 MB** (agente) |
| Com a janela aberta | 258 MB | 177 MB | ~20 MB + ~200 MB da janela, liberados ao fechar |
| Agente pronto (macros funcionando) | – | – | 0,5–1 s após o `Main`; ~2 s desde o início do processo |
| Janela: primeiro quadro, cache quente | 2,3 s | 1,4 s | 1,2–1,5 s |
| Janela: primeiro quadro, logo após instalar | – | – | 2,3 s |
| Tamanho do instalador | – | 180 MB | 8,7 MB (MSI) / 9,9 MB (Setup) |
