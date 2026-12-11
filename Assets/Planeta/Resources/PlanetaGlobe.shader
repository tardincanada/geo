// Globo: cor do relevo + neve/gelo + camada de dados + iluminação do Sol + borda de atmosfera.
// Pipeline embutido (Built-in), compatível com VR Single Pass Instanced.
Shader "Planeta/Globe"
{
    Properties
    {
        _BaseTex ("Relevo", 2D) = "white" {}
        _SimTex ("Simulação", 2D) = "black" {}
        _Layer ("Camada", Float) = 0
        _ShadeMode ("Iluminação (0 instantânea, 1 média diária, 2 total)", Float) = 0
        _SunDir ("Direção do Sol (espaço do objeto)", Vector) = (1,0,0,0)
        _KoppenTex ("Zonas de Köppen", 2D) = "black" {}
        _SurfA ("Superfície vista do espaço (mês A)", 2D) = "black" {}
        _SurfB ("Superfície vista do espaço (mês B)", 2D) = "black" {}
        _SurfBlend ("Mistura A-B", Float) = 0
        _SurfReady ("Imagens carregadas", Float) = 0
        _EditTex ("Relevo editado (hipsométrico)", 2D) = "black" {}
        _EditMask ("Onde houve edição", 2D) = "black" {}
        _NatTex ("Relevo editado (cores da imagem)", 2D) = "black" {}
        _EditView ("Modo de edição do relevo", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _BaseTex;
            sampler2D _SimTex;
            float _Layer;
            float _ShadeMode;
            float4 _SunDir;
            sampler2D _KoppenTex;
            sampler2D _SurfA;
            sampler2D _SurfB;
            float _SurfBlend;
            float _SurfReady;
            sampler2D _EditTex;
            sampler2D _EditMask;
            sampler2D _NatTex;
            float _EditView;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 nObj : TEXCOORD1;
                float3 viewObj : TEXCOORD2;
                float3 sphereN : TEXCOORD3;   // normal da esfera lisa (sem relevo), para a borda de atmosfera
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.nObj = v.normal;
                o.viewObj = ObjSpaceViewDir(v.vertex);
                o.sphereN = v.vertex.xyz;
                return o;
            }

            // Paletas: t em 0..1
            float3 rampTemperature(float t)
            {
                // roxo -> azul -> ciano -> branco (0 °C no meio) -> amarelo -> laranja -> vermelho
                float3 c0 = float3(0.35, 0.10, 0.55);
                float3 c1 = float3(0.10, 0.30, 0.85);
                float3 c2 = float3(0.45, 0.80, 0.95);
                float3 c3 = float3(0.97, 0.97, 0.97);
                float3 c4 = float3(1.00, 0.85, 0.35);
                float3 c5 = float3(0.95, 0.45, 0.15);
                float3 c6 = float3(0.70, 0.08, 0.10);
                float s = saturate(t) * 6.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                if (s < 3) return lerp(c2, c3, s - 2);
                if (s < 4) return lerp(c3, c4, s - 3);
                if (s < 5) return lerp(c4, c5, s - 4);
                return lerp(c5, c6, s - 5);
            }

            float3 rampSun(float t)
            {
                float3 c0 = float3(0.05, 0.03, 0.15);
                float3 c1 = float3(0.65, 0.15, 0.30);
                float3 c2 = float3(1.00, 0.55, 0.10);
                float3 c3 = float3(1.00, 0.95, 0.60);
                float s = saturate(t) * 3.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                return lerp(c2, c3, s - 2);
            }

            float3 rampCurrent(float t)
            {
                // parado = azul-marinho, rápido = ciano e branco
                float3 c0 = float3(0.02, 0.05, 0.15);
                float3 c1 = float3(0.05, 0.35, 0.60);
                float3 c2 = float3(0.30, 0.85, 0.95);
                float3 c3 = float3(1.00, 1.00, 1.00);
                float s = saturate(t) * 3.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                return lerp(c2, c3, s - 2);
            }

            float3 rampThermocline(float t)
            {
                // rasa (água fria perto da superfície) = azul, funda (água quente acumulada) = vermelho
                float3 c0 = float3(0.10, 0.25, 0.75);
                float3 c1 = float3(0.92, 0.92, 0.92);
                float3 c2 = float3(0.80, 0.15, 0.20);
                float s = saturate(t) * 2.0;
                if (s < 1) return lerp(c0, c1, s);
                return lerp(c1, c2, s - 1);
            }

            float3 rampSalt(float t)
            {
                // doce = verde-azulado, médio = branco, salgado = laranja
                float3 c0 = float3(0.10, 0.45, 0.40);
                float3 c1 = float3(0.92, 0.92, 0.88);
                float3 c2 = float3(0.90, 0.45, 0.10);
                float s = saturate(t) * 2.0;
                if (s < 1) return lerp(c0, c1, s);
                return lerp(c1, c2, s - 1);
            }

            float3 rampDensity(float t)
            {
                // leve = amarelo-claro, denso = azul-escuro
                float3 c0 = float3(0.95, 0.90, 0.55);
                float3 c1 = float3(0.30, 0.65, 0.75);
                float3 c2 = float3(0.08, 0.12, 0.45);
                float s = saturate(t) * 2.0;
                if (s < 1) return lerp(c0, c1, s);
                return lerp(c1, c2, s - 1);
            }

            float3 rampHumidity(float t)
            {
                // seco = bege, médio = verde, saturado = azul
                float3 c0 = float3(0.85, 0.72, 0.45);
                float3 c1 = float3(0.45, 0.75, 0.40);
                float3 c2 = float3(0.15, 0.35, 0.85);
                float s = saturate(t) * 2.0;
                if (s < 1) return lerp(c0, c1, s);
                return lerp(c1, c2, s - 1);
            }

            float3 rampWater(float t)
            {
                // pouca água = branco, muita = azul-escuro e roxo
                float3 c0 = float3(0.95, 0.95, 0.92);
                float3 c1 = float3(0.40, 0.70, 0.95);
                float3 c2 = float3(0.10, 0.25, 0.75);
                float3 c3 = float3(0.35, 0.10, 0.50);
                float s = saturate(t) * 3.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                return lerp(c2, c3, s - 2);
            }

            float3 rampWind(float t)
            {
                // calmo = azul-acinzentado, moderado = verde e amarelo, forte = vermelho e magenta
                float3 c0 = float3(0.20, 0.25, 0.45);
                float3 c1 = float3(0.15, 0.55, 0.75);
                float3 c2 = float3(0.35, 0.80, 0.45);
                float3 c3 = float3(0.98, 0.85, 0.25);
                float3 c4 = float3(0.90, 0.30, 0.15);
                float3 c5 = float3(0.75, 0.15, 0.60);
                float s = saturate(t) * 5.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                if (s < 3) return lerp(c2, c3, s - 2);
                if (s < 4) return lerp(c3, c4, s - 3);
                return lerp(c4, c5, s - 4);
            }

            float3 rampRange(float t)
            {
                // pouca diferença no ano = verde-azulado claro, muita = laranja, vermelho e roxo
                float3 c0 = float3(0.25, 0.55, 0.65);
                float3 c1 = float3(0.85, 0.92, 0.80);
                float3 c2 = float3(0.98, 0.80, 0.35);
                float3 c3 = float3(0.88, 0.35, 0.15);
                float3 c4 = float3(0.45, 0.08, 0.35);
                float s = saturate(t) * 4.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                if (s < 3) return lerp(c2, c3, s - 2);
                return lerp(c3, c4, s - 3);
            }

            float3 rampPressure(float t)
            {
                // baixa = azul e roxo, 1013 hPa = branco, alta = laranja e vermelho
                float3 c0 = float3(0.35, 0.15, 0.55);
                float3 c1 = float3(0.20, 0.45, 0.85);
                float3 c2 = float3(0.95, 0.95, 0.95);
                float3 c3 = float3(0.98, 0.65, 0.30);
                float3 c4 = float3(0.75, 0.12, 0.12);
                float s = saturate(t) * 4.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                if (s < 3) return lerp(c2, c3, s - 2);
                return lerp(c3, c4, s - 3);
            }

            float3 rampPrecip(float t)
            {
                // seco = marrom, médio = verde, muito = azul e roxo
                float3 c0 = float3(0.55, 0.38, 0.20);
                float3 c1 = float3(0.92, 0.85, 0.55);
                float3 c2 = float3(0.40, 0.75, 0.35);
                float3 c3 = float3(0.15, 0.55, 0.80);
                float3 c4 = float3(0.12, 0.20, 0.65);
                float3 c5 = float3(0.45, 0.12, 0.55);
                float s = saturate(t) * 5.0;
                if (s < 1) return lerp(c0, c1, s);
                if (s < 2) return lerp(c1, c2, s - 1);
                if (s < 3) return lerp(c2, c3, s - 2);
                if (s < 4) return lerp(c3, c4, s - 3);
                return lerp(c4, c5, s - 4);
            }

            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n = normalize(i.nObj);
                float3 v = normalize(i.viewObj);
                float3 sunDir = normalize(_SunDir.xyz);

                float4 baseS = tex2D(_BaseTex, i.uv);   // rgb = relevo, a = terra (1) ou mar (0)
                // relevo editado pelo jogador: no modo de edição, o mapa hipsométrico no globo todo;
                // fora dele, só onde houve edição (a imagem de alta resolução não conhece o relevo novo)
                if (_EditView > 0.5) baseS = tex2D(_EditTex, i.uv);
                else
                {
                    float editW = tex2D(_EditMask, i.uv).r;
                    if (editW > 0) baseS = lerp(baseS, tex2D(_NatTex, i.uv), editW);
                }
                float4 sim = tex2D(_SimTex, i.uv);     // r = camada (0..1), g = neve na terra, b = insolação diária, a = gelo no mar
                int layer = (int)round(_Layer);
                // camadas de dados reais fixos: a neve e o gelo simulados não entram
                float frozen = (layer == 13 || layer == 14) ? 0 : lerp(sim.a, sim.g, baseS.a);

                float3 col = lerp(baseS.rgb, float3(0.93, 0.95, 0.98), saturate(frozen) * 0.9);
                // manto de gelo que derreteu (g < 0): rocha exposta por cima do gelo da imagem
                if (layer != 13 && layer != 14 && sim.g < 0) col = lerp(col, float3(0.42, 0.38, 0.32), saturate(-sim.g) * baseS.a * 0.9);

                float ocean = 1 - baseS.a;
                if (layer == 1 || layer == 2) col = lerp(col, rampTemperature(sim.r), 0.85);
                else if (layer == 3) col = lerp(col, rampSun(sim.r), 0.9);
                else if (layer == 4) col = lerp(col, sim.rrr, 0.9);
                else if (layer == 5) col = lerp(col, rampCurrent(sim.r), 0.9 * (1 - baseS.a));
                else if (layer == 6) col = lerp(col, rampThermocline(sim.r), 0.9 * ocean);
                else if (layer == 7) col = lerp(col, rampSalt(sim.r), 0.9 * ocean);
                else if (layer == 9) col = lerp(col, rampTemperature(sim.r), 0.85 * ocean);
                else if (layer == 10) col = lerp(col, rampTemperature(sim.r), 0.85);
                else if (layer == 11 && sim.r >= 0) col = lerp(col, rampHumidity(sim.r), 0.85);
                else if (layer == 12 && sim.r >= 0) col = lerp(col, rampWater(sim.r), 0.85);
                else if (layer == 17 && sim.r >= 0) col = lerp(col, rampWind(sim.r), 0.8);
                else if (layer == 18 && sim.r >= 0) col = lerp(col, rampRange(sim.r), 0.85);
                else if (layer == 19 && sim.r >= 0) col = lerp(col, rampPressure(sim.r), 0.85);
                else if ((layer == 20 || layer == 21) && sim.r >= 0) col = lerp(col, rampPrecip(sim.r), 0.85);
                else if (layer == 13)
                {
                    float4 k = tex2D(_KoppenTex, i.uv);   // a = 1 em terra classificada
                    col = lerp(col * 0.55, k.rgb / max(k.a, 1e-3), 0.95 * saturate(k.a));
                }
                else if (layer == 14 && _SurfReady > 0.5)
                {
                    col = lerp(tex2D(_SurfA, i.uv).rgb, tex2D(_SurfB, i.uv).rgb, _SurfBlend);
                }
                else if (layer == 8)
                {
                    float3 d = sim.r > 1.0 ? lerp(float3(1.0, 0.3, 0.8), float3(1.0, 1.0, 1.0), saturate(sim.r - 1.05)) : rampDensity(sim.r);
                    col = lerp(col, d, 0.9 * ocean);
                }

                float shade = 1.0;
                float daylight = 1.0;
                if (_ShadeMode < 0.5)
                {
                    float l = dot(n, sunDir);
                    daylight = smoothstep(-0.08, 0.15, l);
                    shade = 0.12 + 0.88 * (0.35 * daylight + 0.65 * saturate(l));
                }
                else if (_ShadeMode < 1.5)
                {
                    daylight = saturate(sim.b * 1.4);
                    shade = 0.2 + 0.8 * daylight;
                }

                // borda pela esfera lisa: encostas íngremes do relevo exagerado não ganham brilho azul
                float rim = pow(1.0 - saturate(dot(normalize(i.sphereN), v)), 3.0);
                float3 atmosphere = float3(0.35, 0.6, 1.0) * rim * (0.25 + 0.75 * daylight) * 0.8;

                return fixed4(col * shade + atmosphere, 1);
            }
            ENDCG
        }
    }
}
