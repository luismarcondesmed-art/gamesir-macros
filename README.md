# GameSir Macros

Macros nos botões traseiros (**L4, L5, R4, R5**) do **GameSir G7 Pro (Xbox)** no Windows, com uma interface no estilo do GameSir Nexus.

Ao apertar um botão traseiro, o app executa uma sequência de botões, gatilhos e analógicos num **controle Xbox virtual** (ViGEmBus), somada ao que você faz no controle físico.

> Projeto pessoal, sem vínculo com a GameSir. Nenhum arquivo do GameSir Nexus/Connect está neste repositório: a arte do controle é lida da instalação local do Nexus quando o app abre (sem o Nexus, o app desenha o controle).

## Recursos

- **4 botões traseiros, 4 perfis**, com troca pela bandeja ou por `Ctrl+1…4`.
- **Editor de macros**: tocar, segurar ou soltar botões, esperas, gatilhos (**total ou parcial**, 1–99%) e analógicos. Também grava o que você faz no controle.
- **Modos de execução**: uma vez, enquanto segura, liga/desliga e turbo.
- **Duas formas de reconhecer os botões traseiros**:
  - teclas atribuídas no Nexus (padrão: `Num /`, `Num *`, `Num -`, `Num +`), que o app "engole" para o jogo não as receber;
  - leitura nativa das pás (Paddle1–4) quando o controle está no modo Xbox.
- **Visual ao vivo**: o controle mostra em tempo real o que é físico (branco) e o que vem da macro (vermelho).
- **Painel de Status** com controle, controle virtual, botões traseiros, motor de macros e HidHide.
- **Ocultação automática (HidHide, opcional)**: enquanto o app está ativo, os jogos veem só o controle virtual, sem entrada duplicada. O controle físico volta a aparecer ao sair, ao pausar as macros (`Ctrl+M`), ao desligar o Windows ou se o app fechar com erro.
- **Logs completos** em `%LOCALAPPDATA%\GameSirMacros\logs`, com visualizador no app e exportação de diagnóstico.

## Instalação

1. Baixe `GameSirMacros-Setup-x.y.z.exe` em **Releases** e execute. A instalação é só para o seu usuário, sem administrador, em `%LOCALAPPDATA%\Programs\GameSir Macros`.
2. Na primeira abertura, o assistente:
   - instala o **ViGEmBus** (obrigatório). O instalador oficial é baixado do GitHub da Nefarius e tem a assinatura conferida;
   - ajuda a configurar as teclas no Nexus;
   - oferece o **HidHide** (opcional).
3. Para remover, use *Configurações → Apps instalados → GameSir Macros → Desinstalar*. Seus perfis ficam guardados, a menos que você marque para apagar. Os drivers continuam instalados.

Requisitos: Windows 10 2004 (19041) ou mais novo, x64.

### Como funciona a ocultação automática

Ligar ou desligar o HidHide exige administrador. Ao clicar **Ocultar** (uma única confirmação do Windows), o app:

- registra-se no HidHide e oculta só a interface de gamepad do G7 Pro (nunca o teclado usado pelo Nexus);
- cria duas tarefas agendadas sob demanda, `\GameSirMacros\HidHideCloakOn` e `\GameSirMacros\HidHideCloakOff`.

Essas tarefas:

- só rodam o `HidHideCLI` da pasta do HidHide em *Arquivos de Programas*, por meio do `conhost` sem janela;
- valem só para o seu usuário, que pode executá-las mas não alterá-las.

O desinstalador remove as tarefas.

## Compilar

Requer o .NET 8 SDK.

```powershell
dotnet build GameSirMacros.sln
dotnet test tests/GameSirMacros.Core.Tests
dotnet publish src/GameSirMacros.App -c Release -o bin/publish
```

`bin/publish/GameSirMacros.exe` é autossuficiente e não precisa do .NET instalado. O mesmo arquivo serve de instalador: renomeado para `GameSirMacros-Setup-<versão>.exe` (ou aberto com `--install`), ele abre o assistente de instalação.

Opções úteis:

| Argumento | Efeito |
|---|---|
| `--minimized` | Abre na bandeja (usado no início com o Windows) |
| `--install` / `--uninstall` | Assistente de instalação / remoção |
| `--screenshots <pasta>` | Gera capturas de tela de teste (não salva configurações) |

## Estrutura

```
src/GameSirMacros.Core            Domínio, motor de macros, mixer, gravador (sem dependências de Windows)
src/GameSirMacros.Infrastructure  XInput, Windows.Gaming.Input, hook de teclado, ViGEm, HidHide, drivers, logs
src/GameSirMacros.App             WPF (WPF-UI), MVVM, bandeja, instalador
tests/GameSirMacros.Core.Tests    xUnit
legacy/v1                         Primeira versão (WinForms), só como referência
```

## Desempenho (v2.5)

Medido neste PC com 20 s de amostra, após o aquecimento:

| | v2.4 | v2.5 |
|---|---|---|
| CPU na bandeja | 0,8% de 1 núcleo | 0,4% de 1 núcleo |
| RAM na bandeja | 195 MB | 111 MB |
| RAM com a janela aberta | 258 MB | 177 MB |
| Abertura (cache quente) | 2,3 s | 1,4 s |
