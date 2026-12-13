# Changelog

Mais recente primeiro. Cada versão tem notas completas em [`release-notes/`](release-notes/).
Betas não entram aqui: o que eles trazem aparece na versão estável que os junta.

## [0.31.0] — 2026-12-13
Diário de partidas com temperatura e Dica do jogo com Aplicar (meta, watts e gráficos na ordem jogo → aparelho → Lossless instalado), geração de quadros do jogo reconhecida na Unreal, Quick Settings em Abas, Lista ou Resumo, Hz e 1200p, Desligar tudo, receita padrão e por tela, downloads da Steam pelo log, não instalados por letra, programas fixos com download oficial, ajudante privilegiado para TDP/ventoinha, Adrenalin minimizado, minimizar para a barra de tarefas e assistente de boas-vindas. [Notas](release-notes/0.31.0.md)

## [0.30.0] — 2026-12-12
Geração de quadros no launcher (AMD AFMF ou Lossless sem janela, nunca duas), gráficos AMD no Quick Settings (RSR, FSR 4.1, Anti-Lag, Nitidez, Chill) com regras de conflito, FG no HUD, Quick Settings novo em abas com brilho/volume/captura fixos, ícones e seletor segmentado, Travar FPS separado do modo inteligente, modo inteligente integrado à receita, jogo reconhecido quando o launcher reinicia e resoluções da tela em uso. [Notas](release-notes/0.30.0.md)

## [0.29.0] — 2026-12-11
Receitas por jogo (TDP, meta, ventoinha, tela, cor, plano de energia e HUD aplicados ao abrir e desfeitos ao fechar; respeitam o dock), janela de atualização com Atualizar agora / Mais tarde e anel de progresso, busca de versão sem o limite da API do GitHub, limpeza de cache do launcher e log trocado por idade. [Notas](release-notes/0.29.0.md)

## [0.28.0] — 2026-12-06
Diagnóstico de bateria e aviso de carregador no jogo, HUD desenhado pelo próprio launcher (RTSS opcional), ports na aba Emuladores, launcher bem mais leve com jogo aberto (fim de ~4,5 GB/min de alocação no vigia do jogo), abertura pré-compilada, encerramento que não trava, recuperação de tela parada e TDP inteligente que não trava no começo do jogo. [Notas](release-notes/0.28.0.md)

## [0.27.0] — 2026-11-22
TDP inteligente v2 (watt só se comprar FPS, meta por jogo, limite de FPS opcional, medição de FPS própria), controle do Legion Go 2 acordado sem o Legion Space, PawnIO e HidHide instalados sozinhos, contagem e selo na gravação, atalhos e emuladores no Adicionar jogo. [Notas](release-notes/0.27.0.md)

## [0.26.2] — 2026-11-14
TDP inteligente (experimental): ajusta watts e ventoinha pela meta de FPS, aprende por jogo, botão Auto no Quick Settings; capas voltam ao quadro nos temas BigScreen, Clássico e Cartoon. [Notas](release-notes/0.26.2.md)

## [0.26.0] — 2026-11-14
Identidade visual: Configurações em estilo de console, hero do Clássico limpo, capas dissolvendo nas bordas e preenchendo o quadro, Detalhes do jogo em popup, menus com ícones próprios, "Sobre" reformulado, teclado com atalhos de console e tokens de tema (cantos, texto, cores repetidas). [Notas](release-notes/0.26.0.md)

## [0.25.10] — 2026-11-13
Fecha o bloco 0.25: escolha do modo do Quick Settings dentro do jogo (pegar o foco, não pegar, congelar com aviso), toques fantasma corrigidos (ponte HID e controle virando teclado), QS sem passar pelo centro da tela, diagnóstico do estado do jogo. Decisões de QS e administrador registradas. [Notas](release-notes/0.25.10.md)

## [0.25.9] — 2026-11-12
Estável que junta as betas 0.25.9: Quick Settings respondendo ao controle dentro do jogo, capas animadas de volta, teclado na tela com cursor ◀ ▶ e maiúscula, listas das Configurações que só aplicam ao confirmar, refinamento visual e suporte Linux (experimental). Conhecido: em tela cheia exclusiva do Windows o QS aparece sobre fundo preto. [Notas](release-notes/0.25.9.md)

## [0.25.6] — 2026-11-10
Novo botão **Desempenho (bateria)** no Quick Settings: ativa o plano de energia "Alto desempenho", põe o brilho no máximo e reaplica o TDP salvo — mesmo perfil da tomada, na bateria. O `powercfg /setactive` não exige administrador. [Notas](release-notes/0.25.6.md)

## [0.25.5] — 2026-11-10
Hotfix: o TDP e a ventoinha deixam de falhar em silêncio quando o launcher abre sem administrador. Ao lançar um jogo em modo padrão, aparece um aviso com "Reiniciar como administrador" (UAC uma vez); e as novas tarefas elevadas `tdp-apply`/`fan-apply` fazem o slider de TDP/ventoinha do Quick Settings funcionar mesmo sem admin. [Notas](release-notes/0.25.5.md)

## [0.25.4] — 2026-11-10
Hotfix: as capas dos temas Clássico e Clean (e do Cartoon) voltaram a aparecer — a remoção do `AnimatedSource` tinha deixado bindings de `Image.Source` a receber texto em vez de imagem. A navegação por controle na aba Programas também foi corrigida: agora chega ao botão **Adicionar Jogo** tanto na grade vertical (↓ no fim) como na horizontal (→ no fim), inclusive com a lista vazia, e o “ghost card” deixou de prender o direcional. A lista de programas instalados ganhou scrollbar visível e navegação ↑/↓ pelo controle. [Notas](release-notes/0.25.4.md)

## [0.25.3] — 2026-11-10
Lote de correções e acabamento: **Adicionar programa** passa a listar os programas instalados (registo, App Paths e Menu Iniciar) com procura por nome/caminho, atualização manual e preenchimento automático; **ícones vetoriais chunky** em todas as abas, barra de topo, botões de janela e cartões (fim dos emojis); **menos blur** (raios reduzidos a metade) e imagens estáticas nos heróis/capas para poupar GPU. Corrigido: adicionar jogo fechava com `InvalidCastException` e não adicionava; a busca da Nuvem usa o teclado do launcher; HUD do QS 2.0 restaurado com memória; aviso falso de TDP sem admin; reinício com mutex/watchdog; gamepad devolvido após fechar o QS; TDP personalizado ±1 W; foco do QS com scroll; seletor de layout com ícones. [Notas](release-notes/0.25.3.md)

## [0.25.2] — 2026-11-10
Novo **tema Cartoon**, o quarto layout: estúdio de desenho animado dos anos 90/00 com moldura de tinta grossa, cantos tortos, splats, onomatopeias, estrelas de impacto, ícones vetoriais desenhados à mão e capas que "fazem boing" ao ganhar foco. Composição própria: faixa de informação compacta no topo (com a descrição ao lado do logo), grade vertical de capas, filtros no rodapé e ecrã de lançamento (wide capsule) com Jogar/Info/Fechar. Identidade fechada com **duas versões — escura (roxo) e clara (papel)** —, fonte Fredoka, som Bolha e grade fixa (as opções ficam bloqueadas nas Configurações). [Notas](release-notes/0.25.2.md)

## [0.24.2] — 2026-11-09 · **estável**
**Quick Settings 2.0**: o painel novo está ligado e a funcionar — **Brilho** com slider, **TDP** com slider + 4 presets (**Eco 8 W · Normal 15 W · Desempenho 20 W · Custom** até ao máximo do aparelho, com clamp em 3 camadas para o Custom nunca exceder o firmware), **resolução com 3 opções por aparelho** (Legion 900/1080/1200p, ROG 720/900/1080p) e a aplicar de facto, ventoinha, cor, Lossless 2x/3x/4x, Print e Gravar — tudo **centrado**, com os ícones originais e navegável por **D-pad**. Corrigido: painel ficava fora do ecrã e o scroll não chegava ao fim depois de mudar de resolução; QS abria e fechava sozinho no launcher. [Notas](release-notes/0.24.2.md)

## [0.24.1] — 2026-11-09 · **estável**
Fecha o lote de correções que andou em beta: **teclado do launcher** em todas as janelas com texto; **HidHide** com deteção sem distinção de maiúsculas e a esconder **todos** os controles (Xbox BT/BLE incluído); **TDP** porque o instalador passa a instalar e a arrancar o **runtime do PawnIO**; **congelamento opcional** do jogo no QS, com aviso de risco; **foco devolvido ao jogo** ao fechar o painel e menos piscadas; **watchdog** de volta; e **aviso de ecrã inteiro** no painel (limitação conhecida + solução). [Notas](release-notes/0.24.1.md)

## [0.25.1] — 2026-11-09
Hotfix do Quick Settings e dos drivers: o **driver do PawnIO** fica em arranque automático e é iniciado pelo instalador (ficava `STOPPED` após reboot e o TDP dizia “Driver não encontrado”); a tarefa **watchdog** volta a ser criada (`RunLevel` inválido no XML); o launcher **devolve o foco** ao jogo ou a si próprio ao fechar o QS (`foreground=0` deixava os controles mortos); o *enforcer* de topmost passa de 120 ms para 250 ms (fim das piscadas). [Notas](release-notes/0.25.1.md)

## [0.25.0] — 2026-11-09
Instalador com **ecrã de boas-vindas** e escolha de pasta (`--instWelcome` + `--instLocation Either`); **TDP volta a funcionar** porque o instalador passa a instalar o **runtime do PawnIO** (faltava — só o módulo era copiado); **isolamento do controle** cobre todos os pads (Lenovo, Xbox USB/BLE, ROG Ally, DualSense…) e deixa de falhar com maiúsculas/minúsculas; **teclado do launcher em Avalonia** em todas as janelas com campos de texto; **congelamento opcional** do jogo no Quick Settings, com aviso de risco e consentimento. [Notas](release-notes/0.25.0.md)

## [0.24.0] — 2026-11-09
O launcher abre **sem UAC** (asInvoker) e eleva só o que precisa; Central de Controlo na tecla **Y** com Wi‑Fi real (sinal, conectar com senha) e Bluetooth clássico+BLE (descobrir, emparelhar, ligar/desligar); nova aba **Central de Saves** com o Syncthing embutido; parsers de rede movidos para o Core com testes. [Notas](release-notes/0.24.0.md)

## [0.18.4 → 0.23.4] — histórico recuperado
Estas versões saíram sem entrar aqui (só nas notas de cada release). Resumo, da mais antiga para a mais recente:

- **0.18.4 / 0.18.5 / 0.18.6** — correções do Quick Settings e estabilidade. [0.18.6](release-notes/0.18.6.md)
- **0.19.0** *(beta)* — "Cérebro dos Aparelhos": deteção do modelo (Legion Go 2 / Go S / ROG Ally) e limites de TDP por aparelho. [Notas](release-notes/0.19.0.md)
- **0.20.x** — Diário de Sessões (`sessions.jsonl`) e estabilidade do controle. [0.20.1](release-notes/0.20.1.md)
- **0.21.x** — conquistas Steam, tempo de jogo unificado, IGDB/metadados em PT-BR, redesign de Settings/Add Game/Game Hub. [0.21.1](release-notes/0.21.1.md)
- **0.22.3** *(beta)* — Windows Game Mode / OmniConsole (substituir o Xbox FSE) e arranque no boot. [Notas](release-notes/0.22.3-beta.1.md)
- **0.23.x** — fim do OmniConsole, hotfixes; 0.23.4 traz HidHide (segurança em jogos online) e a fase 1 do Syncthing. [0.23.4](release-notes/0.23.4.md)

## [0.18.3] — em preparo (beta)
Busca por nome (sem acento) e filtro por letra (# A–Z) na aba Nuvem; mais fluidez (4 trabalhos pesados fora da thread da tela, capas da Nuvem em segundo plano); correções da revisão independente. [Notas](release-notes/0.18.3.md)

## [0.18.2] — 2026-11-05
Fim do "vaivém" de atualização entre beta e oficial (só instala versão mais nova que a instalada); aba Nuvem em grade vertical; fechar o Xbox Cloud Gaming pelo Quick Settings (L3+R3 → Y); Nuvem fora da busca automática do SteamGridDB; ícones em todas as abas. Inclui a 0.18.1. [Notas](release-notes/0.18.2.md)

## [0.18.1] — só beta
Aba Nuvem em grade vertical, fechar xCloud pelo Quick Settings, ícones nas abas. Saiu na estável junto com a 0.18.2. [Notas](release-notes/0.18.1.md)

## [0.18.0] — 2026-11-05
"Novidades 2.0": página do jogo refeita (tela cheia, toda pelo controle, conquistas, mídia, arquivos, funciona sem internet); Gerenciador de Armazenamento com mover jogo entre discos e limpar cache de shader; Saúde do Aparelho com alertas de temperatura, bateria e espaço; Guardião de suspensão; aba Nuvem com o catálogo do Xbox Cloud Gaming abrindo em tela cheia. [Notas](release-notes/0.18.0.md)

## [0.17.0] — 2026-11-05
Paletas novas (Meia-noite, Crepúsculo, Musgo, Névoa, Alto Contraste) e 9 fontes novas livres; sugestões de fonte por layout atualizadas; base das escalas de tipografia e borda (sem efeito visível ainda); ícones que não faziam sentido (🦆, 🩺 duplicado) corrigidos; botão "Reiniciar Launcher"; overlay que pulava pro centro com o Xbox Game Bar corrigido; barra de status (Wi-Fi/Bluetooth/TDP/bateria/relógio) passa a seguir o tema de cores. Inclui a 0.16.5. [Notas](release-notes/0.17.0.md)

## [0.16.5] — em preparo
Canal beta passa a receber também as versões oficiais (a mais recente vale); launcher que não abria após desligar/ligar com Inicialização Rápida; recuperação do controle do Legion tenta até 3 vezes; relatório de problema com o retrato do controle e eventos do Windows. [Notas](release-notes/0.16.5.md)

## [0.16.4] — 2026-11-05
7 estilos de som novos (CC0) e layout que aplica som e fonte combinando; volume dos sons corrigido (não tinha efeito) e cliques curtos que sumiam; tentativa de destravar o controle do Legion ao ligar abrindo o Legion Space (ainda em teste); opção de o Quick Settings pegar o foco; relatório de crash local; faxina final do plano da v0.16. [Notas](release-notes/0.16.4.md)

## [0.16.3] — 2026-11-05
Central de Ajuda (verificações, manual, reportar erro sem dados pessoais); L3+R3 em qualquer jogo pelo leitor HID; menu e Preferências reorganizados; controle só age com o launcher na frente; atualizações do Windows aparecem de novo; cor, TDP, Quick Settings e Lossless corrigidos. Inclui a 0.16.2, que saiu só como beta. [Notas](release-notes/0.16.3.md)

## [0.16.2] — só beta
Central de Ajuda, sistema de cor único e TDP na abertura com novas tentativas. Saiu na estável junto com a 0.16.3. [Notas](release-notes/0.16.2.md)

## [0.16.1] — 2026-11-04
Quick Settings abre com o jogo rodando de novo; fim do "segundo popup" ao abrir jogo; navegação presa e pisca do Quick Settings corrigidos; Configurações sempre salvam; Handheld em tela cheia como padrão. [Notas](release-notes/0.16.1.md)

## [0.16.0] — 2026-11
"Alicerce": TDP e ventoinha restaurados na abertura; L3+R3 consistente; aparelho volta a suspender; congelamento do jogo desligado por padrão; canal beta; versão num lugar só. [Notas](release-notes/0.16.0.md)

## [0.15.5]
Lossless Scaling: navegação pelo controle, tela cinza na primeira ativação e abertura mais rápida; scroll do Quick Settings. [Notas](release-notes/0.15.5.md)

## [0.15.4]
Detalhes da loja Steam sem chave; filtros novos no layout Moderno; seletor de capas largas corrigido. [Notas](release-notes/0.15.4.md)

## [0.15.3]
Abertura instantânea; fim dos downloads de capa em loop; busca que ignora acentos. [Notas](release-notes/0.15.3.md)

## [0.15.2]
"Patinho Turbo": abertura sem travar, troca de telas mais fluida e capas baixadas só quando faltam. [Notas](release-notes/0.15.2.md)

## [0.15.1]
Restaura o layout Moderno/BigScreen validado, a barra de conectividade e os atalhos. [Notas](release-notes/0.15.1.md)

## [0.15.0]
Novo tema BigScreen para navegar pelo controle; layouts Clássico e Clean melhorados. [Notas](release-notes/0.15.0.md)

## [0.14.9]
Travamento com PNG animado corrigido; FFmpeg incluído pra gravar tela; HUD mais compacto. [Notas](release-notes/0.14.9.md)
