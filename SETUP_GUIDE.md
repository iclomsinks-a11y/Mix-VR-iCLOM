# Guía de Configuración y Montaje en Unity 6 — Mix VR iCLOM (Ensamblaje Modular + Recorte Bajo Encimera 40 mm)

Esta guía documenta paso a paso cómo ensamblar y verificar la aplicación móvil **iOS (ARKit + LiDAR)** y **Android (ARCore + Depth API)** en **Unity 6 (URP)** con **60 FPS estrictos**, **cero alocaciones en `Update()`** y **cero credenciales hardcodeadas**.

---

## 1. Estructura Completa del Repositorio

```text
Mix VR iCLOM/
├── .gitignore                                              # Ignora .env, *service-account*.json, certificados y cachés
├── Packages/manifest.json                                  # Unity 6 URP 17, AR Foundation 6, Unity Sentis 2.1, glTFast 6.8
├── SETUP_GUIDE.md                                          # Guía paso a paso de montaje y verificación
└── Assets/
    ├── Models/
    │   └── GLB FULL ASSEMBLY RC35 2022/                    # Piezas .glb del ensamblaje copiadas desde iCLOM STUDIO
    ├── StreamingAssets/Models/
    │   └── GLB FULL ASSEMBLY RC35 2022/                    # Sincronización + assembly_manifest.json para iOS / Android
    ├── Shaders/
    │   ├── DiminishedCountertopInpaint.shader              # Inpainting encimera/pared + recorte SDF + proyección UV canto 40mm
    │   ├── RealisticWaterStream.shader                     # Agua cristalina URP con refracción, Fresnel y microburbujas
    │   └── UIBlurGlass.shader                              # Glassmorphism Kawase 9-tap + cápsula SDF para dock flotante
    └── Scripts/
        ├── Core/SecureEnvironmentConfig.cs                 # Presupuesto 60 FPS y lectura segura de ../.env en memoria RAM
        ├── AR/ARCountertopCleaner.cs                       # Planos AR + LiDAR/Depth + Segmentación GPU con Unity Sentis
        ├── AR/SurfaceInpaintingController.cs               # Síntesis de superficie limpia + AR Light Estimation + recorte SDF
        ├── AR/CountertopCutoutGenerator.cs                 # Malla procedural bajo encimera con canto de 40 mm y sellado 2020sink
        ├── Product/iCLOMAssemblyLoader.cs                  # Cargador modular glTFast con exclusión de countertop 2020piece1/2
        ├── Product/iCLOMInteractionController.cs           # Control de 2020sink, Sheet V1/V2 PBR, apertura/cierre, grifo y manillas
        ├── Product/WaterFlowController.cs                  # Caudal dinámico regulado por manillas hacia el fondo de 2020sink
        ├── Comparison/ComparisonManager.cs                 # Toggle instantáneo Antes / Después por capas en memoria
        ├── UI/SafeAreaFitter.cs                            # Adaptación sin GC a Screen.safeArea
        ├── UI/UIManager.cs                                 # UI Edge-to-Edge, píldora flotante inferior y Modo Vista Limpia
        └── Editor/iCLOMGlbValidatorEditor.cs               # Menú iCLOM en Unity Editor para sincronizar y auditar piezas GLB
```

---

## 2. Copia y Sincronización de `GLB FULL ASSEMBLY RC35 2022`

> **Nota:** La carpeta `E:\ANTIGRAVITY\iCLOM\iCLOM STUDIO\GLB FULL ASSEMBLY RC35 2022` **ya ha sido copiada y preparada automáticamente** en `Assets/Models/GLB FULL ASSEMBLY RC35 2022/` y `Assets/StreamingAssets/Models/GLB FULL ASSEMBLY RC35 2022/` junto con `assembly_manifest.json`.

Si en el futuro actualizas o exportas nuevas piezas `.glb` desde CAD / SolidWorks / Blender:
1. Copia los archivos `.glb` actualizados dentro de:
   ```text
   E:\ANTIGRAVITY\iCLOM\Mix VR iCLOM\Assets\Models\GLB FULL ASSEMBLY RC35 2022\
   ```
2. En la barra superior de Unity Editor ejecuta:
   - **`iCLOM > 1. Sincronizar GLB FULL ASSEMBLY RC35 2022 hacia StreamingAssets (iOS & Android)`**
   *(Este paso también se ejecuta automáticamente antes de cada Build móvil mediante `IPreprocessBuildWithReport`).*
3. **Regla estricta de exclusión automática:** `iCLOMAssemblyLoader.cs` ignora por completo cualquier archivo `.glb` o nodo interno denominado `countertop 2020piece1`, `countertop 2020piece 2` (así como variantes `countertop 2022piece1/2` o `encimera_con_mueble`), garantizando que únicamente se vea la encimera real reconstruida del usuario con su hueco recortado de 40 mm.

---

## 3. Configuración Base de Unity 6 (URP + AR Foundation 6)

1. **Universal Render Pipeline Asset:**
   - Activa **`Opaque Texture`** (`Downsampling = 2x Bilinear`) para alimentar `UIBlurGlass.shader`, `RealisticWaterStream.shader` y `DiminishedCountertopInpaint.shader`.
   - Activa **`Soft Shadows`** con `Max Distance = 4.0 m`.
2. **Renderer Feature URP:** añade **`AR Background Renderer Feature`** en tu `UniversalRendererData`.
3. **Capas (`Tags and Layers`):**
   - **`Layer 8`**: `DiminishedReality`
   - **`Layer 9`**: `iCLOMProduct`
   - Asegúrate de que la `Main Camera` renderice ambas capas en su `Culling Mask`.
4. **Materiales a crear en `Assets/Materials/`:**
   - `M_DiminishedCountertop` -> Shader `iCLOM/URP/DiminishedCountertopInpaint`
   - `M_iCLOM_WaterStream` -> Shader `iCLOM/URP/RealisticWaterStream`
   - `M_UIBlurGlass` -> Shader `iCLOM/UI/UIBlurGlass`

---

## 4. Conexión de Componentes y Prefabs en el Inspector

### A. `XR Origin (Mobile AR)` y `AR Session`
1. En `XR Origin`:
   - `ARPlaneManager`: `Detection Mode = Horizontal | Vertical`. Asigna un `Plane Prefab` con `MeshRenderer` usando el material **`M_DiminishedCountertop`**, `Layer = 8 (DiminishedReality)` y sin `LineRenderer` perimetral.
   - `ARRaycastManager` y `ARAnchorManager`.
2. En `Main Camera`:
   - `ARCameraManager`: `Light Estimation = Everything`.
   - `ARCameraBackground`.
   - `AROcclusionManager`: `Environment Depth Mode = Best`, `Temporal Smoothing = Enabled`.

### B. GameObject `[iCLOM_AppSystems]`
Añade y conecta en el Inspector:
1. **`SecureEnvironmentConfig.cs`**: `Target Frame Rate = 60`, `Editor Relative Env Path = ../.env`.
2. **`SurfaceInpaintingController.cs`**:
   - `Ar Camera Manager` -> `Main Camera`
   - `Ar Camera Background` -> `Main Camera`
   - `Directional Scene Light` -> `Directional Light`
   - `Inpaint Material` -> `M_DiminishedCountertop`
3. **`ARCountertopCleaner.cs`**:
   - Conecta `ARPlaneManager`, `ARRaycastManager`, `AROcclusionManager`, `ARCameraBackground`, `Main Camera` y `SurfaceInpaintingController`.
   - `Segmentation Model Asset` -> Modelo `.onnx` de segmentación de objetos de cocina para **Unity Sentis** (`Sentis Backend = GPUCompute`).
   - `Diminished Surface Layer = 8`.
4. **`ComparisonManager.cs`**:
   - Conecta `Main Camera`, `ARCountertopCleaner`, `CountertopCutoutGenerator` e `iCLOMInteractionController`.
   - `Diminished Reality Layer Index = 8`, `Iclom Product Layer Index = 9`.

### C. GameObject `[iCLOM_ModularProductRoot]`
Coloca estos 4 componentes en el mismo nodo raíz para que el hueco biselado de 40 mm y todas las piezas `.glb` se desplacen y roten solidariamente al ajustar la posición en AR:
1. **`iCLOMAssemblyLoader.cs`**:
   - `Editor Assembly Folder Relative Path` = `Assets/Models/GLB FULL ASSEMBLY RC35 2022`
   - `Streaming Assets Folder Subpath` = `Models/GLB FULL ASSEMBLY RC35 2022`
   - `Iclom Product Layer = 9`
2. **`CountertopCutoutGenerator.cs`**:
   - `Inpainting Controller` -> `SurfaceInpaintingController`
   - `Diminished Surface Layer = 8`
   - `Countertop Thickness Meters = 0.04` (**40 mm exactos** de espesor de canto vertical interior)
   - `Undermount Flange Overlap Meters = 0.021` (ajusta el hueco al contorno interior superior de `2020sink`)
3. **`WaterFlowController.cs`**:
   - `Water Stream Material` -> `M_iCLOM_WaterStream`
4. **`iCLOMInteractionController.cs`**:
   - Conecta `iCLOMAssemblyLoader`, `CountertopCutoutGenerator`, `ARCountertopCleaner`, `SurfaceInpaintingController`, `ARAnchorManager`, `WaterFlowController` y `Main Camera`.

---

## 5. Configuración del Canvas Edge-to-Edge (`1080 x 1920`) y Barra Flotante Inferior

1. Crea un `Canvas` (`Screen Space - Overlay`) con **`Canvas Scaler`**:
   - `UI Scale Mode` = **`Scale With Screen Size`**
   - `Reference Resolution` = **`1080 x 1920`**
   - `Screen Match Mode` = **`Match Width Or Height`** (`Match = 0.5`)
   - *Sin barras superiores ni marcos:* el vídeo de cámara AR se ve al 100% de borde a borde.
2. Crea un hijo `SafeAreaRoot` estirado (`Stretch/Stretch`) con **`SafeAreaFitter.cs`** (`Conform Bottom = true`, `Conform Top = false`).
3. Dentro crea `FloatingHUDRoot` con **`CanvasGroup`** y añade:
   - **`BottomFloatingDock`** (`Anchor: Bottom-Center`, `Width = 920`, `Height = 136`, `Image` con material **`M_UIBlurGlass`**) conteniendo los 4 botones:
     1. `[Abrir / Cerrar iCLOM]` -> `OnOpenCloseClicked`
     2. `[Acabados Sheet V1 / V2]` -> `OnFinishesToggleClicked`
     3. `[Grifería / Agua]` -> `OnFaucetWaterClicked`
     4. `[Antes / Después]` -> `OnBeforeAfterClicked`
   - **`FinishesPopupPanel`** situado justo encima de `BottomFloatingDock` (`Pos Y = 184`, sin tapar nunca el centro de la pantalla), con `CanvasGroup` y dos contenedores `SheetV1_CircularSelectorRoot` y `SheetV2_CircularSelectorRoot` para los selectores circulares independientes de `Sheet V 1.0` y `Sheet V 2.0`.
4. Añade **`UIManager.cs`** al Canvas y vincula las referencias anteriores.

---

## 6. Verificación de Nombres de Malla y Encastre de `2020sink` (-40 mm)

En el menú superior de Unity Editor haz clic en:
- **`iCLOM > 2. Auditar Ensamblaje GLB FULL ASSEMBLY RC35 2022 y Pieza 2020sink`**

Esta herramienta instancia temporalmente el ensamblaje completo y comprueba en la Consola cada pieza funcional y la exclusión de encimeras CAD:

| Componente Funcional | Nombre Principal Inspector | Nombres / Nodos Detectados Automáticamente en `GLB FULL ASSEMBLY RC35 2022` | Función Geométrica y Mecánica |
| :--- | :--- | :--- | :--- |
| **Cubeta Bajo Encimera** | `2020sink` | `2020sink`, `2020Sink`, `Part_2020sink` | Define el contorno del hueco recortado, recibe el canto vertical de `40 mm` (`0.04f` m) y queda encastrada exactamente a **`-40 mm`** bajo la superficie superior |
| **Lámina Superior 1** | `Sheet_V1` | `Sheet_V1`, `Sheet V1.0`, `DOOR_PIVOT`, `4+3 iCLOM stone chassis` | Personalización PBR en tiempo real y cierre enrasado a cota `0.00 m` |
| **Lámina Superior 2** | `Sheet_V2` | `Sheet_V2`, `SheetV2`, `Sheet for 5mm frame V2.0`, `v2.0sheet` | Personalización PBR independiente y apertura/cierre suave sincronizado |
| **Caño Giratorio** | `Faucet` | `Faucet`, `SPOUT_PIVOT`, `SS+2 faucet`, `2022 faucet`, `2026_faucet_assembly` | Giro táctil sobre eje `Y` local (`±85°`) |
| **Manilla Izquierda** | `Crank_Left` | `Crank_Left`, `LEFT_LEVER_PIVOT`, `left crank` | Giro táctil (`0°..90°`) vinculado al caudal de `WaterFlowController` |
| **Manilla Derecha** | `Crank_Right` | `Crank_Right`, `RIGHT_LEVER_PIVOT`, `right_crank`, `SS right crank` | Giro táctil (`0°..90°`) vinculado al caudal hacia `2020sink` |
| **Piezas Excluidas** | *(Ignoradas)* | `countertop 2020piece1`, `countertop 2020piece 2`, `countertop 2022piece1/2`, `encimera_con_mueble` | Omitidas al 100% en carga y jerarquía |
