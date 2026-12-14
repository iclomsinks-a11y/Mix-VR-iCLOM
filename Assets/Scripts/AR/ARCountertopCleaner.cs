using System;
using System.Collections.Generic;
using Unity.Sentis;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Controlador principal de Realidad Disminuida (Diminished Reality) para la cocina.
    /// 1) Detecta el plano horizontal (encimera) y el plano vertical trasero (pared / salpicadero) con AR Foundation 6 y Depth API / LiDAR.
    /// 2) Ejecuta segmentación semántica en tiempo real con Unity Sentis en GPU para enmascarar fregadero actual,
    ///    grifería completa (base + cuello vertical), platos, estropajos, jaboneras y pequeños electrodomésticos.
    /// Diseñado para 60 FPS estrictos en móvil: cero alocaciones de memoria en Update().
    /// </summary>
    public class ARCountertopCleaner : MonoBehaviour
    {
        [Header("Referencias AR Foundation 6")]
        [Tooltip("Gestor de planos AR para detectar encimera horizontal y pared vertical trasera.")]
        [SerializeField] private ARPlaneManager arPlaneManager;

        [Tooltip("Gestor de raycast AR para posicionamiento y anclaje sobre la encimera.")]
        [SerializeField] private ARRaycastManager arRaycastManager;

        [Tooltip("Gestor de oclusión y profundidad (LiDAR en iOS / Depth API en Android).")]
        [SerializeField] private AROcclusionManager arOcclusionManager;

        [Tooltip("Fondo de cámara AR para capturar fotogramas de entrada hacia Unity Sentis.")]
        [SerializeField] private ARCameraBackground arCameraBackground;

        [Tooltip("Cámara principal AR.")]
        [SerializeField] private Camera arCamera;

        [Header("Controlador de Reconstrucción Visual (Inpainting)")]
        [Tooltip("Controlador encargado de aplicar el shader de síntesis limpia e iluminación real.")]
        [SerializeField] private SurfaceInpaintingController inpaintingController;

        [Header("IA en Dispositivo - Unity Sentis (Segmentación Semántica)")]
        [Tooltip("Modelo ONNX/Sentis de segmentación semántica de objetos de cocina (fregadero, grifo, vajilla, jabonera, electrodomésticos).")]
        [SerializeField] private ModelAsset segmentationModelAsset;

        [Tooltip("Backend de ejecución en dispositivo. GPUCompute recomendado para mantener 60 FPS en iOS Metal y Android Vulkan.")]
        [SerializeField] private BackendType sentisBackend = BackendType.GPUCompute;

        [Tooltip("Resolución cuadrada del tensor de entrada del modelo de segmentación (ej. 256 o 320).")]
        [SerializeField] private int modelInputResolution = 256;

        [Tooltip("Intervalo de fotogramas entre inferencias completas en GPU (2 = 30 Hz de máscara a 60 FPS de render).")]
        [Range(1, 6)]
        [SerializeField] private int inferenceFrameInterval = 2;

        [Tooltip("Nombre opcional de la capa de salida de máscara unificada en el modelo ONNX (vacío = salida principal).")]
        [SerializeField] private string customOutputLayerName = "";

        [Header("Heurística Espacial de Encimera y Salpicadero")]
        [Tooltip("Área mínima en m² para considerar un plano horizontal como encimera válida.")]
        [SerializeField] private float minCountertopAreaSqMeters = 0.12f;

        [Tooltip("Distancia máxima en metros entre el borde trasero de la encimera y un plano vertical para clasificarlo como pared trasera.")]
        [SerializeField] private float maxBacksplashDistanceMeters = 0.45f;

        [Tooltip("Generar malla vertical auxiliar de salpicadero en el borde trasero si la pared lisa aún no ha sido mallada por AR.")]
        [SerializeField] private bool generateFallbackBacksplashProxy = true;

        [Tooltip("Altura en metros del proxy vertical trasero para cubrir grifos altos frente a la pared.")]
        [SerializeField] private float fallbackBacksplashHeight = 0.55f;

        [Tooltip("Capa de renderizado dedicada a las superficies reconstruidas (para alternar en ComparisonManager).")]
        [SerializeField] private int diminishedSurfaceLayer = 0;

        // Estado público de detección espacial (lectura sin alocaciones)
        public ARPlane DetectedCountertopPlane { get; private set; }
        public ARPlane DetectedBacksplashPlane { get; private set; }
        public RenderTexture ObjectSegmentationMaskRT => _segmentationMaskRT;
        public bool HasValidCountertop => DetectedCountertopPlane != null && DetectedCountertopPlane.trackingState == TrackingState.Tracking;
        public bool CleaningActive { get; private set; } = true;

        /// <summary>
        /// Evento disparado una vez cuando se bloquea por primera vez una encimera estable para colocar iCLOM.
        /// </summary>
        public event Action<ARPlane, Vector3, Vector3> OnCountertopReady;

        // Recursos pre-alocados para inferencia Sentis (0 GC en Update)
        private Model _runtimeModel;
        private Worker _sentisWorker;
        private Tensor<float> _inputTensor;
        private TextureTransform _tensorTransform;
        private RenderTexture _modelInputRT;
        private RenderTexture _segmentationMaskRT;
        private bool _sentisReady;
        private int _frameCounter;
        private bool _hasNotifiedCountertopReady;

        // Listas pre-alocadas para evitar basura en el recolector de memoria
        private readonly List<ARPlane> _trackedHorizontalPlanes = new List<ARPlane>(16);
        private readonly List<ARPlane> _trackedVerticalPlanes = new List<ARPlane>(16);
        private readonly List<Renderer> _managedPlaneRenderers = new List<Renderer>(32);
        private readonly List<ARRaycastHit> _raycastHitsBuffer = new List<ARRaycastHit>(8);

        // Proxy vertical auxiliar para cubrir el cuerpo vertical del grifo viejo cuando la pared es blanca/sin textura
        private GameObject _backsplashProxyObject;
        private MeshRenderer _backsplashProxyRenderer;
        private Mesh _backsplashProxyMesh;
        private readonly Vector3[] _proxyVertices = new Vector3[4];
        private readonly Vector3[] _proxyNormals = new Vector3[4];
        private readonly Vector2[] _proxyUVs = new Vector2[4];
        private readonly Color[] _proxyColors = new Color[4];
        private static readonly int[] ProxyTriangles = { 0, 2, 1, 2, 3, 1 };

        // Cache de estado para actualizar vértices del proxy trasero solo si cambian las dimensiones o pose
        private Vector3 _lastProxyOrigin;
        private float _lastProxyHalfWidth;

        private void Awake()
        {
            if (arCamera == null)
            {
                arCamera = Camera.main;
            }

            AllocateRenderTextures();
            InitializeSentisPipeline();
            InitializeFallbackBacksplashProxy();
        }

        private void OnEnable()
        {
            ConfigureARSubsystems();

            if (arPlaneManager != null)
            {
                arPlaneManager.trackablesChanged.AddListener(OnPlanesChanged);
            }
        }

        private void OnDisable()
        {
            if (arPlaneManager != null)
            {
                arPlaneManager.trackablesChanged.RemoveListener(OnPlanesChanged);
            }
        }

        private void OnDestroy()
        {
            _sentisWorker?.Dispose();
            _inputTensor?.Dispose();

            if (_modelInputRT != null)
            {
                _modelInputRT.Release();
                Destroy(_modelInputRT);
            }

            if (_segmentationMaskRT != null)
            {
                _segmentationMaskRT.Release();
                Destroy(_segmentationMaskRT);
            }

            if (_backsplashProxyMesh != null)
            {
                Destroy(_backsplashProxyMesh);
            }
        }

        /// <summary>
        /// Activa detección simultánea de planos horizontales (encimera) y verticales (pared) más Depth API / LiDAR.
        /// </summary>
        private void ConfigureARSubsystems()
        {
            if (arPlaneManager != null)
            {
                arPlaneManager.requestedDetectionMode = PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical;
            }

            if (arOcclusionManager != null)
            {
                arOcclusionManager.requestedEnvironmentDepthMode = EnvironmentDepthMode.Best;
                arOcclusionManager.environmentDepthTemporalSmoothingRequested = true;
            }
        }

        /// <summary>
        /// Pre-aloja los RenderTextures de entrada IA y salida de máscara semántica.
        /// </summary>
        private void AllocateRenderTextures()
        {
            int res = Mathf.Clamp(modelInputResolution, 128, 512);

            _modelInputRT = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "iCLOM_SentisInput_RT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _modelInputRT.Create();

            _segmentationMaskRT = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "iCLOM_ObjectMask_RT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _segmentationMaskRT.Create();

            // Inicializa máscara limpia a negro (sin objetos detectados hasta el primer pase)
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = _segmentationMaskRT;
            GL.Clear(false, true, Color.black);
            RenderTexture.active = previous;
        }

        /// <summary>
        /// Carga el grafo neuronal en Unity Sentis y pre-aloja el Tensor<float> de entrada para cero alocaciones por frame.
        /// </summary>
        private void InitializeSentisPipeline()
        {
            _sentisReady = false;
            if (segmentationModelAsset == null)
            {
                return;
            }

            try
            {
                _runtimeModel = ModelLoader.Load(segmentationModelAsset);
                _sentisWorker = new Worker(_runtimeModel, sentisBackend);

                int res = _modelInputRT.width;
                _inputTensor = new Tensor<float>(new TensorShape(1, 3, res, res));
                _tensorTransform = new TextureTransform().SetDimensions(res, res, 3).SetTensorLayout(TensorLayout.NCHW);
                _sentisReady = true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[ARCountertopCleaner] Error al inicializar Unity Sentis: {ex.Message}");
                _sentisReady = false;
            }
        }

        /// <summary>
        /// Crea un plano vertical ligero que se ancla automáticamente al borde trasero de la encimera
        /// para garantizar que el cuerpo vertical del grifo antiguo frente a la pared quede 100% cubierto.
        /// </summary>
        private void InitializeFallbackBacksplashProxy()
        {
            _backsplashProxyMesh = new Mesh { name = "iCLOM_BacksplashProxyMesh" };
            _backsplashProxyMesh.MarkDynamic();

            for (int i = 0; i < 4; i++)
            {
                _proxyVertices[i] = Vector3.zero;
                _proxyNormals[i] = Vector3.forward;
            }

            _proxyUVs[0] = new Vector2(0f, 0f);
            _proxyUVs[1] = new Vector2(1f, 0f);
            _proxyUVs[2] = new Vector2(0f, 1f);
            _proxyUVs[3] = new Vector2(1f, 1f);

            _proxyColors[0] = Color.white;
            _proxyColors[1] = Color.white;
            _proxyColors[2] = new Color(1f, 1f, 1f, 0f);
            _proxyColors[3] = new Color(1f, 1f, 1f, 0f);

            _backsplashProxyMesh.SetVertices(_proxyVertices);
            _backsplashProxyMesh.SetNormals(_proxyNormals);
            _backsplashProxyMesh.SetUVs(0, _proxyUVs);
            _backsplashProxyMesh.SetColors(_proxyColors);
            _backsplashProxyMesh.SetTriangles(ProxyTriangles, 0);

            _backsplashProxyObject = new GameObject("iCLOM_VerticalBacksplashProxy");
            _backsplashProxyObject.transform.SetParent(transform, false);
            _backsplashProxyObject.layer = diminishedSurfaceLayer;

            MeshFilter mf = _backsplashProxyObject.AddComponent<MeshFilter>();
            mf.sharedMesh = _backsplashProxyMesh;

            _backsplashProxyRenderer = _backsplashProxyObject.AddComponent<MeshRenderer>();
            _backsplashProxyRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _backsplashProxyRenderer.receiveShadows = true;

            if (inpaintingController != null && inpaintingController.InpaintMaterial != null)
            {
                _backsplashProxyRenderer.sharedMaterial = inpaintingController.InpaintMaterial;
            }

            _backsplashProxyObject.SetActive(false);
        }

        private void Update()
        {
            if (!CleaningActive)
            {
                return;
            }

            _frameCounter++;

            // 1. Ejecución de segmentación semántica en GPU en intervalo controlado (cero alocaciones de memoria)
            if (_frameCounter % inferenceFrameInterval == 0)
            {
                ExecuteSemanticSegmentationStep();
            }

            // 2. Actualización del proxy vertical trasero si tenemos encimera activa y no hay plano vertical AR completo
            if (generateFallbackBacksplashProxy && HasValidCountertop)
            {
                UpdateBacksplashProxyTransform();
            }
        }

        /// <summary>
        /// Ejecuta el pase de segmentación semántica en dispositivo con Unity Sentis sin bloquear la CPU ni generar GC.
        /// Enmascara fregadero antiguo, grifo (base + cuello vertical), platos, estropajos, jaboneras y electrodomésticos.
        /// </summary>
        private void ExecuteSemanticSegmentationStep()
        {
            // Capturamos el frame actual de la cámara AR hacia el buffer cuadrado de entrada
            if (arCameraBackground != null && arCameraBackground.material != null)
            {
                Graphics.Blit(null, _modelInputRT, arCameraBackground.material);
            }
            else if (inpaintingController != null && inpaintingController.LiveCameraFeedRT != null)
            {
                Graphics.Blit(inpaintingController.LiveCameraFeedRT, _modelInputRT);
            }
            else
            {
                return;
            }

            if (_sentisReady && _sentisWorker != null)
            {
                // Conversión directa GPU Texture -> Tensor NCHW pre-alocado
                TextureConverter.ToTensor(_modelInputRT, _inputTensor, _tensorTransform);
                _sentisWorker.Schedule(_inputTensor);

                Tensor<float> outputTensor = string.IsNullOrEmpty(customOutputLayerName)
                    ? _sentisWorker.PeekOutput() as Tensor<float>
                    : _sentisWorker.PeekOutput(customOutputLayerName) as Tensor<float>;

                if (outputTensor != null)
                {
                    // Volcado directo en GPU hacia la textura de máscara consumida por el shader URP
                    TextureConverter.RenderToTexture(outputTensor, _segmentationMaskRT);
                }
            }
            else
            {
                // Modo respaldo espacial sin modelo ONNX asignado: utiliza profundidad LiDAR/Depth API o máscara suave central
                if (arOcclusionManager != null && arOcclusionManager.environmentDepthTexture != null)
                {
                    Graphics.Blit(arOcclusionManager.environmentDepthTexture, _segmentationMaskRT);
                }
            }

            if (inpaintingController != null)
            {
                inpaintingController.SetSegmentationMask(_segmentationMaskRT);
            }
        }

        /// <summary>
        /// Callback de AR Foundation 6 (ARTrackablesChangedEventArgs) al detectar, actualizar o fusionar planos.
        /// </summary>
        private void OnPlanesChanged(ARTrackablesChangedEventArgs<ARPlane> args)
        {
            var added = args.added;
            for (int i = 0; i < added.Count; i++)
            {
                RegisterOrUpdatePlane(added[i]);
            }

            var updated = args.updated;
            for (int i = 0; i < updated.Count; i++)
            {
                RegisterOrUpdatePlane(updated[i]);
            }

            var removed = args.removed;
            for (int i = 0; i < removed.Count; i++)
            {
                ARPlane removedPlane = removed[i].Value;
                if (removedPlane != null)
                {
                    UnregisterPlane(removedPlane);
                }
            }

            EvaluateBestCountertopAndBacksplash();
        }

        private void RegisterOrUpdatePlane(ARPlane plane)
        {
            if (plane == null)
            {
                return;
            }

            plane.gameObject.layer = diminishedSurfaceLayer;

            MeshRenderer planeRenderer = plane.GetComponent<MeshRenderer>();
            if (planeRenderer != null)
            {
                if (inpaintingController != null && inpaintingController.InpaintMaterial != null)
                {
                    planeRenderer.sharedMaterial = inpaintingController.InpaintMaterial;
                }

                planeRenderer.receiveShadows = true;
                planeRenderer.shadowCastingMode = ShadowCastingMode.Off;

                if (!_managedPlaneRenderers.Contains(planeRenderer))
                {
                    _managedPlaneRenderers.Add(planeRenderer);
                }
            }

            if (plane.alignment == PlaneAlignment.HorizontalUp)
            {
                if (!_trackedHorizontalPlanes.Contains(plane))
                {
                    _trackedHorizontalPlanes.Add(plane);
                }
            }
            else if (plane.alignment == PlaneAlignment.Vertical)
            {
                if (!_trackedVerticalPlanes.Contains(plane))
                {
                    _trackedVerticalPlanes.Add(plane);
                }
            }
        }

        private void UnregisterPlane(ARPlane plane)
        {
            _trackedHorizontalPlanes.Remove(plane);
            _trackedVerticalPlanes.Remove(plane);

            MeshRenderer planeRenderer = plane.GetComponent<MeshRenderer>();
            if (planeRenderer != null)
            {
                _managedPlaneRenderers.Remove(planeRenderer);
            }

            if (DetectedCountertopPlane == plane)
            {
                DetectedCountertopPlane = null;
            }

            if (DetectedBacksplashPlane == plane)
            {
                DetectedBacksplashPlane = null;
            }
        }

        /// <summary>
        /// Selecciona el plano horizontal principal (encimera) y vincula la pared vertical trasera (salpicadero).
        /// </summary>
        private void EvaluateBestCountertopAndBacksplash()
        {
            ARPlane bestCountertop = null;
            float bestScore = -1f;
            Vector3 camPos = arCamera != null ? arCamera.transform.position : Vector3.zero;
            Vector3 camForward = arCamera != null ? arCamera.transform.forward : Vector3.forward;

            for (int i = 0; i < _trackedHorizontalPlanes.Count; i++)
            {
                ARPlane candidate = _trackedHorizontalPlanes[i];
                if (candidate == null || candidate.trackingState != TrackingState.Tracking)
                {
                    continue;
                }

                float area = candidate.size.x * candidate.size.y;
                if (area < minCountertopAreaSqMeters)
                {
                    continue;
                }

                // Priorizamos superficies situadas por debajo de la altura del móvil (encimera típica frente al usuario)
                float heightDelta = camPos.y - candidate.center.y;
                float ergonomicBonus = (heightDelta > 0.10f && heightDelta < 1.35f) ? 2.0f : 0.6f;

                Vector3 toPlane = candidate.center - camPos;
                float viewAlignment = Mathf.Max(0.1f, Vector3.Dot(toPlane.normalized, camForward));
                float score = area * ergonomicBonus * viewAlignment;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestCountertop = candidate;
                }
            }

            if (bestCountertop != null)
            {
                DetectedCountertopPlane = bestCountertop;

                // Buscamos el plano vertical trasero más cercano al borde posterior de la encimera
                ARPlane bestWall = null;
                float closestWallDist = maxBacksplashDistanceMeters;
                Vector3 rearReference = bestCountertop.center + Vector3.ProjectOnPlane(camForward, Vector3.up).normalized * (bestCountertop.extents.y);

                for (int i = 0; i < _trackedVerticalPlanes.Count; i++)
                {
                    ARPlane wallCandidate = _trackedVerticalPlanes[i];
                    if (wallCandidate == null || wallCandidate.trackingState != TrackingState.Tracking)
                    {
                        continue;
                    }

                    Vector3 closestPoint = wallCandidate.transform.position;
                    float horizontalDist = Vector2.Distance(
                        new Vector2(rearReference.x, rearReference.z),
                        new Vector2(closestPoint.x, closestPoint.z));

                    if (horizontalDist < closestWallDist)
                    {
                        closestWallDist = horizontalDist;
                        bestWall = wallCandidate;
                    }
                }

                DetectedBacksplashPlane = bestWall;

                if (!_hasNotifiedCountertopReady)
                {
                    _hasNotifiedCountertopReady = true;
                    Vector3 wallNormal = bestWall != null
                        ? bestWall.normal
                        : -Vector3.ProjectOnPlane(camForward, Vector3.up).normalized;

                    OnCountertopReady?.Invoke(DetectedCountertopPlane, DetectedCountertopPlane.center, wallNormal);
                }
            }
        }

        /// <summary>
        /// Posiciona y actualiza sin alocaciones la geometría vertical trasera cuando AR aún no ha detectado la pared lisa,
        /// asegurando que el cuerpo vertical del grifo antiguo quede limpiamente reconstruido.
        /// </summary>
        private void UpdateBacksplashProxyTransform()
        {
            if (_backsplashProxyObject == null)
            {
                return;
            }

            bool needProxy = DetectedBacksplashPlane == null && CleaningActive;
            if (_backsplashProxyObject.activeSelf != needProxy)
            {
                _backsplashProxyObject.SetActive(needProxy);
            }

            if (!needProxy || DetectedCountertopPlane == null || arCamera == null)
            {
                return;
            }

            Vector3 camForwardFlat = Vector3.ProjectOnPlane(arCamera.transform.forward, Vector3.up);
            if (camForwardFlat.sqrMagnitude < 0.001f)
            {
                camForwardFlat = Vector3.forward;
            }
            camForwardFlat.Normalize();

            Vector3 planeCenter = DetectedCountertopPlane.center;
            float halfWidth = Mathf.Max(0.45f, DetectedCountertopPlane.extents.x);
            float rearDepth = Mathf.Max(0.22f, DetectedCountertopPlane.extents.y);

            Vector3 proxyOrigin = planeCenter + camForwardFlat * rearDepth;
            Quaternion proxyRot = Quaternion.LookRotation(-camForwardFlat, Vector3.up);

            _backsplashProxyObject.transform.SetPositionAndRotation(proxyOrigin, proxyRot);

            if (Mathf.Abs(halfWidth - _lastProxyHalfWidth) > 0.005f ||
                (proxyOrigin - _lastProxyOrigin).sqrMagnitude > 0.0001f)
            {
                _lastProxyHalfWidth = halfWidth;
                _lastProxyOrigin = proxyOrigin;

                _proxyVertices[0] = new Vector3(-halfWidth, -0.02f, 0f);
                _proxyVertices[1] = new Vector3( halfWidth, -0.02f, 0f);
                _proxyVertices[2] = new Vector3(-halfWidth, fallbackBacksplashHeight, 0f);
                _proxyVertices[3] = new Vector3( halfWidth, fallbackBacksplashHeight, 0f);

                _backsplashProxyMesh.SetVertices(_proxyVertices);
                _backsplashProxyMesh.RecalculateBounds();
            }
        }

        /// <summary>
        /// Realiza un raycast AR sin generar basura en memoria sobre el plano horizontal de la encimera.
        /// </summary>
        public bool TryRaycastCountertop(Vector2 screenPosition, out Pose hitPose)
        {
            hitPose = Pose.identity;
            if (arRaycastManager == null)
            {
                return false;
            }

            _raycastHitsBuffer.Clear();
            if (arRaycastManager.Raycast(screenPosition, _raycastHitsBuffer, TrackableType.PlaneWithinPolygon))
            {
                for (int i = 0; i < _raycastHitsBuffer.Count; i++)
                {
                    ARRaycastHit hit = _raycastHitsBuffer[i];
                    ARPlane hitPlane = arPlaneManager != null ? arPlaneManager.GetPlane(hit.trackableId) : null;
                    if (hitPlane == null || hitPlane.alignment == PlaneAlignment.HorizontalUp)
                    {
                        hitPose = hit.pose;
                        return true;
                    }
                }
            }

            // Respaldo matemático contra el plano infinito de la encimera detectada para arrastre suave continuo
            if (HasValidCountertop && arCamera != null)
            {
                Ray ray = arCamera.ScreenPointToRay(screenPosition);
                Plane infiniteCountertop = new Plane(Vector3.up, DetectedCountertopPlane.center);
                if (infiniteCountertop.Raycast(ray, out float enter) && enter > 0.1f && enter < 5.0f)
                {
                    hitPose = new Pose(ray.GetPoint(enter), DetectedCountertopPlane.transform.rotation);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Activa o desactiva al instante todas las mallas de limpieza en memoria sin perder el tracking AR.
        /// Invocado por ComparisonManager para el botón "Antes / Después".
        /// </summary>
        public void SetCleaningLayerVisible(bool visible)
        {
            CleaningActive = visible;

            for (int i = 0; i < _managedPlaneRenderers.Count; i++)
            {
                Renderer r = _managedPlaneRenderers[i];
                if (r != null)
                {
                    r.enabled = visible;
                }
            }

            if (_backsplashProxyObject != null)
            {
                _backsplashProxyObject.SetActive(visible && generateFallbackBacksplashProxy && DetectedBacksplashPlane == null && HasValidCountertop);
            }

            if (inpaintingController != null)
            {
                inpaintingController.SetDiminishedRealityEnabled(visible);
            }
        }
    }
}
