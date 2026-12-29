# Novidades

## 5.1.0

### Resposta
- **Leitura na chegada:** em jogo, o app lê o controle no instante em que o Windows recebe cada envio dele, em vez de esperar a próxima leitura do relógio. Medido com um controle virtual, a espera média caiu de 0,78 ms para 0,04 ms (de 1,7 ms para 0,04 ms com a leitura rápida desligada), sem gastar mais processador. O relógio continua como garantia.
- O Status mostra quantos envios por segundo o próprio controle faz, que é o limite dele.
- Ao ligar o controle, o controle virtual volta sem a espera fixa de 0,7 s.

### Novo
- **Guardar a jogada que acabei de fazer:** em jogo, segure View e aperte duas vezes o botão traseiro. O app corta a jogada na última pausa e a salva como macro nesse botão. A jogada fica só na memória até você pedir.
- **Desfazer gravação:** o menu do ícone na bandeja traz de volta a macro que uma gravação pelo controle substituiu.
- **Botões traseiros no Windows:** sem jogo na frente, L4 toca ou pausa, L5 passa a faixa, R4 e R5 mudam o volume. Dá para trocar ou desligar em Configurações > Windows e avisos. Enquanto você digita, o teclado numérico continua normal.

### Correções
- O app não avisa mais "modo Xbox" quando o controle só está desligado ou dormindo. Agora mostra "Controle desligado".
- Com o receptor na USB e o controle no cabo, vale o cabo.
## 5.0.5

- Correção: o app podia dar erro ao fechar, inclusive durante uma atualização. Cada etapa do encerramento agora é feita mesmo que outra falhe.
- Se um jogo já estiver aberto quando o app começar a esconder o controle, o aviso agora pede para fechar e abrir o jogo.
- Ao passar para o modo Xbox com um jogo aberto, aparece um aviso só, em vez de dois seguidos.

## 5.0.4

- **A atualização espera o jogo fechar.** Com um jogo aberto, o download é feito na hora e a instalação começa sozinha quando o jogo fecha. Antes, atualizar com o jogo aberto podia fazer o jogo ler o controle físico direto, e o RB fantasma voltava.
- Correção: a tela dos botões dava erro ao apertar o LS ou o RS com o analógico inclinado.

## 5.0.3

- **Correção: RB que não funcionava às vezes.** Em alguns apertos do RB, o controle também manda um ↓ falso de até 4 ms. O app tomava esse RB por defeito e escondia o aperto inteiro. Agora, se o RB continua depois que o ↓ solta, ele vai para o jogo.
- **Correção: RB fantasma com o ↓ segurado.** Se o sinal do RB oscila enquanto o ↓ está segurado, ele fica escondido até o ↓ soltar.
- Os logs anotam cada aperto do RB com a duração, para separar falha do app de falha do botão.

## 5.0.2

- **Correção: RB ao apertar ↓ no direcional.** Quando o controle voltava do modo Xbox com um jogo aberto, ele ficava visível por alguns segundos, e o jogo passava a ler o controle físico direto, sem a correção do RB. Agora o controle já volta escondido, e o jogo só vê o controle virtual.
- Se o app abrir com um jogo já em uso, um aviso pede para desligar e ligar o controle, para o jogo soltar o controle físico.
- O controle também é escondido quando volta em outra porta USB.

## 5.0.1

- **Correção visual:** o desenho do controle tinha uma névoa clara ao redor, mais visível entre as empunhaduras. O brilho atrás do desenho e a linha clara no contorno foram retirados, na frente e nas costas.

## 5.0.0

Ícone novo, painel do jogo mais discreto e correções de estabilidade.

- **Ícone novo.** Desenhado para cada tamanho, então fica nítido também na bandeja e na barra de tarefas.
- **Painel sobre o jogo mais discreto.** Agora é uma linha curta e translúcida no canto inferior esquerdo, que aparece e some suavemente. Só aparece quando um jogo é reconhecido ou quando o perfil, a pausa, a gravação ou o modo do controle mudam. Segurar o Shift não abre mais o painel.
- **Posição, opacidade e detalhes do painel** em Configurações > Aparência. A posição também está no menu da bandeja. Ctrl+Shift+G continua abrindo e fechando o painel completo.
- O painel aparece no monitor em que o jogo está, e não mais sempre no principal.
- **Correção:** se a janela do app fosse encerrada no meio de um envio, o agente em segundo plano podia fechar junto e parar as macros.
- **Correção:** uma macro segurada podia continuar rodando se o controle desconectasse com o botão traseiro apertado.
- **Correção:** uma gravação feita pelo controle não prende mais as macros se o controle desconectar, e fechar a janela do app não a interrompe.
- **Correção:** se o antivírus ou um backup estivesse usando o arquivo de configuração, ele era tratado como corrompido e trocado por uma cópia antiga. Agora o app espera, e tenta salvar de novo se a gravação falhar.
- **Correção:** com o processador muito ocupado, um botão traseiro podia demorar a responder. As teclas agora têm um caminho próprio, que não espera pelo resto do app.
- O app procura versões novas a cada 12 horas, e não só ao iniciar.
- Log bem menor durante os jogos (a vibração gerava várias linhas por segundo).

## 4.6.0

Interface nova, com a cara do Windows 11 e do G7 Pro de verdade.

- **Visual do Windows 11.** Fundo Mica, que pega um pouco da cor do papel de parede, cantos, fontes e tamanhos de texto do sistema. O app segue a cor de destaque do Windows em todos os botões. O tema claro também foi refeito.
- **Configurações em uma página própria.** O painel lateral deu lugar a uma página com 8 categorias: Perfil, Jogos, Controle, Vibração, Aparência, Windows e avisos, Atualizações e Ferramentas. Cada opção tem ícone e uma explicação curta.
- **Controle redesenhado.** A frente e as costas seguem o G7 Pro real: frente vermelha que escurece até o preto, empunhaduras com textura, direcional em disco de metal, botões ABXY pretos, travas dos gatilhos e dos botões traseiros. L5 e R5 agora aparecem e são clicáveis na vista da frente.
- **Mais integrado ao Windows.** O botão de maximizar abre os layouts de encaixe do Windows 11. O botão direito no ícone da barra de tarefas mostra perfis, Configurações, Status e Logs. A barra de tarefas mostra o progresso da atualização. Há atalhos para as Configurações do Windows (notificações, Modo de Jogo, USB e cores).
- **Sair do caminho no modo Xbox** agora é uma opção, em Configurações > Controle. Ela já vinha ligada e continua assim.
- Correções: ícone trocado por "ğ" no Status, textos cortados no Status e nos Logs, e "1 passos".

## 4.5.0

Fecha a primeira etapa da 5.0 ("o app nunca fica fora do caminho sem avisar") e começa a terceira (confiabilidade).

- **Modo Xbox percebido em segundos.** O Windows agora avisa o app quando o controle entra ou sai do USB. Antes, um controle que voltava no modo Xbox só era percebido até 60 s depois, e nesse tempo o jogo via um controle virtual parado. O app espera 2 s para confirmar, para não reagir a uma passagem rápida por esse modo.
- **Alerta visível.** No modo Xbox, o ícone da bandeja ganha um "!" vermelho e o painel sobre o jogo mostra o motivo em vermelho.
- **Caminho do controle, no Status.** Quatro linhas na ordem do comando: modo, leitura pelo app, controle físico escondido e estados enviados ao jogo por segundo. No modo Xbox, o controle virtual desligado aparece como proposital, e não como erro.
- **Saúde sem sessões vazias.** Jogos em que o controle não foi usado não entram mais no histórico de latência.
- **Testes automáticos.** 17 testes novos (troca de modo, regras do atualizador silencioso, histórico) e uma verificação no GitHub a cada envio de código.

## 4.4.0

Segunda etapa da 5.0 (latência sem picos), parte 1.

- **Saúde no Status.** Um bloco novo mostra as últimas sessões de jogo (até 8, dos últimos 7 dias) com a latência p99, o maior pico e o maior intervalo entre leituras do controle. Verde quer dizer dentro da meta da 5.0; amarelo, fora. O histórico fica só no seu PC.
- **Primeiro toque mais rápido depois de uma pausa.** Com a "Leitura rápida do controle" ligada, o app lê o controle a cada 1 ms o tempo todo dentro do jogo. Antes ele caía para 4 ms depois de 0,25 s parado, e o primeiro toque podia esperar até 4 ms.
- **Log mais limpo.** A linha "Jogo?" só sai quando a avaliação de um programa muda, e não a cada troca de janela.

## 4.3.1

- **Atualização sem janelas, e o app volta sozinho.** O botão Atualizar baixa e confere a versão nova. Depois, o serviço do GameSir Macros instala sem abrir o instalador e sem pedir permissão ao Windows, e reabre o app em cerca de 30 segundos. Antes de instalar, o serviço confere de novo o arquivo com a lista oficial do GitHub e só aceita uma versão mais nova. A atualização ao sair pela bandeja também usa esse caminho. Se o serviço não puder instalar, o instalador abre como antes.
- Esta versão ainda é instalada do jeito antigo, porque o serviço que já está no seu PC não sabe fazer isso. O caminho novo vale a partir da próxima atualização.

## 4.3.0

Primeira etapa da 5.0 ("o app nunca fica fora do caminho sem avisar") e correções achadas nos logs de 21/12.

- **Modo Xbox: o app sai do caminho e avisa.** Quando o controle entra no modo Xbox (Nexus aberto, ou o controle religando nesse modo), o app não consegue lê-lo. Agora ele desliga o controle virtual até o controle voltar ao modo PC. Assim o jogo vê só o controle de verdade, sem um controle parado no slot 1. Uma notificação avisa quando isso acontece, outra quando um jogo abre nesse modo e outra quando tudo volta. O aviso no log sai uma vez por episódio (antes repetia a cada alt-tab). O Status mostra "app fora do caminho".
- **Vigia não fica mais desligado depois da suspensão.** Na 4.2.3/4.2.4, depois de suspender o PC, o vigia entrava num ciclo de "aguardando 10 s" e parava de proteger a leitura do controle e as teclas até o app reiniciar (21/12: 456 linhas seguidas, das 20:36 às 21:58).
- **Leitura do controle não trava mais durante vibração rápida.** Uma consulta ao GameInput feita dentro de uma trava da vibração podia segurar a leitura do controle: em 21/12 às 19:41 a entrada ficou parada 141 ms. A consulta agora é feita fora da trava.
- **Sair pela bandeja avisa o serviço uma vez só.** Antes, o app reabria a conexão com o serviço depois de se despedir e repetia o aviso.

## 4.2.4

- **Leitura do controle não atrasa mais quando o jogo usa 100% da CPU.** As threads que leem o controle e enviam ao controle virtual agora se registram no agendador multimídia do Windows (MMCSS, tarefa "Games", prioridade alta), o mesmo que o Windows usa para áudio e entrada de jogos. Na sessão de 21/12, um jogo com a CPU a 100% fazia a leitura esperar até 34 ms pela vez dela; com o MMCSS ela roda na faixa de tempo real. O log mostra no início "Thread de leitura do controle: MMCSS Games, prioridade alta".
- **Atualizar ficou mais rápido.** Antes, o instalador sempre criava um ponto de restauração do Windows, que levava uns 17 s de uma instalação de 32 s. Agora isso é opcional: *Configurações → Atualizações → Ponto de restauração do Windows*, que vem desligado. Vale para o botão Atualizar e para a atualização feita ao sair. Quem roda o Setup.exe à mão pode pular o ponto de restauração com `GameSirMacros-Setup-x.y.z.exe -disablesystemrestore`.

## 4.2.3

Build de diagnóstico para a sessão de testes em jogos (a 4.2.2 foi a primeira versão de teste, só com o trace).

- **Trace de latência**: com um jogo em primeiro plano, o log ganha a cada 10 s uma linha "Latência" com média, p50, p99 e máximo de cada etapa: intervalo real entre leituras do controle, chamada XInput, processamento (correção do RB, camada Shift, mixer), fila e envio ao controle virtual, total leitura→jogo, gancho de teclado e pá→macro.
- Quando uma etapa passa do limite (ex.: leitura atrasada mais de 12 ms, leitura→jogo acima de 5 ms), o log mostra um aviso "Latência: picos".
- Custo: algumas operações atômicas por leitura, sem alocação nem escrita no log nas threads de entrada.

### Correções

- **"Sair" na bandeja não reabre mais o app**: ao fechar, uma última mensagem ao serviço *Helper* era enviada sem o aviso de saída, e o serviço achava que o app tinha caído e o reabria 5 s depois (com o aviso "fechamento inesperado"). Isso também acontecia durante a atualização.
- Ao voltar da suspensão, o vigia não troca mais à toa a thread de leitura do controle ("leitura parada há 247313125 ms").
- Ao conectar o controle, a leitura não para mais por ~150 ms enquanto a vibração é preparada: isso agora roda fora da thread de leitura.

## 4.2.1

Botões traseiros (L4, L5, R4, R5) mais confiáveis.

- **Leitura direta do teclado do controle**: no modo PC as pás chegam como teclas do teclado do próprio controle. Agora o app também lê esse teclado pelo Raw Input, que diz de qual dispositivo veio cada tecla. Se o Windows pular o gancho de teclado (acontece com o PC ocupado), a pá é recuperada por essa leitura e a macro roda mesmo assim, sem disparar duas vezes.
- **Volta ao jogo sem atraso**: ao voltar para um jogo que já estava aberto (alt-tab, launcher, navegador), as pás funcionam na hora. Antes ficavam 0,8 s mandando "/", "-", "*" e "+" para o jogo.
- **Pá segurada não fica presa**: se a soltura de uma pá se perde, ela é liberada 1 s depois, sem esperar o próximo aperto. Uma macro em modo "segurar" não fica mais rodando sozinha.
- **Gancho de teclado mais leve**: o gancho não escreve mais no log nem cria objetos a cada tecla. Isso reduz a chance de o Windows desligá-lo por demora.
- **Status mostra por que uma pá não funcionou**:
  - "Teclado do controle": quantas teclas vieram do controle e quantas foram recuperadas.
  - "Pás fora de jogo": pás apertadas sem jogo detectado, com o nome do app em primeiro plano. Se era um jogo, marque "Sempre é jogo".
  - "Teclas desconhecidas": o controle mandou teclas que nenhuma pá usa (as teclas mudaram no Nexus).
  - O log avisa quando um jogo abre com o controle no modo Xbox, em que as pás não chegam ao app.

### Correções

- A tecla de uma pá podia ficar "presa" até o próximo aperto quando a soltura se perdia.
- O registro do PrintScreen era escrito dentro do gancho de teclado, o que podia atrasar todas as teclas.

## 4.2.0

Versão de confiabilidade: o controle responde mais rápido, nenhum toque se perde e o app se recupera sozinho.

- **RB sempre reconhecido**: a correção do RB fantasma (defeito do direcional ↓ do G7 Pro) foi refeita.
  - Um toque rápido no RB nunca mais é engolido: antes, um RB solto em menos de 60 ms sumia.
  - A espera para conferir se o ↓ vem junto caiu de 60 ms para 12 ms. Medido no seu controle: em 909 casos o RB fantasma chegou junto com o ↓ ou no máximo 3 ms antes.
  - Combos RB + ↓ continuam funcionando; o RB fantasma continua escondido.
  - Status mostra quantos RB fantasmas foram filtrados, quantos toques de RB foram recuperados e a espera usada.
- **Resposta mais rápida em jogo**: com um jogo aberto o controle é lido pelo menos 250 vezes por segundo, mesmo parado. Antes, depois de alguns segundos sem mexer, a leitura caía até 30 Hz e o primeiro aperto chegava atrasado (ou um toque curto se perdia). Fora de jogos a economia de CPU continua.
- **Envio ao controle virtual em paralelo**: a leitura do controle não espera mais o driver ViGEm; todos os estados chegam ao jogo, na ordem.
- **O app se recupera sozinho**:
  - Se a leitura do controle ou o teclado do Nexus travar, o app reinicia só aquela parte, sem fechar.
  - Se o app fechar de forma inesperada, o serviço o reabre (até 3 vezes em 5 minutos). Na volta aparece um aviso discreto; clique nele para **exportar o diagnóstico**.
  - Erro grave: o app salva um relatório em `logs\crash` (incluído no diagnóstico).
- **Configurações mais seguras**: salvas de forma atômica, com 3 backups. Um arquivo corrompido é recuperado sozinho do backup mais novo que estiver bom. Configurações da 4.0 e da 4.1 continuam valendo.

### Correções

- Toque rápido no RB podia não chegar ao jogo mesmo sem apertar o ↓.
- Um botão traseiro podia parar de responder (e uma macro ficar rodando) quando o Windows perdia a soltura da tecla do Nexus; agora a soltura é refeita no próximo aperto.
- Botão traseiro segurado ao suspender o PC não deixa mais a macro rodando na volta.
- Uma tecla do Nexus solta durante a captura de tecla (assistente) não fica mais "presa".
- A verificação do RB fantasma usava um timer de até 15 ms de atraso; agora é feita na própria leitura do controle.
- Depois de recuperar uma configuração corrompida, o primeiro salvamento podia apagar o único backup bom.
- Ao desligar ou reiniciar o Windows, as últimas alterações são salvas antes de o app fechar.
- Um erro na bandeja não derruba mais as macros.


## 4.1.0

- **Macros só em jogos**: o app reconhece quando um jogo está em primeiro plano (bibliotecas Steam, Epic, GOG, EA, Ubisoft, Battle.net, Riot e Xbox; jogos que o Game Bar do Windows conhece; jogos dos perfis; e, para o resto, Direct3D/Vulkan + leitura de controle + tela cheia). Fora de jogos, os botões traseiros não viram macro e as teclas do Nexus (inclusive o Share) não são capturadas, então o teclado funciona normalmente.
  - Navegadores, launchers, Explorer, Discord, IDEs e o próprio app nunca contam como jogo. Iniciar, busca e Game Bar por cima do jogo não desligam as macros.
  - Troca suave: uma alternância rápida (Alt+Tab) não liga e desliga as macros; de um jogo direto para outro, sem pausa.
  - "Sempre é jogo" / "Nunca é jogo" com um clique, em *Configurações → Jogos* ou na bandeja (*App atual*).
  - Estado na barra da janela, no painel sobre o jogo, na bandeja e no Status. Aviso opcional ao entrar num jogo.
  - Pode ser desligado (*Macros só em jogos*), voltando ao comportamento da 4.0.
- **Vibração completa**: a vibração que o jogo manda para o controle virtual chega ao G7 Pro pelo melhor caminho disponível (GameInput → Windows.Gaming.Input → XInput), incluindo os **motores dos gatilhos**.
  - *Configurações → Vibração*: liga/desliga, intensidade 0–150%, vibração nos gatilhos (Desligada / Automática / Sempre) com intensidade própria, botões **Testar grips** e **Testar gatilhos**, pulso opcional ao iniciar macro ou Shift e escolha manual do método (avançado).
  - Automática: os motores do LT/RT vibram junto com o jogo na medida em que cada gatilho está apertado.
  - A vibração para na hora ao pausar, sair, trocar de jogo, ao controle desconectar ou o PC suspender.
- **Bateria em %** no Status e na barra (quando o controle informa).
- **Modelo 3D removido**: o desenho 2D de frente e de trás é a vista do controle.

### Correções

- Controle virtual: depois de reinstalar ou reiniciar o ViGEmBus, o app recria a conexão em vez de ficar preso num cliente inválido; se o driver só aparecer depois, o app tenta de novo sozinho (antes era preciso reabrir).
- Ao voltar da suspensão, o hook de teclado é reinstalado, a ocultação do HidHide é reaplicada e o controle é reconectado.
- A vibração não fica mais "presa" ligada ao pausar as macros ou fechar o jogo.
- A lista de teclas observadas não é reinstalada à toa quando nada mudou.
- Configurações da 4.0.x migram sozinhas (a opção antiga "Vibração no controle" vira a nova seção Vibração).


## 4.0.3

- **L5 e R5 no lugar certo**: agora são os mini bumpers da borda de cima (ao lado da USB-C, por dentro dos bumpers), no 3D e no desenho de trás. L4 e R4 continuam as pás compridas de baixo.
- Pás L4/R4 maiores, em gota, dentro de um rebaixo na traseira; travas ao lado de cada pá.
- Traseira com chave de modo (BT / com fio / 2.4G) e furo de reset; borda de cima com o rasgo ao lado da USB-C; borda de baixo com entrada P2, botões de mudo e pareamento e 3 LEDs.

## 4.0.2

- **Controle 3D com volume de verdade**: carcaça arredondada e grossa, grips que descem e vão para trás, frente vermelha brilhante e grips pretos foscos.
- Analógicos elevados com anel cromado e topo côncavo; ABXY abaulados; D-pad com profundidade; gatilhos curvos e bumpers longos.
- Botão Xbox com anel de LED branco; porta USB-C e travas de gatilho na borda de cima.
- Traseira com plaqueta lisa, 4 LEDs e as pás como abas arredondadas no lado de dentro dos grips.
- Iluminação em 3 pontos e ângulo inicial em 3/4. Continua sem gastar CPU quando parado.

## 4.0.1

- **Controle em 3D** na tela principal: arraste para girar, roda do mouse para zoom, duplo clique para voltar. Frente/Trás gira o controle com animação.
- Ao vivo em 3D: botões afundam e acendem (branco = controle, vermelho = macro), analógicos inclinam, gatilhos giram, bumpers e pás traseiras afundam.
- Clique numa pá traseira (ou no Share) do modelo para editar a macro dela.
- Opção *Configurações → Aparência → Controle 3D* (ligada). Em PCs sem aceleração 3D, o app usa o desenho 2D sozinho.
- Parado, o 3D não gasta CPU (medido: 0,01%); girando, ~2%.

## 4.0.0

Versão de consolidação: sem recursos novos de macro, foco em acabamento e estabilidade.

- **Controle de frente e de trás**: botão "Frente / Trás" na tela principal. A vista de trás mostra L4, L5, R4 e R5 onde eles realmente ficam, além dos gatilhos e bumpers, com as macros e o destaque ao vivo (gatilho enche conforme é puxado).
- **Botão Xbox** de volta no desenho do controle, com o símbolo e o anel iluminado; acende ao ser apertado.
- **Share como botão Shift** agora pode ser escolhido nas configurações do perfil.
- Camada Shift testada de ponta a ponta (toque rápido roda a macro do próprio Shift, Toggle desliga em qualquer camada, troca de perfil e pausa sem perder o Shift).
- Atalho `Ctrl+Shift+G` do painel: se estiver ocupado ao iniciar (comum logo após entrar no Windows ou atualizar), o app tenta de novo por 2 minutos.
- Logs da janela não perdem mais as últimas linhas ao fechar; mensagens do controle virtual mais claras.
- Status mostra corretamente que o controle é desenhado pelo app.
- README atualizado; testes automáticos: 83.

## 3.0.12
- Camada Shift corrigida e coberta por testes; toque rápido no Shift roda a macro dele.

## 3.0.11
- Verificação rápida, notificações do Windows, menu da bandeja mais completo, menor uso de CPU com o controle parado.

## 3.0.10
- Share do controle com macro sem tirar print.

## 3.0.9
- Gravação pelo controle, perfil por jogo, camada Shift, botão Share com macro, painel sobre o jogo, tema claro, correção do RB fantasma, controle redesenhado.
