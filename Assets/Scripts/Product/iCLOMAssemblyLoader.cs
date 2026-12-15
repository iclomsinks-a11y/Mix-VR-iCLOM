using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;
using UnityEngine.Networking;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Cargador modular asíncrono basado en glTFast para el ensamblaje completo de piezas .glb
    /// ubicado en Assets/Models/GLB FULL ASSEMBLY RC35 2022/ (y StreamingAssets en compilaciones iOS / Android).
    /// Instancia todas las piezas en sus coordenadas de origen (0,0,0) bajo un nodo raíz común,
    /// EXCLUYENDO estrictamente countertop 2020piece1 y countertop 2020piece 2 (tanto por archivo como por nodo interno).
    /// </summary>
    public class iCLOMAssemblyLoader : MonoBehaviour
    {
        [Serializable]
        private class AssemblyManifestData
        {
            public string[] files;
        }

        [Header("Rutas de la Carpeta de Ensamblaje GLB")]
        [Tooltip("Ruta relativa en el proyecto para carga directa desde Assets/Models en Unity Editor.")]
        [SerializeField] private string editorAssemblyFolderRelativePath = "Assets/Models/GLB FULL ASSEMBLY RC35 2022";

        [Tooltip("Subruta dentro de StreamingAssets para carga nativa en dispositivos móviles iOS y Android.")]
        [SerializeField] private string streamingAssetsFolderSubpath = "Models/GLB FULL ASSEMBLY RC35 2022";

        [Tooltip("Nombre del manifiesto JSON dentro de la carpeta para listar archivos .glb en Android APK/AAB.")]
        [SerializeField] private string manifestFileName = "assembly_manifest.json";

        [Tooltip("Capa de renderizado asignada a todas las piezas instanciadas del ensamblaje iCLOM.")]
        [SerializeField] private int iclomProductLayer = 9;

        [Header("Reglas Estrictas de Exclusión de Piezas de Encimera y Tubos Ocultos")]
        [Tooltip("Cualquier archivo .glb o subnodo interno cuyo nombre coincida con estos patrones será ignorado/eliminado por completo.")]
        [SerializeField] private string[] excludedCountertopPatterns = new string[]
        {
            "countertop 2020piece1",
            "countertop 2020piece 2",
            "countertop_2020piece1",
            "countertop_2020piece_2",
            "countertop 2022piece1",
            "countertop 2022piece 2",
            "encimera_con_mueble",
            "mueble iclom",
            "ext tube",
            "ext_tube",
            "fluids tube",
            "fluids_tube",
            "fluids side",
            "din 471 fluids tube",
            "et2022",
            "ft2022",
            "et5x10",
            "ft5x10",
            "ext washer",
            "inner pipe",
            "latiguillo",
            "pvc desague"
        };

        [Header("Prevención de Solapamiento en Carpetas Mixtas")]
        [Tooltip("Si la carpeta contiene tanto las piezas sueltas como un archivo maestro consolidado (ej. MASTER_2026), evita duplicar mallas superpuestas.")]
        [SerializeField] private bool preventDuplicateMasterOverlap = true;

        [Tooltip("Prefabs GLB preimportados opcionales como respaldo si no se usa StreamingAssets.")]
        [SerializeField] private GameObject[] optionalPreImportedPartPrefabs;

        private readonly List<GltfImport> _loadedGltfImports = new List<GltfImport>(24);
        private readonly List<GameObject> _instantiatedPartRoots = new List<GameObject>(24);

        public Transform AssemblyRoot { get; private set; }
        public bool IsLoaded { get; private set; }
        public int LoadedPartsCount => _instantiatedPartRoots.Count;

        private void OnDestroy()
        {
            DisposeLoadedImports();
        }

        private void DisposeLoadedImports()
        {
            for (int i = 0; i < _loadedGltfImports.Count; i++)
            {
                _loadedGltfImports[i]?.Dispose();
            }
            _loadedGltfImports.Clear();
        }

        /// <summary>
        /// Carga e instancia asíncronamente todas las piezas .glb permitidas de la carpeta de ensamblaje
        /// en sus coordenadas de origen bajo parentContainer.
        /// </summary>
        public async Task<bool> LoadFullAssemblyAsync(Transform parentContainer)
        {
            DisposeLoadedImports();
            _instantiatedPartRoots.Clear();
            IsLoaded = false;

            if (AssemblyRoot == null)
            {
                GameObject rootObj = new GameObject("iCLOM_RC35_ModularAssembly");
                AssemblyRoot = rootObj.transform;
            }

            AssemblyRoot.SetParent(parentContainer, false);
            AssemblyRoot.localPosition = Vector3.zero;
            AssemblyRoot.localRotation = Quaternion.identity;
            AssemblyRoot.localScale = Vector3.one;

            List<string> candidateUris = await DiscoverAssemblyGlbUrisAsync();
            FilterCandidateUris(candidateUris, out List<string> finalUrisToLoad);

            int successCount = 0;
            for (int i = 0; i < finalUrisToLoad.Count; i++)
            {
                string uri = finalUrisToLoad[i];
                string cleanPartName = ExtractFileNameWithoutExtension(uri);

                // Doble verificación de la regla estricta de exclusión antes de tocar disco o red
                if (IsExcludedCountertopName(cleanPartName))
                {
                    continue;
                }

                GltfImport gltf = new GltfImport();
                bool loaded = await gltf.Load(uri);
                if (!loaded)
                {
                    gltf.Dispose();
                    Debug.LogWarning($"[iCLOMAssemblyLoader] No se pudo cargar el archivo GLB: {cleanPartName}");
                    continue;
                }

                GameObject partContainer = new GameObject($"Part_{cleanPartName}");
                Transform partTransform = partContainer.transform;
                partTransform.SetParent(AssemblyRoot, false);
                partTransform.localPosition = Vector3.zero;
                partTransform.localRotation = Quaternion.identity;
                partTransform.localScale = Vector3.one;

                bool instantiated = await gltf.InstantiateMainSceneAsync(partTransform);
                if (!instantiated)
                {
                    Destroy(partContainer);
                    gltf.Dispose();
                    continue;
                }

                // Purga cualquier nodo interno de encimera o mueble CAD que pudiera venir empaquetado dentro de un GLB
                StripExcludedNodesRecursively(partTransform);
                AssignLayerRecursively(partTransform, iclomProductLayer);

                _loadedGltfImports.Add(gltf);
                _instantiatedPartRoots.Add(partContainer);
                successCount++;
            }

            // Respaldo opcional mediante prefabs importados en el Inspector si la lista de URIs estuvo vacía
            if (successCount == 0 && optionalPreImportedPartPrefabs != null)
            {
                for (int i = 0; i < optionalPreImportedPartPrefabs.Length; i++)
                {
                    GameObject prefab = optionalPreImportedPartPrefabs[i];
                    if (prefab == null || IsExcludedCountertopName(prefab.name))
                    {
                        continue;
                    }

                    GameObject instance = Instantiate(prefab, AssemblyRoot, false);
                    instance.transform.localPosition = Vector3.zero;
                    instance.transform.localRotation = Quaternion.identity;
                    instance.transform.localScale = Vector3.one;

                    StripExcludedNodesRecursively(instance.transform);
                    AssignLayerRecursively(instance.transform, iclomProductLayer);
                    _instantiatedPartRoots.Add(instance);
                    successCount++;
                }
            }

            IsLoaded = successCount > 0;
            if (!IsLoaded)
            {
                Debug.LogError("[iCLOMAssemblyLoader] No se instanció ninguna pieza de GLB FULL ASSEMBLY RC35 2022.");
            }

            return IsLoaded;
        }

        /// <summary>
        /// Descubre todos los archivos .glb disponibles en Assets/Models/GLB FULL ASSEMBLY RC35 2022 (Editor)
        /// o StreamingAssets/Models/GLB FULL ASSEMBLY RC35 2022 (iOS y Android).
        /// </summary>
        private async Task<List<string>> DiscoverAssemblyGlbUrisAsync()
        {
            List<string> uris = new List<string>(24);

#if UNITY_EDITOR
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (!string.IsNullOrEmpty(projectRoot))
            {
                string editorDir = Path.Combine(projectRoot, editorAssemblyFolderRelativePath);
                if (Directory.Exists(editorDir))
                {
                    string[] files = Directory.GetFiles(editorDir, "*.glb", SearchOption.TopDirectoryOnly);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length; i++)
                    {
                        uris.Add(new Uri(files[i]).AbsoluteUri);
                    }
                    if (uris.Count > 0)
                    {
                        return uris;
                    }
                }
            }
#endif

            string streamingFolder = Path.Combine(Application.streamingAssetsPath, streamingAssetsFolderSubpath);

            // En Android (jar:file://) o iOS leemos primero assembly_manifest.json para descubrir cada .glb sin Directory.GetFiles
            string manifestPath = CombineStreamingUri(streamingFolder, manifestFileName);
            string manifestJson = await TryReadTextViaWebRequestOrFileAsync(manifestPath);

            if (!string.IsNullOrEmpty(manifestJson))
            {
                AssemblyManifestData manifest = JsonUtility.FromJson<AssemblyManifestData>(manifestJson);
                if (manifest != null && manifest.files != null)
                {
                    for (int i = 0; i < manifest.files.Length; i++)
                    {
                        string fileName = manifest.files[i];
                        if (!string.IsNullOrEmpty(fileName) && fileName.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                        {
                            uris.Add(CombineStreamingUri(streamingFolder, fileName));
                        }
                    }
                    if (uris.Count > 0)
                    {
                        return uris;
                    }
                }
            }

            // Respaldo de sistema de archivos directo (iOS / Standalone)
            if (!streamingFolder.Contains("://") && Directory.Exists(streamingFolder))
            {
                string[] files = Directory.GetFiles(streamingFolder, "*.glb", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    uris.Add(new Uri(files[i]).AbsoluteUri);
                }
            }

            return uris;
        }

        /// <summary>
        /// Aplica la regla de exclusión de countertop 2020piece1 y countertop 2020piece 2
        /// y gestiona carpetas que contienen simultáneamente piezas sueltas y snapshots maestros completos.
        /// </summary>
        private void FilterCandidateUris(List<string> rawUris, out List<string> filteredUris)
        {
            filteredUris = new List<string>(rawUris.Count);
            string master2026Uri = null;
            string fullAssembly2022Uri = null;

            for (int i = 0; i < rawUris.Count; i++)
            {
                string uri = rawUris[i];
                string baseName = ExtractFileNameWithoutExtension(uri);

                if (IsExcludedCountertopName(baseName))
                {
                    continue;
                }

                if (baseName.IndexOf("MASTER_2026", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    master2026Uri = uri;
                }
                else if (baseName.IndexOf("glb_full_assembly", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    fullAssembly2022Uri = uri;
                }

                filteredUris.Add(uri);
            }

            // Si preventDuplicateMasterOverlap está activo y conviven archivos consolidados completos junto a piezas sueltas
            // exportadas en origen de pieza, priorizamos el ensamblaje con coordenadas de montaje íntegras sin triplicar geometría.
            if (preventDuplicateMasterOverlap && (master2026Uri != null || fullAssembly2022Uri != null))
            {
                string primaryAssemblyUri = master2026Uri ?? fullAssembly2022Uri;
                filteredUris.Clear();
                filteredUris.Add(primaryAssemblyUri);
            }
        }

        public bool IsExcludedCountertopName(string candidateName)
        {
            if (string.IsNullOrEmpty(candidateName))
            {
                return false;
            }

            // Normalizamos guiones bajos y espacios múltiples para capturar cualquier variante de nombre
            string normalized = candidateName.Replace('_', ' ').Trim();

            for (int i = 0; i < excludedCountertopPatterns.Length; i++)
            {
                string pattern = excludedCountertopPatterns[i];
                if (string.IsNullOrEmpty(pattern))
                {
                    continue;
                }

                string normalizedPattern = pattern.Replace('_', ' ').Trim();
                if (normalized.IndexOf(normalizedPattern, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Elimina inmediatamente cualquier nodo hijo dentro de un GLB cargado que corresponda a
        /// countertop 2020piece1, countertop 2020piece 2, countertop 2022piece o muebles auxiliares.
        /// </summary>
        private void StripExcludedNodesRecursively(Transform current)
        {
            if (current == null)
            {
                return;
            }

            for (int i = current.childCount - 1; i >= 0; i--)
            {
                Transform child = current.GetChild(i);
                if (IsExcludedCountertopName(child.name))
                {
                    child.gameObject.SetActive(false);
                    Destroy(child.gameObject);
                }
                else
                {
                    StripExcludedNodesRecursively(child);
                }
            }
        }

        private static void AssignLayerRecursively(Transform root, int layer)
        {
            root.gameObject.layer = layer;
            int childCount = root.childCount;
            for (int i = 0; i < childCount; i++)
            {
                AssignLayerRecursively(root.GetChild(i), layer);
            }
        }

        private static string CombineStreamingUri(string baseFolder, string fileName)
        {
            if (baseFolder.Contains("://"))
            {
                return baseFolder.TrimEnd('/') + "/" + Uri.EscapeDataString(fileName).Replace("%2F", "/");
            }

            string combined = Path.Combine(baseFolder, fileName);
            return new Uri(combined).AbsoluteUri;
        }

        private static string ExtractFileNameWithoutExtension(string uriOrPath)
        {
            try
            {
                string unescaped = Uri.UnescapeDataString(uriOrPath);
                return Path.GetFileNameWithoutExtension(unescaped);
            }
            catch
            {
                return Path.GetFileNameWithoutExtension(uriOrPath);
            }
        }

        private static async Task<string> TryReadTextViaWebRequestOrFileAsync(string uriOrPath)
        {
            if (!uriOrPath.StartsWith("jar:", StringComparison.OrdinalIgnoreCase) &&
                !uriOrPath.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Uri u = new Uri(uriOrPath);
                    if (u.IsFile && File.Exists(u.LocalPath))
                    {
                        return File.ReadAllText(u.LocalPath);
                    }
                }
                catch
                {
                    // Continuamos hacia UnityWebRequest
                }
            }

            using (UnityWebRequest req = UnityWebRequest.Get(uriOrPath))
            {
                UnityWebRequestAsyncOperation op = req.SendWebRequest();
                while (!op.isDone)
                {
                    await Task.Yield();
                }

                if (req.result == UnityWebRequest.Result.Success)
                {
                    return req.downloadHandler.text;
                }
            }

            return null;
        }
    }
}
