# Recursos do controle (G7 Pro) no GameSir Macros

Levantamento para a 4.1: o que o controle oferece, o que o app cobre e o que fica de fora.

## Como o controle aparece no Windows

| Modo | VID:PID | Interface | Observação |
|---|---|---|---|
| PC (cabo) | 3537:6700 | XInputHID | Modo normal do app. HidHide esconde o controle dos jogos. |
| PC (dongle 2.4G) | 3537:6701 | XInputHID | Igual ao cabo. |
| Xbox (GIP) | 3537:109B / 109C | GIP (driver Xbox) | Entra quando o Nexus é aberto. Botões traseiros não chegam ao app; o HidHide não esconde o controle (o jogo pode ver dois controles). |

Os botões traseiros (L4, L5, R4, R5) e o Share chegam como teclas configuradas no Nexus e são lidos por um hook de teclado.

## Vibração

O jogo vibra o **controle virtual** (Xbox 360 do ViGEmBus), que só tem dois motores. O app repassa isso ao controle físico, que tem quatro: dois nas empunhaduras e um em cada gatilho.

Ordem de tentativa (método *Automático*), sempre filtrando pelo VID 3537 para não vibrar o próprio controle virtual:

1. **GameInput** (`gameinput.dll` do sistema, `SetRumbleState`): quatro motores, incluindo gatilhos. O app lê `supportedRumbleMotors` e só usa os gatilhos se o controle declarar.
2. **Windows.Gaming.Input** (`Gamepad.Vibration`): quatro motores.
3. **XInput** (`XInputSetState`): só os dois motores das empunhaduras.

Se o método escolhido não alcançar o controle (por exemplo, o controle foi trocado de modo), o app troca sozinho e mostra o método em uso em *Configurações → Vibração* e no *Status*.

Por que funciona mesmo com o HidHide ligado: o serviço Helper coloca o próprio app na lista de permitidos do HidHide, então o app continua enxergando o controle físico; só os jogos ficam com o virtual.

Gatilhos: o Xbox 360 não tem motores nos gatilhos, então a força deles é derivada da vibração do jogo:

- **Automática**: proporcional a quanto cada gatilho está apertado (sensação de impulse trigger: acelerar, atirar).
- **Sempre**: os dois gatilhos vibram com qualquer vibração.
- **Desligada**: só as empunhaduras.

Garantias: as escritas são agrupadas (no máximo uma a cada 8 ms e só quando o valor muda) e a vibração é zerada ao pausar as macros, sair, trocar de jogo, o controle virtual cair, o controle físico desconectar ou o PC suspender.

**Teste no hardware ainda pendente**: durante o desenvolvimento o controle estava desligado. Para confirmar, use *Testar grips* e *Testar gatilhos*; o texto abaixo dos botões diz qual método respondeu e se os gatilhos estão disponíveis.

## Bateria

Lida pelo GameInput (porcentagem) quando o controle informa (sem fio). Sem isso, o app mostra o nível do XInput (Vazia/Baixa/Média/Cheia).

## O que não é reimplementado

Ficam no Nexus, de propósito:

- **Giroscópio** e mapeamento de movimento.
- **Perfis gravados no controle**, curvas de analógico/gatilho, zonas mortas, iluminação e firmware.

Esses recursos usam o canal HID proprietário do fabricante. Escrever nele pode desconfigurar ou danificar o controle, e o app **não** envia nada por esse canal: só usa as APIs padrão do Windows (XInput, Windows.Gaming.Input, GameInput).

## Detecção de jogos

Sinais, do mais forte ao mais fraco:

1. Lista "Nunca é jogo" (vence tudo) e o próprio GameSir Macros.
2. Lista "Sempre é jogo".
3. Apps conhecidos que não são jogo: navegadores, launchers, Explorer, Discord, IDEs, players, OBS etc.
4. Jogos ligados a um perfil.
5. Pasta de uma biblioteca: Steam (todas as bibliotecas), Epic, GOG, EA/Origin, Ubisoft, Battle.net, Riot, Xbox (`XboxGames` ou `MicrosoftGame.config`).
6. Jogos que o Game Bar do Windows conhece (`GameConfigStore`).
7. Heurística: Direct3D/Vulkan/OpenGL carregado + leitura de controle (XInput/GameInput/DirectInput) + tela cheia. Precisa dos três.

O estado só muda depois de estável (0,8 s para entrar, 1,5 s para sair). Telas do Windows por cima do jogo (Iniciar, busca, Game Bar, notificações) mantêm o estado. Cada decisão vai para o log com o motivo.

Com o jogo fora de foco, o hook de teclado deixa de capturar as teclas do Nexus, então elas voltam a funcionar como teclas normais.
