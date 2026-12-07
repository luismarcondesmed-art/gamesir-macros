# Integração nativa com o Windows: o que dá e o que não dá

Investigação de 07/12/2026: GameSir G7 Pro, receptor no modo HID (VID 3537, PID 6701), Windows 11 Pro 26300, modo desenvolvedor ligado.
Ferramentas usadas, todas somente leitura e sem enviar nada ao controle: `tools/NativeProbe` e `tools/InjectProbe`.
Registros: `%LOCALAPPDATA%\GameSirMacros\logs\native-probe-*.log`.

## 1. Entrada: ler os botões traseiros sem o Nexus

| Caminho | A/B/X/Y, gatilhos, direcional | L4/L5/R4/R5 (modo 6701) | Observações |
|---|---|---|---|
| Windows.Gaming.Input `RawGameController` | sim (14 botões) | **não** | Só entrega entrada ao processo com a janela em primeiro plano. Não serve para um app em segundo plano. |
| Windows.Gaming.Input `Gamepad` (Paddle1–4) | sim | **não** | Paddle1–4 só existem para controles GIP/Xbox. |
| `UINavigationController` | sim | não | Mesmo limite de foco. |
| GameInput (gameinput.dll do sistema) | sim (18 botões declarados) | **não**: os botões 14–17 nunca mudaram | Funciona em segundo plano. É a melhor API de leitura. |
| HID bruto (coleção 01/05, relatório de 16 bytes) | sim (byte 11 = A/B/X/Y…, byte 13 = direcional) | **não**: nenhum byte muda ao apertar as pás | Também funciona em segundo plano. |
| Canal do fabricante (HID FFF0/0040, interface MI_01) | não | **não**: nenhum relatório chega | Provavelmente só responde a comandos de configuração do Nexus (que não enviamos). |
| Teclas do teclado (perfil do Nexus) | n/a | **sim** | É o que o app usa hoje. As pás chegam como teclas do teclado numérico, e o hook do Agent as consome. |

**Conclusão:** no modo HID (6701), o firmware não coloca as pás no relatório de controle. Elas só existem como as teclas que o Nexus gravou no controle. Nenhuma API do Windows consegue lê-las de outro jeito.

Os botões traseiros só ficam acessíveis de forma nativa no **modo Xbox (GIP)**. Nesse modo, o Windows os expõe como `Paddle1–4` (WGI `Gamepad` e GameInput), sem teclas e sem Nexus.

### O que bloqueia o modo Xbox hoje

O dispositivo "XBOX Synthetic Gamepad Bus" (`synthgpdriver.inf`, instalado pelo Gaming Services) está com **erro código 10**. Sem ele, o receptor no modo Xbox não é enumerado, e por isso o controle fica no modo 6701.

Para reparar:
1. Configurações → Aplicativos → Gaming Services → Opções avançadas → **Reparar**. Se não resolver, use **Redefinir**.
2. Ou reinstale o Gaming Services pela Microsoft Store.
3. Reinicie o computador e confira no Gerenciador de Dispositivos se o barramento sumiu da lista de erros.

## 2. Saída: o "controle virtual" que o jogo vê

| Caminho | Resultado |
|---|---|
| **ViGEmBus** (atual) | Funciona. O jogo vê um Xbox 360 (045E:028E) via XInput, WGI e GameInput. |
| `InputInjector.InjectGamepadInput` (pacote MSIX com `inputInjectionBrokered`) | **Não substitui.** A injeção não cria um controle que XInput/WGI/GameInput enxerguem. Serve só para navegar na interface do Windows. |
| Fábrica personalizada GIP (`GipGameControllerProvider`) | Exige o controle no modo Xbox. Bloqueado pelo mesmo erro do barramento sintético. |
| Driver próprio (UMDF/KMDF) | Possível, mas exige assinatura EV e atestado da Microsoft (custo anual e manutenção). Não compensa enquanto o ViGEm funcionar. |

**Conclusão:** o ViGEmBus continua necessário para as macros (somar botões, gatilhos e analógicos ao que você faz no controle).

## 3. Esconder o controle físico dos jogos

- **HidHide** (atual) é o único jeito confiável de o jogo ver só o controle virtual, e não os dois.
- No modo Xbox com leitura nativa, existe uma alternativa sem HidHide: usar as pás **apenas para macros** e deixar o controle físico visível. Nesse caso, a macro precisa só acrescentar entradas, e não substituí-las. Isso resolve o caso "pá → combinação", mas não o "remapear sem o botão original aparecer".

## 4. Empacotamento e integração com o Windows

- **Assinatura de código** (por exemplo, Azure Trusted Signing, cerca de US$ 10/mês): acaba com os falsos positivos de antivírus e com o aviso do SmartScreen. É o maior ganho de "parecer nativo".
- **MSIX**: dá instalação e atualização limpas, mas os drivers (ViGEm/HidHide) e o serviço Helper continuam precisando do instalador MSI/Burn. Hoje não vale migrar.
- **Widget da Game Bar** (Win+G): um painel para trocar perfil ou pausar macros sem sair do jogo. Exige o app empacotado (MSIX) com a extensão `microsoft.gameBarUIExtension`. É um bom passo depois da assinatura.
- **Perfis por jogo**: detectar o executável em primeiro plano e trocar o perfil sozinho. Não depende de nada novo do Windows.
- **Inicialização**: o atalho em `Run` já existe. A tarefa agendada no logon é alternativa só se precisar de prioridade.

## 5. Roteiro recomendado

1. **Agora (sem mudar nada no sistema):** manter o modo atual (teclas do Nexus → Agent → ViGEm), que funciona.
2. **Reparar o Gaming Services** (ação do usuário) e testar o controle no modo Xbox. Se o barramento sintético voltar a funcionar, rodar a sonda de novo para confirmar que Paddle1–4 aparecem.
3. **Se o modo Xbox funcionar:** adicionar ao Agent uma fonte de entrada via **GameInput** (funciona em segundo plano) que lê Paddle1–4 diretamente. O Nexus deixa de ser necessário: nada de teclas, nada de perfil gravado no controle. O hook de teclado fica só como alternativa para o modo 6701.
4. **Assinar** o instalador e os executáveis.
5. **Perfis por jogo** e, depois, o **widget da Game Bar**.

ViGEmBus e HidHide continuam no projeto em todos os cenários.
