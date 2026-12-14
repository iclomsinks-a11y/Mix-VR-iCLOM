using UnityEngine;
using UnityEngine.Rendering;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Simulador físico y visual del caudal de agua para la grifería iCLOM.
    /// Vincula los ángulos de apertura de Crank_Left y Crank_Right a un chorro laminar procedural
    /// con shader URP RealisticWaterStream y un sistema de partículas de salpicadura sin alocaciones en Update().
    /// </summary>
    public class WaterFlowController : MonoBehaviour
    {
        [Header("Referencias de Boquilla y Shader URP")]
        [Tooltip("Transform de la boca del caño / aireador desde donde nace el chorro de agua.")]
        [SerializeField] private Transform spoutOutletTransform;

        [Tooltip("Material URP con el shader iCLOM/URP/RealisticWaterStream.")]
        [SerializeField] private Material waterStreamMaterial;

        [Tooltip("Sistema de partículas opcional para microgotas y espuma al impactar en la cubeta de iCLOM.")]
        [SerializeField] private ParticleSystem splashParticleSystem;

        [Header("Geometría y Física del Chorro")]
        [Tooltip("Longitud máxima de caída del chorro hacia el fondo del fregadero (metros).")]
        [Range(0.08f, 0.50f)]
        [SerializeField] private float streamDropLengthMeters = 0.24f;

        [Tooltip("Radio del aireador en la salida del caño (metros).")]
        [Range(0.004f, 0.025f)]
        [SerializeField] private float nozzleRadiusMeters = 0.009f;

        [Tooltip("Velocidad de respuesta suave de la válvula cerámica al girar las manillas.")]
        [SerializeField] private float valveResponseSpeed = 10.0f;

        [Tooltip("Tasa máxima de emisión de partículas de salpicadura con caudal al 100%.")]
        [SerializeField] private float maxSplashParticlesPerSecond = 85f;

        [Header("Mezcla Térmica Visual (Manilla Izquierda / Derecha)")]
        [Tooltip("Tinte cristalino con agua fría predominante.")]
        [SerializeField] private Color coldWaterTint = new Color(0.84f, 0.95f, 1.00f, 0.58f);

        [Tooltip("Tinte ligeramente más cálido/vaporoso al abrir agua caliente.")]
        [SerializeField] private Color warmWaterTint = new Color(0.92f, 0.96f, 0.99f, 0.64f);

        // IDs de propiedades de shader cacheados (cero GC)
        private static readonly int PropFlowRate = Shader.PropertyToID("_FlowRate");
        private static readonly int PropFlowSpeed = Shader.PropertyToID("_FlowSpeed");
        private static readonly int PropAerationAmount = Shader.PropertyToID("_AerationAmount");
        private static readonly int PropWaterTint = Shader.PropertyToID("_WaterTint");

        private const int RadialSegments = 12;
        private const int HeightRings = 6;

        private GameObject _streamMeshObject;
        private MeshFilter _streamMeshFilter;
        private MeshRenderer _streamMeshRenderer;
        private Mesh _streamMesh;
        private MaterialPropertyBlock _waterPropBlock;

        // Buffers pre-alocados para geometría del chorro (0 alocaciones en tiempo real)
        private Vector3[] _vertices;
        private Vector3[] _normals;
        private Vector2[] _uvs;
        private Color[] _colors;
        private int[] _triangles;

        private float _leftValveRatio;
        private float _rightValveRatio;
        private float _targetFlowNormalized;
        private float _currentFlowNormalized;
        private bool _forceHiddenByComparison;
        private Transform _targetSinkBasinTransform;
        private float _dynamicBasinBottomOffsetMeters = 0.24f;

        public float CurrentFlowNormalized => _currentFlowNormalized;
        public bool IsWaterFlowing => _currentFlowNormalized > 0.01f;

        private void Awake()
        {
            _waterPropBlock = new MaterialPropertyBlock();
            EnsureWaterMaterial();
            BuildProceduralStreamMesh();
            EnsureSplashParticleSystem();
            UpdateVisualVisibility(false);
        }

        private void OnDestroy()
        {
            if (_streamMesh != null)
            {
                Destroy(_streamMesh);
            }
        }

        private void EnsureWaterMaterial()
        {
            if (waterStreamMaterial == null)
            {
                Shader shader = Shader.Find("iCLOM/URP/RealisticWaterStream");
                if (shader != null)
                {
                    waterStreamMaterial = new Material(shader) { name = "M_iCLOM_WaterStream_Runtime" };
                }
            }
        }

        /// <summary>
        /// Construye una malla tubular cónica ligera que se estrecha por gravedad (efecto vena contracta).
        /// Se genera una única vez en Awake() para mantener 0 bytes de GC en Update().
        /// </summary>
        private void BuildProceduralStreamMesh()
        {
            _streamMeshObject = new GameObject("iCLOM_DynamicWaterStream");
            _streamMeshObject.transform.SetParent(transform, false);
            _streamMeshObject.layer = gameObject.layer;

            _streamMeshFilter = _streamMeshObject.AddComponent<MeshFilter>();
            _streamMeshRenderer = _streamMeshObject.AddComponent<MeshRenderer>();
            _streamMeshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _streamMeshRenderer.receiveShadows = false;
            _streamMeshRenderer.sharedMaterial = waterStreamMaterial;

            int vertCount = (RadialSegments + 1) * HeightRings;
            int triCount = RadialSegments * (HeightRings - 1) * 6;

            _vertices = new Vector3[vertCount];
            _normals = new Vector3[vertCount];
            _uvs = new Vector2[vertCount];
            _colors = new Color[vertCount];
            _triangles = new int[triCount];

            int vIdx = 0;
            for (int y = 0; y < HeightRings; y++)
            {
                float v = y / (float)(HeightRings - 1);
                // Estrechamiento físico natural por aceleración gravitatoria
                float taper = Mathf.Lerp(1.0f, 0.62f, Mathf.Sqrt(v));
                float radius = nozzleRadiusMeters * taper;
                float posY = -v * streamDropLengthMeters;

                for (int x = 0; x <= RadialSegments; x++)
                {
                    float u = x / (float)RadialSegments;
                    float angle = u * Mathf.PI * 2.0f;
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);

                    _vertices[vIdx] = new Vector3(cos * radius, posY, sin * radius);
                    _normals[vIdx] = new Vector3(cos, 0f, sin);
                    _uvs[vIdx] = new Vector2(u, v);
                    _colors[vIdx] = Color.white;
                    vIdx++;
                }
            }

            int tIdx = 0;
            int stride = RadialSegments + 1;
            for (int y = 0; y < HeightRings - 1; y++)
            {
                for (int x = 0; x < RadialSegments; x++)
                {
                    int i0 = y * stride + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;

                    _triangles[tIdx++] = i0;
                    _triangles[tIdx++] = i2;
                    _triangles[tIdx++] = i1;

                    _triangles[tIdx++] = i1;
                    _triangles[tIdx++] = i2;
                    _triangles[tIdx++] = i3;
                }
            }

            _streamMesh = new Mesh { name = "iCLOM_WaterColumnMesh" };
            _streamMesh.vertices = _vertices;
            _streamMesh.normals = _normals;
            _streamMesh.uv = _uvs;
            _streamMesh.colors = _colors;
            _streamMesh.triangles = _triangles;
            _streamMesh.RecalculateBounds();

            _streamMeshFilter.sharedMesh = _streamMesh;
        }

        /// <summary>
        /// Si no se asignó un ParticleSystem en el Inspector, configura uno ligero pre-alocado para salpicaduras en la cubeta.
        /// </summary>
        private void EnsureSplashParticleSystem()
        {
            if (splashParticleSystem != null)
            {
                return;
            }

            GameObject splashObj = new GameObject("iCLOM_WaterSplashParticles");
            splashObj.transform.SetParent(transform, false);
            splashObj.layer = gameObject.layer;

            splashParticleSystem = splashObj.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = splashParticleSystem.main;
            main.loop = true;
            main.playOnAwake = false;
            main.maxParticles = 96;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.36f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.25f, 0.65f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.004f, 0.011f);
            main.gravityModifier = 0.85f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = new Color(0.92f, 0.97f, 1.0f, 0.65f);

            ParticleSystem.EmissionModule emission = splashParticleSystem.emission;
            emission.rateOverTime = 0f;

            ParticleSystem.ShapeModule shape = splashParticleSystem.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 48f;
            shape.radius = 0.012f;
            shape.rotation = new Vector3(-90f, 0f, 0f);

            ParticleSystemRenderer psRenderer = splashObj.GetComponent<ParticleSystemRenderer>();
            if (psRenderer != null && waterStreamMaterial != null)
            {
                psRenderer.sharedMaterial = waterStreamMaterial;
                psRenderer.shadowCastingMode = ShadowCastingMode.Off;
            }
        }

        /// <summary>
        /// Asigna dinámicamente la boquilla del caño y la cubeta bajo encimera 2020sink (-40 mm)
        /// para que el chorro y las salpicaduras caigan con precisión física al fondo real del fregadero.
        /// </summary>
        public void BindSpoutOutlet(Transform outletTransform, int renderLayer, Transform sink2020Transform = null)
        {
            spoutOutletTransform = outletTransform;
            _targetSinkBasinTransform = sink2020Transform;
            gameObject.layer = renderLayer;

            if (_streamMeshObject != null)
            {
                _streamMeshObject.layer = renderLayer;
            }

            if (splashParticleSystem != null)
            {
                splashParticleSystem.gameObject.layer = renderLayer;
            }

            if (_targetSinkBasinTransform != null && spoutOutletTransform != null)
            {
                Renderer[] sinkRenderers = _targetSinkBasinTransform.GetComponentsInChildren<Renderer>(true);
                if (sinkRenderers != null && sinkRenderers.Length > 0)
                {
                    Bounds b = sinkRenderers[0].bounds;
                    for (int i = 1; i < sinkRenderers.Length; i++)
                    {
                        b.Encapsulate(sinkRenderers[i].bounds);
                    }

                    // Calcula caída vertical exacta desde la boca del aireador hasta el fondo interior de 2020sink encastrado a -40mm
                    float drop = spoutOutletTransform.position.y - (b.min.y + 0.015f);
                    if (drop > 0.08f && drop < 0.65f)
                    {
                        _dynamicBasinBottomOffsetMeters = drop;
                    }
                }
            }
            else
            {
                _dynamicBasinBottomOffsetMeters = streamDropLengthMeters;
            }
        }

        /// <summary>
        /// Recibe los factores de apertura normalizados (0..1) de Crank_Left y Crank_Right desde iCLOMInteractionController.
        /// </summary>
        public void SetValveOpenings(float leftCrankNormalized, float rightCrankNormalized)
        {
            _leftValveRatio = Mathf.Clamp01(leftCrankNormalized);
            _rightValveRatio = Mathf.Clamp01(rightCrankNormalized);

            // Cualquiera de las dos manillas activa caudal; ambas abiertas alcanzan el 100% de presión máxima
            float dominant = Mathf.Max(_leftValveRatio, _rightValveRatio);
            float combined = (_leftValveRatio + _rightValveRatio) * 0.5f;
            _targetFlowNormalized = Mathf.Clamp01(dominant * 0.72f + combined * 0.28f);
        }

        /// <summary>
        /// Cierra instantáneamente o fuerza ocultación durante el modo comparador "Antes / Después".
        /// </summary>
        public void SetComparisonVisibility(bool visible)
        {
            _forceHiddenByComparison = !visible;
            UpdateVisualVisibility(visible && _currentFlowNormalized > 0.008f);
        }

        private void Update()
        {
            _currentFlowNormalized = Mathf.MoveTowards(
                _currentFlowNormalized,
                _targetFlowNormalized,
                Time.deltaTime * valveResponseSpeed);

            bool shouldRender = !_forceHiddenByComparison && _currentFlowNormalized > 0.008f && spoutOutletTransform != null;
            UpdateVisualVisibility(shouldRender);

            if (!shouldRender)
            {
                return;
            }

            // 1. Alinear el nacimiento del chorro con la boca del aireador, cayendo siempre vertical por gravedad mundial
            Vector3 outletPos = spoutOutletTransform.position;
            _streamMeshObject.transform.SetPositionAndRotation(outletPos, Quaternion.identity);

            float radialScale = Mathf.Lerp(0.42f, 1.05f, _currentFlowNormalized);
            float verticalScale = _dynamicBasinBottomOffsetMeters / Mathf.Max(0.05f, streamDropLengthMeters);
            _streamMeshObject.transform.localScale = new Vector3(radialScale, verticalScale, radialScale);

            // 2. Actualizar propiedades ópticas del shader URP mediante MaterialPropertyBlock (0 alocaciones)
            float thermalBalance = (_leftValveRatio + _rightValveRatio) > 0.001f
                ? _leftValveRatio / (_leftValveRatio + _rightValveRatio)
                : 0f;
            Color blendedTint = Color.Lerp(coldWaterTint, warmWaterTint, thermalBalance);

            _streamMeshRenderer.GetPropertyBlock(_waterPropBlock);
            _waterPropBlock.SetFloat(PropFlowRate, _currentFlowNormalized);
            _waterPropBlock.SetFloat(PropFlowSpeed, Mathf.Lerp(3.2f, 8.0f, _currentFlowNormalized));
            _waterPropBlock.SetFloat(PropAerationAmount, Mathf.Lerp(0.15f, 0.52f, _currentFlowNormalized));
            _waterPropBlock.SetColor(PropWaterTint, blendedTint);
            _streamMeshRenderer.SetPropertyBlock(_waterPropBlock);

            // 3. Posicionar y modular partículas de impacto en el fondo interior de 2020sink
            if (splashParticleSystem != null)
            {
                Vector3 impactPoint = outletPos + Vector3.down * (_dynamicBasinBottomOffsetMeters * 0.96f);
                splashParticleSystem.transform.position = impactPoint;

                ParticleSystem.EmissionModule emission = splashParticleSystem.emission;
                emission.rateOverTime = _currentFlowNormalized * maxSplashParticlesPerSecond;

                if (!splashParticleSystem.isPlaying)
                {
                    splashParticleSystem.Play();
                }
            }
        }

        private void UpdateVisualVisibility(bool visible)
        {
            if (_streamMeshRenderer != null && _streamMeshRenderer.enabled != visible)
            {
                _streamMeshRenderer.enabled = visible;
            }

            if (splashParticleSystem != null && !visible && splashParticleSystem.isPlaying)
            {
                splashParticleSystem.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }
    }
}
