# Novidades

## 4.2.2

Build de diagnóstico para a sessão de testes em jogos.

- **Trace de latência**: com um jogo em primeiro plano, o log ganha a cada 10 s uma linha "Latência" com média, p50, p99 e máximo de cada etapa: intervalo real entre leituras do controle, chamada XInput, processamento (correção do RB, camada Shift, mixer), fila e envio ao controle virtual, total leitura→jogo, gancho de teclado e pá→macro.
- Quando uma etapa passa do limite (ex.: leitura atrasada mais de 12 ms, leitura→jogo acima de 5 ms), o log mostra um aviso "Latência: picos".
- Custo: algumas operações atômicas por leitura, sem alocação nem escrita no log nas threads de entrada.
## 4.2.1

BotÃµes traseiros (L4, L5, R4, R5) mais confiÃ¡veis.

- **Leitura direta do teclado do controle**: no modo PC as pÃ¡s chegam como teclas do teclado do prÃ³prio controle. Agora o app tambÃ©m lÃª esse teclado pelo Raw Input, que diz de qual dispositivo veio cada tecla. Se o Windows pular o gancho de teclado (acontece com o PC ocupado), a pÃ¡ Ã© recuperada por essa leitura e a macro roda mesmo assim, sem disparar duas vezes.
- **Volta ao jogo sem atraso**: ao voltar para um jogo que jÃ¡ estava aberto (alt-tab, launcher, navegador), as pÃ¡s funcionam na hora. Antes ficavam 0,8 s mandando "/", "-", "*" e "+" para o jogo.
- **PÃ¡ segurada nÃ£o fica presa**: se a soltura de uma pÃ¡ se perde, ela Ã© liberada 1 s depois, sem esperar o prÃ³ximo aperto. Uma macro em modo "segurar" nÃ£o fica mais rodando sozinha.
- **Gancho de teclado mais leve**: o gancho nÃ£o escreve mais no log nem cria objetos a cada tecla. Isso reduz a chance de o Windows desligÃ¡-lo por demora.
- **Status mostra por que uma pÃ¡ nÃ£o funcionou**:
  - "Teclado do controle": quantas teclas vieram do controle e quantas foram recuperadas.
  - "PÃ¡s fora de jogo": pÃ¡s apertadas sem jogo detectado, com o nome do app em primeiro plano. Se era um jogo, marque "Sempre Ã© jogo".
  - "Teclas desconhecidas": o controle mandou teclas que nenhuma pÃ¡ usa (as teclas mudaram no Nexus).
  - O log avisa quando um jogo abre com o controle no modo Xbox, em que as pÃ¡s nÃ£o chegam ao app.

### CorreÃ§Ãµes

- A tecla de uma pÃ¡ podia ficar "presa" atÃ© o prÃ³ximo aperto quando a soltura se perdia.
- O registro do PrintScreen era escrito dentro do gancho de teclado, o que podia atrasar todas as teclas.

## 4.2.0

VersÃ£o de confiabilidade: o controle responde mais rÃ¡pido, nenhum toque se perde e o app se recupera sozinho.

- **RB sempre reconhecido**: a correÃ§Ã£o do RB fantasma (defeito do direcional â†“ do G7 Pro) foi refeita.
  - Um toque rÃ¡pido no RB nunca mais Ã© engolido: antes, um RB solto em menos de 60 ms sumia.
  - A espera para conferir se o â†“ vem junto caiu de 60 ms para 12 ms. Medido no seu controle: em 909 casos o RB fantasma chegou junto com o â†“ ou no mÃ¡ximo 3 ms antes.
  - Combos RB + â†“ continuam funcionando; o RB fantasma continua escondido.
  - Status mostra quantos RB fantasmas foram filtrados, quantos toques de RB foram recuperados e a espera usada.
- **Resposta mais rÃ¡pida em jogo**: com um jogo aberto o controle Ã© lido pelo menos 250 vezes por segundo, mesmo parado. Antes, depois de alguns segundos sem mexer, a leitura caÃ­a atÃ© 30 Hz e o primeiro aperto chegava atrasado (ou um toque curto se perdia). Fora de jogos a economia de CPU continua.
- **Envio ao controle virtual em paralelo**: a leitura do controle nÃ£o espera mais o driver ViGEm; todos os estados chegam ao jogo, na ordem.
- **O app se recupera sozinho**:
  - Se a leitura do controle ou o teclado do Nexus travar, o app reinicia sÃ³ aquela parte, sem fechar.
  - Se o app fechar de forma inesperada, o serviÃ§o o reabre (atÃ© 3 vezes em 5 minutos). Na volta aparece um aviso discreto; clique nele para **exportar o diagnÃ³stico**.
  - Erro grave: o app salva um relatÃ³rio em `logs\crash` (incluÃ­do no diagnÃ³stico).
- **ConfiguraÃ§Ãµes mais seguras**: salvas de forma atÃ´mica, com 3 backups. Um arquivo corrompido Ã© recuperado sozinho do backup mais novo que estiver bom. ConfiguraÃ§Ãµes da 4.0 e da 4.1 continuam valendo.

### CorreÃ§Ãµes

- Toque rÃ¡pido no RB podia nÃ£o chegar ao jogo mesmo sem apertar o â†“.
- Um botÃ£o traseiro podia parar de responder (e uma macro ficar rodando) quando o Windows perdia a soltura da tecla do Nexus; agora a soltura Ã© refeita no prÃ³ximo aperto.
- BotÃ£o traseiro segurado ao suspender o PC nÃ£o deixa mais a macro rodando na volta.
- Uma tecla do Nexus solta durante a captura de tecla (assistente) nÃ£o fica mais "presa".
- A verificaÃ§Ã£o do RB fantasma usava um timer de atÃ© 15 ms de atraso; agora Ã© feita na prÃ³pria leitura do controle.
- Depois de recuperar uma configuraÃ§Ã£o corrompida, o primeiro salvamento podia apagar o Ãºnico backup bom.
- Ao desligar ou reiniciar o Windows, as Ãºltimas alteraÃ§Ãµes sÃ£o salvas antes de o app fechar.
- Um erro na bandeja nÃ£o derruba mais as macros.


## 4.1.0

- **Macros sÃ³ em jogos**: o app reconhece quando um jogo estÃ¡ em primeiro plano (bibliotecas Steam, Epic, GOG, EA, Ubisoft, Battle.net, Riot e Xbox; jogos que o Game Bar do Windows conhece; jogos dos perfis; e, para o resto, Direct3D/Vulkan + leitura de controle + tela cheia). Fora de jogos, os botÃµes traseiros nÃ£o viram macro e as teclas do Nexus (inclusive o Share) nÃ£o sÃ£o capturadas, entÃ£o o teclado funciona normalmente.
  - Navegadores, launchers, Explorer, Discord, IDEs e o prÃ³prio app nunca contam como jogo. Iniciar, busca e Game Bar por cima do jogo nÃ£o desligam as macros.
  - Troca suave: uma alternÃ¢ncia rÃ¡pida (Alt+Tab) nÃ£o liga e desliga as macros; de um jogo direto para outro, sem pausa.
  - "Sempre Ã© jogo" / "Nunca Ã© jogo" com um clique, em *ConfiguraÃ§Ãµes â†’ Jogos* ou na bandeja (*App atual*).
  - Estado na barra da janela, no painel sobre o jogo, na bandeja e no Status. Aviso opcional ao entrar num jogo.
  - Pode ser desligado (*Macros sÃ³ em jogos*), voltando ao comportamento da 4.0.
- **VibraÃ§Ã£o completa**: a vibraÃ§Ã£o que o jogo manda para o controle virtual chega ao G7 Pro pelo melhor caminho disponÃ­vel (GameInput â†’ Windows.Gaming.Input â†’ XInput), incluindo os **motores dos gatilhos**.
  - *ConfiguraÃ§Ãµes â†’ VibraÃ§Ã£o*: liga/desliga, intensidade 0â€“150%, vibraÃ§Ã£o nos gatilhos (Desligada / AutomÃ¡tica / Sempre) com intensidade prÃ³pria, botÃµes **Testar grips** e **Testar gatilhos**, pulso opcional ao iniciar macro ou Shift e escolha manual do mÃ©todo (avanÃ§ado).
  - AutomÃ¡tica: os motores do LT/RT vibram junto com o jogo na medida em que cada gatilho estÃ¡ apertado.
  - A vibraÃ§Ã£o para na hora ao pausar, sair, trocar de jogo, ao controle desconectar ou o PC suspender.
- **Bateria em %** no Status e na barra (quando o controle informa).
- **Modelo 3D removido**: o desenho 2D de frente e de trÃ¡s Ã© a vista do controle.

### CorreÃ§Ãµes

- Controle virtual: depois de reinstalar ou reiniciar o ViGEmBus, o app recria a conexÃ£o em vez de ficar preso num cliente invÃ¡lido; se o driver sÃ³ aparecer depois, o app tenta de novo sozinho (antes era preciso reabrir).
- Ao voltar da suspensÃ£o, o hook de teclado Ã© reinstalado, a ocultaÃ§Ã£o do HidHide Ã© reaplicada e o controle Ã© reconectado.
- A vibraÃ§Ã£o nÃ£o fica mais "presa" ligada ao pausar as macros ou fechar o jogo.
- A lista de teclas observadas nÃ£o Ã© reinstalada Ã  toa quando nada mudou.
- ConfiguraÃ§Ãµes da 4.0.x migram sozinhas (a opÃ§Ã£o antiga "VibraÃ§Ã£o no controle" vira a nova seÃ§Ã£o VibraÃ§Ã£o).


## 4.0.3

- **L5 e R5 no lugar certo**: agora sÃ£o os mini bumpers da borda de cima (ao lado da USB-C, por dentro dos bumpers), no 3D e no desenho de trÃ¡s. L4 e R4 continuam as pÃ¡s compridas de baixo.
- PÃ¡s L4/R4 maiores, em gota, dentro de um rebaixo na traseira; travas ao lado de cada pÃ¡.
- Traseira com chave de modo (BT / com fio / 2.4G) e furo de reset; borda de cima com o rasgo ao lado da USB-C; borda de baixo com entrada P2, botÃµes de mudo e pareamento e 3 LEDs.

## 4.0.2

- **Controle 3D com volume de verdade**: carcaÃ§a arredondada e grossa, grips que descem e vÃ£o para trÃ¡s, frente vermelha brilhante e grips pretos foscos.
- AnalÃ³gicos elevados com anel cromado e topo cÃ´ncavo; ABXY abaulados; D-pad com profundidade; gatilhos curvos e bumpers longos.
- BotÃ£o Xbox com anel de LED branco; porta USB-C e travas de gatilho na borda de cima.
- Traseira com plaqueta lisa, 4 LEDs e as pÃ¡s como abas arredondadas no lado de dentro dos grips.
- IluminaÃ§Ã£o em 3 pontos e Ã¢ngulo inicial em 3/4. Continua sem gastar CPU quando parado.

## 4.0.1

- **Controle em 3D** na tela principal: arraste para girar, roda do mouse para zoom, duplo clique para voltar. Frente/TrÃ¡s gira o controle com animaÃ§Ã£o.
- Ao vivo em 3D: botÃµes afundam e acendem (branco = controle, vermelho = macro), analÃ³gicos inclinam, gatilhos giram, bumpers e pÃ¡s traseiras afundam.
- Clique numa pÃ¡ traseira (ou no Share) do modelo para editar a macro dela.
- OpÃ§Ã£o *ConfiguraÃ§Ãµes â†’ AparÃªncia â†’ Controle 3D* (ligada). Em PCs sem aceleraÃ§Ã£o 3D, o app usa o desenho 2D sozinho.
- Parado, o 3D nÃ£o gasta CPU (medido: 0,01%); girando, ~2%.

## 4.0.0

VersÃ£o de consolidaÃ§Ã£o: sem recursos novos de macro, foco em acabamento e estabilidade.

- **Controle de frente e de trÃ¡s**: botÃ£o "Frente / TrÃ¡s" na tela principal. A vista de trÃ¡s mostra L4, L5, R4 e R5 onde eles realmente ficam, alÃ©m dos gatilhos e bumpers, com as macros e o destaque ao vivo (gatilho enche conforme Ã© puxado).
- **BotÃ£o Xbox** de volta no desenho do controle, com o sÃ­mbolo e o anel iluminado; acende ao ser apertado.
- **Share como botÃ£o Shift** agora pode ser escolhido nas configuraÃ§Ãµes do perfil.
- Camada Shift testada de ponta a ponta (toque rÃ¡pido roda a macro do prÃ³prio Shift, Toggle desliga em qualquer camada, troca de perfil e pausa sem perder o Shift).
- Atalho `Ctrl+Shift+G` do painel: se estiver ocupado ao iniciar (comum logo apÃ³s entrar no Windows ou atualizar), o app tenta de novo por 2 minutos.
- Logs da janela nÃ£o perdem mais as Ãºltimas linhas ao fechar; mensagens do controle virtual mais claras.
- Status mostra corretamente que o controle Ã© desenhado pelo app.
- README atualizado; testes automÃ¡ticos: 83.

## 3.0.12
- Camada Shift corrigida e coberta por testes; toque rÃ¡pido no Shift roda a macro dele.

## 3.0.11
- VerificaÃ§Ã£o rÃ¡pida, notificaÃ§Ãµes do Windows, menu da bandeja mais completo, menor uso de CPU com o controle parado.

## 3.0.10
- Share do controle com macro sem tirar print.

## 3.0.9
- GravaÃ§Ã£o pelo controle, perfil por jogo, camada Shift, botÃ£o Share com macro, painel sobre o jogo, tema claro, correÃ§Ã£o do RB fantasma, controle redesenhado.
