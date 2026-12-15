using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Generador procedural de alta precisión para instalación bajo encimera (Undermount) de 2020sink:
    /// 1) Adapta el hueco sobre la encimera reconstruida al contorno exacto del perímetro superior de 2020sink.
    /// 2) Genera proceduralmente un canto / pared interior vertical de 40 mm (0.04f metros) con micro-bisel superior
    ///    y proyección UV métrica continua para proyectar la misma textura muestreada de la encimera real del usuario.
    /// 3) Encastra y sella geométricamente la pieza 2020sink exactamente a -40 mm (-0.04f m) bajo la cara superior.
    /// Cero alocaciones de memoria en Update() para garantizar 60 FPS estrictos en dispositivos móviles.
    /// </summary>
    public class CountertopCutoutGenerator : MonoBehaviour
    {
        [Header("Dependencias de Renderizado URP")]
        [Tooltip("Controlador de síntesis de textura que provee el material DiminishedCountertopInpaint.")]
        [SerializeField] private SurfaceInpaintingController inpaintingController;

        [Tooltip("Capa de renderizado Diminished Reality (conmutada al instante por ComparisonManager).")]
        [SerializeField] private int diminishedSurfaceLayer = 8;

        [Header("Especificación Física Bajo Encimera (40 mm)")]
        [Tooltip("Espesor exacto del canto vertical recortado de la encimera (0.04f = 40 mm).")]
        [SerializeField] private float countertopThicknessMeters = 0.04f;

        [Tooltip("Solape interior del ala de montaje bajo encimera de 2020sink respecto a su borde exterior (metros).")]
        [SerializeField] private float undermountFlangeOverlapMeters = 0.021f;

        [Tooltip("Radio de curvatura de las 4 esquinas interiores del hueco recortado (metros).")]
        [Range(0.004f, 0.080f)]
        [SerializeField] private float innerCornerRadiusMeters = 0.022f;

        [Tooltip("Tamaño del micro-bisel pulido en la arista superior del canto de 40 mm (metros).")]
        [Range(0.0005f, 0.005f)]
        [SerializeField] private float topBevelMeters = 0.002f;

        [Tooltip("Extensión exterior de la corona de encimera limpia para tapar cualquier fregadero convencional más grande (metros).")]
        [SerializeField] private Vector2 outerCleanDeckMarginMeters = new Vector2(0.28f, 0.22f);

        [Tooltip("Subdivisiones por esquina redondeada (8 = 36 segmentos perimetrales suaves y ultraligeros en GPU).")]
        [Range(4, 16)]
        [SerializeField] private int cornerSubdivisions = 8;

        // Dimensiones por defecto verificadas sobre el CAD real de 2020sink.glb (590x440 exterior -> ~548x397 hueco interior)
        private Vector2 _cutoutHalfExtentsXZ = new Vector2(0.274f, 0.1985f);
        private Vector2 _cutoutLocalCenterXZ = Vector2.zero;

        private GameObject _cutoutMeshObject;
        private MeshFilter _cutoutMeshFilter;
        private MeshRenderer _cutoutMeshRenderer;
        private Mesh _cutoutMesh;

        // Tapa continua sin hueco abierto (activa cuando iCLOM está cerrado <= 1°)
        private GameObject _closedCapObject;
        private MeshFilter _closedCapFilter;
        private MeshRenderer _closedCapRenderer;
        private Mesh _closedCapMesh;

        // Máscara Oclusora de Profundidad tipo Portal (ColorMask 0, ZWrite On) para que 2020sink
        // SOLO se vea mirando a través de la boca del hueco de la encimera y jamás sobresalga por fuera
        private GameObject _depthPortalObject;
        private MeshFilter _depthPortalFilter;
        private MeshRenderer _depthPortalRenderer;
        private Mesh _depthPortalMesh;
        private Material _depthPortalMaterial;

        // Buffers reutilizables pre-alocados (evita basura en memoria si se regenera el contorno)
        private readonly List<Vector3> _vertices = new List<Vector3>(256);
        private readonly List<Vector3> _normals = new List<Vector3>(256);
        private readonly List<Vector2> _uvs = new List<Vector2>(256);
        private readonly List<Vector3> _rimAnchors = new List<Vector3>(256);
        private readonly List<Color> _colors = new List<Color>(256);
        private readonly List<int> _triangles = new List<int>(1024);

        private Vector2[] _perimeterPoints;
        private Vector2[] _perimeterOutwardNormals;
        private float[] _perimeterArcLengths;

        private bool _isInitialized;
        private bool _isVisible = true;
        private bool _isCutoutOpen; // false cuando doorAngle <= 1° (tapa continua); true cuando doorAngle > 1° (hueco 40 mm)

        public float CountertopThicknessMeters => countertopThicknessMeters;
        public Vector2 CutoutHalfExtentsXZ => _cutoutHalfExtentsXZ;
        public float InnerCornerRadiusMeters => innerCornerRadiusMeters;

        private void Awake()
        {
            InitializeCutoutMeshObject();
        }

        private void OnDestroy()
        {
            if (_cutoutMesh != null)
            {
                Destroy(_cutoutMesh);
            }

            if (_closedCapMesh != null)
            {
                Destroy(_closedCapMesh);
            }

            if (_depthPortalMesh != null)
            {
                Destroy(_depthPortalMesh);
            }

            if (_depthPortalMaterial != null)
            {
                Destroy(_depthPortalMaterial);
            }
        }

        private void InitializeCutoutMeshObject()
        {
            if (_isInitialized)
            {
                return;
            }

            _cutoutMesh = new Mesh { name = "iCLOM_40mm_UndermountCutout_Mesh" };

            _cutoutMeshObject = new GameObject("iCLOM_40mm_CountertopCutout");
            _cutoutMeshObject.transform.SetParent(transform, false);
            _cutoutMeshObject.layer = diminishedSurfaceLayer;

            _cutoutMeshFilter = _cutoutMeshObject.AddComponent<MeshFilter>();
            _cutoutMeshFilter.sharedMesh = _cutoutMesh;

            _cutoutMeshRenderer = _cutoutMeshObject.AddComponent<MeshRenderer>();
            _cutoutMeshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _cutoutMeshRenderer.receiveShadows = true;

            if (inpaintingController != null && inpaintingController.InpaintMaterial != null)
            {
                _cutoutMeshRenderer.sharedMaterial = inpaintingController.InpaintMaterial;
            }

            _closedCapMesh = new Mesh { name = "iCLOM_ClosedContinuousInpaintCap_Mesh" };

            _closedCapObject = new GameObject("iCLOM_ClosedContinuousInpaintCap");
            _closedCapObject.transform.SetParent(transform, false);
            _closedCapObject.layer = diminishedSurfaceLayer;

            _closedCapFilter = _closedCapObject.AddComponent<MeshFilter>();
            _closedCapFilter.sharedMesh = _closedCapMesh;

            _closedCapRenderer = _closedCapObject.AddComponent<MeshRenderer>();
            _closedCapRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _closedCapRenderer.receiveShadows = true;

            if (inpaintingController != null && inpaintingController.InpaintMaterial != null)
            {
                _closedCapRenderer.sharedMaterial = inpaintingController.InpaintMaterial;
            }

            _depthPortalMesh = new Mesh { name = "iCLOM_DepthPortalOccluder_Mesh" };
            _depthPortalObject = new GameObject("iCLOM_DepthPortalOccluder");
            _depthPortalObject.transform.SetParent(transform, false);
            _depthPortalObject.layer = diminishedSurfaceLayer;

            _depthPortalFilter = _depthPortalObject.AddComponent<MeshFilter>();
            _depthPortalFilter.sharedMesh = _depthPortalMesh;

            _depthPortalRenderer = _depthPortalObject.AddComponent<MeshRenderer>();
            _depthPortalRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _depthPortalRenderer.receiveShadows = false;

            Shader portalShader = Shader.Find("iCLOM/URP/DepthPortalMask");
            if (portalShader != null)
            {
                _depthPortalMaterial = new Material(portalShader) { name = "M_DepthPortalMask_Runtime" };
                _depthPortalRenderer.sharedMaterial = _depthPortalMaterial;
            }

            _cutoutMeshObject.SetActive(false);
            _closedCapObject.SetActive(false);
            _depthPortalObject.SetActive(false);
            _isInitialized = true;
        }

        /// <summary>
        /// Analiza la geometría real de la pieza 2020sink cargada por iCLOMAssemblyLoader:
        /// 1) Encastra 2020sink exactamente a -40 mm (-0.04f m) por debajo de la cara superior de la encimera reconstruida.
        /// 2) Extrae el contorno superior exacto de la cubeta y construye la corona limpia + canto vertical de 40 mm.
        /// </summary>
        public void AdaptCutoutAndMount2020Sink(Transform sink2020Transform, Transform assemblyRootTransform)
        {
            InitializeCutoutMeshObject();

            if (inpaintingController != null && inpaintingController.InpaintMaterial != null)
            {
                _cutoutMeshRenderer.sharedMaterial = inpaintingController.InpaintMaterial;
                _closedCapRenderer.sharedMaterial = inpaintingController.InpaintMaterial;
            }

            if (sink2020Transform != null && assemblyRootTransform != null)
            {
                Extract2020SinkContourAndMountAtMinus40mm(sink2020Transform, assemblyRootTransform);
            }

            RebuildProcedural40mmCutoutMesh();
            RebuildClosedContinuousCapMesh();
            RebuildDepthPortalOccluderMesh();

            _cutoutMeshObject.SetActive(true);
            _closedCapObject.SetActive(true);
            _depthPortalObject.SetActive(_depthPortalMaterial != null);
            ApplyRendererStates();
            SyncCutoutToInpaintingShader();
        }

        /// <summary>
        /// Calcula los límites superiores reales de la malla 2020sink en el espacio del ensamblaje,
        /// baja su labio superior exactamente a y = -0.04f m (-40 mm) respecto a la superficie superior de la encimera
        /// y determina las semidimensiones exactas del hueco interior recortado.
        /// </summary>
        private void Extract2020SinkContourAndMountAtMinus40mm(Transform sinkTransform, Transform assemblyRoot)
        {
            MeshFilter[] sinkMeshes = sinkTransform.GetComponentsInChildren<MeshFilter>(true);
            if (sinkMeshes == null || sinkMeshes.Length == 0)
            {
                // Respaldo directo por posición si el nodo contenedor aún no expuso MeshFilters hijos
                Vector3 pos = sinkTransform.localPosition;
                sinkTransform.localPosition = new Vector3(pos.x, -countertopThicknessMeters, pos.z);
                return;
            }

            Bounds rootLocalBounds = new Bounds(Vector3.zero, Vector3.zero);
            bool hasBounds = false;

            for (int m = 0; m < sinkMeshes.Length; m++)
            {
                Mesh mesh = sinkMeshes[m].sharedMesh;
                if (mesh == null)
                {
                    continue;
                }

                Transform meshTf = sinkMeshes[m].transform;
                Bounds b = mesh.bounds;
                Vector3 min = b.min;
                Vector3 max = b.max;

                // Transformamos las 8 esquinas del bounding box de la malla al sistema de coordenadas raíz del ensamblaje
                for (int ix = 0; ix <= 1; ix++)
                {
                    for (int iy = 0; iy <= 1; iy++)
                    {
                        for (int iz = 0; iz <= 1; iz++)
                        {
                            Vector3 cornerLocal = new Vector3(
                                ix == 0 ? min.x : max.x,
                                iy == 0 ? min.y : max.y,
                                iz == 0 ? min.z : max.z);

                            Vector3 cornerWorld = meshTf.TransformPoint(cornerLocal);
                            Vector3 cornerInAssembly = assemblyRoot.InverseTransformPoint(cornerWorld);

                            if (!hasBounds)
                            {
                                rootLocalBounds = new Bounds(cornerInAssembly, Vector3.zero);
                                hasBounds = true;
                            }
                            else
                            {
                                rootLocalBounds.Encapsulate(cornerInAssembly);
                            }
                        }
                    }
                }
            }

            if (!hasBounds)
            {
                return;
            }

            // 1. Posicionar 2020sink encastrado exactamente a -40 mm (-0.04f m) por debajo de la cara superior (y = 0)
            float currentTopRimY = rootLocalBounds.max.y;
            float targetTopRimY = -countertopThicknessMeters;
            float deltaY = targetTopRimY - currentTopRimY;

            if (Mathf.Abs(deltaY) > 0.0001f)
            {
                // Ajustamos en el eje vertical del ensamblaje para sellar el labio superior de 2020sink contra la base del canto de 40mm
                Vector3 worldOffset = assemblyRoot.TransformVector(new Vector3(0f, deltaY, 0f));
                sinkTransform.position += worldOffset;
            }

            // 2. Calcular el perímetro interior exacto descontando el ala perimetral de apoyo bajo encimera
            float innerHalfX = Mathf.Max(0.12f, rootLocalBounds.extents.x - undermountFlangeOverlapMeters);
            float innerHalfZ = Mathf.Max(0.10f, rootLocalBounds.extents.z - undermountFlangeOverlapMeters);

            _cutoutHalfExtentsXZ = new Vector2(innerHalfX, innerHalfZ);
            _cutoutLocalCenterXZ = new Vector2(rootLocalBounds.center.x, rootLocalBounds.center.z);
        }

        /// <summary>
        /// Construye la malla procedural compuesta por:
        /// - Anillo superior limpio a ras (y = 0.000 m) que oculta el fregadero viejo dejando abierto el hueco de 2020sink.
        /// - Micro-bisel superior de 2 mm + pared interior vertical de 40 mm (hasta y = -0.0405 m para sellado hermético con 2020sink).
        /// - Proyección UV continua en metros para que el shader envuelva la textura real de la encimera por los 40 mm de espesor.
        /// </summary>
        public void RebuildProcedural40mmCutoutMesh()
        {
            int ptsPerCorner = Mathf.Max(2, cornerSubdivisions + 1);
            int ringCount = ptsPerCorner * 4 + 1; // +1 cierra la costura UV con continuidad perfecta

            if (_perimeterPoints == null || _perimeterPoints.Length != ringCount)
            {
                _perimeterPoints = new Vector2[ringCount];
                _perimeterOutwardNormals = new Vector2[ringCount];
                _perimeterArcLengths = new float[ringCount];
            }

            float r = Mathf.Min(innerCornerRadiusMeters, Mathf.Min(_cutoutHalfExtentsXZ.x, _cutoutHalfExtentsXZ.y) * 0.85f);
            float innerBoxX = _cutoutHalfExtentsXZ.x - r;
            float innerBoxZ = _cutoutHalfExtentsXZ.y - r;

            // Recorrido antihorario de las 4 esquinas redondeadas del perímetro interior de 2020sink
            int idx = 0;
            for (int c = 0; c < 4; c++)
            {
                float startAngle = c * (Mathf.PI * 0.5f);
                Vector2 cornerCenter;
                switch (c)
                {
                    case 0: cornerCenter = new Vector2( innerBoxX,  innerBoxZ); break;
                    case 1: cornerCenter = new Vector2(-innerBoxX,  innerBoxZ); break;
                    case 2: cornerCenter = new Vector2(-innerBoxX, -innerBoxZ); break;
                    default: cornerCenter = new Vector2( innerBoxX, -innerBoxZ); break;
                }

                for (int s = 0; s < ptsPerCorner; s++)
                {
                    float t = s / (float)(ptsPerCorner - 1);
                    float angle = startAngle + t * (Mathf.PI * 0.5f);
                    Vector2 dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

                    _perimeterPoints[idx] = _cutoutLocalCenterXZ + cornerCenter + dir * r;
                    _perimeterOutwardNormals[idx] = dir;
                    idx++;
                }
            }

            // Cerramos el bucle en el último índice para evitar salto de costura UV
            _perimeterPoints[ringCount - 1] = _perimeterPoints[0];
            _perimeterOutwardNormals[ringCount - 1] = _perimeterOutwardNormals[0];

            _perimeterArcLengths[0] = 0f;
            for (int i = 1; i < ringCount; i++)
            {
                _perimeterArcLengths[i] = _perimeterArcLengths[i - 1] + Vector2.Distance(_perimeterPoints[i], _perimeterPoints[i - 1]);
            }

            _vertices.Clear();
            _normals.Clear();
            _uvs.Clear();
            _rimAnchors.Clear();
            _colors.Clear();
            _triangles.Clear();

            // =========================================================================
            // 1. CORONA SUPERIOR PLANA DE ENCIMERA LIMPIA (Y = 0.000 m)
            // Cubre el fregadero original alrededor del recorte y funde suavemente hacia la encimera real
            // =========================================================================
            Color innerDeckColor = new Color(0f, 0f, 1f, 1f); // b=1 identifica malla procedural, g=0 cara horizontal, a=1 opaco
            Color outerDeckColor = new Color(0f, 0f, 1f, 0f); // a=0 fundido perimetral invisible sin bordes duros

            int deckBaseIndex = _vertices.Count;
            for (int i = 0; i < ringCount; i++)
            {
                Vector2 innerPt = _perimeterPoints[i];
                Vector2 outDir = _perimeterOutwardNormals[i];

                // Anillo interior (justo en el inicio del bisel superior)
                Vector2 bevelOuterXZ = innerPt + outDir * topBevelMeters;
                Vector3 innerPos = new Vector3(bevelOuterXZ.x, 0f, bevelOuterXZ.y);

                // Anillo exterior expandido para cubrir por completo cualquier fregadero/encastre antiguo
                Vector2 outerXZ = new Vector2(
                    innerPt.x + outDir.x * outerCleanDeckMarginMeters.x,
                    innerPt.z + outDir.y * outerCleanDeckMarginMeters.y);
                Vector3 outerPos = new Vector3(outerXZ.x, 0f, outerXZ.y);

                _vertices.Add(innerPos);
                _normals.Add(Vector3.up);
                _uvs.Add(new Vector2(innerPos.x, innerPos.z));
                _rimAnchors.Add(innerPos);
                _colors.Add(innerDeckColor);

                _vertices.Add(outerPos);
                _normals.Add(Vector3.up);
                _uvs.Add(new Vector2(outerPos.x, outerPos.z));
                _rimAnchors.Add(outerPos);
                _colors.Add(outerDeckColor);
            }

            for (int i = 0; i < ringCount - 1; i++)
            {
                int i0 = deckBaseIndex + i * 2;
                int i1 = i0 + 1;
                int i2 = i0 + 2;
                int i3 = i0 + 3;

                // Orientación de cara superior hacia +Y
                _triangles.Add(i0);
                _triangles.Add(i1);
                _triangles.Add(i2);

                _triangles.Add(i2);
                _triangles.Add(i1);
                _triangles.Add(i3);
            }

            // =========================================================================
            // 2. MICRO-BISEL SUPERIOR + CANTO INTERIOR VERTICAL DE 40 mm (0.04f m)
            // Tres anillos verticales:
            //   Fila 0: Labio superior en encimera (y = 0.000 m, desplazado +topBevelMeters)
            //   Fila 1: Arista interior tras bisel (y = -topBevelMeters)
            //   Fila 2: Base inferior del espesor de 40 mm (y = -0.0405 m, sellado hermético sobre 2020sink)
            // =========================================================================
            Color rimColor = new Color(1f, 1f, 1f, 1f); // g=1 y b=1 activan proyección UV y sombreado de canto de 40mm en el shader
            float bottomY = -(countertopThicknessMeters + 0.0006f); // +0.6 mm de solape inferior contra el ala de 2020sink para cero fugas de luz
            float bevelY = -Mathf.Min(topBevelMeters, countertopThicknessMeters * 0.25f);

            int rimBaseIndex = _vertices.Count;
            for (int i = 0; i < ringCount; i++)
            {
                Vector2 innerPt = _perimeterPoints[i];
                Vector2 outDir = _perimeterOutwardNormals[i];
                float arcU = _perimeterArcLengths[i];

                // Normal interior horizontal apuntando hacia el centro de la cubeta 2020sink
                Vector3 inwardNormal = new Vector3(-outDir.x, 0f, -outDir.y).normalized;
                Vector3 bevelNormal = (inwardNormal + Vector3.up).normalized;

                // Puntos de anclaje UV plegados sobre la cara superior limpia hacia afuera (para que la veta doble por los 40mm)
                Vector2 anchorTopXZ = innerPt + outDir * 0.018f;
                Vector2 anchorMidXZ = innerPt + outDir * (0.018f + topBevelMeters);
                Vector2 anchorBotXZ = innerPt + outDir * (0.018f + countertopThicknessMeters);

                // Fila 0: inicio superior del bisel
                Vector2 topLipXZ = innerPt + outDir * topBevelMeters;
                _vertices.Add(new Vector3(topLipXZ.x, 0f, topLipXZ.y));
                _normals.Add(bevelNormal);
                _uvs.Add(new Vector2(arcU, 0f));
                _rimAnchors.Add(new Vector3(anchorTopXZ.x, 0f, anchorTopXZ.y));
                _colors.Add(rimColor);

                // Fila 1: transición bisel -> pared vertical interior
                _vertices.Add(new Vector3(innerPt.x, bevelY, innerPt.y));
                _normals.Add(inwardNormal);
                _uvs.Add(new Vector2(arcU, Mathf.Abs(bevelY) / Mathf.Max(0.001f, countertopThicknessMeters)));
                _rimAnchors.Add(new Vector3(anchorMidXZ.x, 0f, anchorMidXZ.y));
                _colors.Add(rimColor);

                // Fila 2: base del canto de 40 mm sellada sobre 2020sink
                _vertices.Add(new Vector3(innerPt.x, bottomY, innerPt.y));
                _normals.Add(inwardNormal);
                _uvs.Add(new Vector2(arcU, 1f));
                _rimAnchors.Add(new Vector3(anchorBotXZ.x, 0f, anchorBotXZ.y));
                _colors.Add(rimColor);
            }

            for (int i = 0; i < ringCount - 1; i++)
            {
                int c0 = rimBaseIndex + i * 3;
                int n0 = c0 + 3;

                // Franja del micro-bisel (Fila 0 -> Fila 1) mirando hacia el interior del hueco
                _triangles.Add(c0);
                _triangles.Add(n0);
                _triangles.Add(c0 + 1);

                _triangles.Add(c0 + 1);
                _triangles.Add(n0);
                _triangles.Add(n0 + 1);

                // Franja de la pared vertical de 40 mm (Fila 1 -> Fila 2) mirando hacia el interior del hueco
                _triangles.Add(c0 + 1);
                _triangles.Add(n0 + 1);
                _triangles.Add(c0 + 2);

                _triangles.Add(c0 + 2);
                _triangles.Add(n0 + 1);
                _triangles.Add(n0 + 2);
            }

            _cutoutMesh.Clear();
            _cutoutMesh.SetVertices(_vertices);
            _cutoutMesh.SetNormals(_normals);
            _cutoutMesh.SetUVs(0, _uvs);
            _cutoutMesh.SetUVs(1, _rimAnchors);
            _cutoutMesh.SetColors(_colors);
            _cutoutMesh.SetTriangles(_triangles, 0);
            _cutoutMesh.RecalculateBounds();
        }

        /// <summary>
        /// Construye la tapa continua cerrada (sin hueco abierto) a y = -0.001 m (-1 mm anti Z-fighting)
        /// para que cuando iCLOM esté cerrado (doorAngle <= 1°) la encimera reconstruida sea una superficie
        /// continua al 100 % bajo Sheet V 1.0 y Sheet V 2.0 cubriendo por completo el fregadero antiguo.
        /// </summary>
        private void RebuildClosedContinuousCapMesh()
        {
            if (_perimeterPoints == null || _perimeterPoints.Length < 4 || _closedCapMesh == null)
            {
                return;
            }

            int ringCount = _perimeterPoints.Length;
            const float capY = -0.001f;

            _vertices.Clear();
            _normals.Clear();
            _uvs.Clear();
            _rimAnchors.Clear();
            _colors.Clear();
            _triangles.Clear();

            Color solidCapColor = new Color(0f, 0f, 1f, 1f);
            Color outerFadeColor = new Color(0f, 0f, 1f, 0f);

            // Índice 0: centro sólido continuo del antiguo hueco
            Vector3 centerPos = new Vector3(_cutoutLocalCenterXZ.x, capY, _cutoutLocalCenterXZ.y);
            _vertices.Add(centerPos);
            _normals.Add(Vector3.up);
            _uvs.Add(new Vector2(centerPos.x, centerPos.z));
            _rimAnchors.Add(centerPos);
            _colors.Add(solidCapColor);

            const int ringBase = 1;
            for (int i = 0; i < ringCount; i++)
            {
                Vector2 innerPt = _perimeterPoints[i];
                Vector2 outDir = _perimeterOutwardNormals[i];

                Vector3 innerPos = new Vector3(innerPt.x, capY, innerPt.y);
                Vector3 outerPos = new Vector3(
                    innerPt.x + outDir.x * outerCleanDeckMarginMeters.x,
                    capY,
                    innerPt.y + outDir.y * outerCleanDeckMarginMeters.y);

                _vertices.Add(innerPos);
                _normals.Add(Vector3.up);
                _uvs.Add(new Vector2(innerPos.x, innerPos.z));
                _rimAnchors.Add(innerPos);
                _colors.Add(solidCapColor);

                _vertices.Add(outerPos);
                _normals.Add(Vector3.up);
                _uvs.Add(new Vector2(outerPos.x, outerPos.z));
                _rimAnchors.Add(outerPos);
                _colors.Add(outerFadeColor);
            }

            for (int i = 0; i < ringCount - 1; i++)
            {
                int innerCurr = ringBase + i * 2;
                int outerCurr = innerCurr + 1;
                int innerNext = innerCurr + 2;
                int outerNext = innerCurr + 3;

                // Abanico central continuo hacia +Y
                _triangles.Add(0);
                _triangles.Add(innerCurr);
                _triangles.Add(innerNext);

                // Faldón exterior con fundido perimetral hacia +Y
                _triangles.Add(innerCurr);
                _triangles.Add(outerCurr);
                _triangles.Add(innerNext);

                _triangles.Add(innerNext);
                _triangles.Add(outerCurr);
                _triangles.Add(outerNext);
            }

            _closedCapMesh.Clear();
            _closedCapMesh.SetVertices(_vertices);
            _closedCapMesh.SetNormals(_normals);
            _closedCapMesh.SetUVs(0, _uvs);
            _closedCapMesh.SetUVs(1, _rimAnchors);
            _closedCapMesh.SetColors(_colors);
            _closedCapMesh.SetTriangles(_triangles, 0);
            _closedCapMesh.RecalculateBounds();
        }

        /// <summary>
        /// Construye el plano oclusor de profundidad invisible (DepthPortalMask.shader, Queue = Geometry-15)
        /// extendido 2.5 m alrededor del perímetro exacto del hueco para que el exterior de la cubeta 2020sink
        /// quede oculto en el Z-buffer y 2020sink SOLO sea visible a través de la abertura del hueco.
        /// </summary>
        private void RebuildDepthPortalOccluderMesh()
        {
            if (_perimeterPoints == null || _perimeterPoints.Length < 4 || _depthPortalMesh == null)
            {
                return;
            }

            int ringCount = _perimeterPoints.Length;
            const float occY = -0.0004f;
            const float portalExtentMeters = 2.5f;

            _vertices.Clear();
            _triangles.Clear();

            for (int i = 0; i < ringCount; i++)
            {
                Vector2 innerPt = _perimeterPoints[i];
                Vector2 outDir = _perimeterOutwardNormals[i];

                _vertices.Add(new Vector3(innerPt.x, occY, innerPt.y));
                _vertices.Add(new Vector3(
                    innerPt.x + outDir.x * portalExtentMeters,
                    occY,
                    innerPt.y + outDir.y * portalExtentMeters));
            }

            for (int i = 0; i < ringCount - 1; i++)
            {
                int i0 = i * 2;
                int i1 = i0 + 1;
                int i2 = i0 + 2;
                int i3 = i0 + 3;

                _triangles.Add(i0);
                _triangles.Add(i1);
                _triangles.Add(i2);

                _triangles.Add(i2);
                _triangles.Add(i1);
                _triangles.Add(i3);
            }

            _depthPortalMesh.Clear();
            _depthPortalMesh.SetVertices(_vertices);
            _depthPortalMesh.SetTriangles(_triangles, 0);
            _depthPortalMesh.RecalculateBounds();
        }

        /// <summary>
        /// Sincroniza sin alocaciones la pose mundial del hueco de 40 mm hacia el shader DiminishedCountertopInpaint
        /// cada vez que el usuario coloca, arrastra o rota iCLOM sobre la encimera.
        /// </summary>
        public void SyncCutoutToInpaintingShader()
        {
            if (inpaintingController == null)
            {
                return;
            }

            Vector3 worldCutoutCenter = transform.TransformPoint(new Vector3(_cutoutLocalCenterXZ.x, 0f, _cutoutLocalCenterXZ.y));
            Vector3 outerFootprint = new Vector3(
                _cutoutHalfExtentsXZ.x + outerCleanDeckMarginMeters.x,
                0.22f,
                _cutoutHalfExtentsXZ.y + outerCleanDeckMarginMeters.y);

            bool perforateHoleNow = _isVisible && _isCutoutOpen && _cutoutMeshObject != null && _cutoutMeshObject.activeInHierarchy;

            inpaintingController.UpdateUndermountCutout(
                perforateHoleNow,
                worldCutoutCenter,
                transform.right,
                transform.forward,
                _cutoutHalfExtentsXZ,
                countertopThicknessMeters,
                innerCornerRadiusMeters,
                outerFootprint);
        }

        /// <summary>
        /// Conmuta en 0 ms entre tapa continua cerrada (doorAngle <= 1°) y hueco abierto con canto de 40 mm (doorAngle > 1°).
        /// Cero alocaciones de memoria.
        /// </summary>
        public void SetCutoutOpenState(bool isOpenAboveOneDegree)
        {
            if (_isCutoutOpen == isOpenAboveOneDegree)
            {
                return;
            }

            _isCutoutOpen = isOpenAboveOneDegree;
            ApplyRendererStates();
            SyncCutoutToInpaintingShader();
        }

        private void ApplyRendererStates()
        {
            if (_cutoutMeshRenderer != null)
            {
                _cutoutMeshRenderer.enabled = _isVisible && _isCutoutOpen;
            }

            if (_depthPortalRenderer != null)
            {
                _depthPortalRenderer.enabled = _isVisible && _isCutoutOpen && _depthPortalMaterial != null;
            }

            if (_closedCapRenderer != null)
            {
                _closedCapRenderer.enabled = _isVisible && !_isCutoutOpen;
            }
        }

        /// <summary>
        /// Oculta o muestra al instante el recorte biselado de 40 mm / tapa continua para el modo comparador "Antes / Después".
        /// </summary>
        public void SetCutoutVisibleInMemory(bool visible)
        {
            _isVisible = visible;
            ApplyRendererStates();
            SyncCutoutToInpaintingShader();
        }
    }
}
