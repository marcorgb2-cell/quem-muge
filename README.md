# Quem Muge?

Jogo multiplayer 3D para jogar com amigos: os **Animais** escondem-se no meio de manadas de NPCs que
fazem os sons gravados pelos próprios jogadores, e o **Caçador** tem de descobrir quem são os jogadores
verdadeiros. Voz por proximidade, desafios de som e rondas em que o Caçador muda.

## Descarregar e jogar (Windows)

1. Vai a **[Releases](../../releases/latest)** e descarrega o `QuemMuge.zip`.
2. Descomprime numa pasta e abre o `QuemMuge.exe` (não é preciso instalar nada).
3. Se o Windows mostrar "O Windows protegeu o PC": **Mais informações → Executar mesmo assim**.

Como ligar os PCs (rede de casa, Radmin VPN, Hamachi…), alojar e entrar numa sala:
[Documentation/ComoJogarComAmigos.md](Documentation/ComoJogarComAmigos.md).

Todos os jogadores têm de usar a **mesma versão**.

## Para quem quer mexer no código

- Godot 4.7.2 .NET (C#). Projeto em `Source/`.
- `Scripts\test.cmd` corre os testes automáticos; `Scripts\exportar.cmd` gera `Build\QuemMuge.zip`
  (precisa do Godot .NET em `Tools\Godot`, que não está no repositório).
- Estado e decisões: [Documentation/EstadoDesenvolvimento.md](Documentation/EstadoDesenvolvimento.md).

## Licenças dos recursos

- Modelos de animais e natureza: Quaternius, CC0 (ver `Source/Assets/*/LICENSE.txt`).
- Caçador: "Adventurer" da Quaternius (Ultimate Modular Men), CC0 — `Source/Assets/Characters/LICENSE.txt`.
- Macaco: tomk (OpenGameArt), CC0 — `Source/Assets/Animals/Monkey/LICENSE.txt`.
- Lirili Larila: Szymczakgame (MakerWorld), indicado como CC0 — `Source/Assets/Animals/Lirili/LICENSE.txt` (preparado por `Tools/Lirili`).
- Textura do chão: Grass001 do ambientCG, CC0 — `Source/Assets/Ground/LICENSE.txt`.
- Som ambiente: "Birds and Wind - Ambient" de Spring Spring (OpenGameArt), CC0 — `Source/Assets/Sound/LICENSE.txt`.
- Voz: Concentus (Opus em C#), BSD-3-Clause.
