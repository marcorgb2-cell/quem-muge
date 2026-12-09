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
| 2. Base do jogo | 🔨 Em curso |
| 3. Multiplayer | ⏳ Por fazer |
| 4. Áudio | ⏳ Por fazer |
| 5. Mecânicas | ⏳ Por fazer |
| 6. Interface | ⏳ Por fazer |
| 7. Testes | ⏳ Por fazer |

## Funcionalidades

### Concluídas
- Configurações da sala (`Shared/MatchSettings.cs`): todos os campos da secção 10, predefinições do
  documento (420 s / 600 s / −30 / +30), correção de valores inválidos vindos da rede, JSON. 5 testes.

### Em desenvolvimento (Fase 2)
- Cenário 3D, modelos dos animais, movimento, câmaras de 1.ª e 3.ª pessoa, servidor local mínimo.

### Por implementar
- Tudo o resto das secções 2–12 (ver fases).

## Como testar

`Scripts\test.cmd` compila e corre os testes automáticos sem janela (`Scripts\test.cmd Filtro` corre só alguns).
