# Quem Muge? — Estado do desenvolvimento

Nome provisório. Projeto Godot 4.7.2 .NET (C#) em `C:\coisas\jogo`.

## Decisões aprovadas (Fase 1 — Planeamento, 2026-12-09)

- **Motor:** Godot 4.7.2 .NET (C#). O mesmo projeto é cliente e servidor.
- **Rede:** servidor com autoridade (ENet/UDP). Qualquer jogador pode "Alojar servidor" no seu PC.
  Ligação pela internet sem custos: Hamachi / Radmin VPN / ZeroTier / rede local (salas descobertas
  automaticamente) + "Ligar por IP"; playit.gg opcional. Sem VPS. Uso entre amigos, não comercial.
- **Voz:** passa pelo servidor, comprimida em Opus (Concentus, BSD-3). O servidor mede o volume real
  (desafios e pontuação) e só reencaminha a voz a quem está dentro do raio de proximidade.
- **Gravações:** só em memória, nunca em disco; apagadas quando o jogador sai ou a sala fecha.
- **Modelos:** packs CC0 (Quaternius / Kenney), com aprovação de cada download.
- **Mecânicas:**
  - desafio de som = som acumulado dentro da janela, com pausas curtas permitidas;
  - pontuação = base × intensidade × proximidade, com teto por segundo;
  - Animal desligado é controlado como NPC enquanto não volta e fica isento de desafios;
  - o papel de Caçador roda em cada ronda;
  - quem entra a meio fica espectador até à ronda seguinte;
  - sons de cobertura dos NPCs nos desafios: desligado por agora (mas, desde a v0.8.1, os NPCs fazem
    o som gravado de vez em quando, a pedido do utilizador — não conta para desafios nem pontos);
  - jogadores Animais usam o mesmo modelo, animações e velocidades dos NPCs da sua espécie.

## Pendente do utilizador

- Confirmar se o PC tem microfone (até lá: testes com áudio simulado).
- Imagem de referência do medidor de microfone (necessária na Fase 4).

## Fases

| Fase | Estado |
|---|---|
| 1. Planeamento | ✅ Concluída e aprovada |
| 2. Base do jogo | ✅ Concluída (2026-12-09, 21 testes) |
| 3. Multiplayer | ✅ Concluída (2026-12-09, 38 testes) |
| 4. Áudio | ✅ Concluída (2026-12-09, 50 testes) |
| 5. Mecânicas | ✅ Concluída (2026-12-09, 60 testes) |
| 6. Interface | ✅ Concluída (2026-12-10, 67 testes) |
| 7. Testes | ✅ Testes automáticos concluídos (2026-12-10, 76 testes) — falta o teste real com amigos e microfone |

## Funcionalidades

### Concluídas
- Configurações da sala (`Shared/MatchSettings.cs`): todos os campos da secção 10, predefinições do
  documento (420 s / 600 s / −30 / +30), correção de valores inválidos vindos da rede, JSON. 5 testes.

- **Fase 2 — Base do jogo** (16 testes novos):
  - Recursos CC0 (Quaternius): *Ultimate Animated Animal Pack* (glTF, 12 modelos) e
    *Stylized Nature MegaKit [Standard]* (68 modelos de natureza). Licenças em `Source/Assets/*/LICENSE.txt`.
  - Catálogo de 11 espécies (`Shared/SpeciesCatalog.cs`): alpaca, touro, vaca, corça, burro, raposa,
    cavalo (2 cores), husky, shiba, veado, lobo; alturas realistas; filtrado pela lista da sala.
  - Mapa determinístico por semente (`Shared/WorldMap.cs`): relevo suave, colinas a fechar o mapa,
    bosques, árvores, rochas (sólidas) e erva/flores/arbustos (sem colisão, servem de esconderijo).
    Igual no servidor e nos clientes sem ser enviado pela rede. Visual com MultiMesh (`Client/World/MapBuilder.cs`).
  - Movimento único e determinístico (`Shared/Movement.cs`): andar/correr, Animais rodam o corpo em
    vez de andar de lado (como os NPCs vão fazer), Caçador anda de lado; colisões com árvores/rochas e limites.
  - Servidor com autoridade (`Server/GameSimulation.cs`): só o servidor muda posições; corrige inputs
    impossíveis, ignora sequências repetidas e impede "speed hack" (orçamento de tempo).
  - Previsão do cliente + reconciliação com o servidor (`Client/Net/PredictedMover.cs`), testada com 6 frames de atraso.
  - Animais animados (`Client/Actors/AnimalVisual.cs`): parado / andar / galope pela velocidade, ritmo
    das patas ajustado ao tamanho; também existem Comer, Reagir ao impacto e Morrer para as fases seguintes.
  - Caçador visto pelos outros: figura simples de formas (`Client/Actors/HunterVisual.cs`).
  - Câmaras (`Client/Cameras`): 1.ª pessoa com arma visível (Caçador); 3.ª pessoa orbital com zoom,
    distância conforme o tamanho do animal, nunca entra no chão.
  - Modo de teste (`Client/Game/SandboxGame.cs`): escolher Caçador ou qualquer espécie (Tab), mostruário
    com uma figura de cada espécie. Capturas em `Documentation/Capturas/fase2_*.png`.

- **Fase 3 — Multiplayer** (17 testes novos, 3 deles com rede ENet real):
  - Protocolo binário próprio com versão (`Shared/Net/Protocol.cs`); pacotes mal formados são ignorados.
  - Servidor ENet/UDP (`Server/GameServer.cs`) dentro do jogo de quem aloja ("Alojar servidor") ou
    sozinho sem janela (`--qm-servidor`). Porta 47810 (tenta até 47819).
  - Salas (`Server/Room.cs`, `RoomManager.cs`): códigos de 6 caracteres sem ambiguidades ou código
    escolhido pelo anfitrião (4–8), públicas/privadas, partida rápida/personalizada, máximo de jogadores,
    nomes repetidos distinguidos.
  - Permissões verificadas no servidor: só o anfitrião inicia/termina, expulsa (fica banido da sala),
    muda equipas, passa a liderança, altera regras (só no lobby, sempre corrigidas).
  - Equipas automáticas (Caçador roda a cada partida; Animais a mais ficam espectadores) ou manuais
    (validadas). Espécies únicas; quem não escolheu recebe uma livre.
  - Anfitrião que sai ou perde a ligação: liderança passa para quem está há mais tempo. Sala vazia fecha.
  - Reconexão: token de sessão; o servidor guarda o lugar 60 s em partida (20 s no lobby) e o cliente
    tenta voltar sozinho (mesmo id, equipa, espécie e posição).
  - Entrada a meio: fica espectador até à ronda seguinte (ou é recusada, conforme a configuração).
  - "Início manual" desligado: a partida começa sozinha quando a sala enche.
  - Descoberta de salas (`Server/LanDiscovery.cs`, `Client/Net/LanBrowser.cs`): broadcast por cada placa
    de rede (inclui Hamachi/Radmin/ZeroTier); salas públicas na lista, privadas só pelo código. "Ligar por IP".
  - Sincronização: inputs com redundância (4 por pacote), estados 20/s, previsão + reconciliação com
    suavização das correções, outros jogadores interpolados 100 ms no passado.
  - Espectador sempre em 3.ª pessoa (também a seguir o Caçador), Q/E muda de jogador.
  - Interface funcional: menu (nome, alojar, entrar por código/IP, lista de salas, modo de teste),
    lobby (jogadores, espécies, controlos do anfitrião, painel com TODAS as configurações da secção 10).
  - Teste real com 3 janelas (3 processos) no 2.º monitor: entrada pela lista da rede, escolha de espécie,
    início automático, espectador a ver o Caçador de outro processo.
  - Guia para os amigos: `Documentation/ComoJogarComAmigos.md`.

- **Fase 4 — Áudio** (12 testes novos, 1 com rede real):
  - Voz em Opus (Concentus, C#): 48 kHz mono, blocos de 20 ms, ~24 kbps (`Shared/Audio/VoiceCodec.cs`).
  - Gravação do som do animal no lobby (0,5 a 4 s, obrigatória para quem joga como Animal). O servidor
    descodifica, corta o silêncio, mede a duração real e envia-a a todos. Só em memória: apagada quando o
    jogador sai. Botões "Ouvir" para o próprio som e o dos outros.
  - Sons dos NPCs: biblioteca de gravações por espécie e reprodução 3D com o Volume dos NPCs
    (`Client/Audio/RecordingLibrary.cs`). Quem a dispara (NPC atingido) chega com os NPCs na fase 5.
  - Voz por proximidade decidida pelo servidor (`Server/RoomAudio.cs`): só recebe quem está dentro do
    raio; no lobby todos se ouvem; espectadores ouvem à volta de quem seguem e só falam entre si.
    Som 3D no cliente (vem da posição de quem fala), com amortecedor de atraso e disfarce de perdas.
  - Sempre ligado (predefinição) ou Pressionar para falar (tecla V, configurável); corte de ruído.
  - Medidor do microfone (segmentos verticais amarelo → laranja → vermelho, ícone de microfone riscado
    quando não transmite) no ecrã dos Animais, no lobby e nas definições. Linha branca = nível mínimo
    dos desafios.
  - Desafios de som periódicos (intervalo e tempo de resposta configuráveis): o Animal tem de fazer
    barulho durante o tempo da sua gravação (somado, pode ser aos bocados). O volume é medido pelo
    servidor; durante o desafio o microfone abre sozinho (Pressionar para falar não o evita).
    Falhar destaca o Animal (feixe vermelho visível através das árvores) só para o Caçador, durante o
    tempo configurado. Animal desligado fica isento.
  - Definições pessoais de som (menu, lobby e Esc na partida): microfone, modo, tecla, ganho, corte de
    ruído, volume das vozes e dos animais, teste "ouvir o meu microfone".
  - Proteções: tamanho dos pacotes limitado, pacotes de voz inválidos ignorados, limite de 75 blocos/s
    por jogador.
  - Teste com 3 janelas: voz trocada entre processos, gravações recebidas por todos, desafio cumprido
    por um Animal, falhado por outro e destaque visto pelo Caçador.

- **Fase 5 — Mecânicas** (10 testes novos, 1 com rede real; teste do áudio da fase 4 atualizado):
  - NPCs no servidor (`Server/NpcBrain.cs`, `Server/MatchRules.cs`): uma manada por espécie em jogo
    (quantidade configurável: "NPCs por manada"), o jogador nasce no meio da sua. Passeiam, param e
    comem, com o MESMO movimento e velocidade dos jogadores (não atravessam árvores nem saem do mapa).
    Enviados de forma compacta nos estados (posição, direção, velocidade), lista de espécies à parte.
  - Tiros do Caçador (clique esquerdo, mira no centro, recarga 0,9 s, alcance 150 m) decididos pelo
    servidor com compensação de atraso (vê o mundo como o Caçador o via, até 0,5 s atrás). Árvores,
    rochas e relevo bloqueiam o tiro. Todos veem/ouvem o disparo (traço, impacto, som de tiro).
  - NPC atingido: −30 s (configurável), foge durante o tempo configurado e faz o som gravado pelo
    jogador da sua espécie, ouvido em 3D por todos.
  - Animal atingido: +30 s (sem passar o tempo máximo), sai da ronda e passa a espectador (3.ª pessoa).
  - Tempo da ronda (420 s inicial, máximo 600 s) e vitória: Caçador ganha se apanhar todos os Animais,
    Animais ganham quando o tempo acaba. Se o Caçador sair, ganham os Animais.
  - Pontuação só dos Animais: barulho perto do Caçador = 10 pontos/s × volume × proximidade, com teto
    por segundo, usando o volume medido pelo servidor (modos "só proximidade" e "só intensidade").
  - Rondas: resultados de 10 s, Caçador roda, pontos somados; no fim, classificação final no lobby.
  - Tabela ao vivo no canto (apanhados esbatidos), relógio, "Ronda X de Y", mira do Caçador.
  - Animal sem ligação continua em jogo controlado pelo servidor como um NPC.
  - Teste com 3 janelas: partida completa de 3 rondas com Caçador automático (cada jogador foi
    Caçador uma vez), NPCs atingidos, Animais apanhados, resultados e classificação final.
    Capturas em `Documentation/Capturas/fase5_*.png`.

- **Fase 6 — Interface** (7 testes novos + verificações a mais no teste de rede da fase 5; protocolo v4):
  - Aspeto comum (`Client/UI/UiTheme.cs`): botões, painéis, separadores, listas e caixas com as mesmas cores.
  - Menu principal e lobby com o próprio mapa animado por trás (`MenuBackdrop.cs`).
  - Retratos dos animais e do Caçador desenhados a partir dos modelos 3D (`SpeciesIcons.cs`), usados na
    tabela de pontos, no lobby (jogadores e botões de espécie) e nos resultados.
  - Lobby: cartões por jogador (retrato, anfitrião, equipa, som gravado, sem ligação, "a falar"), espécies com
    imagem, "Copiar código", botão "Testar microfone" (ouvir-se) junto à gravação, estado "Tudo pronto /
    falta gravar", resultados finais abertos automaticamente e botão "Resultados da última partida".
  - Tabela de classificação na partida: posição, retrato, nome e pontos; linhas dos apanhados escurecidas;
    aviso de jogador sem ligação.
  - Ecrã de resultados (`ResultsView.cs`), na pausa entre rondas e no fim: equipa vencedora, pontuações
    (ronda, total, desafios cumpridos/falhados), animais encontrados (por quem e a que minuto) e estatísticas
    da ronda (duração, tiros, precisão, NPCs atingidos e tempo perdido, desafios). O servidor envia estes dados.
  - Personalização individual (`SettingsPanel.cs`, só neste PC, guardada no perfil): separadores Som e microfone
    (microfone, modo, tecla, sensibilidade/ganho, corte de ruído, volumes, teste com medidor), Volume dos
    jogadores (volume 0–200 % ou silenciar cada jogador), Gráficos (ecrã inteiro, sincronização vertical,
    limite de imagens, qualidade/sombras, resolução 3D, relva baixa, mostrar FPS) e Controlos (sensibilidade
    do rato, inverter eixo vertical, campo de visão, lista de teclas).
  - Efeitos: recuo e clarão da arma, partículas no impacto, marcador de acerto na mira, NPC atingido reage
    antes de fugir, animal apanhado faz a animação de cair.
  - Ajuda de controlos na partida (aparece no início de cada ronda; F1 mostra/esconde).
  - Corrigido: os ecrãs criados no arranque ficavam com tamanho 0 (âncoras), por isso o menu antigo não
    ocupava o ecrã todo.
  - Teste com 3 janelas: partida de 3 rondas, lobby, definições e resultados.
    Capturas em `Documentation/Capturas/fase6_*.png`.

- **Fase 7 — Testes** (9 testes novos; rede real com ligação má imitada):
  - `Shared/Net/LagProxy.cs`: intermediário UDP que imita a internet (atraso, variação, perda, "cabo cortado").
    Também no jogo: `--qm-rede-lenta=ms,perda%,variação`.
  - **Vários jogadores:** 10 jogadores (o máximo da sala) com 150 ms ±30 e 5 % de perda: ~22 KB/s por jogador,
    ~20 estados/s, previsão sem correções, todos os tiros e resultados entregues, voz ~90 % (o esperado com 5 % de perda
    em cada sentido; o amortecedor disfarça o resto). Passo do servidor ~0,25 ms (10 jogadores + 72 NPCs).
  - **Microfone:** os dois modos (Sempre ligado com som/silêncio; Pressionar para falar com e sem tecla).
    Diagnóstico `--qm-testar-microfone`. Neste PC: há microfone USB e o Windows deixa usá-lo (ruído de fundo
    real), mas falta confirmar com voz.
  - **Vitórias:** o tempo acaba, o Caçador sai, os Animais saem, todos apanhados (fase 5), Animais desligados
    continuam até passar o tempo de reconexão. Testado em rede com os resultados a chegar a todos.
  - **Reconexões:** Animal e Caçador voltam com o mesmo papel, espécie, estado e controlo (o Caçador volta a
    disparar); "cabo cortado" numa ligação má: os dois lados detetam e o jogador volta sozinho; quem volta durante
    os resultados também os recebe.
  - **Permissões do anfitrião:** todas as ações recusadas a quem não é anfitrião; passar a liderança; equipas
    manuais; configurações e equipas bloqueadas a meio; expulso a meio sai do jogo e não volta.
  - **Corrigido:**
    - Com a ligação instável, o ENet deitava fora voz e estados (o seu "travão" de pacotes não fiáveis): desligado.
    - Voz e inputs partilhavam o mesmo canal "só o mais recente": um bloco de voz atrasado fazia perder inputs e
      vice-versa. A voz tem agora um canal próprio sem ordem (o amortecedor já a reordena).
    - Um corte de rede só era detetado após ~30 s: agora 3–10 s (o Animal passa a ser controlado pelo servidor e o
      jogador volta mais depressa).
    - Quem voltava a ligar durante os resultados não os via.
    - Se os Animais saíssem todos, o motivo dizia "foram apanhados".
  - **Desempenho** (`--qm-medir-fps`, `--qm-qualidade`), RTX 5060 Ti, 1600×900, 2 jogos abertos ao mesmo tempo:
    Alta 92–128 FPS, Média 165–176, Baixa 258–266. Na primeira vez, placas integradas começam em Baixa.
  - **Exportação** (`Scripts\exportar.cmd` → `Build\QuemMuge.zip`, ~105 MB): verifica erros e arranque do jogo exportado.
    Testada descomprimida noutra pasta: partida de 3 rondas entre duas cópias, uma numa ligação má.

- **v0.7.1 — serrilhado ao longe corrigido** (pedido no teste): as 20 texturas da natureza não tinham mipmaps
  (cintilavam ao longe) e passam a ter, comprimidas na placa gráfica; folhas recortadas com "alpha to coverage" e
  filtro anisotrópico; MSAA 4x (Alta) / 2x (Média); nova opção **Antisserrilhado** (Desligado, FXAA, SMAA por omissão,
  TAA). Desempenho Alta: 92–128 → 156 FPS (2 jogos abertos). 2 testes novos (78).

- **v0.8.0 — conteúdo novo** (pedido pelo utilizador, recursos CC0 aprovados a 2026-12-10):
  - **Chão com textura** (ambientCG Grass001): shader do terreno mistura a textura em duas escalas com as cores
    de cada zona (relva, seca, encostas); com mipmaps e mapa de relevo.
  - **Som ambiente** (pássaros e vento, OpenGameArt) em ciclo, no menu e no jogo; canal "Ambiente" com volume
    próprio em Definições → Som (60 % por omissão).
  - **Novo Caçador**: "Adventurer" da Quaternius com animações (parado com arma, andar, correr, disparar visto
    pelos outros); espingarda presa ao pulso direito.
  - **Macaco** (12.ª espécie; tomk, OpenGameArt): o modelo só trazia um salto, por isso as animações (parado,
    andar, correr, comer, susto, cair) são geradas por código (`MonkeyAnimations`).
  - **Cocos** (tecla C, só Animais vivos, 4 s entre cocos, só por diversão — denunciam quem os faz): o servidor
    valida e avisa todos; ficam 60 s ou até ao fim da ronda; som "plop" gerado por código.
  - Protocolo 5: a 0.8 não joga com a 0.7. Testes: 85 (7 novos). Desempenho Alta 134–144 FPS (2 jogos abertos).
  - Limitações: o macaco é de outro autor (estilo um pouco diferente) e as suas animações são mais simples; quem
    entra/reconecta a meio da ronda não vê os cocos antigos.

- **v0.8.1 — pedidos do teste da 0.8.0** (2026-12-10):
  - **Sons dos NPCs**: a cada 10–25 s, o servidor escolhe um NPC ao acaso de cada manada e ele faz o som
    gravado pelo jogador dessa espécie (antes só faziam som ao levar um tiro). Todos ouvem o mesmo NPC ao
    mesmo tempo; o primeiro som chega 3–12 s depois do início. Não conta para desafios nem pontos.
  - **Arbustos sólidos**: ninguém (jogadores nem NPCs) entra nos arbustos; colisão de 0,7 m × escala (o
    desenho tem ~0,8 m). A erva alta e os fetos continuam a servir de esconderijo e os tiros continuam a
    atravessar os arbustos.
  - **Lobby**: deixou de haver o botão "Ouvir" o som dos outros jogadores (cada um só ouve o seu).
  - Protocolo 6: a 0.8.1 não joga com a 0.8.0. Testes: 89 (4 novos).

- **v0.8.2 — animais presos no início da ronda** (erro encontrado no teste): cada ronda cria uma simulação
  nova no servidor e o cliente recomeçava a numerar os inputs no 1; inputs da ronda anterior que ainda
  chegavam (números altos) faziam o servidor ignorar os novos até a contagem os ultrapassar — o animal
  ficava parado, às vezes minutos. Correção: a numeração nunca recomeça enquanto o jogo está aberto e o
  servidor aceita um recomeço (número muito mais baixo). Compatível com a 0.8.1. Testes: 92 (3 novos,
  incl. 400 inícios simulados sem ninguém preso nos arbustos).

- **v0.9.0 — Lirili Larila** (13.ª espécie, pedido do utilizador): modelo de impressão 3D do MakerWorld
  (Szymczakgame, indicado como CC0; é um remix de um modelo do Printables cuja licença não foi possível
  verificar — o utilizador escolheu usá-lo). `Tools/Lirili/build_lirili.cmd` converte o .3mf (700 mil
  triângulos) e simplifica-o para ~5 mil, alinha-o, pinta-o (cabeça/tromba de elefante, corpo de cato,
  sandálias) e cria o esqueleto (10 ossos) e os pesos; animações por código (`LiriliAnimations`, com a
  base comum `ProceduralAnimation`, partilhada com o macaco). Protocolo 7 (a 0.8 não conhece a espécie).
  Testes: 93. Limitação: anda em duas pernas a balançar à volta da pose do modelo (que está a meio de um
  passo); as animações são simples.

## Atualização "missões e mapa" (plano aprovado em 2026-12-10)

Etapas: 1 análise ✅ · 2 cabana e mapa ✅ (v0.10.0) · 3 mini-missões ✅ (v0.11.0) · 4 munições, cão e rasteira ✅ (v0.12.0) ·
5 iluminação e hora do dia ✅ (v0.13.0) · 6 testes finais ✅ (v0.13.1). Temporizador sem alterações (420 s, −30 s, +30 s, máx. 600 s).
Decisões: tudo feito por código (sem descargas); só os Caçadores entram na cabana; os Caçadores começam
cada ronda na cabana; missões 20 pontos; carregador 6 balas, recarga 5 s; cão 12 m / 60 s / espera 90 s /
marcador 3 s; rasteira a 2 m e só por trás; ciclo automático = um dia em 20 min.

- **v0.10.0 — cabana do Caçador e mapa mais rico** (etapa 2):
  - **Cabana** (feita de raiz, `CabinBuilder`), sítio fixo a norte (0, −50) com o chão aplanado: paredes de
    troncos encaixados, telhado de duas águas com alpendre, chaminé, janelas com portadas, lenha, cepo com
    machado, barril e caminho de pedras. Interior: lareira (luz a tremeluzir), mesa, bancos, tapete,
    cabide de espingardas, lanterna e caixa de munições com a **zona de recarga** marcada no chão (a
    recarga em si é da etapa 4). A porta abre-se sozinha quando um Caçador se aproxima.
  - **Colisões com paredes** (`Wall`, segmentos com espessura) na regra única de movimento, iguais no
    servidor e na previsão; um passo grande nunca atravessa uma parede. A porta só deixa passar Caçadores.
    Paredes, telhado e chaminé travam os tiros (`ShotBlocker`); a porta aberta deixa disparar para fora.
  - **Caçadores nascem dentro da cabana**, virados para a porta; os Animais a 20 m ou mais e nunca na água.
  - **Água**: 2 lagos (margem pouco funda onde se anda, centro fundo que não se atravessa) e um riacho
    pouco fundo que se atravessa a pé, com água animada, espuma na margem, nenúfares e juncos.
  - **Zonas**: pinhais, bosques de folhosas, bosques de árvores torcidas (copas vermelhas), zona rochosa,
    zona húmida (a sul) e prados.
  - **Elementos com função** (cada um com número fixo, para as missões): arbustos com bagas, troncos caídos
    (sólidos), cepos, tocas, formações rochosas, miradouro (marco de pedras no ponto alto), pedras de sal,
    charcos de lama, zonas de terra seca, rodas de cogumelos, locais de descanso com musgo e fetos, árvores
    jovens, prados de erva alta e prados de flores.
  - Protocolo 8 (o mapa mudou: a 0.10 não joga com a 0.9). Testes: 104 (11 novos: cabana, porta, paredes
    com passos grandes, previsão = servidor, nascimentos em 25 mapas, tiros contra a cabana e pela porta,
    lagos e riacho em 15 mapas, todos os elementos em 30 mapas). Rede: teste com 2 janelas (Caçador sai da
    cabana; os dois veem o mesmo mapa). Desempenho (Alta): 178–220 FPS; Baixa: ~300 FPS neste PC.
  - Limitações: as janelas da cabana são de vidro (não se dispara por elas); a câmara de 3.ª pessoa pode
    atravessar as paredes da cabana; os NPCs não evitam a água funda nem a cabana de propósito (encostam-se
    e mudam de destino).

- **v0.11.0 — mini-missões dos Animais** (etapa 3):
  - **20 missões** (`Shared/Missions.cs`), cada uma ligada a um sítio do mapa e a grupos de espécies: beber
    no lago, refrescar-se e pescar no riacho, pastar na erva alta, comer bagas, comer flores, coçar-se numa
    árvore, esfregar a cabeça numa árvore jovem, dormir no local de descanso, marcar território num cepo,
    escavar uma toca, cheirar cogumelos, rebolar na lama, banho de pó, uivar no rochedo, lamber o sal,
    saltar e arranhar troncos caídos, derrubar um ramo seco e vigiar do miradouro.
  - **5 por Animal e por ronda**, sorteadas pelo servidor (só da espécie e só as que existem no mapa) e
    enviadas **só a esse jogador** (o Caçador e os outros não as recebem).
  - **E** faz a missão quando o animal está no sítio certo (aparece "E — …"); **E** outra vez cancela;
    **Tab** (manter) mostra a lista com a distância e a direção de cada sítio. Contador "Missões x/5".
  - O **servidor valida** tudo: missão do jogador, ainda por fazer, uma de cada vez, no sítio certo (mesma
    regra do cliente, com pequena folga para o atraso). Durante a ação o animal **fica parado** (o servidor
    ignora o movimento) e vira-se para o alvo; no fim dá os pontos (**"Pontos por mini-missão"**, 20 por
    omissão, 0–100, nas definições da sala). Cancelar, ser apanhado ou perder a ligação: sem pontos.
  - **Todos veem a ação**: animação do modelo (comer, ataque, coice, salto, cabeça em baixo) mais uma pose
    por código (deitar, rebolar, uivar de cabeça no ar, coçar-se a abanar, saltitar, olhar à volta) e
    efeitos (terra, lama, pó, salpicos, folhas, ramo seco a cair).
  - Protocolo 9 (a 0.11 não joga com a 0.10). Testes: 112 (8 novos: catálogo, todas as missões
    alcançáveis em 20 mapas e 2 tamanhos de animal, longe não conta, missões privadas e só para Animais,
    validação/parado/pontos/sem repetir, cancelar e apanhado sem pontos, 0 pontos, rede a sério com 2
    clientes). Teste com 2 janelas: o Lobo automático cumpriu as 5 missões; o Caçador viu as ações.
  - Limitações: os NPCs ainda não fazem estas ações, por isso um animal a fazer uma missão **pode
    denunciar-se** ao Caçador (é o risco da missão); a animação de "saltar o tronco" é no lugar (não passa
    para o outro lado); a câmara de 3.ª pessoa pode ficar atrás de um tronco durante a ação.

- **v0.12.0 — munições, cão de guarda e rasteira** (etapa 4):
  - **Munições** (ligadas por omissão; nas definições: "Munições limitadas", "Balas no carregador" 1–20,
    "Tempo de recarga" 1–20 s): o servidor conta as balas e recusa tiros sem munições. Recarrega só no
    círculo amarelo dentro da cabana: ao fim de 5 s parado lá dentro fica cheio; sair do círculo recomeça.
    No ecrã do Caçador: balas (▮▮▮▯▯▯ 3/6), barra de recarga e aviso "Sem munições — volta à cabana".
  - **Cão de guarda** (G): o Caçador põe-no onde olha, até 12 m; 1 de cada vez, fica 60 s, espera 90 s
    entre cães. Husky com colete e coleira vermelhos e um círculo vermelho de 12 m no chão (todos veem).
    Quando um Animal (não NPC) entra no círculo, o cão ladra (todos ouvem; som feito por código) e o
    Caçador recebe o aviso "O cão ladrou! Há um Animal na área do cão." — sabe que há alguém ali, mas
    não qual nem onde exatamente (desde a v0.13.2 já não há seta; o servidor nem envia quem foi). O
    mesmo Animal só volta a fazer ladrar 8 s depois. O Animal recebe o aviso "O cão farejou-te!".
  - **Rasteira** (F, Animais): a 2 m e só por trás (60° para cada lado), espera de 20 s. O Caçador leva
    o toque (0,5 s), cai (0,9 s), fica deitado 2,5 s e levanta-se em 1 s: nesse tempo não anda nem
    dispara e a recarga é interrompida. Os outros veem a animação (HitRecieve → Death → Death ao
    contrário); o próprio Caçador vê a câmara cair ao chão e voltar a subir; ouve-se a pancada.
    Não funciona a meio de uma missão nem com o Caçador já no chão.
  - Protocolo 10 (a 0.12 não joga com a 0.11). Testes: 118 (6 novos: 6 balas e depois nada; recarga só no
    círculo e reinicia ao sair; munições ilimitadas e limites das definições; cão a 12 m, um de cada vez,
    ladra para todos, alerta só ao Caçador e ao Animal, 8 s, NPCs não contam, 60 s e 90 s; rasteira só por
    trás e a 2 m, Caçador parado e sem disparar 4,9 s, espera de 20 s, não durante missão; rede a sério com
    2 clientes). Teste com 2 janelas: o Caçador pôs o cão, o cão farejou o Lobo (seta e aviso), o Lobo
    automático passou 3 rasteiras e os dois ecrãs mostraram a queda.
  - Limitações: com as janelas de teste escondidas o relógio do servidor atrasa-se um pouco face ao
    relógio real, e o contador da rasteira no Animal pode dizer "pronta" 1–2 s antes do servidor (o
    servidor recusa e avisa); o cão não se mexe nem persegue; as balas não se veem na espingarda.

- **v0.13.0 — iluminação e hora do dia** (etapa 5):
  - **Hora do dia** nas definições da sala (só o anfitrião, só no lobby): Manhã (8h30, luz suave e
    neblina leve), Meio-dia (13h, sol alto e forte, sombras curtas), Fim de tarde (19h, luz dourada, sol
    baixo e sombras longas, céu de pôr do sol), Noite (23h30, lua azulada, céu estrelado, mais nevoeiro)
    e **Ciclo automático** (omissão): começa às 7h no início da partida e dá a volta completa em
    "Duração do dia" minutos (20 por omissão, 5–60), continuando entre rondas. O dia dura mais do que a
    noite (a noite é ~1/3 do ciclo). As mudanças são graduais (8 momentos-chave interpolados) e a troca
    sol ↔ lua faz-se com a luz apagada no crepúsculo (sem saltos nas sombras).
  - **Sincronização**: o servidor envia o modo e os segundos de ciclo no início e a cada 15 s (e a quem
    volta a ligar-se); cada jogador avança a hora sozinho, por isso todos veem a mesma luz sem tráfego
    extra. Indicador no ecrã: "Fim de tarde · 19:00" por baixo do tempo da ronda.
  - **Iluminação** (`DayLighting`, `Shared/DayCycle.cs`): cor e força do sol/lua, céu, luz ambiente,
    reflexos do céu, nevoeiro com perspetiva aérea e brilho do sol, neblina junto ao chão, exposição e
    estrelas, tudo conforme a hora. Por qualidade: SSAO (sombreado de contacto) e brilho em Média e Alta,
    SSIL (luz refletida) em Alta, sombras com bordas suaves; Baixa fica leve. De noite há um mínimo de
    luz garantido (lua e luz ambiente azulada).
  - Protocolo 11 (a 0.13 não joga com a 0.12). Testes: 125 (7 novos: aspeto de cada hora, dia inteiro
    sem saltos e sempre com luz mínima, ciclo começa de manhã e passa pelas 4 fases, definições, só o
    anfitrião escolhe e só no lobby, ciclo continua e é reenviado, rede a sério com a mesma hora nos 2
    clientes). Teste com 2 janelas: a hora ficou igual nas duas a cada sincronização; capturas de noite e
    fim de tarde numa partida.
  - Desempenho (RTX 5060 Ti, 1600×900, 2 jogos abertos): Alta ~100 FPS, Média 129–156, Baixa ~214. Os
    efeitos novos custam ~15% na Alta; a penumbra "real" das sombras foi retirada por custar mais 15%.
  - Limitações: de noite, um animal parado à sombra das árvores fica escuro (vê-se a silhueta); as luzes
    da cabana não mudam com a hora; o teste antigo de 10 jogadores em rede má falhou 1 vez em 4 por tempo
    (passa sozinho; já era sensível à carga do PC).

- **v0.13.1 — testes finais da atualização** (etapa 6):
  - **Conflitos revistos e corrigidos**: a tecla de falar já não pode ser uma tecla do jogo (W A S D, setas,
    Shift, C, E, F, G, Tab, Esc, F1; volta a V); quem entra a meio da partida passa a ver os cães que já
    estavam postos. Verificado sem alterações: cada ronda começa com carregador cheio, sem cães, sem
    ninguém caído e com missões novas, e o ciclo do dia continua; Animal apanhado não passa rasteiras,
    não faz missões e o cão ignora-o; com 2 Caçadores as balas e os cães são de cada um, os alertas vão para
    os dois e a rasteira só derruba o Caçador que está de costas; quem volta a ligar-se recupera balas, cão,
    missões e hora; definições guardadas por versões antigas recebem os valores novos por omissão; o
    temporizador original (420 s, −30 s, +30 s, máx. 600 s) não mudou.
  - Testes: 131 (6 novos de integração), a bateria completa passou 3 vezes seguidas.
  - **Partida completa com 3 janelas** (3 rondas de 60 s, ciclo do dia, o Caçador roda, uma janela com
    rede má simulada: 150 ms, 5% de perda, ±40 ms): as 3 janelas viram exatamente o mesmo (3 cães, 34
    latidos, 2 rasteiras, 17 sincronizações da hora); a Raposa automática cumpriu 9 missões (180 pontos);
    sem erros. Outra partida com o Caçador a disparar terminou as 3 rondas por captura, também sem erros.
  - Desempenho (da etapa 5): Alta ~100 FPS, Média 129–156, Baixa ~214 com 2 jogos abertos neste PC.
  - Falta: o teste real com amigos em PCs diferentes e com voz verdadeira.

- **v0.13.2 — o cão não revela qual Animal** (pedido do utilizador):
  - Quando um Animal entra na área do cão, o cão ladra (todos ouvem) e o Caçador recebe só "O cão ladrou!
    Há um Animal na área do cão.": sem seta amarela e sem nome. O servidor envia ao Caçador o Animal 0 (não
    diz qual); só o próprio Animal recebe o seu id e o aviso "O cão farejou-te!". Protocolo 12.
  - Testes: 131/131; verificado com 2 janelas (aviso sem seta no ecrã do Caçador).
- **v0.13.3 — trocar de microfone sem bloquear** (um amigo, Windows 10, ficava com o jogo sem responder nas
  definições ao mudar o microfone; não reproduzido neste PC):
  - O microfone só é reiniciado quando a escolha muda. Antes comparava-se com AudioServer.InputDevice, que
    só muda uns instantes depois (o Windows troca em segundo plano) ou nunca, se o microfone guardado já não
    existe: cada mexida numa barra das definições voltava a abrir o microfone. Escolher um microfone
    reiniciava-o duas vezes; agora uma. Microfone guardado que não existe → usa o predefinido do Windows.
  - Registo: o log (%APPDATA%\QuemMuge\logs\godot.log) mostra cada passo ([microfone] dispositivos / a mudar /
    ligado, com tempos) e é escrito logo (flush_stdout_on_print), para se ver onde parou se voltar a bloquear.
  - Diagnóstico --qm-trocar-microfone. Testes 131/131; trocas de 25–70 ms no menu e na sala, sem travagens.
- **v0.13.4 — microfone com mais de 2 canais** (causa real do bloqueio do amigo, encontrada no log dele: 1,9
  milhões de linhas "WASAPI: unsupported channel count in microphone!", 216 MB). O Godot só aceita
  microfones de 1 ou 2 canais (os "Microphone Array" de portátil costumam ter 4) e repete o erro sem parar.
  - Client/Audio/MicGuard.cs: Logger do motor (OS.AddLogger) conta esse erro; o VoiceChat desliga esse
    microfone no frame seguinte (BlockedMicSource) e mostra como resolver: escolher outro microfone ou, no
    Windows, Som → Gravação → Propriedades → Avançadas → formato de 2 canais. O microfone fica marcado como
    mau até ser escolhido outra vez nas definições. Na partida: "Microfone não suportado — escolhe outro nas
    Definições"; ao gravar o som do animal aparece a mesma explicação.
  - Teste novo (132) e simulação --qm-simular-micro-mau (com --qm-abrir-som): bloqueado em 1 frame, outro
    microfone volta a funcionar. Não testado com um microfone de 4 canais verdadeiro (não há neste PC).
- **v0.14.0 — 4 mudanças pedidas** (protocolo 13; não joga com versões anteriores):
  - **Sair do jogo**: botão no menu principal (fecha como a janela: guarda o perfil e fecha o servidor).
  - **NPCs mais vivos**: 22% dos passeios são a correr (e mais longe); de 30 a 70 s, cada NPC pode ir fazer
    uma missão da sua espécie a menos de 25 m (14% das vezes que acaba uma pausa). Chega, fica parado com
    a mesma animação e efeitos que um jogador (ActionStart/ActionEnd com o id do NPC); sem pontos. Se for
    atingido a meio, larga a missão e foge. Os Animais sem ligação não fazem missões. NpcBrain.cs (modos
    ToMission/Acting), MatchMissions.cs (PickNpcMission, NpcMissionTick).
  - **Caçador trancado 8 s**: no início de cada ronda a porta da cabana fica fechada e nem os Caçadores
    passam (WorldMap.HunterDoorLocked, servidor e previsão do cliente); o tempo da ronda corre na mesma
    (valores do temporizador sem alterações). MatchStatus leva DoorLockLeft; o Caçador vê "Estás trancado
    na cabana — a porta abre em N s" e depois "A porta abriu!"; os Animais são avisados no início.
  - **Colisões**: rochas medidas nos modelos — raio 1,40/1,40/1,55 × escala (antes 0,9) e centro deslocado
    como o desenho (a 3.ª rocha está 0,85 m para um lado), também nos tiros. Arbustos: só o miolo é sólido
    (0,45 × escala, antes 0,7): já se passa entre dois arbustos quando há espaço à vista. O mapa muda um
    pouco (a colocação usa as colisões novas).
  - Testes: 136 (4 novos em Phase16ChangesTests). Duas janelas: porta fechada aos 3 s, Caçador cá fora aos
    11 s; as duas janelas viram as mesmas 6 missões de NPCs em 2 min; botão Sair no menu.
### Limitações conhecidas (fase 7)
- Ainda não houve uma partida com PCs diferentes nem com voz real ao microfone: só o utilizador o pode fazer.
- Com perda de pacotes a voz perde blocos (disfarçados pelo amortecedor); não é reenviada, para não atrasar.
- O jogo exportado não é assinado: o Windows mostra um aviso na primeira vez.
- O desempenho só foi medido neste PC (placa dedicada forte).

### Limitações conhecidas (fase 6)
- Baixar "Relva baixa e pedras" só reduz relva curta, trevos, pedras, flores e cogumelos; a relva alta,
  arbustos e fetos (esconderijos) ficam sempre, para ninguém ganhar vantagem. Muda a partir da ronda seguinte.
- O volume de cada jogador é guardado pelo nome (os ids mudam a cada ligação).
- O medidor do microfone continua feito a partir da descrição (falta a imagem de referência).
- O Caçador continua a ser uma figura de formas simples.

### Limitações conhecidas (fase 5)
- Com equipas automáticas TODOS os jogadores têm de gravar antes de começar (o Caçador roda e
  cada um acaba por ser Animal). Com equipas manuais só os Animais.
- Equilíbrio (recarga, 10 pontos/s, tamanho das manadas) por afinar nos testes com amigos (fase 7).

### Limitações conhecidas (fase 4)
- Testado com microfone simulado (som gerado). Ainda falta o teste com um microfone real
  (Windows pode pedir permissão de microfone para o jogo).
- O medidor segue a descrição do documento; será ajustado quando houver a imagem de referência.

### Limitações conhecidas (fase 3)
- Expulsão bane o id da sessão: quem reabrir o jogo recebe id novo e pode voltar a entrar.
- Se o PC que aloja o servidor fechar o jogo, a sala termina (não há migração do servidor).
- O Windows pode pedir autorização da firewall na primeira vez que se aloja.
- Ainda não testado com PCs diferentes (só vários processos no mesmo PC); fica para a fase 7.

### Limitações conhecidas (fase 2)
- O Caçador é uma figura de formas simples (os packs aprovados não têm humano). Pode ser trocado depois.
- A câmara de 3.ª pessoa não desvia de árvores (só do chão); pode atravessar folhagem.

### Por implementar
- Teste real: partida com amigos em PCs diferentes (Radmin VPN/Hamachi/rede local) e voz ao microfone.
  Corrigir o que aparecer nesse teste.

## Publicação

- Repositório público: <https://github.com/marcorgb2-cell/quem-muge> (branch `main`, tags de cada fase).
- Os amigos descarregam em **Releases** (`/releases/latest`). Nova versão: subir a versão, correr
  `Scripts\exportar.cmd`, `git push` com as tags e criar uma Release nova com o `Build\QuemMuge.zip`
  (o zip tem >100 MB: nunca vai para o repositório, só como anexo da Release).

## Como testar

- `Scripts\test.cmd` compila e corre os testes automáticos sem janela (`Scripts\test.cmd Filtro` corre só alguns).
- `Scripts\exportar.cmd` gera `Build\QuemMuge.zip` para enviar aos amigos.
- `Scripts\jogar.cmd` abre o modo de teste (`Scripts\jogar.cmd secundario` abre no 2.º monitor).
  Clicar na janela captura o rato; Esc liberta; Tab escolhe o papel.
