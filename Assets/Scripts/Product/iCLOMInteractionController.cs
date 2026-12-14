using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.XR.ARFoundation;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Definición serializable de acabados PBR personalizables en tiempo real para Sheet V 1.0 y Sheet V 2.0.
    /// </summary>
    [Serializable]
    public struct SheetFinishPreset
    {
        public string finishName;
        public Color albedoColor;
        [Range(0f, 1f)] public float metallic;
        [Range(0f, 1f)] public float smoothness;
    }

    /// <summary>
    /// Controlador integral de interacciones 3D del ensamblaje modular iCLOM:
    /// 1) Coordina iCLOMAssemblyLoader (carga glTFast de GLB FULL ASSEMBLY RC35 2022 sin countertop 2020piece1 / 2)
    ///    y CountertopCutoutGenerator (hueco bajo encimera con canto vertical de 40 mm y 2020sink encastrado a -40 mm).
    /// 2) Ajuste fino táctil (arrastre 1 dedo en plano horizontal y rotación 2 dedos en eje Y, moviendo solidariamente el recorte de 40 mm).
    /// 3) Localización automática de 2020sink, Sheet_V1 (Sheet V 1.0), Sheet_V2 (Sheet V 2.0), Faucet, Crank_Left y Crank_Right.
    /// 4) Personalización PBR en tiempo real de láminas, cierre enrasado continuo y grifería funcional vinculada a WaterFlowController.
    /// Cero alocaciones de memoria en Update() para garantizar 60 FPS en iOS y Android.
    /// </summary>
    public class iCLOMInteractionController : MonoBehaviour
    {
        public enum InteractionFocusMode
        {
            PlacementAndSheets = 0,
            FaucetAndWater = 1
        }

        private enum ActiveTouchTarget
        {
            None = 0,
            CountertopDrag = 1,
            FaucetSwivel = 2,
            CrankLeft = 3,
            CrankRight = 4
        }

        [Header("Dependencias Espaciales, Ensamblaje y Hueco 40 mm")]
        [Tooltip("Cargador modular glTFast de la carpeta Assets/Models/GLB FULL ASSEMBLY RC35 2022.")]
        [SerializeField] private iCLOMAssemblyLoader assemblyLoader;

        [Tooltip("Generador procedural del hueco bajo encimera y canto vertical de 40 mm (0.04m) alrededor de 2020sink.")]
        [SerializeField] private CountertopCutoutGenerator cutoutGenerator;

        [Tooltip("Controlador AR de detección y limpieza de encimera.")]
        [SerializeField] private ARCountertopCleaner countertopCleaner;

        [Tooltip("Controlador de inpainting para sincronizar la huella perimetral continua de iCLOM.")]
        [SerializeField] private SurfaceInpaintingController inpaintingController;

        [Tooltip("Gestor de anclas AR opcional para bloquear el ensamblaje milimétricamente al mundo físico.")]
        [SerializeField] private ARAnchorManager arAnchorManager;

        [Tooltip("Controlador de simulación de agua vinculado a Crank_Left y Crank_Right hacia 2020sink.")]
        [SerializeField] private WaterFlowController waterFlowController;

        [Tooltip("Cámara AR principal para raycasting táctil sobre las piezas 3D.")]
        [SerializeField] private Camera arCamera;

        [Header("Respaldo de Carga GLB Único (Opcional si no se asigna AssemblyLoader)")]
        [SerializeField] private string fallbackSingleGlbPath = "Assets/Models/iCLOM.glb";
        [SerializeField] private int iclomProductLayer = 9;
        [SerializeField] private float flushHeightOffsetMeters = 0.0f;

        [Header("Nombres de Piezas en el Ensamblaje GLB")]
        [SerializeField] private string sink2020NodeName = "2020sink";
        [SerializeField] private string sheetV1NodeName = "Sheet_V1";
        [SerializeField] private string sheetV2NodeName = "Sheet_V2";
        [SerializeField] private string faucetNodeName = "Faucet";
        [SerializeField] private string crankLeftNodeName = "Crank_Left";
        [SerializeField] private string crankRightNodeName = "Crank_Right";
        [SerializeField] private string waterOutletNodeName = "WaterOutlet";

        [Header("Cinemática de Apertura y Cierre (Sheet V 1.0 / Sheet V 2.0)")]
        [Tooltip("Duración suave de transición entre modo uso abierto y modo superficie continua enrasada.")]
        [SerializeField] private float openCloseSmoothTime = 0.32f;

        [Tooltip("Umbral en grados por debajo del cual (<= 1°) se ocultan por completo 2020sink, grifo, mecanismos y hueco de 40 mm.")]
        [Range(0.2f, 5.0f)]
        [SerializeField] private float closedHideThresholdDegrees = 1.0f;

        [Tooltip("Ángulo local de apertura para Sheet V 1.0 en modo uso (grados).")]
        [SerializeField] private Vector3 sheetV1OpenEulerOffset = new Vector3(-86f, 0f, 0f);
        [SerializeField] private Vector3 sheetV1OpenPositionOffset = Vector3.zero;

        [Tooltip("Ángulo local de apertura para Sheet V 2.0 en modo uso (grados).")]
        [SerializeField] private Vector3 sheetV2OpenEulerOffset = new Vector3(-86f, 0f, 0f);
        [SerializeField] private Vector3 sheetV2OpenPositionOffset = new Vector3(0f, -0.008f, 0f);

        [Header("Cinemática Táctil de Grifería (Faucet y Manillas)")]
        [Tooltip("Límite angular de giro del caño Faucet sobre su eje Y local (grados).")]
        [SerializeField] private float faucetMaxSwivelAngle = 85f;
        [SerializeField] private float faucetTouchSensitivity = 0.35f;

        [Tooltip("Ángulo máximo de apertura de Crank_Left y Crank_Right (grados).")]
        [SerializeField] private float crankMaxOpenAngle = 90f;
        [SerializeField] private Vector3 crankLeftRotationAxis = Vector3.right;
        [SerializeField] private Vector3 crankRightRotationAxis = Vector3.right;
        [SerializeField] private float crankTouchSensitivity = 0.45f;

        [Header("Catálogo de Acabados PBR (Sheet V 1.0 y Sheet V 2.0)")]
        [SerializeField] private SheetFinishPreset[] finishPresets = new SheetFinishPreset[]
        {
            new SheetFinishPreset { finishName = "Mármol Negro Marquina", albedoColor = new Color(0.11f, 0.11f, 0.13f, 1f), metallic = 0.04f, smoothness = 0.88f },
            new SheetFinishPreset { finishName = "Cuarzo Blanco Calacatta", albedoColor = new Color(0.93f, 0.92f, 0.90f, 1f), metallic = 0.02f, smoothness = 0.85f },
            new SheetFinishPreset { finishName = "Acero Inox Cepillado", albedoColor = new Color(0.74f, 0.76f, 0.78f, 1f), metallic = 0.92f, smoothness = 0.72f },
            new SheetFinishPreset { finishName = "Granito Arena Cálido", albedoColor = new Color(0.76f, 0.70f, 0.61f, 1f), metallic = 0.05f, smoothness = 0.76f },
            new SheetFinishPreset { finishName = "Roble Natural Mate", albedoColor = new Color(0.58f, 0.43f, 0.29f, 1f), metallic = 0.00f, smoothness = 0.42f },
            new SheetFinishPreset { finishName = "Pizarra Gris Antracita", albedoColor = new Color(0.26f, 0.28f, 0.30f, 1f), metallic = 0.08f, smoothness = 0.54f }
        };

        // IDs de propiedades PBR cacheados (URP/Lit + glTFast ShaderGraph, 0 GC)
        private static readonly int PropURPBaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int PropURPMetallic = Shader.PropertyToID("_Metallic");
        private static readonly int PropURPSmoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int PropGltfBaseColor = Shader.PropertyToID("baseColorFactor");
        private static readonly int PropGltfMetallic = Shader.PropertyToID("metallicFactor");
        private static readonly int PropGltfRoughness = Shader.PropertyToID("roughnessFactor");

        // Alias verificados directamente sobre los archivos reales de GLB FULL ASSEMBLY RC35 2022
        private static readonly string[] Sink2020Aliases = { "2020sink", "2020Sink", "Part_2020sink" };
        private static readonly string[] SheetV1Aliases = { "Sheet_V1", "Sheet V1.0", "DOOR_PIVOT", "StoneChassis", "4+3 iCLOM stone chassis" };
        private static readonly string[] SheetV2Aliases = { "Sheet_V2", "SheetV2", "Sheet for 5mm frame V2.0", "v2.0sheet", "Part_v2.0sheet" };
        private static readonly string[] FaucetAliases = { "Faucet", "SPOUT_PIVOT", "F2026_SS+2 faucet", "SS+2 faucet", "2022 faucet", "smt faucet", "2026_faucet_assembly" };
        private static readonly string[] CrankLeftAliases = { "Crank_Left", "LEFT_LEVER_PIVOT", "left crank", "left_deco" };
        private static readonly string[] CrankRightAliases = { "Crank_Right", "RIGHT_LEVER_PIVOT", "right_crank", "right crank", "SS right crank" };
        private static readonly string[] WaterOutletAliases = { "WaterOutlet", "F2026_aireador", "18mm_osmosis_aerator", "aireador", "aerator" };

        private GltfImport _fallbackSingleImport;
        private Transform _modelContainer;
        private ARAnchor _currentAnchor;

        // Referencias a las piezas del ensamblaje localizadas automáticamente
        private Transform _sink2020Transform;
        private Transform _sheetV1Transform;
        private Transform _sheetV2Transform;
        private Transform _faucetTransform;
        private Transform _crankLeftTransform;
        private Transform _crankRightTransform;
        private Transform _spoutOutletTransform;

        // Poses locales en estado cerrado a ras
        private Quaternion _sheetV1ClosedRot;
        private Vector3 _sheetV1ClosedPos;
        private Quaternion _sheetV2ClosedRot;
        private Vector3 _sheetV2ClosedPos;
        private Quaternion _faucetInitialRot;
        private Quaternion _crankLeftInitialRot;
        private Quaternion _crankRightInitialRot;

        // Listas cacheadas para cero alocaciones en tiempo real
        private readonly List<Renderer> _allModelRenderers = new List<Renderer>(128);
        private readonly List<Renderer> _topFlushSheetRenderers = new List<Renderer>(16);
        private readonly List<Renderer> _interiorSubsurfaceRenderers = new List<Renderer>(112);
        private readonly List<Collider> _interiorInteractiveColliders = new List<Collider>(8);
        private readonly List<Renderer> _sheetV1Renderers = new List<Renderer>(16);
        private readonly List<Renderer> _sheetV2Renderers = new List<Renderer>(16);
        private readonly RaycastHit[] _physicsHitsBuffer = new RaycastHit[12];

        private MaterialPropertyBlock _sheetV1PropBlock;
        private MaterialPropertyBlock _sheetV2PropBlock;

        private bool _isModelLoaded;
        private bool _isPlacedOnCountertop;
        private bool _isOpenState;
        private bool _isProductVisibleInComparison = true;
        private bool _isInteriorCurrentlyRevealed = true;
        private float _currentOpenFactor;
        private float _openVelocity;

        private float _currentFaucetAngle;
        private float _targetFaucetAngle;
        private float _currentCrankLeftAngle;
        private float _targetCrankLeftAngle;
        private float _currentCrankRightAngle;
        private float _targetCrankRightAngle;

        private Vector3 _cachedHalfExtents = new Vector3(0.45f, 0.24f, 0.30f);

        // Seguimiento táctil sin GC
        private ActiveTouchTarget _activeTouchTarget = ActiveTouchTarget.None;
        private Vector2 _previousPointerPos;
        private float _previousTwoFingerAngle;
        private bool _wasTwoFingerRotating;
        private bool _pointerStartedOnUI;
        private bool _pointerInteractedWith3D;
        private float _pointerDownTime;
        private Vector2 _pointerDownPos;

        public bool IsModelLoaded => _isModelLoaded;
        public bool IsPlacedOnCountertop => _isPlacedOnCountertop;
        public bool IsOpen => _isOpenState;
        public Transform Sink2020Transform => _sink2020Transform;
        public InteractionFocusMode CurrentFocusMode { get; private set; } = InteractionFocusMode.PlacementAndSheets;
        public SheetFinishPreset[] FinishPresets => finishPresets;

        public event Action OnBackgroundCleanTap;
        public event Action<bool> OnOpenStateChanged;

        private async void Awake()
        {
            if (arCamera == null)
            {
                arCamera = Camera.main;
            }

            if (assemblyLoader == null)
            {
                assemblyLoader = GetComponent<iCLOMAssemblyLoader>();
            }

            if (cutoutGenerator == null)
            {
                cutoutGenerator = GetComponent<CountertopCutoutGenerator>();
            }

            _sheetV1PropBlock = new MaterialPropertyBlock();
            _sheetV2PropBlock = new MaterialPropertyBlock();

            _modelContainer = new GameObject("iCLOM_Assembly_Container").transform;
            _modelContainer.SetParent(transform, false);
            _modelContainer.gameObject.SetActive(false);

            await LoadModularAssemblyAndConfigureCutoutAsync();
        }

        private void OnEnable()
        {
            if (countertopCleaner != null)
            {
                countertopCleaner.OnCountertopReady += HandleCountertopDetectedFirstTime;
            }
        }

        private void OnDisable()
        {
            if (countertopCleaner != null)
            {
                countertopCleaner.OnCountertopReady -= HandleCountertopDetectedFirstTime;
            }
        }

        private void OnDestroy()
        {
            _fallbackSingleImport?.Dispose();
        }

        /// <summary>
        /// Carga el ensamblaje modular desde Assets/Models/GLB FULL ASSEMBLY RC35 2022 omitiendo countertops,
        /// localiza 2020sink + láminas + grifo + manillas, encastra 2020sink a -40 mm y genera el canto vertical de 40 mm.
        /// </summary>
        private async Task LoadModularAssemblyAndConfigureCutoutAsync()
        {
            bool loaded = false;

            if (assemblyLoader != null)
            {
                loaded = await assemblyLoader.LoadFullAssemblyAsync(_modelContainer);
            }

            // Respaldo de archivo único si no se adjuntó iCLOMAssemblyLoader en la escena
            if (!loaded && !string.IsNullOrEmpty(fallbackSingleGlbPath))
            {
                string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty;
                string fullFallback = Path.Combine(projectRoot, fallbackSingleGlbPath);
                if (File.Exists(fullFallback))
                {
                    _fallbackSingleImport = new GltfImport();
                    if (await _fallbackSingleImport.Load(new Uri(fullFallback).AbsoluteUri))
                    {
                        loaded = await _fallbackSingleImport.InstantiateMainSceneAsync(_modelContainer);
                        AssignLayerRecursively(_modelContainer, iclomProductLayer);
                    }
                }
            }

            if (!loaded)
            {
                Debug.LogError("[iCLOMInteractionController] Falló la carga del ensamblaje modular iCLOM.");
                return;
            }

            LocateAssemblyPartsAndSetupColliders();

            // Encastramos 2020sink a -40 mm (-0.04f m) y adaptamos proceduralmente el hueco y canto de 40 mm
            if (cutoutGenerator != null)
            {
                cutoutGenerator.AdaptCutoutAndMount2020Sink(_sink2020Transform, _modelContainer);
            }

            // Vinculamos la boca del caño y la profundidad interior de 2020sink (-40mm) al simulador de agua
            if (waterFlowController != null && _spoutOutletTransform != null)
            {
                waterFlowController.BindSpoutOutlet(_spoutOutletTransform, iclomProductLayer, _sink2020Transform);
            }

            // Estado inicial cerrado (0° <= 1°): ocultamos 2020sink, grifo, mecanismos y hueco dejando solo las láminas enrasadas
            _isInteriorCurrentlyRevealed = true;
            SyncClosedVsOpenInteriorVisibilityZeroAlloc(false);

            _isModelLoaded = true;

            if (!_isPlacedOnCountertop && countertopCleaner != null && countertopCleaner.HasValidCountertop)
            {
                ARPlane plane = countertopCleaner.DetectedCountertopPlane;
                Vector3 wallNormal = countertopCleaner.DetectedBacksplashPlane != null
                    ? countertopCleaner.DetectedBacksplashPlane.normal
                    : -Vector3.ProjectOnPlane(arCamera != null ? arCamera.transform.forward : Vector3.forward, Vector3.up).normalized;

                PlaceFlushOnCountertop(plane.center, wallNormal, plane);
            }
        }

        /// <summary>
        /// Localiza 2020sink, Sheet_V1, Sheet_V2, Faucet, Crank_Left y Crank_Right en la jerarquía ensamblada.
        /// </summary>
        private void LocateAssemblyPartsAndSetupColliders()
        {
            _allModelRenderers.Clear();
            _topFlushSheetRenderers.Clear();
            _interiorSubsurfaceRenderers.Clear();
            _interiorInteractiveColliders.Clear();
            _sheetV1Renderers.Clear();
            _sheetV2Renderers.Clear();

            _modelContainer.GetComponentsInChildren(true, _allModelRenderers);

            if (_allModelRenderers.Count > 0)
            {
                Bounds combinedBounds = _allModelRenderers[0].bounds;
                for (int i = 1; i < _allModelRenderers.Count; i++)
                {
                    combinedBounds.Encapsulate(_allModelRenderers[i].bounds);
                }
                _cachedHalfExtents = combinedBounds.extents;

                BoxCollider rootCol = _modelContainer.gameObject.GetComponent<BoxCollider>();
                if (rootCol == null)
                {
                    rootCol = _modelContainer.gameObject.AddComponent<BoxCollider>();
                }
                rootCol.center = _modelContainer.InverseTransformPoint(combinedBounds.center);
                rootCol.size = combinedBounds.size;
            }

            _sink2020Transform = FindNodeWithAliases(_modelContainer, sink2020NodeName, Sink2020Aliases);
            _sheetV1Transform = FindNodeWithAliases(_modelContainer, sheetV1NodeName, SheetV1Aliases);
            _sheetV2Transform = FindNodeWithAliases(_modelContainer, sheetV2NodeName, SheetV2Aliases);
            _faucetTransform = FindNodeWithAliases(_modelContainer, faucetNodeName, FaucetAliases);
            _crankLeftTransform = FindNodeWithAliases(_modelContainer, crankLeftNodeName, CrankLeftAliases);
            _crankRightTransform = FindNodeWithAliases(_modelContainer, crankRightNodeName, CrankRightAliases);
            _spoutOutletTransform = FindNodeWithAliases(_modelContainer, waterOutletNodeName, WaterOutletAliases);

            if (_sheetV1Transform != null)
            {
                _sheetV1ClosedRot = _sheetV1Transform.localRotation;
                _sheetV1ClosedPos = _sheetV1Transform.localPosition;
                _sheetV1Transform.GetComponentsInChildren(true, _sheetV1Renderers);
                EnsurePartCollider(_sheetV1Transform);
            }

            if (_sheetV2Transform != null)
            {
                _sheetV2ClosedRot = _sheetV2Transform.localRotation;
                _sheetV2ClosedPos = _sheetV2Transform.localPosition;
                _sheetV2Transform.GetComponentsInChildren(true, _sheetV2Renderers);
                EnsurePartCollider(_sheetV2Transform);
            }

            if (_faucetTransform != null)
            {
                _faucetInitialRot = _faucetTransform.localRotation;
                EnsurePartCollider(_faucetTransform, 1.35f);

                if (_spoutOutletTransform == null)
                {
                    GameObject autoOutlet = new GameObject("Auto_WaterOutlet");
                    autoOutlet.transform.SetParent(_faucetTransform, false);
                    Bounds faucetBounds = CalculateHierarchyLocalBounds(_faucetTransform);
                    autoOutlet.transform.localPosition = new Vector3(
                        faucetBounds.center.x,
                        faucetBounds.max.y * 0.72f,
                        faucetBounds.max.z * 0.90f);
                    _spoutOutletTransform = autoOutlet.transform;
                }
            }

            if (_crankLeftTransform != null)
            {
                _crankLeftInitialRot = _crankLeftTransform.localRotation;
                EnsurePartCollider(_crankLeftTransform, 1.8f);
            }

            if (_crankRightTransform != null)
            {
                _crankRightInitialRot = _crankRightTransform.localRotation;
                EnsurePartCollider(_crankRightTransform, 1.8f);
            }

            // Clasificamos cada Renderer una sola vez: láminas superiores enrasadas vs interior (2020sink, grifo y mecanismos)
            for (int i = 0; i < _allModelRenderers.Count; i++)
            {
                Renderer r = _allModelRenderers[i];
                if (r == null)
                {
                    continue;
                }

                if (IsTopFlushSheetRenderer(r))
                {
                    _topFlushSheetRenderers.Add(r);

                    // Si DOOR_PIVOT agrupa todo, filtramos _sheetV1Renderers solo a la lámina de cubierta Sheet V 1.0
                    string lowerName = r.name.ToLowerInvariant();
                    if (lowerName.Contains("stonechassis") ||
                        lowerName.Contains("4+3 iclom stone chassis") ||
                        lowerName.Contains("sheet_v1") ||
                        lowerName.Contains("sheet v1"))
                    {
                        if (!_sheetV1Renderers.Contains(r))
                        {
                            _sheetV1Renderers.Add(r);
                        }
                    }
                }
                else
                {
                    _interiorSubsurfaceRenderers.Add(r);
                    // Evitamos que mecanismos metálicos hijos de DOOR_PIVOT reciban por error el material PBR de Sheet V 1.0
                    _sheetV1Renderers.Remove(r);
                }
            }

            CacheInteractiveCollider(_faucetTransform);
            CacheInteractiveCollider(_crankLeftTransform);
            CacheInteractiveCollider(_crankRightTransform);
        }

        private bool IsTopFlushSheetRenderer(Renderer r)
        {
            string n = r.name;
            if (n.IndexOf("StoneChassis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("4+3 iCLOM stone chassis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Sheet_V1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Sheet V1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Sheet_V2", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("SheetV2", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Sheet for 5mm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("v2.0sheet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("17x25 power button", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("3mm aluminum board for 5mm frame", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (_sheetV2Transform != null && (r.transform == _sheetV2Transform || r.transform.IsChildOf(_sheetV2Transform)))
            {
                return true;
            }

            // Si Sheet_V1 es una malla aislada (y no el nodo padre DOOR_PIVOT que contiene el grifo)
            if (_sheetV1Transform != null &&
                _sheetV1Transform.name.IndexOf("DOOR_PIVOT", StringComparison.OrdinalIgnoreCase) < 0 &&
                (r.transform == _sheetV1Transform || r.transform.IsChildOf(_sheetV1Transform)))
            {
                return true;
            }

            return false;
        }

        private void CacheInteractiveCollider(Transform partTransform)
        {
            if (partTransform == null)
            {
                return;
            }

            Collider col = partTransform.GetComponent<Collider>();
            if (col != null && !_interiorInteractiveColliders.Contains(col))
            {
                _interiorInteractiveColliders.Add(col);
            }
        }

        private static Transform FindNodeWithAliases(Transform root, string primaryName, string[] fallbackAliases)
        {
            if (root == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(primaryName))
            {
                Transform exact = FindRecursiveExact(root, primaryName);
                if (exact != null)
                {
                    return exact;
                }
            }

            for (int i = 0; i < fallbackAliases.Length; i++)
            {
                Transform match = FindRecursiveContains(root, fallbackAliases[i]);
                if (match != null)
                {
                    return match;
                }
            }

            return null;
        }

        private static Transform FindRecursiveExact(Transform parent, string targetName)
        {
            if (string.Equals(parent.name, targetName, StringComparison.OrdinalIgnoreCase))
            {
                return parent;
            }

            int childCount = parent.childCount;
            for (int i = 0; i < childCount; i++)
            {
                Transform found = FindRecursiveExact(parent.GetChild(i), targetName);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static Transform FindRecursiveContains(Transform parent, string substring)
        {
            if (parent.name.IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return parent;
            }

            int childCount = parent.childCount;
            for (int i = 0; i < childCount; i++)
            {
                Transform found = FindRecursiveContains(parent.GetChild(i), substring);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static void AssignLayerRecursively(Transform root, int layer)
        {
            root.gameObject.layer = layer;
            int count = root.childCount;
            for (int i = 0; i < count; i++)
            {
                AssignLayerRecursively(root.GetChild(i), layer);
            }
        }

        private static Bounds CalculateHierarchyLocalBounds(Transform partRoot)
        {
            Renderer[] renderers = partRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                return new Bounds(Vector3.zero, Vector3.one * 0.05f);
            }

            Bounds worldBounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                worldBounds.Encapsulate(renderers[i].bounds);
            }

            Vector3 localCenter = partRoot.InverseTransformPoint(worldBounds.center);
            Vector3 lossy = partRoot.lossyScale;
            Vector3 localSize = new Vector3(
                Mathf.Abs(lossy.x) > 0.0001f ? worldBounds.size.x / Mathf.Abs(lossy.x) : worldBounds.size.x,
                Mathf.Abs(lossy.y) > 0.0001f ? worldBounds.size.y / Mathf.Abs(lossy.y) : worldBounds.size.y,
                Mathf.Abs(lossy.z) > 0.0001f ? worldBounds.size.z / Mathf.Abs(lossy.z) : worldBounds.size.z);

            return new Bounds(localCenter, localSize);
        }

        private static void EnsurePartCollider(Transform partRoot, float touchPaddingMultiplier = 1.1f)
        {
            if (partRoot == null || partRoot.GetComponent<Collider>() != null)
            {
                return;
            }

            Bounds localBounds = CalculateHierarchyLocalBounds(partRoot);
            BoxCollider box = partRoot.gameObject.AddComponent<BoxCollider>();
            box.center = localBounds.center;
            box.size = Vector3.Max(localBounds.size * touchPaddingMultiplier, Vector3.one * 0.035f);
        }

        private void HandleCountertopDetectedFirstTime(ARPlane plane, Vector3 centerPosition, Vector3 wallNormal)
        {
            if (_isModelLoaded && !_isPlacedOnCountertop)
            {
                PlaceFlushOnCountertop(centerPosition, wallNormal, plane);
            }
        }

        /// <summary>
        /// Posiciona el ensamblaje iCLOM y su hueco recortado de 40 mm enrasados sobre el plano superior de la encimera.
        /// </summary>
        public void PlaceFlushOnCountertop(Vector3 worldPosition, Vector3 forwardTowardsUser, ARPlane attachPlane = null)
        {
            Vector3 flatForward = Vector3.ProjectOnPlane(forwardTowardsUser, Vector3.up);
            if (flatForward.sqrMagnitude < 0.001f && arCamera != null)
            {
                flatForward = -Vector3.ProjectOnPlane(arCamera.transform.forward, Vector3.up);
            }
            if (flatForward.sqrMagnitude < 0.001f)
            {
                flatForward = Vector3.back;
            }
            flatForward.Normalize();

            Vector3 alignedPos = new Vector3(worldPosition.x, worldPosition.y + flushHeightOffsetMeters, worldPosition.z);
            Quaternion alignedRot = Quaternion.LookRotation(flatForward, Vector3.up);

            transform.SetPositionAndRotation(alignedPos, alignedRot);
            _modelContainer.gameObject.SetActive(true);
            _isPlacedOnCountertop = true;

            if (arAnchorManager != null && attachPlane != null && _currentAnchor == null)
            {
                _currentAnchor = arAnchorManager.AttachAnchor(attachPlane, new Pose(alignedPos, alignedRot));
                if (_currentAnchor != null)
                {
                    transform.SetParent(_currentAnchor.transform, true);
                }
            }

            SyncCutoutAndInpaintingFootprint();
        }

        private void Update()
        {
            if (!_isModelLoaded)
            {
                return;
            }

            ProcessTouchAndPointerInputZeroAlloc();
            UpdateKinematicsZeroAlloc();
        }

        private void ProcessTouchAndPointerInputZeroAlloc()
        {
            Touchscreen touchscreen = Touchscreen.current;
            if (touchscreen != null)
            {
                int activeTouchCount = 0;
                TouchControl firstTouch = null;
                TouchControl secondTouch = null;

                var touches = touchscreen.touches;
                int count = touches.Count;
                for (int i = 0; i < count; i++)
                {
                    TouchControl tc = touches[i];
                    if (tc.press.isPressed)
                    {
                        if (activeTouchCount == 0) firstTouch = tc;
                        else if (activeTouchCount == 1) secondTouch = tc;
                        activeTouchCount++;
                    }
                }

                // Gesto de 2 dedos: rotación fina en eje Y de todo el conjunto (ensamblaje + hueco de 40 mm)
                if (activeTouchCount >= 2 && firstTouch != null && secondTouch != null)
                {
                    if (IsScreenPointOverUI(firstTouch.position.ReadValue(), firstTouch.touchId.ReadValue()))
                    {
                        return;
                    }

                    Vector2 p0 = firstTouch.position.ReadValue();
                    Vector2 p1 = secondTouch.position.ReadValue();
                    Vector2 diff = p1 - p0;
                    float currentAngle = Mathf.Atan2(diff.y, diff.x) * Mathf.Rad2Deg;

                    if (_wasTwoFingerRotating)
                    {
                        float deltaAngle = Mathf.DeltaAngle(_previousTwoFingerAngle, currentAngle);
                        RotateOnCountertopY(-deltaAngle);
                    }

                    _previousTwoFingerAngle = currentAngle;
                    _wasTwoFingerRotating = true;
                    _pointerInteractedWith3D = true;
                    _activeTouchTarget = ActiveTouchTarget.None;
                    return;
                }

                _wasTwoFingerRotating = false;

                if (activeTouchCount == 1 && firstTouch != null)
                {
                    Vector2 pos = firstTouch.position.ReadValue();
                    int touchId = firstTouch.touchId.ReadValue();
                    UnityEngine.InputSystem.TouchPhase phase = firstTouch.phase.ReadValue();

                    if (phase == UnityEngine.InputSystem.TouchPhase.Began)
                    {
                        OnPointerDown(pos, touchId);
                    }
                    else if (phase == UnityEngine.InputSystem.TouchPhase.Moved || phase == UnityEngine.InputSystem.TouchPhase.Stationary)
                    {
                        OnPointerDrag(pos);
                    }
                    else if (phase == UnityEngine.InputSystem.TouchPhase.Ended || phase == UnityEngine.InputSystem.TouchPhase.Canceled)
                    {
                        OnPointerUp(pos);
                    }
                    return;
                }

                if (_activeTouchTarget != ActiveTouchTarget.None || _pointerDownTime > 0f)
                {
                    OnPointerUp(_previousPointerPos);
                }
                return;
            }

            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                Vector2 mousePos = mouse.position.ReadValue();
                if (mouse.leftButton.wasPressedThisFrame)
                {
                    OnPointerDown(mousePos, -1);
                }
                else if (mouse.leftButton.isPressed)
                {
                    OnPointerDrag(mousePos);
                }
                else if (mouse.leftButton.wasReleasedThisFrame)
                {
                    OnPointerUp(mousePos);
                }
            }
        }

        private bool IsScreenPointOverUI(Vector2 screenPos, int pointerId)
        {
            if (EventSystem.current == null)
            {
                return false;
            }

            if (pointerId >= 0 && EventSystem.current.IsPointerOverGameObject(pointerId))
            {
                return true;
            }

            return EventSystem.current.IsPointerOverGameObject();
        }

        private void OnPointerDown(Vector2 screenPos, int pointerId)
        {
            _previousPointerPos = screenPos;
            _pointerDownPos = screenPos;
            _pointerDownTime = Time.unscaledTime;
            _pointerInteractedWith3D = false;
            _activeTouchTarget = ActiveTouchTarget.None;

            _pointerStartedOnUI = IsScreenPointOverUI(screenPos, pointerId);
            if (_pointerStartedOnUI || !_isPlacedOnCountertop || arCamera == null)
            {
                return;
            }

            Ray ray = arCamera.ScreenPointToRay(screenPos);
            int hitCount = Physics.RaycastNonAlloc(ray, _physicsHitsBuffer, 5.0f);

            ActiveTouchTarget bestTarget = ActiveTouchTarget.None;
            float closestDist = float.MaxValue;

            for (int i = 0; i < hitCount; i++)
            {
                Transform hitTransform = _physicsHitsBuffer[i].transform;
                float dist = _physicsHitsBuffer[i].distance;

                if (_crankLeftTransform != null && (hitTransform == _crankLeftTransform || hitTransform.IsChildOf(_crankLeftTransform)))
                {
                    bestTarget = ActiveTouchTarget.CrankLeft;
                    break;
                }

                if (_crankRightTransform != null && (hitTransform == _crankRightTransform || hitTransform.IsChildOf(_crankRightTransform)))
                {
                    bestTarget = ActiveTouchTarget.CrankRight;
                    break;
                }

                if (_faucetTransform != null && (hitTransform == _faucetTransform || hitTransform.IsChildOf(_faucetTransform)))
                {
                    bestTarget = ActiveTouchTarget.FaucetSwivel;
                    break;
                }

                if (CurrentFocusMode == InteractionFocusMode.PlacementAndSheets &&
                    dist < closestDist &&
                    (hitTransform == _modelContainer || hitTransform.IsChildOf(_modelContainer)))
                {
                    closestDist = dist;
                    bestTarget = ActiveTouchTarget.CountertopDrag;
                }
            }

            _activeTouchTarget = bestTarget;
            if (_activeTouchTarget != ActiveTouchTarget.None)
            {
                _pointerInteractedWith3D = true;
            }
        }

        private void OnPointerDrag(Vector2 screenPos)
        {
            if (_pointerStartedOnUI || _activeTouchTarget == ActiveTouchTarget.None)
            {
                _previousPointerPos = screenPos;
                return;
            }

            Vector2 delta = screenPos - _previousPointerPos;
            _previousPointerPos = screenPos;

            switch (_activeTouchTarget)
            {
                case ActiveTouchTarget.CountertopDrag:
                    if (countertopCleaner != null && countertopCleaner.TryRaycastCountertop(screenPos, out Pose hitPose))
                    {
                        Vector3 currentPos = transform.position;
                        float lockedY = countertopCleaner.HasValidCountertop
                            ? countertopCleaner.DetectedCountertopPlane.center.y + flushHeightOffsetMeters
                            : hitPose.position.y + flushHeightOffsetMeters;

                        transform.position = Vector3.Lerp(
                            currentPos,
                            new Vector3(hitPose.position.x, lockedY, hitPose.position.z),
                            0.45f);
                        SyncCutoutAndInpaintingFootprint();
                    }
                    break;

                case ActiveTouchTarget.FaucetSwivel:
                    _targetFaucetAngle = Mathf.Clamp(
                        _targetFaucetAngle - delta.x * faucetTouchSensitivity,
                        -faucetMaxSwivelAngle,
                        faucetMaxSwivelAngle);
                    break;

                case ActiveTouchTarget.CrankLeft:
                    float leftInput = Mathf.Abs(delta.y) > Mathf.Abs(delta.x) ? delta.y : delta.x;
                    _targetCrankLeftAngle = Mathf.Clamp(
                        _targetCrankLeftAngle + leftInput * crankTouchSensitivity,
                        0f,
                        crankMaxOpenAngle);
                    break;

                case ActiveTouchTarget.CrankRight:
                    float rightInput = Mathf.Abs(delta.y) > Mathf.Abs(delta.x) ? delta.y : delta.x;
                    _targetCrankRightAngle = Mathf.Clamp(
                        _targetCrankRightAngle + rightInput * crankTouchSensitivity,
                        0f,
                        crankMaxOpenAngle);
                    break;
            }
        }

        private void OnPointerUp(Vector2 screenPos)
        {
            float duration = Time.unscaledTime - _pointerDownTime;
            float moveDist = Vector2.Distance(screenPos, _pointerDownPos);

            if (_pointerDownTime > 0f && !_pointerStartedOnUI && !_pointerInteractedWith3D && duration < 0.30f && moveDist < 24f)
            {
                OnBackgroundCleanTap?.Invoke();
            }

            _pointerDownTime = 0f;
            _pointerStartedOnUI = false;
            _pointerInteractedWith3D = false;
            _activeTouchTarget = ActiveTouchTarget.None;
        }

        private void UpdateKinematicsZeroAlloc()
        {
            float targetOpen = _isOpenState ? 1.0f : 0.0f;
            _currentOpenFactor = Mathf.SmoothDamp(_currentOpenFactor, targetOpen, ref _openVelocity, openCloseSmoothTime);

            float maxReferenceDegrees = Mathf.Max(Mathf.Abs(sheetV1OpenEulerOffset.x), 86f);
            float currentDoorDegrees = _currentOpenFactor * maxReferenceDegrees;

            // Conmutación automática en el umbral exacto de 1° (cero alocaciones):
            // <= 1° => Oculta 2020sink, grifo, mecanismos y hueco de 40 mm (tapa continua + láminas enrasadas)
            //  > 1° => Activa inmediatamente 2020sink a -40 mm, grifo, mecanismos y hueco con canto de 40 mm
            SyncClosedVsOpenInteriorVisibilityZeroAlloc(currentDoorDegrees > closedHideThresholdDegrees);

            if (_sheetV1Transform != null)
            {
                Quaternion openRotV1 = _sheetV1ClosedRot * Quaternion.Euler(sheetV1OpenEulerOffset);
                _sheetV1Transform.localRotation = Quaternion.Slerp(_sheetV1ClosedRot, openRotV1, _currentOpenFactor);
                _sheetV1Transform.localPosition = Vector3.Lerp(_sheetV1ClosedPos, _sheetV1ClosedPos + sheetV1OpenPositionOffset, _currentOpenFactor);
            }

            if (_sheetV2Transform != null)
            {
                Quaternion openRotV2 = _sheetV2ClosedRot * Quaternion.Euler(sheetV2OpenEulerOffset);
                _sheetV2Transform.localRotation = Quaternion.Slerp(_sheetV2ClosedRot, openRotV2, _currentOpenFactor);
                _sheetV2Transform.localPosition = Vector3.Lerp(_sheetV2ClosedPos, _sheetV2ClosedPos + sheetV2OpenPositionOffset, _currentOpenFactor);
            }

            float smoothStep = Time.deltaTime * 14.0f;

            if (_faucetTransform != null)
            {
                _currentFaucetAngle = Mathf.Lerp(_currentFaucetAngle, _targetFaucetAngle, smoothStep);
                _faucetTransform.localRotation = _faucetInitialRot * Quaternion.AngleAxis(_currentFaucetAngle, Vector3.up);
            }

            if (_crankLeftTransform != null)
            {
                _currentCrankLeftAngle = Mathf.Lerp(_currentCrankLeftAngle, _targetCrankLeftAngle, smoothStep);
                _crankLeftTransform.localRotation = _crankLeftInitialRot * Quaternion.AngleAxis(_currentCrankLeftAngle, crankLeftRotationAxis);
            }

            if (_crankRightTransform != null)
            {
                _currentCrankRightAngle = Mathf.Lerp(_currentCrankRightAngle, _targetCrankRightAngle, smoothStep);
                _crankRightTransform.localRotation = _crankRightInitialRot * Quaternion.AngleAxis(_currentCrankRightAngle, crankRightRotationAxis);
            }

            if (waterFlowController != null)
            {
                float maxAngle = Mathf.Max(1f, crankMaxOpenAngle);
                float safetyInterlock = _currentOpenFactor > 0.25f || _isOpenState ? 1.0f : 0.0f;
                float leftNorm = (_currentCrankLeftAngle / maxAngle) * safetyInterlock;
                float rightNorm = (_currentCrankRightAngle / maxAngle) * safetyInterlock;
                waterFlowController.SetValveOpenings(leftNorm, rightNorm);
            }
        }

        public void RotateOnCountertopY(float deltaDegrees)
        {
            transform.Rotate(Vector3.up, deltaDegrees, Space.World);
            SyncCutoutAndInpaintingFootprint();
        }

        private void SyncCutoutAndInpaintingFootprint()
        {
            if (cutoutGenerator != null)
            {
                cutoutGenerator.SyncCutoutToInpaintingShader();
            }
            else if (inpaintingController != null)
            {
                inpaintingController.UpdateiCLOMFootprint(
                    transform.position,
                    transform.right,
                    transform.forward,
                    _cachedHalfExtents);
            }
        }

        public void ToggleOpenClose()
        {
            SetOpenState(!_isOpenState);
        }

        public void SetOpenState(bool open)
        {
            _isOpenState = open;
            if (!open)
            {
                _targetCrankLeftAngle = 0f;
                _targetCrankRightAngle = 0f;
            }
            OnOpenStateChanged?.Invoke(_isOpenState);
        }

        public void SetInteractionFocusMode(InteractionFocusMode mode)
        {
            CurrentFocusMode = mode;
            if (mode == InteractionFocusMode.FaucetAndWater && !_isOpenState)
            {
                SetOpenState(true);
            }
        }

        public void ApplyFinishToSheetV1(int presetIndex)
        {
            if (presetIndex >= 0 && presetIndex < finishPresets.Length)
            {
                SheetFinishPreset p = finishPresets[presetIndex];
                ApplyCustomPBRToSheet(_sheetV1Renderers, _sheetV1PropBlock, p.albedoColor, p.metallic, p.smoothness);
            }
        }

        public void ApplyFinishToSheetV2(int presetIndex)
        {
            if (presetIndex >= 0 && presetIndex < finishPresets.Length)
            {
                SheetFinishPreset p = finishPresets[presetIndex];
                ApplyCustomPBRToSheet(_sheetV2Renderers, _sheetV2PropBlock, p.albedoColor, p.metallic, p.smoothness);
            }
        }

        public void ApplyCustomColorToSheetV1(Color color, float metallic = 0.05f, float smoothness = 0.82f)
        {
            ApplyCustomPBRToSheet(_sheetV1Renderers, _sheetV1PropBlock, color, metallic, smoothness);
        }

        public void ApplyCustomColorToSheetV2(Color color, float metallic = 0.05f, float smoothness = 0.82f)
        {
            ApplyCustomPBRToSheet(_sheetV2Renderers, _sheetV2PropBlock, color, metallic, smoothness);
        }

        private static void ApplyCustomPBRToSheet(
            List<Renderer> targetRenderers,
            MaterialPropertyBlock propBlock,
            Color albedo,
            float metallic,
            float smoothness)
        {
            float roughness = 1.0f - Mathf.Clamp01(smoothness);
            for (int i = 0; i < targetRenderers.Count; i++)
            {
                Renderer r = targetRenderers[i];
                if (r == null)
                {
                    continue;
                }

                r.GetPropertyBlock(propBlock);
                propBlock.SetColor(PropURPBaseColor, albedo);
                propBlock.SetFloat(PropURPMetallic, metallic);
                propBlock.SetFloat(PropURPSmoothness, smoothness);

                propBlock.SetColor(PropGltfBaseColor, albedo);
                propBlock.SetFloat(PropGltfMetallic, metallic);
                propBlock.SetFloat(PropGltfRoughness, roughness);
                r.SetPropertyBlock(propBlock);
            }
        }

        /// <summary>
        /// Activa o desactiva en memoria las mallas internas (2020sink, grifo, manillas, chasis inferior)
        /// y el hueco recortado de 40 mm según el umbral de apertura de 1°. Cero alocaciones de memoria.
        /// </summary>
        private void SyncClosedVsOpenInteriorVisibilityZeroAlloc(bool revealInteriorAndCutout)
        {
            if (_isInteriorCurrentlyRevealed == revealInteriorAndCutout)
            {
                return;
            }

            _isInteriorCurrentlyRevealed = revealInteriorAndCutout;
            bool renderInteriorNow = _isProductVisibleInComparison && _isInteriorCurrentlyRevealed;

            for (int i = 0; i < _interiorSubsurfaceRenderers.Count; i++)
            {
                Renderer r = _interiorSubsurfaceRenderers[i];
                if (r != null)
                {
                    r.enabled = renderInteriorNow;
                }
            }

            for (int i = 0; i < _interiorInteractiveColliders.Count; i++)
            {
                Collider c = _interiorInteractiveColliders[i];
                if (c != null)
                {
                    c.enabled = renderInteriorNow;
                }
            }

            if (cutoutGenerator != null)
            {
                cutoutGenerator.SetCutoutOpenState(revealInteriorAndCutout);
            }
        }

        /// <summary>
        /// Muestra u oculta instantáneamente en memoria todas las piezas del ensamblaje iCLOM y el agua
        /// respetando si las piezas internas deben permanecer ocultas en estado cerrado (<= 1°).
        /// </summary>
        public void SetProductVisibleInMemory(bool visible)
        {
            _isProductVisibleInComparison = visible;

            for (int i = 0; i < _topFlushSheetRenderers.Count; i++)
            {
                Renderer r = _topFlushSheetRenderers[i];
                if (r != null)
                {
                    r.enabled = visible;
                }
            }

            bool showInterior = visible && _isInteriorCurrentlyRevealed;
            for (int i = 0; i < _interiorSubsurfaceRenderers.Count; i++)
            {
                Renderer r = _interiorSubsurfaceRenderers[i];
                if (r != null)
                {
                    r.enabled = showInterior;
                }
            }

            for (int i = 0; i < _interiorInteractiveColliders.Count; i++)
            {
                Collider c = _interiorInteractiveColliders[i];
                if (c != null)
                {
                    c.enabled = showInterior;
                }
            }

            if (waterFlowController != null)
            {
                waterFlowController.SetComparisonVisibility(showInterior);
            }
        }
    }
}
