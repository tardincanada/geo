using System.IO;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Planeta
{
    /// <summary>
    /// Liga o VR no projeto (uma vez só, e de novo sem custo a cada executável gerado):
    /// OpenXR como provedor do Windows, iniciar o XR junto com o jogo, perfis dos controles
    /// do Quest (Oculus Touch e Meta Quest Touch Plus/Pro) e entrada "Both" (antiga + nova).
    /// Sem óculos conectados o jogo abre normal no monitor.
    /// Uso: menu Planeta > Ligar VR (OpenXR), ou
    /// Unity.exe -batchmode -quit -projectPath ... -executeMethod Planeta.VrSetup.Run -logFile vr_log.txt
    /// </summary>
    public static class VrSetup
    {
        const string Folder = "Assets/XR";
        const string SettingsPath = Folder + "/XRGeneralSettingsPerBuildTarget.asset";

        static readonly string[] Profiles =
        {
            "OculusTouchControllerProfile",
            "MetaQuestTouchPlusControllerProfile",
            "MetaQuestTouchProControllerProfile",
        };

        [MenuItem("Planeta/Ligar VR (OpenXR)")]
        public static void Run() { Ensure(); }

        /// <summary>Chamado também pelo BuildGame antes de gerar o executável.</summary>
        public static void Ensure()
        {
            const BuildTargetGroup g = BuildTargetGroup.Standalone;

            // 1) XR Plug-in Management: configurações por plataforma
            EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget);
            if (perTarget == null)
            {
                perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(SettingsPath);
                if (perTarget == null)
                {
                    if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "XR");
                    perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(perTarget, SettingsPath);
                }
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
            }
            string perTargetPath = AssetDatabase.GetAssetPath(perTarget);

            var gs = perTarget.SettingsForBuildTarget(g);
            if (gs == null)
            {
                gs = ScriptableObject.CreateInstance<XRGeneralSettings>();
                gs.name = "Standalone Settings";
                perTarget.SetSettingsForBuildTarget(g, gs);
                AssetDatabase.AddObjectToAsset(gs, perTargetPath);
            }
            if (gs.Manager == null)
            {
                var mgr = ScriptableObject.CreateInstance<XRManagerSettings>();
                mgr.name = "Standalone Providers";
                gs.Manager = mgr;
                AssetDatabase.AddObjectToAsset(mgr, perTargetPath);
            }
            gs.InitManagerOnStart = true;

            // 2) OpenXR como provedor
            bool ok = XRPackageMetadataStore.AssignLoader(gs.Manager, typeof(OpenXRLoader).FullName, g);
            Debug.Log("[VrSetup] OpenXR no Windows: " + (ok ? "ligado" : "já estava ligado ou falhou"));
            EditorUtility.SetDirty(gs); EditorUtility.SetDirty(gs.Manager); EditorUtility.SetDirty(perTarget);

            // 3) Perfis dos controles do Quest
            FeatureHelpers.RefreshFeatures(g); // cria as entradas dos perfis se o pacote acabou de ser instalado
            var ox = OpenXRSettings.GetSettingsForBuildTargetGroup(g);
            if (ox == null) Debug.LogWarning("[VrSetup] configurações do OpenXR ainda não existem; rode de novo depois que o Unity terminar de importar.");
            else
            {
                Debug.Log("[VrSetup] perfis de controle disponíveis: " + ox.GetFeatures<OpenXRInteractionFeature>().Length);
                foreach (var f in ox.GetFeatures<OpenXRInteractionFeature>())
                {
                    string n = f.GetType().Name;
                    if (System.Array.IndexOf(Profiles, n) >= 0 && !f.enabled)
                    {
                        f.enabled = true;
                        EditorUtility.SetDirty(f);
                        Debug.Log("[VrSetup] perfil ligado: " + n);
                    }
                }
                foreach (var f in ox.GetFeatures<OpenXRInteractionFeature>())
                    if (f.enabled) Debug.Log("[VrSetup] perfil ativo: " + f.GetType().Name);
                EditorUtility.SetDirty(ox);
            }

            // 4) Entrada: "Both" (o código aceita as duas; o OpenXR pede a nova)
            var ps = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (ps != null && ps.Length > 0)
            {
                var so = new SerializedObject(ps[0]);
                var p = so.FindProperty("activeInputHandler");
                if (p != null && p.intValue != 2)
                {
                    p.intValue = 2;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    Debug.Log("[VrSetup] entrada trocada para Both (vale no próximo início do Unity)");
                }
            }

            // 5) DirectX 11: com o pipeline padrão (built-in), o OpenXR em DirectX 12 desenha só o olho esquerdo, invertido
            var apis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
            if (PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64) || apis.Length == 0 || apis[0] != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
            {
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });
                Debug.Log("[VrSetup] vídeo: DirectX 11");
            }

            AssetDatabase.SaveAssets();
            Debug.Log("[VrSetup] pronto");
        }
    }
}
