using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Controlador de síntesis de textura e inpainting en tiempo real para encimera y pared trasera.
    /// Alimenta el shader URP DiminishedCountertopInpaint con el feed limpio de cámara, la máscara semántica de Sentis,
    /// la huella de continuidad a ras de iCLOM y la estimación de luz ambiental real (ARCameraManager Light Estimation).
    /// Cumple presupuesto estricto de 60 FPS sin alocaciones de memoria en Update().
    /// </summary>
    public class SurfaceInpaintingController : MonoBehaviour
    {
        [Header("Dependencias AR y Iluminación")]
        [Tooltip("Gestor de cámara AR con Light Estimation habilitado (Ambient Intensity, Color y Main Light).")]
        [SerializeField] private ARCameraManager arCameraManager;

        [Tooltip("Componente de fondo de vídeo AR para capturar píxeles reales limpios de la encimera y pared.")]
        [SerializeField] private ARCameraBackground arCameraBackground;

        [Tooltip("Luz direccional principal URP que proyecta sombras reales de iCLOM sobre la encimera limpia.")]
        [SerializeField] private Light directionalSceneLight;

        [Header("Material y Parámetros de Síntesis URP")]
        [Tooltip("Material con el shader iCLOM/URP/DiminishedCountertopInpaint.")]
        [SerializeField] private Material inpaintMaterial;

        [Tooltip("Escala de resolución del buffer de cámara para síntesis (0.5 = mitad de resolución nativa, ideal para 60 FPS).")]
        [Range(0.25f, 1.0f)]
        [SerializeField] private float cameraFeedResolutionScale = 0.5f;

        [Tooltip("Intervalo en segundos para refrescar el parche limpio estabilizado de encimera.")]
        [SerializeField] private float patchStabilizationInterval = 0.75f;

        [Tooltip("Velocidad de interpolación suave de la luz estimada AR para evitar parpadeos.")]
        [SerializeField] private float lightSmoothingSpeed = 6.0f;

        [Tooltip("Suavizado perimetral en metros alrededor del modelo iCLOM para garantizar continuidad visual total.")]
        [Range(0.01f, 0.15f)]
        [SerializeField] private float iclomContinuityFeatherMeters = 0.045f;

        // Propiedades cacheadas de Shader (evita cualquier alocación de strings en Update)
        private static readonly int PropCameraFeedTex = Shader.PropertyToID("_CameraFeedTex");
        private static readonly int PropObjectMaskTex = Shader.PropertyToID("_ObjectMaskTex");
        private static readonly int PropSynthesizedPatchTex = Shader.PropertyToID("_SynthesizedPatchTex");
        private static readonly int PropUseCachedPatch = Shader.PropertyToID("_UseCachedPatch");
        private static readonly int PropGlobalInpaintWeight = Shader.PropertyToID("_GlobalInpaintWeight");
        private static readonly int PropHasExplicitCameraFeed = Shader.PropertyToID("_HasExplicitCameraFeed");

        private static readonly int PropICLOMCenterWS = Shader.PropertyToID("_iCLOMCenterWS");
        private static readonly int PropICLOMExtents = Shader.PropertyToID("_iCLOMExtents");
        private static readonly int PropICLOMRightWS = Shader.PropertyToID("_iCLOMRightWS");
        private static readonly int PropICLOMForwardWS = Shader.PropertyToID("_iCLOMForwardWS");
        private static readonly int PropContinuityFeather = Shader.PropertyToID("_ContinuityFeather");

        private static readonly int PropCutoutActive = Shader.PropertyToID("_CutoutActive");
        private static readonly int PropCutoutHalfSize = Shader.PropertyToID("_CutoutHalfSize");

        private static readonly int PropARLightColor = Shader.PropertyToID("_ARLightColor");
        private static readonly int PropARLightIntensity = Shader.PropertyToID("_ARLightIntensity");

        private RenderTexture _liveCameraFeedRT;
        private RenderTexture _stabilizedPatchRT;
        private float _patchTimer;
        private bool _diminishedEnabled = true;

        // Estado interpolado de estimación de luz real
        private Color _targetLightColor = Color.white;
        private Color _currentLightColor = Color.white;
        private float _targetLightIntensity = 1.0f;
        private float _currentLightIntensity = 1.0f;
        private Quaternion _targetLightRotation = Quaternion.Euler(50f, -30f, 0f);

        public Material InpaintMaterial => inpaintMaterial;
        public RenderTexture LiveCameraFeedRT => _liveCameraFeedRT;

        private void Awake()
        {
            EnsureMaterialExists();
            AllocateInpaintingBuffers();

            if (directionalSceneLight != null)
            {
                _targetLightRotation = directionalSceneLight.transform.rotation;
            }
        }

        private void OnEnable()
        {
            if (arCameraManager != null)
            {
                arCameraManager.frameReceived += OnARCameraFrameReceived;
            }
        }

        private void OnDisable()
        {
            if (arCameraManager != null)
            {
                arCameraManager.frameReceived -= OnARCameraFrameReceived;
            }

            Shader.SetGlobalFloat(PropHasExplicitCameraFeed, 0f);
        }

        private void OnDestroy()
        {
            if (_liveCameraFeedRT != null)
            {
                _liveCameraFeedRT.Release();
                Destroy(_liveCameraFeedRT);
            }

            if (_stabilizedPatchRT != null)
            {
                _stabilizedPatchRT.Release();
                Destroy(_stabilizedPatchRT);
            }
        }

        private void EnsureMaterialExists()
        {
            if (inpaintMaterial == null)
            {
                Shader shader = Shader.Find("iCLOM/URP/DiminishedCountertopInpaint");
                if (shader != null)
                {
                    inpaintMaterial = new Material(shader) { name = "M_DiminishedCountertopInpaint_Runtime" };
                }
            }
        }

        private void AllocateInpaintingBuffers()
        {
            int width = Mathf.Max(256, Mathf.RoundToInt(Screen.width * cameraFeedResolutionScale));
            int height = Mathf.Max(256, Mathf.RoundToInt(Screen.height * cameraFeedResolutionScale));

            _liveCameraFeedRT = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = "iCLOM_LiveCameraFeed_RT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _liveCameraFeedRT.Create();

            _stabilizedPatchRT = new RenderTexture(256, 256, 0, RenderTextureFormat.ARGB32)
            {
                name = "iCLOM_StabilizedCleanPatch_RT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Repeat
            };
            _stabilizedPatchRT.Create();

            if (inpaintMaterial != null)
            {
                inpaintMaterial.SetTexture(PropCameraFeedTex, _liveCameraFeedRT);
                inpaintMaterial.SetTexture(PropSynthesizedPatchTex, _stabilizedPatchRT);
                inpaintMaterial.SetFloat(PropContinuityFeather, iclomContinuityFeatherMeters);
                inpaintMaterial.SetFloat(PropGlobalInpaintWeight, 1.0f);
            }
        }

        private void Update()
        {
            if (inpaintMaterial == null)
            {
                return;
            }

            // 1. Captura en GPU del feed de cámara AR antes de dibujar geometría virtual (cero alocaciones)
            if (_diminishedEnabled && arCameraBackground != null && arCameraBackground.material != null)
            {
                Graphics.Blit(null, _liveCameraFeedRT, arCameraBackground.material);
                Shader.SetGlobalFloat(PropHasExplicitCameraFeed, 1.0f);

                _patchTimer += Time.deltaTime;
                if (_patchTimer >= patchStabilizationInterval)
                {
                    _patchTimer = 0f;
                    Graphics.Blit(_liveCameraFeedRT, _stabilizedPatchRT);
                    inpaintMaterial.SetFloat(PropUseCachedPatch, 1.0f);
                }
            }
            else
            {
                // Si el material de cámara nativa aún no está listo, el shader muestrea automáticamente _CameraOpaqueTexture
                Shader.SetGlobalFloat(PropHasExplicitCameraFeed, 0.0f);
            }

            // 2. Interpolación temporal suave de estimación lumínica AR sobre superficie e iluminación URP
            float dt = Time.deltaTime * lightSmoothingSpeed;
            _currentLightColor = Color.Lerp(_currentLightColor, _targetLightColor, dt);
            _currentLightIntensity = Mathf.Lerp(_currentLightIntensity, _targetLightIntensity, dt);

            inpaintMaterial.SetColor(PropARLightColor, _currentLightColor);
            inpaintMaterial.SetFloat(PropARLightIntensity, _currentLightIntensity);

            if (directionalSceneLight != null)
            {
                directionalSceneLight.color = _currentLightColor;
                directionalSceneLight.intensity = _currentLightIntensity;
                directionalSceneLight.transform.rotation = Quaternion.Slerp(
                    directionalSceneLight.transform.rotation,
                    _targetLightRotation,
                    dt);
            }
        }

        /// <summary>
        /// Recibe las métricas reales del sensor de cámara (ARKit / ARCore Light Estimation)
        /// para igualar brillo, temperatura de color, dirección de sombras y armónicos esféricos.
        /// </summary>
        private void OnARCameraFrameReceived(ARCameraFrameEventArgs args)
        {
            ARLightEstimationData lightData = args.lightEstimation;

            if (lightData.averageMainLightBrightness.HasValue)
            {
                _targetLightIntensity = Mathf.Clamp(lightData.averageMainLightBrightness.Value, 0.25f, 2.5f);
            }
            else if (lightData.averageBrightness.HasValue)
            {
                _targetLightIntensity = Mathf.Clamp(lightData.averageBrightness.Value * 1.35f, 0.25f, 2.5f);
            }

            if (lightData.mainLightColor.HasValue)
            {
                _targetLightColor = lightData.mainLightColor.Value;
            }
            else if (lightData.colorCorrection.HasValue)
            {
                _targetLightColor = lightData.colorCorrection.Value;
            }
            else if (lightData.averageColorTemperature.HasValue)
            {
                _targetLightColor = Mathf.CorrelatedColorTemperatureToRGB(lightData.averageColorTemperature.Value);
            }

            if (lightData.mainLightDirection.HasValue)
            {
                Vector3 dir = lightData.mainLightDirection.Value;
                if (dir.sqrMagnitude > 0.001f)
                {
                    _targetLightRotation = Quaternion.LookRotation(dir);
                }
            }

            if (lightData.ambientSphericalHarmonics.HasValue)
            {
                RenderSettings.ambientMode = AmbientMode.Skybox;
                RenderSettings.ambientProbe = lightData.ambientSphericalHarmonics.Value;
            }
        }

        /// <summary>
        /// Vincula la textura de máscara generada en GPU por Unity Sentis en ARCountertopCleaner.
        /// </summary>
        public void SetSegmentationMask(Texture maskTexture)
        {
            if (inpaintMaterial != null && maskTexture != null)
            {
                inpaintMaterial.SetTexture(PropObjectMaskTex, maskTexture);
            }
        }

        /// <summary>
        /// Sincroniza en cada cambio de pose la huella exacta del modelo iCLOM.glb sobre la encimera
        /// para eliminar cualquier junta, borde o desnivel cuando iCLOM está cerrado.
        /// </summary>
        public void UpdateiCLOMFootprint(Vector3 centerWS, Vector3 rightWS, Vector3 forwardWS, Vector3 halfExtents)
        {
            if (inpaintMaterial == null)
            {
                return;
            }

            inpaintMaterial.SetVector(PropICLOMCenterWS, new Vector4(centerWS.x, centerWS.y, centerWS.z, 1f));
            inpaintMaterial.SetVector(PropICLOMRightWS, new Vector4(rightWS.x, rightWS.y, rightWS.z, 0f));
            inpaintMaterial.SetVector(PropICLOMForwardWS, new Vector4(forwardWS.x, forwardWS.y, forwardWS.z, 0f));
            inpaintMaterial.SetVector(PropICLOMExtents, new Vector4(halfExtents.x, halfExtents.y, halfExtents.z, 0f));
            inpaintMaterial.SetFloat(PropContinuityFeather, iclomContinuityFeatherMeters);
        }

        /// <summary>
        /// Sincroniza el volumen del hueco bajo encimera (2020sink) y el espesor del canto vertical de 40 mm (0.04m)
        /// para perforar limpiamente el plano AR subyacente y proyectar correctamente los UVs del canto.
        /// </summary>
        public void UpdateUndermountCutout(
            bool cutoutActive,
            Vector3 centerWS,
            Vector3 rightWS,
            Vector3 forwardWS,
            Vector2 holeHalfExtentsXZ,
            float slabThicknessMeters,
            float cornerRadiusMeters,
            Vector3 outerDeckHalfExtents)
        {
            if (inpaintMaterial == null)
            {
                return;
            }

            inpaintMaterial.SetFloat(PropCutoutActive, cutoutActive ? 1.0f : 0.0f);
            inpaintMaterial.SetVector(
                PropCutoutHalfSize,
                new Vector4(holeHalfExtentsXZ.x, slabThicknessMeters, holeHalfExtentsXZ.y, cornerRadiusMeters));

            UpdateiCLOMFootprint(centerWS, rightWS, forwardWS, outerDeckHalfExtents);
        }

        /// <summary>
        /// Activa o desactiva la capa de reconstrucción limpia en tiempo real para el modo comparador "Antes / Después".
        /// </summary>
        public void SetDiminishedRealityEnabled(bool active)
        {
            _diminishedEnabled = active;
            if (inpaintMaterial != null)
            {
                inpaintMaterial.SetFloat(PropGlobalInpaintWeight, active ? 1.0f : 0.0f);
            }
        }
    }
}
