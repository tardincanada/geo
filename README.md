# Simulador climático planetário em VR

Um globo da Terra flutuando no espaço, com o clima simulado em tempo real. Roda no PC (Unity 6) e aparece no Meta Quest 3 por Air Link, cabo Link ou Virtual Desktop.

Plano completo do projeto (arquitetura e marcos M1 a M6): https://claude.ai/artifact/3tMujWSXUaYyJMuaBfk85T

## O que já funciona (marco M1)

- Textura da Terra com cerca de 7 km por pixel (relevo e fundo do mar do ETOPO1) e costas nítidas; relevo da malha exagerado 30 vezes.
- Órbita com inclinação do eixo, excentricidade e periélio: as estações do ano saem da geometria, não de tabela.
- Balanço de energia em cada célula de 2°: insolação, albedo, radiação de onda longa, efeito estufa do CO2 e transporte de calor entre latitudes e entre terra e mar.
- Oceano com mais inércia térmica que os continentes, neve sazonal, gelo marinho e calotas, que aumentam o albedo.
- Camadas: natural, temperatura agora, temperatura média do ano, insolação e albedo.
- Parâmetros editáveis durante a simulação: inclinação do eixo, CO2, constante solar e excentricidade.

Ainda não há vento, umidade, chuva nem correntes oceânicas: entram no M2 e no M3.

## Como abrir

1. Instale o **Unity Hub** e o **Unity 6.3 LTS (6000.3.29f1)**. Evite a 6000.0.40f1: ela tem alerta de segurança (CVE-2025-59489).
2. Baixe este repositório (Code > Download ZIP, ou `git clone`).
3. No Unity Hub: **Add > Add project from disk** e escolha a pasta do repositório. O projeto está marcado para a 6000.3.29f1.
4. Para não perder o estado ao atualizar o código, em **Edit > Preferences > General > Script Changes While Playing** escolha **Recompile After Finished Playing**.
5. Com o projeto aberto, crie uma cena vazia (**File > New Scene > Basic**), salve como `Assets/Main.unity` e aperte **Play**. O globo aparece sozinho; dá para testar no monitor antes de ir para o VR.

## Como ligar o VR (uma vez só)

1. **Edit > Project Settings > XR Plug-in Management**. Se aparecer o botão, clique em **Install XR Plugin Management**.
2. Na aba do Windows (ícone de monitor), marque **OpenXR**. O Unity instala o pacote e pode perguntar sobre o novo sistema de entrada: responda **Yes** e deixe ele reiniciar.
3. Em **XR Plug-in Management > OpenXR**, na lista **Enabled Interaction Profiles**, clique em **+** e adicione **Oculus Touch Controller Profile** (e também **Meta Quest Touch Plus Controller Profile**, se aparecer).
4. No PC, abra o app **Meta Horizon Link** (antigo Oculus) e em **Settings > General** defina como **OpenXR Runtime ativo**.
5. No Quest 3, ligue o **Air Link** (Configurações rápidas > Link). Se usar o Virtual Desktop, abra o modo VR dele; o Unity usa o runtime OpenXR ativo.
6. Aperte **Play** no Unity. O globo aparece à sua frente, um pouco abaixo da altura dos olhos.

## Controles

| VR (Quest) | Desktop | Ação |
| --- | --- | --- |
| Grip (uma mão) | Arrastar com o mouse | Girar o globo |
| Grip nas duas mãos | Roda do mouse | Aumentar / diminuir |
| A | L | Trocar camada |
| B | Espaço | Pausar |
| Stick direito para os lados | + / - | Velocidade do tempo (1 hora/s até 4 meses/s) |
| X | Tab ou setas cima/baixo | Escolher parâmetro |
| Stick esquerdo para os lados | Setas esquerda/direita | Ajustar o parâmetro |
| Clique no stick direito | F | Iluminação: automática, dia e noite, média do dia, luz total |
| Y | C | Recentralizar o globo à frente |
| Clique no stick esquerdo | R | Voltar à Terra atual |

Ao abrir, o modelo roda 6 anos simulados em segundo plano para equilibrar o clima (alguns segundos).

## Como testar o M1

- Em velocidade de 15 dias/s, a neve avança sobre a América do Norte e a Sibéria no inverno e recua no verão.
- Camada **Temperatura média do ano** (depois do primeiro ano): cerca de 28 °C no equador, 5 °C perto de 50° N e bem abaixo de zero nas calotas.
- Inclinação em 0°: as estações desaparecem. Inclinação acima de 50°: os polos recebem mais sol no verão que o equador e os invernos ficam extremos.
- CO2 alto (ex.: 2000 ppm) aquece e derrete a neve; constante solar baixa pode levar a Terra bola de neve.

## Estrutura

- `Assets/Planeta/Scripts/ClimateModel.cs`: o modelo físico (órbita, insolação, balanço de energia, gelo).
- `Assets/Planeta/Scripts/GlobeRenderer.cs`: malha do globo, textura do relevo e camadas.
- `Assets/Planeta/Scripts/SimulationController.cs`: monta a cena, avança o tempo, painel e controles.
- `Assets/Planeta/Scripts/AppInput.cs`: controles do Quest e teclado/mouse.
- `Assets/Planeta/Resources/`: shaders e os dados da Terra (`earth_1deg.bytes`).
- `Tools/`: scripts Python que geraram a grade da Terra e o protótipo usado para calibrar o modelo.

## Dados

Relevo, batimetria e espessura de gelo vêm do modelo LITHO1.0 (Pasyanos, Masters, Laske e Ma, 2014, *Journal of Geophysical Research*), distribuído no pacote Python `litho1pt0`, reamostrado para 1°.

A textura do globo (`earth_color.bytes`, cores de relevo e batimetria do ETOPO1, NOAA) e a máscara terra/mar (`earth_mask.bytes`, GSHHS) vêm do pacote Python `basemap-data`. São carregadas em tempo de execução para escapar do limite de 2048 px do importador de texturas do Unity.
