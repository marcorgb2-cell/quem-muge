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
  - sons de cobertura dos NPCs nos desafios: desligado por agora;
  - jogadores Animais usam o mesmo modelo, animações e velocidades dos NPCs da sua espécie.

## Pendente do utilizador

- Confirmar se o PC tem microfone (até lá: testes com áudio simulado).
- Imagem de referência do medidor de microfone (necessária na Fase 4).

## Fases

| Fase | Estado |
|---|---|
| 1. Planeamento | ✅ Concluída e aprovada |
| 2. Base do jogo | ✅ Concluída (2026-12-09, 21 testes) — à espera de aprovação para a fase 3 |
| 3. Multiplayer | ⏳ Por fazer |
| 4. Áudio | ⏳ Por fazer |
| 5. Mecânicas | ⏳ Por fazer |
| 6. Interface | ⏳ Por fazer |
| 7. Testes | ⏳ Por fazer |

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

### Limitações conhecidas (fase 2)
- O Caçador é uma figura de formas simples (os packs aprovados não têm humano). Pode ser trocado depois.
- A câmara de 3.ª pessoa não desvia de árvores (só do chão); pode atravessar folhagem.
- As figuras do mostruário estão paradas: os NPCs com comportamento chegam na fase 5.
- A previsão corrige de imediato (sem suavização visual); a suavização entra com a rede real na fase 3.

### Por implementar
- Fases 3 a 7 (salas, rede, voz, mecânicas, interface, testes com vários jogadores).

## Como testar

- `Scripts\test.cmd` compila e corre os testes automáticos sem janela (`Scripts\test.cmd Filtro` corre só alguns).
- `Scripts\jogar.cmd` abre o modo de teste (`Scripts\jogar.cmd secundario` abre no 2.º monitor).
  Clicar na janela captura o rato; Esc liberta; Tab escolhe o papel.
