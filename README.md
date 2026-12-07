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
- **Ocultação automática (HidHide)**: enquanto o app está ativo, os jogos veem só o controle virtual, sem entrada duplicada. Não há nada para clicar: o serviço *GameSir Macros Helper* liga a ocultação com o app aberto e as macros ligadas. Ele desliga na hora ao pausar (`Ctrl+M`), ao fechar o app ou se ele travar, ao sair da conta ou desligar o Windows, e também quando o próprio serviço para.
- **Logs completos** em `%LOCALAPPDATA%\GameSirMacros\logs`, com visualizador no app e exportação de diagnóstico.

## Instalação

1. Baixe `GameSirMacros-Setup-x.y.z.exe` em **Releases** e execute. O Windows pede permissão uma vez para instalar o app em `C:\Program Files\GameSir Macros` e o serviço *GameSir Macros Helper*.
2. Na primeira abertura, o assistente:
   - instala o **ViGEmBus** (obrigatório). O instalador oficial é baixado do GitHub da Nefarius e tem a assinatura conferida;
   - ajuda a configurar as teclas no Nexus;
   - oferece o **HidHide** (opcional).
3. Para remover, use *Configurações → Apps instalados → GameSir Macros → Desinstalar*. Seus perfis ficam guardados, a menos que você marque para apagar. Os drivers continuam instalados.

Requisitos: Windows 10 2004 (19041) ou mais novo, x64.

### Como funciona a ocultação automática

O serviço *GameSir Macros Helper* (LocalSystem) é o mesmo executável, rodando com `--service` a partir de *Arquivos de Programas*.

- **Ao iniciar:** desliga qualquer ocultação que tenha ficado presa, libera no HidHide só o app instalado (removendo cópias antigas) e marca para ocultação só a interface de gamepad do G7 Pro (nunca o teclado usado pelo Nexus).
- **Comunicação:** o app conversa com o serviço por um *named pipe* e só o executável instalado é aceito. A ocultação fica ligada enquanto essa conexão estiver aberta e o app pedir; se o app fechar ou travar, a conexão cai e a ocultação desliga.
- **Registro:** `%ProgramData%\GameSirMacros\helper.log`.

O desinstalador para e remove o serviço e desliga a ocultação.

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
