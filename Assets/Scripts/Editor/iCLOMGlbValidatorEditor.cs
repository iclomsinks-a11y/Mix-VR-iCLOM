#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace iCLOM.MixVR.EditorTools
{
    /// <summary>
    /// Utilidad de Editor para:
    /// 1) Sincronizar automáticamente Assets/Models/GLB FULL ASSEMBLY RC35 2022 hacia StreamingAssets antes de compilar iOS/Android
    ///    y generar assembly_manifest.json excluyendo countertop 2020piece1 y countertop 2020piece 2.
    /// 2) Auditar en 1 clic las piezas del ensamblaje (2020sink, Sheet V 1.0, Sheet V 2.0, Faucet, Crank_Left, Crank_Right).
    /// </summary>
    public class iCLOMGlbValidatorEditor : IPreprocessBuildWithReport
    {
        [Serializable]
        private class ManifestPayload
        {
            public string[] files;
        }

        private const string AssemblySourceFolder = "Assets/Models/GLB FULL ASSEMBLY RC35 2022";
        private const string AssemblyStreamingFolder = "Assets/StreamingAssets/Models/GLB FULL ASSEMBLY RC35 2022";

        private static readonly string[] ExcludedCountertops =
        {
            "countertop 2020piece1",
            "countertop 2020piece 2",
            "countertop_2020piece1",
            "countertop_2020piece_2",
            "countertop 2022piece1",
            "countertop 2022piece 2",
            "encimera_con_mueble"
        };

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            SyncAssemblyFolderToStreamingAssets();
        }

        [MenuItem("iCLOM/1. Sincronizar GLB FULL ASSEMBLY RC35 2022 hacia StreamingAssets (iOS & Android)")]
        public static void SyncAssemblyFolderToStreamingAssets()
        {
            if (!Directory.Exists(AssemblySourceFolder))
            {
                Debug.LogWarning($"[iCLOM Build] No se encontró la carpeta {AssemblySourceFolder}.");
                return;
            }

            if (!Directory.Exists(AssemblyStreamingFolder))
            {
                Directory.CreateDirectory(AssemblyStreamingFolder);
            }

            string[] glbFiles = Directory.GetFiles(AssemblySourceFolder, "*.glb", SearchOption.TopDirectoryOnly);
            Array.Sort(glbFiles, StringComparer.OrdinalIgnoreCase);

            List<string> includedFileNames = new List<string>(glbFiles.Length);
            int excludedCount = 0;

            for (int i = 0; i < glbFiles.Length; i++)
            {
                string fileName = Path.GetFileName(glbFiles[i]);
                string baseName = Path.GetFileNameWithoutExtension(fileName);

                if (IsExcluded(baseName))
                {
                    excludedCount++;
                    string staleTarget = Path.Combine(AssemblyStreamingFolder, fileName);
                    if (File.Exists(staleTarget))
                    {
                        File.Delete(staleTarget);
                    }
                    continue;
                }

                File.Copy(glbFiles[i], Path.Combine(AssemblyStreamingFolder, fileName), true);
                includedFileNames.Add(fileName);
            }

            ManifestPayload manifest = new ManifestPayload { files = includedFileNames.ToArray() };
            string json = JsonUtility.ToJson(manifest, true);
            File.WriteAllText(Path.Combine(AssemblySourceFolder, "assembly_manifest.json"), json);
            File.WriteAllText(Path.Combine(AssemblyStreamingFolder, "assembly_manifest.json"), json);

            AssetDatabase.Refresh();
            Debug.Log($"[iCLOM Build] Sincronizadas {includedFileNames.Count} piezas GLB en StreamingAssets ({excludedCount} piezas de countertop excluidas por regla de arquitectura).");
        }

        [MenuItem("iCLOM/2. Auditar Ensamblaje GLB FULL ASSEMBLY RC35 2022 y Pieza 2020sink")]
        public static async void AuditModularAssemblyAndSink()
        {
            GameObject tempHost = new GameObject("__TEMP_iCLOM_ASSEMBLY_AUDIT__");
            try
            {
                iCLOMAssemblyLoader loader = tempHost.AddComponent<iCLOMAssemblyLoader>();
                bool ok = await loader.LoadFullAssemblyAsync(tempHost.transform);
                if (!ok || loader.AssemblyRoot == null)
                {
                    Debug.LogError("[iCLOM Auditor] No se pudo cargar el ensamblaje desde Assets/Models/GLB FULL ASSEMBLY RC35 2022.");
                    return;
                }

                Transform root = loader.AssemblyRoot;
                CheckNode(root, "2020sink (Bajo encimera -40 mm)", new[] { "2020sink", "2020Sink" });
                CheckNode(root, "Sheet V 1.0 (Sheet_V1)", new[] { "Sheet_V1", "Sheet V1.0", "DOOR_PIVOT", "StoneChassis", "4+3 iCLOM stone chassis" });
                CheckNode(root, "Sheet V 2.0 (Sheet_V2)", new[] { "Sheet_V2", "SheetV2", "Sheet for 5mm frame V2.0", "v2.0sheet" });
                CheckNode(root, "Faucet (Caño giratorio)", new[] { "Faucet", "SPOUT_PIVOT", "SS+2 faucet", "2022 faucet", "2026_faucet_assembly" });
                CheckNode(root, "Crank_Left (Manilla izquierda)", new[] { "Crank_Left", "LEFT_LEVER_PIVOT", "left crank" });
                CheckNode(root, "Crank_Right (Manilla derecha)", new[] { "Crank_Right", "RIGHT_LEVER_PIVOT", "right_crank", "right crank" });

                // Verificación de que no quedó ningún countertop infiltrado
                Transform leakedCountertop = FindAnyToken(root, new[] { "countertop 2020piece1", "countertop 2020piece 2", "countertop 2022piece" });
                if (leakedCountertop == null)
                {
                    Debug.Log("[iCLOM Auditor] REGLA DE EXCLUSIÓN OK -> 0 piezas 'countertop' presentes en el ensamblaje cargado.");
                }
                else
                {
                    Debug.LogError($"[iCLOM Auditor] ERROR -> Se detectó nodo de countertop no excluido: {leakedCountertop.name}");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempHost);
            }
        }

        private static bool IsExcluded(string name)
        {
            string norm = name.Replace('_', ' ');
            for (int i = 0; i < ExcludedCountertops.Length; i++)
            {
                if (norm.IndexOf(ExcludedCountertops[i].Replace('_', ' '), StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static void CheckNode(Transform root, string label, string[] tokens)
        {
            Transform found = FindAnyToken(root, tokens);
            if (found != null)
            {
                Debug.Log($"[iCLOM Auditor] OK -> {label} encontrado en '{found.name}' | PosLocal: {found.localPosition}");
            }
            else
            {
                Debug.LogWarning($"[iCLOM Auditor] AVISO -> No se localizó '{label}'. Verifique nombres en GLB FULL ASSEMBLY RC35 2022.");
            }
        }

        private static Transform FindAnyToken(Transform parent, string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (parent.name.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return parent;
                }
            }

            for (int c = 0; c < parent.childCount; c++)
            {
                Transform res = FindAnyToken(parent.GetChild(c), tokens);
                if (res != null)
                {
                    return res;
                }
            }

            return null;
        }
    }
}
#endif
