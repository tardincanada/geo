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

## Oceano (M3, parte 1)

- Correntes de superfície movidas pela tensão do vento observada (NOAA/NCEP, média mensal 1991-2020), com força de Coriolis e costas reais: giros subtropicais e subpolares, Corrente do Golfo, Kuroshio, Agulhas, Corrente do Brasil, correntes equatoriais e a circumpolar antártica surgem da física, sem serem desenhadas à mão.
- A profundidade da termoclina (onde a água quente de cima encontra a fria de baixo) sobe e desce com o vento.
- As correntes carregam calor no modelo de clima: a Europa Ocidental fica mais quente que o Labrador na mesma latitude.
- Camadas novas: **Correntes do oceano** (com partículas animadas seguindo as correntes) e **Profundidade da termoclina**.
- O modelo é genérico: costas, fundo do mar, raio e sentido de rotação do planeta entram como dados. Para outros planetas sem dados de vento, ele usa ventos aproximados que seguem o sentido da rotação.
- A física roda numa thread separada, então o VR não trava mesmo com o tempo acelerado.

Ainda faltam no oceano: salinidade e circulação profunda (AMOC) e o El Niño. A atmosfera (vento, umidade, chuva calculados) vem no M2.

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
| Grip (uma mão) e mover a mão | Arrastar com o mouse | Girar o globo: para os lados gira no eixo, para cima/baixo inclina para ver os polos (no VR o eixo começa em pé) |
| Grip nas duas mãos | Roda do mouse | Aumentar / diminuir |
| A | L | Trocar camada (natural, temperatura, média anual, insolação, albedo, correntes, termoclina) |
| B | Espaço | Pausar |
| Stick direito para os lados | + / - | Velocidade do tempo (1 hora/s até 4 meses/s) |
| X | Tab ou setas cima/baixo | Escolher parâmetro |
| Stick esquerdo para os lados | Setas esquerda/direita | Ajustar o parâmetro |
| Clique no stick direito | F | Iluminação: automática, dia e noite, média do dia, luz total |
| Y | C | Recentralizar o globo à frente (no VR também volta o norte para cima) |
| Stick esquerdo para cima/baixo | | Subir / descer o painel |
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
- `Assets/Planeta/Scripts/OceanModel.cs`: o oceano (correntes e termoclina).
- `Assets/Planeta/Scripts/SimulationRunner.cs`: roda clima e oceano numa thread própria.
- `Assets/Planeta/Scripts/CurrentParticles.cs`: partículas que seguem as correntes.
- O equilíbrio do oceano (12 anos simulados) é calculado no seu PC no primeiro Play (cerca de 1 minuto) e guardado em `%USERPROFILE%\AppData\LocalLow\...\equilibrio`. Se as costas, a rotação ou o vento mudarem, ele é recalculado sozinho.
- `Tools/`: scripts Python que geraram os dados e os protótipos usados para calibrar os modelos (`ocean_prototype.py` usa exatamente o mesmo esquema numérico do `OceanModel.cs`).

## Dados

Relevo, batimetria e espessura de gelo vêm do modelo LITHO1.0 (Pasyanos, Masters, Laske e Ma, 2014, *Journal of Geophysical Research*), distribuído no pacote Python `litho1pt0`, reamostrado para 1°.

A textura do globo (`earth_color.bytes`, cores de relevo e batimetria do ETOPO1, NOAA) e a máscara terra/mar (`earth_mask.bytes`, GSHHS) vêm do pacote Python `basemap-data`. São carregadas em tempo de execução para escapar do limite de 2048 px do importador de texturas do Unity.

## Dados NOAA

Dados reais usados para forçar e calibrar o oceano (marco M3). Todos são refeitos com `python Tools/fetch_noaa.py` (precisa de `numpy` e `netCDF4`; o ETOPO precisa também de `tifffile` e `imagecodecs`). Os downloads ficam em `Tools/noaa_cache/`, fora do git.

**Formato** de cada `Assets/Planeta/Resources/noaa_<nome>.bytes`: 4 bytes ASCII `NOAA`, depois `int32` little-endian W, H, N (camadas) e N×W×H valores little-endian (`float32`; `int16` no ETOPO). A camada k ocupa os valores de k·W·H a (k+1)·W·H. Grade de 1°: centros de célula, linha 0 = 89,5° N, coluna 0 = 179,5° W (igual a `earth_1deg.bytes`). Valor ausente ou terra = NaN.

| Arquivo | Fonte | Camadas (ordem) | Unidade |
| --- | --- | --- | --- |
| `noaa_taux`, `noaa_tauy` | NCEP/NCAR Reanálise 1, médias mensais 1991-2020 (`uflx`, `vflx`), PSL | 12 meses (jan a dez) | N/m², tensão do vento **sobre o oceano**, leste/norte positivos |
| `noaa_precip` | NCEP/NCAR R1 `prate` | 12 meses | m/s de água |
| `noaa_evap` | NCEP/NCAR R1 `lhtfl` ÷ 2,5×10⁶ J/kg ÷ 1000 kg/m³ | 12 meses | m/s de água (positivo = evaporação) |
| `noaa_sst` | NOAA OISST v2.1, climatologia mensal 1991-2020, média de blocos 4×4 de 0,25° | 12 meses | °C |
| `noaa_woa_temp`, `noaa_woa_salt` | World Ocean Atlas 2023, 1°, normal climática 1991-2020 (`decav91C0`), campo analisado | 96 = 12 meses × 8 profundidades; camada = mês·8 + nível; níveis 0, 50, 100, 200, 500, 1000, 2000, 3000 m | °C / salinidade prática (PSS-78) |
| `noaa_etopo` | ETOPO 2022, 60″, média para 1/4° (1440×720; linha 0 = 89,875° N, coluna 0 = 179,875° W) | 2: superfície (topo do gelo), embasamento rochoso | m (int16) |
| `Tools/data/oni.csv` | Índice ONI, CPC/NCEP | uma linha por mês (mês central da média de 3 meses) | °C |

**Convenções e cuidados**

- No NCEP, `uflx`/`vflx` são fluxo de momento positivo para cima (a atmosfera ganha momento). A tensão sobre o oceano é o negativo: `tau = -flx`. O script confere: alísios do Pacífico Norte saem com τx ≈ −0,06 N/m² e os ventos de oeste a 50° S com ≈ +0,17 N/m².
- Os campos do NCEP (vento, chuva e evaporação) foram interpolados bilinearmente da grade gaussiana T62 e **existem também sobre terra**, para não deixar buracos onde a costa do modelo difere da do NCEP. O modelo aplica a própria máscara de mar.
- Os arquivos mensais do WOA23 só vão até 1500 m; 2000 e 3000 m vêm do arquivo da estação que contém o mês (jan-mar, abr-jun, jul-set, out-dez).
- No OISST, a célula de 1° vira NaN quando menos da metade das 16 células de 0,25° é mar.

## Cenários prontos e partidas salvas

**Partidas salvas** (aba **Partidas**): "Salvar a partida agora" grava o planeta inteiro como está (oceano, clima, gelo dos continentes, atmosfera, vegetação, zonas climáticas, relevo editado e parâmetros) em `%USERPROFILE%\AppData\LocalLow\<empresa>\<jogo>\partidas\*.plsav`; a lista abre ou apaga as partidas. Ao sair do jogo a partida é salva sozinha ("Salvamento automático").

**Cenários prontos**: o mesmo arquivo, calculado antes e posto em `Assets/StreamingAssets/cenarios/<cenário>.plsav`, que vai dentro do executável. Com ele, a Terra atual, a rotação invertida e as eras começam na hora, com oceano e atmosfera já equilibrados (sem os ~15 minutos de equilíbrio). Os arquivos não vão para o git (são gerados no PC).

Para (re)fazer **todos** de uma vez (depois de qualquer mudança na física; o jogo ignora os que foram calculados com outra física e calcula na hora, e o `BuildGame` avisa quais estão velhos):

```
"C:\Program Files\Unity\Hub\Editor\6000.3.29f1\Editor\Unity.exe" -batchmode -projectPath C:\experimentos\geo-teste -executeMethod Planeta.BakeScenarios.Run -logFile cenarios_log.txt
```

(ou menu **Planeta > Preparar cenários prontos (todos)**; sem `-nographics` e sem `-quit`, sai sozinho). Cada cenário roda o equilíbrio de sempre, liga a atmosfera, roda mais 3 anos acoplados (`PLANETA_PRESET_ANOS`), grava, e em seguida abre o arquivo como o jogador abriria para conferir que começa na hora. Relatório em `Assets/StreamingAssets/cenarios/relatorio.txt`. `PLANETA_CENARIOS="terra;era:pangeia"` faz só alguns; `PLANETA_SO_CONFERIR=1` só confere os que existem.

A validade é automática: o arquivo guarda a impressão digital do código da física e dos dados de partida (`PhysicsCode`: comentários e espaços não contam) e a configuração do planeta (`StartKey`). Partidas do jogador de outra versão da física abrem assim mesmo, com aviso (o clima se reajusta).

## Validação contra o clima real

`Planeta.Validacao` (menu **Planeta > Validar contra dados reais**, ou em lote) roda a Terra a partir da mesma partida equilibrada do jogo, mede 1 ano e compara com observações da NOAA:

- temperatura do ar sobre a terra (10 mil estações GHCN-M, 1991-2020), temperatura do mar (OISST), gelo marinho (OISST), salinidade da superfície e forma da termoclina tropical (WOA23);
- AMOC a 26,5° N, Corrente da Flórida, Bering, passagem da Indonésia, extensão do gelo em março e setembro, temperatura média global;
- passagens que devem estar abertas ou fechadas (Panamá, Suez, Gibraltar, Bering, Drake, Malaca, Dinamarca, Bab-el-Mandeb, Flórida);
- serrilhado de malha na termoclina e na salinidade.

Ela acha sozinha as manchas de erro (células vizinhas com o mesmo erro acima de um limite), dá nome à região e grava um ranking em `Validacao/ultimo/relatorio.md` (mais `relatorio.json`, `metricas.tsv` e mapas de erro em PNG), comparando com a validação anterior.

```
"C:\Program Files\Unity\Hub\Editor\6000.3.29f1\Editor\Unity.exe" -batchmode -nographics -projectPath C:\experimentos\geo-val -executeMethod Planeta.Validacao.Run -quit -logFile val.log
```

No Claude Code, o agente **validador-clima** (`.claude/agents/validador-clima.md`) faz tudo isso no PC, vigia a GPU e explica as maiores discrepâncias com hipóteses de causa, sem mexer na física. As observações extras vêm de `python Tools/fetch_validacao.py`.
