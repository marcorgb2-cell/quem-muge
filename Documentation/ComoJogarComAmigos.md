# Como jogar com amigos

O jogo não precisa de nenhum serviço pago. Quem aloja a sala é o "servidor": o PC dele tem de
ficar ligado durante a partida.

## 0. Instalar o jogo

1. Descarregam o **QuemMuge.zip** da versão mais recente:
   <https://github.com/marcorgb2-cell/quem-muge/releases/latest>
   (link direto: <https://github.com/marcorgb2-cell/quem-muge/releases/latest/download/QuemMuge.zip>).
2. Descomprimem-no numa pasta qualquer (ex.: `C:\Jogos\QuemMuge`) e abrem **QuemMuge.exe**.
   Não é preciso instalar mais nada (o .NET vai dentro da pasta `data_QuemMuge_windows_x86_64`, que tem
   de ficar ao lado do .exe).
3. O Windows pode mostrar "O Windows protegeu o PC" (o jogo não é assinado): **Mais informações → Executar mesmo assim**.
4. **Todos têm de ter a mesma versão** (aparece no canto do menu). Com versões diferentes o servidor recusa a entrada.
5. Testem o microfone em **Definições → Som e microfone**: ao falar a barra tem de subir. Se não mexer,
   escolham o microfone certo na lista e confirmem em *Definições do Windows → Privacidade → Microfone* que
   as aplicações podem usar o microfone.
6. Na primeira vez, PCs com placa gráfica integrada começam na qualidade **Baixa**; podem mudar em *Definições → Gráficos*.

## 1. Pôr os PCs na mesma rede

Escolham **uma** destas opções (todos usam a mesma):

| Opção | Notas |
|---|---|
| Mesma casa (Wi-Fi / cabo) | Não é preciso nada. |
| **Radmin VPN** (grátis) | Sem limite prático de pessoas. Um cria uma rede (nome + palavra-passe), os outros entram. |
| Hamachi (grátis) | Máximo de 5 pessoas por rede na versão grátis. |
| ZeroTier (grátis) | Até cerca de 10 dispositivos. |

## 2. Alojar

1. Abre o jogo, escreve o teu nome e o nome da sala.
2. Carrega em **Partida rápida** (predefinições) ou **Partida personalizada**.
3. Da primeira vez, o Windows pode perguntar se o jogo pode usar a rede: **permite em redes privadas**
   (e públicas, se a rede do Hamachi/Radmin aparecer como pública). Sem isso os amigos não conseguem entrar.
4. No lobby aparece o **código da sala** e os endereços do teu PC (ex.: `25.x.x.x` do Hamachi, `26.x.x.x` do Radmin).

## 3. Entrar

- **Lista de salas públicas:** aparece sozinha no menu (atualiza a cada 3 s). Duplo clique para entrar.
- **Código:** escreve o código e carrega em *Entrar*. O jogo procura a sala na rede (serve também para salas privadas).
- **Ligar por IP:** se a procura não encontrar, escreve o IP de quem aloja (ex.: `26.12.34.56`) e o código.
  A porta é 47810 por omissão (se estiver ocupada o servidor usa 47811–47819 e mostra-a no menu).

## Portas usadas

- UDP **47810** (jogo; até 47819 se ocupada)
- UDP **47811** (descoberta de salas na rede)

## Se a ligação falhar a meio

Um corte de rede é detetado em 3 a 10 segundos. O jogo tenta voltar a ligar sozinho durante cerca de 1 minuto e o servidor guarda o lugar
(equipa, espécie, posição). Se o anfitrião da sala sair, a liderança passa para quem está há mais tempo.
Se o PC que aloja o servidor fechar o jogo, a sala termina para todos.
