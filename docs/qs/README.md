# Quick Settings — backup e propostas

## Backup do QS atual (QS 2.0, 12/12/2026, branch feature/0.30-graficos)
`backup-2026-12-12-qs2/` — cópia de `QsPanel.axaml` e `QsPanel.axaml.cs` como estavam antes da reformulação
visual (cartões com "quadradinhos"; limite de FPS separado e meta 30/40/60/120 da 0.30). Serve para voltar atrás ou
para oferecer como "estilo clássico" numa futura personalização do QS.

## Propostas de layout (dezembro/2026)
Canvas no Claude: https://claude.ai/artifact/DqUZaFaxZX7ztHm6bJugre — cópias em `propostas-2026-12/`.

- **A · Lista** (`Main.dc.html`) — uma linha por ajuste, seletores segmentados e interruptores (estilo Steam Deck).
- **B · Abas no topo** (`Abas.dc.html`) — **ESCOLHIDA** pelo Marcelo em 12/12, com os ajustes dele: cabeçalho com
  bateria (ícone), nome do jogo + "Receita do jogo ativa" no centro e FPS à direita; barras de brilho e volume logo
  abaixo; abas Desempenho / Gráficos / Tela / Sistema (LB/RB); TDP grande com Eco/Normal/Máximo/Auto; meta do Auto e
  limite de FPS; ventoinha.
- **C · Blocos com estado** (`Blocos.dc.html`) — blocos 2×4 com ícone e estado, opções do bloco abrem embaixo (estilo Game Bar).
- **D · Resumo + seções** (`Painel.dc.html`) — números ao vivo (FPS, W, °C, bateria), cartão "Dica do jogo" e seções recolhíveis.

Ideia futura (Marcelo): oferecer os layouts como **personalização do QS** (o usuário escolhe o estilo).
