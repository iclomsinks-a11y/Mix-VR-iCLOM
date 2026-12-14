# Informe Técnico y Arquitectónico Completo — Mix VR iCLOM (Contexto para Google AI)

> [!NOTE]
> **Propósito de este documento:** Este informe describe con precisión de ingeniería toda la arquitectura, algoritmos gráficos, shaders, cinemática CAD, flujo de datos, interfaz móvil e infraestructura de despliegue de la aplicación **Mix VR iCLOM** (tanto en su versión **WebAR en producción** como en su arquitectura nativa **Unity 6 iOS/Android**). Está estructurado para servir como contexto técnico completo al realizar consultas de arquitectura, rendimiento, Computer Vision, shaders o evolución de producto en **Google AI (Gemini / AI Studio)**.

---

## 1. Resumen Ejecutivo y Problema Técnico Resuelto

**Producto físico (`iCLOM RC35`):** Fregadero inteligente motorizado de instalación **bajo encimera (undermount)** con grifería escamoteable/abatible y doble lámina superior móvil (**`Sheet V 1.0`** y **`Sheet V 2.0`**). Cuando iCLOM está cerrado, las láminas quedan enrasadas a cota `0.00 mm` con la encimera, transformando la zona de lavado en una superficie de trabajo 100 % continua; al abrirse, descubre la cubeta **`2020sink`** encastrada `40 mm` por debajo del nivel superior y despliega el caño y las manillas.

**Reto de Realidad Mixta (Diminished Reality + Augmented Reality):**
En una cocina real ya existen un fregadero convencional sobre encimera o encastrado, un grifo alto frente a la pared/salpicadero, platos, jaboneras, estropajos y pequeños electrodomésticos. Superponer un modelo 3D en AR convencional fallaría visualmente porque:
1. El grifo antiguo sobresaldría por detrás del nuevo producto.
2. Si el fregadero viejo es más ancho que iCLOM, asomarían sus bordes metálicos.
3. Un plano opaco plano taparía el interior profundo de la cubeta bajo encimera `2020sink`.

**Solución implementada en Mix VR iCLOM:**
1. **Limpieza espacial (Diminished Reality):** Segmentación y enmascarado de los objetos actuales sobre encimera y pared trasera + síntesis de textura en tiempo real (*Inpainting*) muestreando píxeles limpios adyacentes de la encimera real del usuario (mármol, granito, cuarzo, madera) y del salpicadero vertical.
2. **Perforación bajo encimera y canto procedural de `40 mm` (`0.04 m`):** La superficie limpia no es una tapa ciega; recorta matemáticamente el contorno superior exacto de `2020sink`, extruye una pared interior vertical de **`40 mm` de espesor** con micro-bisel superior de `2 mm`, proyecta con continuidad UV la misma veta real de la encimera doblando hacia abajo por esos `40 mm`, y encastra `2020sink` exactamente a **`-40 mm`**.
3. **Interacción 3D completa a `60 FPS`:** Carga modular del ensamblaje real **`GLB FULL ASSEMBLY RC35 2022`** (excluyendo estrictamente piezas de encimera CAD), personalización PBR independiente de `Sheet V 1.0` y `Sheet V 2.0`, apertura/cierre enrasado, giro táctil de caño y manillas con simulación física/óptica de agua cayendo dentro de `2020sink`, comparador instantáneo **Antes / Después (`0 ms`)** y UI **Edge-to-Edge Glassmorphism** con **Modo Vista Limpia**.

---

## 2. Arquitectura Dual del Sistema (WebAR en Producción + Nativa Unity 6)

El repositorio `Mix-VR-iCLOM` implementa una arquitectura espejo en dos plataformas que comparten exactamente las mismas reglas geométricas, ópticas, cinemáticas y de interfaz:

| Dimensión | Capa WebAR en Producción (`https://iCLOMvr.gestarian.com`) | Capa Nativa Móvil iOS & Android (`Unity 6`) |
| :--- | :--- | :--- |
| **Motor / Runtime** | Three.js (`0.174`) + WebGL2 + React 19 + TypeScript + Vite 6 | Unity 6 (`6000.0+`) + Universal Render Pipeline (`URP 17.0.3`) |
| **Captura / Tracking AR** | `MediaDevices.getUserMedia` (`environment` 1080p) + Raycasting / Plano matemático + Estimación lumínica en vivo | `AR Foundation 6.0.3` (`ARKit 6` + `ARCore 6`) + `ARPlaneManager` (H+V) + `AROcclusionManager` (LiDAR / Depth API) + `ARAnchorManager` |
| **Visión / Segmentación** | Muestreo direccional multi-tap sobre `THREE.VideoTexture` + estimación RGB/luminancia en canvas `16x16` | `Unity Sentis 2.1.1` (`BackendType.GPUCompute`, tensores NCHW pre-alocados en GPU) + respaldo de profundidad LiDAR/Depth |
| **Carga 3D CAD** | `GLTFLoader` + `DRACOLoader` desde `/models/GLB FULL ASSEMBLY RC35 2022/` | `glTFast 6.8.0` (`GltfImport.Load` + `InstantiateMainSceneAsync`) desde `Assets/Models` y `StreamingAssets` |
| **Shaders a Medida** | GLSL (`diminishedInpaintShader.ts`) + `MeshPhysicalMaterial` (IOR `1.333`) + CSS `backdrop-filter` | HLSL URP: `DiminishedCountertopInpaint.shader`, `RealisticWaterStream.shader`, `UIBlurGlass.shader` |
| **Presupuesto FPS / Memoria** | `60 FPS`, objetos `Raycaster`/`Vector`/`Plane`/`Color` pre-alocados fuera de `requestAnimationFrame` | `60 FPS` (`Application.targetFrameRate = 60`), **0 bytes de GC** en `Update()`, `RaycastNonAlloc`, `MaterialPropertyBlock` |

```mermaid
flowchart TD
    Cam["Cámara Móvil Rear Feed (ARKit / ARCore / getUserMedia)"] --> Seg["Segmentación & Profundidad (Unity Sentis GPU / VideoTexture)"]
    Cam --> LightEst["Estimación de Luz Real (ARCameraManager / Luminancia & Temperatura RGB)"]

    Seg --> Inpaint["Shader Diminished Reality Inpainting (Encimera Horizontal + Pared Vertical)"]
    LightEst --> Inpaint
    LightEst --> DirLight["Luz Direccional + Sombras Suaves de Contacto"]

    GLB["Carpeta GLB FULL ASSEMBLY RC35 2022"] --> Loader["Cargador Modular (Excluye countertop 2020piece1 / 2 y muebles CAD)"]
    Loader --> Sink["Pieza 2020sink Encastrada a -40 mm (-0.04 m)"]
    Sink --> Cutout["Generador Procedural Hueco + Canto Vertical 40 mm + Micro-bisel 2 mm"]
    Cutout --> Inpaint

    Loader --> Kinematics["Controlador Interacciones 3D (DOOR_PIVOT, SPOUT_PIVOT, LEVER_PIVOTS)"]
    Kinematics --> PBR["Personalización PBR Independiente (Sheet V1.0 & Sheet V2.0)"]
    Kinematics --> Water["Simulador de Agua Laminar + Salpicadura en Fondo de 2020sink"]

    UI["UI Edge-to-Edge + Dock Flotante Glassmorphism + Logo www.iclom.com"] --> Kinematics
    UI --> Compare["ComparisonManager (Toggle 0 ms Antes / Después en Memoria)"]
    Compare --> Inpaint
    Compare --> Kinematics
```

---

## 3. Detalle de Subsistemas Técnicos

### 3.1. Realidad Disminuida e Inpainting en Tiempo Real
* **Archivos clave:**
  * Unity C#: `Assets/Scripts/AR/ARCountertopCleaner.cs`, `Assets/Scripts/AR/SurfaceInpaintingController.cs`
  * Unity Shader: `Assets/Shaders/DiminishedCountertopInpaint.shader`
  * WebAR TS/GLSL: `src/shaders/diminishedInpaintShader.ts`
* **Detección Espacial Dual (Horizontal + Vertical):**
  * `ARPlaneManager` opera en `PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical`.
  * El sistema puntúa los planos horizontales según área mínima (`>= 0.12 m²`), diferencia de cota ergonómica bajo el móvil (`0.10 m .. 1.35 m`) y alineación con el vector de mirada para fijar la **encimera principal**.
  * Busca el plano vertical trasero más próximo (`<= 0.45 m`) como **salpicadero/pared**. Si la pared es lisa y ARKit/ARCore aún no la ha mallado, `ARCountertopCleaner` levanta automáticamente un **proxy vertical dinámico** en el borde posterior de la encimera (`0.55 m` de alto) que se actualiza solo cuando cambian las dimensiones (`SetVertices` sin GC) para garantizar que el cuello vertical del grifo antiguo quede siempre cubierto.
* **Segmentación en Dispositivo con Unity Sentis (`GPUCompute`):**
  * Pre-aloja `_modelInputRT`, `_segmentationMaskRT` y `Tensor<float>(1, 3, H, W)` en `Awake()`.
  * En `Update()` (cada `inferenceFrameInterval` frames, ej. `30 Hz` de máscara sobre `60 FPS` de render) convierte la textura de cámara en GPU con `TextureConverter.ToTensor`, ejecuta `_sentisWorker.Schedule(_inputTensor)` y vuelca la salida directamente en GPU con `TextureConverter.RenderToTexture(outputTensor, _segmentationMaskRT)` **sin descargar arrays a CPU** (`CompleteOperationsAndDownload` evitado deliberadamente para no introducir *stalls* en el hilo principal).
  * Si no se asigna activo `.onnx`, conmuta limpiamente al buffer de profundidad `AROcclusionManager.environmentDepthTexture` (LiDAR / Depth API).
* **Síntesis de Textura Diferenciada Encimera vs. Pared:**
  * **Dilatación de máscara en cruz (5 taps):** Expande la máscara semántica (`_MaskDilateUV = 0.024`) para borrar también los halos especulares y las sombras proyectadas por el fregadero/grifo viejos.
  * **Muestreo direccional inteligente:**
    * En **encimera horizontal** (`abs(normalWS.y) > 0.55`): muestrea 6 direcciones en abanico lateral y diagonal con *jitter* hash determinista sin textura auxiliar, ponderando cada tap por su puntuación de limpieza (`1 - mask`) y mezclando opcionalmente con un parche estabilizado temporalmente (`_SynthesizedPatchTex`).
    * En **pared vertical trasera**: muestrea **exclusivamente en el eje horizontal** a la misma cota `Y`, conservando juntas horizontales de azulejos, cenefas y gradientes verticales de iluminación.

---

### 3.2. Perforación Bajo Encimera y Canto Procedural de `40 mm` (`0.04 m`)
* **Archivos clave:**
  * Unity C#: `Assets/Scripts/AR/CountertopCutoutGenerator.cs`
  * WebAR TS: `src/engine/CountertopCutoutMesh.ts`
* **Geometría exacta basada en `2020sink.glb`:**
  * Del análisis directo de los vértices del CAD `2020sink.glb`, la pieza tiene dimensiones exteriores `590 x 440 mm` (`X: -0.295..+0.295 m`, `Z: -0.220..+0.220 m`, profundidad de cubeta `233.5 mm`). Descontando el ala perimetral de apoyo bajo encimera (`21 mm`), el hueco libre interior es de **`~548 x 397 mm`** con esquinas redondeadas (`R22 mm .. R32 mm`).
  * `CountertopCutoutGenerator` transforma las 8 esquinas del *bounding box* de los `MeshFilter` de `2020sink` al espacio raíz del ensamblaje, desplaza verticalmente `2020sink` para que su labio superior quede sellado exactamente en **`y = -0.040 m` (`-40 mm`)** y construye una malla procedural en dos cuerpos:
    1. **Corona Superior Plana (`y = 0.000 m`):** Rodea el perímetro abierto de `2020sink` y se extiende hacia afuera (`+28 cm / +22 cm`) para tapar fregaderos antiguos de mayor tamaño, desvaneciendo el alfa en su borde exterior (`alpha: 1 -> 0`) para fundirse sin costuras con la encimera real.
    2. **Micro-bisel Superior (`2 mm`) + Canto Vertical Interior de `40 mm` (`y = 0.000 m -> -0.002 m -> -0.0406 m`):**
       * Incluye `0.6 mm` adicionales de solape inferior contra el ala de `2020sink` para impedir cualquier fuga subpíxel de luz.
       * **Solución al estiramiento UV en paredes verticales:** Si el canto vertical muestrease su propia coordenada de pantalla (`screenPos`), copiaría los píxeles oscuros del interior del fregadero viejo. Por ello, cada vértice del canto almacena en un atributo dedicado (`TEXCOORD1` / `rimAnchor`) una posición **plegada hacia afuera sobre el plano limpio horizontal** (`innerPt + outwardNormal * (0.018 + depth)`), además de longitud de arco métrica (`arcU`) en `uv.x` y profundidad normalizada (`0..1`) en `uv.y`. El shader proyecta `rimAnchor` a pantalla para que la veta de mármol, granito o madera **doble físicamente por la arista y descienda de forma continua por los `40 mm` de espesor**, añadiendo sombreado Lambertiano interior, oclusión ambiental de cavidad (`cavityAO`) hacia la junta de `-40 mm` y brillo especular en el labio biselado superior.
  * **Descarte SDF en `ARPlane`:** Para que los polígonos generados por `ARPlaneMeshVisualizer` no tapen la boca recién abierta, `DiminishedCountertopInpaint.shader` evalúa `RoundedRectCutoutSDF(localXZ, _CutoutHalfSize.xz, cornerRadius)` y ejecuta `discard` dentro del hueco sobre cualquier plano no procedural.

---

### 3.3. Carga Modular del Ensamblaje CAD y Regla de Exclusión
* **Archivos clave:**
  * Unity C#: `Assets/Scripts/Product/iCLOMAssemblyLoader.cs`, `Assets/Scripts/Editor/iCLOMGlbValidatorEditor.cs`
  * WebAR TS: `src/engine/iCLOMWebAREngine.ts`
* **Origen de datos:** Carpeta `GLB FULL ASSEMBLY RC35 2022` (sincronizada en `Assets/Models/`, `Assets/StreamingAssets/Models/` y `public/models/` junto con un índice `assembly_manifest.json` para evitar la limitación de `Directory.GetFiles` dentro de paquetes comprimidos `jar:file://` en Android APK/AAB).
* **Doble filtro de exclusión (`countertop 2020piece1` y `countertop 2020piece 2`):**
  1. **Filtro previo a la carga:** Ningún archivo `.glb` cuyo nombre coincida (normalizando espacios y guiones bajos) con `countertop 2020piece1`, `countertop 2020piece 2`, `countertop 2022piece1`, `countertop 2022piece 2` o `encimera_con_mueble` se descarga ni se parsea con `glTFast`/`GLTFLoader`.
  2. **Purga jerárquica post-instanciación:** Al instanciar ensamblajes maestros que contienen piezas de encimera empaquetadas como subnodos internos (como `countertop 2022piece1-1`, `countertop 2022piece 2-1` o `mueble iclom 900x580-1`), el cargador recorre el árbol de `Transform` y los elimina inmediatamente antes del primer render.
* **Prevención de solapamiento en carpetas mixtas:** Si en la carpeta coexisten piezas sueltas exportadas en origen local de pieza con el ensamblaje maestro consolidado (`iclom_rc35_MASTER_2026_definitivo.glb`), `preventDuplicateMasterOverlap` evita triplicar mallas superpuestas manteniendo todas las coordenadas y pivotes originales de SolidWorks.

---

### 3.4. Cinemática Mecánica Exacta, Personalización PBR y Simulación de Agua
* **Archivos clave:**
  * Unity C#: `Assets/Scripts/Product/iCLOMInteractionController.cs`, `Assets/Scripts/Product/WaterFlowController.cs`, `Assets/Shaders/RealisticWaterStream.shader`
  * WebAR TS: `src/engine/iCLOMWebAREngine.ts`
* **Mapeo de nodos y pivotes reales del ensamblaje iCLOM:**
  * **`2020sink` (`2020Sink`):** Cubeta bajo encimera encastrada a `-40 mm`.
  * **`DOOR_PIVOT` (`Sheet_V1` / `Sheet V 1.0` + `Sheet_V2` / `Sheet V 2.0`):** En la pose base CAD la puerta está abierta a `90°` vertical; rotar `+90°` en `X` (`((90 - doorAngle) * π) / 180`) la cierra completamente horizontal y enrasada a `y = 0.000 m`.
  * **`SPOUT_PIVOT` (`Faucet`):** Caño abatible/giratorio sobre su eje `Y` local (`((90 - spoutAngle) * π) / 180`), con aireador empotrado `M24x1` en la coordenada local `(-0.0003, -0.0115, 0.191)`.
  * **`LEFT_LEVER_PIVOT` (`Crank_Left` — Agua caliente):** Rotación antihoraria `+Z` (`0°..90°`).
  * **`RIGHT_LEVER_PIVOT` (`Crank_Right` — Agua fría):** Rotación horaria `-Z` (`0°..90°`).
* **Enclavamiento físico de seguridad (`Safety Interlock`):**
  * El agua solo puede fluir si las láminas están abiertas y el caño desplegado. Al pulsar **Cerrar iCLOM**, el controlador cierra primero válvulas de agua y pliega el caño antes de enrasar las láminas, evitando colisiones mecánicas.
* **Personalización PBR independiente (`Sheet V 1.0` y `Sheet V 2.0`):**
  * En Unity utiliza `MaterialPropertyBlock` escribiendo simultáneamente propiedades de `URP/Lit` (`_BaseColor`, `_Metallic`, `_Smoothness`) y de `glTFast PBR` (`baseColorFactor`, `metallicFactor`, `roughnessFactor`) sin duplicar materiales por frame.
  * Incluye 6 acabados arquitectónicos (Mármol Negro Marquina, Cuarzo Blanco Calacatta, Acero Inox Cepillado, Granito Arena Cálido, Roble Natural Mate, Pizarra Antracita / **Mimetizar Encimera Real** en vivo).
* **Simulación dinámica de agua (`WaterFlowController`):**
  * Calcula el caudal combinado a partir de la apertura normalizada de ambas manillas (`dominant * 0.72 + combined * 0.28`) y el balance térmico entre agua fría y caliente.
  * Genera una columna tubular cónica con estrechamiento gravitatorio (*vena contracta*) desde la boquilla del aireador hasta el fondo interior de `2020sink` (ajustando automáticamente la caída a la profundidad real encastrada a `-40 mm`), con refracción de `_CameraOpaqueTexture`, Fresnel, espuma de aireador y partículas/anillos de impacto en la base de la cubeta.

---

### 3.5. Comparador Instantáneo "Antes / Después" (`0 ms`)
* **Archivos clave:** `Assets/Scripts/Comparison/ComparisonManager.cs` y `setComparisonAfterState()` en `src/engine/iCLOMWebAREngine.ts`.
* **Mecanismo en memoria sin pérdida de tracking:**
  * No destruye objetos, no detiene el stream de cámara ni reinicia `ARSession` o `ARAnchor`.
  * Conmuta en `0 ms` mediante operación de bits sobre `arCamera.cullingMask` (`Layer 8: DiminishedReality` y `Layer 9: iCLOMProduct`), `Renderer.enabled` cacheado y `_GlobalInpaintWeight` (`1.0 <-> 0.0`):
    * **Estado A (Después — Con iCLOM):** Encimera y pared limpias + hueco biselado de `40 mm` + ensamblaje 3D iCLOM y agua activos.
    * **Estado B (Antes — Cocina Original):** Imagen cruda 100 % real de la cámara mostrando el fregadero antiguo, grifo viejo y objetos reales del usuario en su posición física exacta.

---

### 3.6. Diseño UI Edge-to-Edge, Glassmorphism y Modo Vista Limpia
* **Archivos clave:** `Assets/Scripts/UI/UIManager.cs`, `Assets/Scripts/UI/SafeAreaFitter.cs`, `Assets/Shaders/UIBlurGlass.shader`, `src/App.tsx`, `src/styles.css`.
* **Reglas visuales implementadas:**
  1. **100 % Edge-to-Edge:** La cámara AR ocupa toda la pantalla (`100dvw x 100dvh`, `Canvas Scaler 1080x1920 Match 0.5`), sin barras superiores opacas ni marcos.
  2. **Insignia corporativa flotante:** Píldora translúcida en la esquina superior izquierda (respetando `safe-area-inset-top`) con el isotipo oficial recortado con canal alfa (`iclom-logo.png`), que al pulsarse redirige a **`https://www.iclom.com`**.
  3. **Barra flotante inferior (Bottom Floating Dock):** Píldora minimalista con `UIBlurGlass.shader` (desenfoque Kawase de 9 muestras sobre `_CameraOpaqueTexture` + SDF de cápsula corregido por `_AspectRatio` y labio especular superior) adaptada a `Screen.safeArea` con 4 controles:
     * `[Abrir / Cerrar iCLOM]`
     * `[Acabados V1 / V2]` (despliega justo encima dos coronas circulares compactas para `Sheet V 1.0` y `Sheet V 2.0` sin tapar el centro de la pantalla)
     * `[Grifería / Agua]` (habilita/enfoca el control táctil y ajuste fino de caño y manillas)
     * `[Antes / Después]` (botón destacado en tono ámbar/dorado)
  4. **Modo Vista Limpia:** Un toque corto sobre el fondo (fuera de elementos UI y fuera de los colliders 3D de iCLOM) desvanece y desliza suavemente todas las píldoras flotantes (`SmoothDamp` sobre `CanvasGroup.alpha` sin corrutinas) para admirar la cocina a pantalla completa; otro toque las restaura.

---

## 4. Ingeniería de Rendimiento (`60 FPS`) y Seguridad

### Garantía de Cero Alocaciones (`0 GC`) en `Update()` / `requestAnimationFrame`
1. **IDs de Shader pre-cacheados:** Todos los uniformes usan `static readonly int` generados una única vez con `Shader.PropertyToID`.
2. **Física y Raycasting sin basura:** Uso exclusivo de `Physics.RaycastNonAlloc` con array fijo `_physicsHitsBuffer[12]` y lista reutilizable `_raycastHitsBuffer` en `ARRaycastManager.Raycast`.
3. **Geometría y Tensores pre-alocados:** El tensor `Tensor<float>` de Sentis, los `RenderTexture`, los `MaterialPropertyBlock` y los buffers de vértices del chorro de agua y del proxy vertical se reservan una sola vez en `Awake()`.
4. **Animación UI sin corrutinas:** Todas las transiciones de apertura, válvulas y fade-out de UI utilizan `Mathf.SmoothDamp` / interpolación escalar directa en `Update()`, evitando `new WaitForEndOfFrame()` o clausuras lambda por frame.
5. **`SafeAreaFitter` reactivo por cambio de estado:** Compara `Screen.safeArea`, resolución y `Screen.orientation` contra valores cacheados y solo recalcula anclas cuando ocurre un cambio real (rotación o redimensionado).

### Seguridad de Credenciales y Despliegue
* **Cero secretos hardcodeados:** Ningún script C#, TypeScript, HTML o asset contiene API keys ni tokens.
* **`SecureEnvironmentConfig.cs`:** En entorno de desarrollo carga variables dinámicamente en un diccionario en RAM desde `../.env` (fuera del repositorio) o desde `Application.persistentDataPath` / variables del sistema, sin imprimir valores sensibles en logs ni serializarlos en escenas.
* **`.gitignore`:** Bloquea `.env`, `.env.*`, `*service-account*.json`, `*credentials*.json`, `.keystore`, `.p12`, `node_modules/` y `dist/`.

---

## 5. Estado Actual del Despliegue e Infraestructura

* **Dominio en Producción:** `https://iCLOMvr.gestarian.com` (CNAME proxied en Cloudflare DNS apuntando a `iclomvr.pages.dev`).
* **Hosting & Edge API:** Cloudflare Pages (`iclomvr`) + Cloudflare Pages Function de verificación de estado en `https://iCLOMvr.gestarian.com/api/health` (`HTTP 200 OK`).
* **Cabeceras de Seguridad y Permisos (`public/_headers`):**
  * `Permissions-Policy: camera=(self), accelerometer=(self), gyroscope=(self), magnetometer=(self), xr-spatial-tracking=(self)`
  * `Cache-Control: public, max-age=31536000, immutable` sobre `/models/*` para carga instantánea de los archivos `.glb` en visitas sucesivas.
* **Control de Versiones:** Repositorio `https://github.com/iclomsinks-a11y/Mix-VR-iCLOM` (rama `main`).

---

## 6. Áreas Sugeridas para Consultar o Debatir con Google AI

Si vas a hacerle preguntas a Google AI usando este informe, estos son algunos ejes técnicos de alto valor sobre los que puedes profundizar:
1. **Entrenamiento / Fine-Tuning del modelo ONNX para Unity Sentis:** Qué arquitectura ligera (`YOLOv8n-seg`, `FastSAM`, `MobileNetV3-DeepLabV3+` cuantizado en `FP16`) ofrece mejor equilibrio precisión/latencia en GPU móvil para segmentar simultáneamente fregaderos inox/cerámicos, cuellos finos de grifería cromada y vajilla.
2. **Evolución del Inpainting en WebAR:** Cómo añadir un modelo ligero en navegador con `WebGPU` / `ONNX Runtime Web` o `MediaPipe Image Segmenter` para generar en la versión web la misma máscara semántica por píxel que ejecuta `Unity Sentis` en la versión nativa.
3. **WebXR Hit-Test + Depth Sensing API:** Cómo combinar el modo actual universal (`getUserMedia` compatible con el 100 % de iOS Safari y Android Chrome) con una capa progresiva `navigator.xr.requestSession('immersive-ar', { optionalFeatures: ['hit-test', 'depth-sensing', 'light-estimation', 'dom-overlay'] })` en dispositivos Android ARCore compatibles.
4. **Refinamiento Óptico del Canto de `40 mm`:** Técnicas de *Normal Mapping from Luminance Derivative* (`dFdx`/`dFdy`) en `DiminishedCountertopInpaint.shader` para darle micro-rugosidad táctil diferenciada al canto biselado cuando la encimera detectada es madera porosa frente a cuarzo pulido.
