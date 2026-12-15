import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/examples/jsm/loaders/DRACOLoader.js';
import { createDiminishedCountertopMaterial } from '../shaders/diminishedInpaintShader';
import {
  build40mmUndermountCutoutGeometry,
  buildClosedContinuousCountertopCapGeometry,
  buildDepthPortalOccluderGeometry
} from './CountertopCutoutMesh';
import type { KitchenPhotoAnalysis, Point2D } from './PhotoInpaintProcessor';

export interface SheetPBRPreset {
  id: string;
  name: string;
  color: string;
  metalness: number;
  roughness: number;
  mimicLiveCountertop?: boolean;
}

export const SHEET_FINISH_PRESETS: SheetPBRPreset[] = [
  { id: 'mimic-live', name: 'Mimetizar Encimera Real', color: '#cfc9bf', metalness: 0.03, roughness: 0.24, mimicLiveCountertop: true },
  { id: 'negro-marquina', name: 'Mármol Negro Marquina', color: '#1b1c20', metalness: 0.04, roughness: 0.16 },
  { id: 'blanco-calacatta', name: 'Cuarzo Blanco Calacatta', color: '#eceae4', metalness: 0.02, roughness: 0.18 },
  { id: 'inox-cepillado', name: 'Acero Inox Cepillado', color: '#bfc5cc', metalness: 0.92, roughness: 0.28 },
  { id: 'granito-arena', name: 'Granito Arena Cálido', color: '#c4b39b', metalness: 0.05, roughness: 0.26 },
  { id: 'roble-natural', name: 'Roble Natural Mate', color: '#946d49', metalness: 0.0, roughness: 0.58 }
];

export type FocusInteractionMode = 'placement' | 'faucet';

export interface EngineCallbacks {
  onLoaded?: () => void;
  onBackgroundCleanTap?: () => void;
  onManualAnchorMove?: (normX: number, normY: number) => void;
  onKinematicsSync?: (state: {
    isOpen: boolean;
    spoutAngle: number;
    leftCrankAngle: number;
    rightCrankAngle: number;
    waterFlow: number;
  }) => void;
}

const EXCLUDED_PART_OR_COUNTERTOP_TOKENS = [
  'countertop 2020piece1',
  'countertop 2020piece 2',
  'countertop_2020piece1',
  'countertop_2020piece_2',
  'countertop 2022piece1',
  'countertop 2022piece 2',
  'encimera_con_mueble',
  'mueble iclom',
  // Tubos internos que no deben mostrarse nunca
  'ext tube',
  'ext_tube',
  'fluids tube',
  'fluids_tube',
  'fluids side',
  'din 471 fluids tube',
  'et2022',
  'ft2022',
  'et5x10',
  'ft5x10',
  'ext washer',
  'inner pipe',
  'latiguillo',
  'pvc desague'
];

function isExcludedPartName(name: string): boolean {
  const norm = name.replace(/_/g, ' ').toLowerCase().trim();
  return EXCLUDED_PART_OR_COUNTERTOP_TOKENS.some((token) => norm.includes(token.replace(/_/g, ' ')));
}

/**
 * Motor 3D WebAR + Diminished Reality a 60 FPS (0 alocaciones por frame en el bucle de render).
 * Coordina la limpieza de encimera/pared, el hueco bajo encimera con canto vertical de 40 mm,
 * el ensamblaje GLB FULL ASSEMBLY RC35 2022 (excluyendo countertops), las láminas PBR, grifería, agua y Antes/Después.
 */
export class iCLOMWebAREngine {
  private container: HTMLElement;
  private callbacks: EngineCallbacks;

  private renderer: THREE.WebGLRenderer;
  private scene: THREE.Scene;
  private camera: THREE.PerspectiveCamera;

  private anchorGroup = new THREE.Group();
  private assemblyOffsetGroup = new THREE.Group();
  private diminishedGroup = new THREE.Group();

  private inpaintMaterial: THREE.ShaderMaterial;
  private videoTexture: THREE.VideoTexture | null = null;
  private videoElement: HTMLVideoElement | null = null;

  private dirLight: THREE.DirectionalLight;
  private hemiLight: THREE.HemisphereLight;
  private shadowCatcherMesh: THREE.Mesh;

  // Piezas localizadas del ensamblaje GLB
  private sink2020Obj: THREE.Object3D | null = null;
  private doorPivot: THREE.Object3D | null = null;
  private spoutPivot: THREE.Object3D | null = null;
  private leftLeverPivot: THREE.Object3D | null = null;
  private rightLeverPivot: THREE.Object3D | null = null;

  private sheetV1Materials: THREE.MeshStandardMaterial[] = [];
  private sheetV2Materials: THREE.MeshStandardMaterial[] = [];
  private sheetV1MimicLive = false;
  private sheetV2MimicLive = false;

  // Mallas internas ocultables en estado cerrado (<= 1°): 2020sink, grifo, manillas y mecanismos bajo encimera
  private interiorSubsurfaceMeshes: THREE.Mesh[] = [];
  private sink2020Meshes: THREE.Mesh[] = [];
  private open40mmCutoutMesh: THREE.Mesh | null = null;
  private closedContinuousCapMesh: THREE.Mesh | null = null;
  private depthPortalOccluderMesh: THREE.Mesh | null = null;
  private isInteriorCurrentlyRevealed: boolean | null = null;
  private isPlacementReady = true; // false mientras escanea la encimera en cámara en vivo

  // Simulación de agua realista hacia el interior de 2020sink (-40 mm)
  private waterStreamMesh: THREE.Mesh | null = null;
  private waterRippleMesh: THREE.Mesh | null = null;
  private waterMaterial: THREE.MeshPhysicalMaterial | null = null;

  // Estado cinemático pre-alocado (0 GC en bucle animate)
  private isOpenTarget = false;
  private currentDoorAngle = 0; // 0° = cerrado enrasado continuo, 90° = abierto vertical
  private targetDoorAngle = 0;

  private currentSpoutAngle = 0; // 0° = plegado, 90° = desplegado sobre cubeta, permite giro lateral
  private targetSpoutAngle = 0;

  private currentLeftCrank = 0; // 0°..90° (Agua caliente)
  private targetLeftCrank = 0;

  private currentRightCrank = 0; // 0°..90° (Agua fría)
  private targetRightCrank = 0;

  private currentWaterFlow = 0;
  private focusMode: FocusInteractionMode = 'placement';
  private isShowingAfterICLOM = true;

  // Buffers pre-alocados para raycasting y gestos táctiles sin GC
  private readonly raycaster = new THREE.Raycaster();
  private readonly pointerNDC = new THREE.Vector2();
  private readonly countertopMathPlane = new THREE.Plane(new THREE.Vector3(0, 1, 0), 0);
  private readonly planeHitPoint = new THREE.Vector3();
  private readonly tempColor = new THREE.Color();

  // Estimación de luz real desde vídeo AR (muestreo ligero cada 20 frames)
  private lightCanvas: HTMLCanvasElement;
  private lightCtx: CanvasRenderingContext2D | null;
  private frameCounter = 0;

  // Control de punteros / gestos multitáctiles
  private activePointers = new Map<number, { x: number; y: number }>();
  private dragMode: 'none' | 'placement' | 'spout' | 'crankLeft' | 'crankRight' | 'orbit' = 'none';
  private prevPointerX = 0;
  private prevPointerY = 0;
  private prevTwoFingerAngle = 0;
  private wasTwoFinger = false;
  private downTimestamp = 0;
  private downX = 0;
  private downY = 0;
  private hit3DOnDown = false;

  // Ángulos de cámara suaves para inspección en modo estudio
  private camOrbitYaw = 0;
  private camOrbitPitch = 0.62;
  private camDistance = 1.02;
  private isPhotoCalibratedMode = false;
  private photoTexture: THREE.CanvasTexture | null = null;

  // Dimensiones físicas base (metros) de la puerta cerrada de iCLOM medidas sobre el CAD cargado
  private baseClosedDoorWidth = 0.548;
  private baseClosedDoorDepth = 0.397;

  private rafId = 0;
  private lastFrameTime = performance.now();
  private disposed = false;

  constructor(container: HTMLElement, callbacks: EngineCallbacks = {}) {
    this.container = container;
    this.callbacks = callbacks;

    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(
      46,
      Math.max(1, container.clientWidth) / Math.max(1, container.clientHeight),
      0.02,
      25
    );
    this.updateCameraPose();

    this.renderer = new THREE.WebGLRenderer({
      antialias: true,
      alpha: true,
      powerPreference: 'high-performance'
    });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    this.renderer.setSize(container.clientWidth, container.clientHeight);
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping;
    this.renderer.toneMappingExposure = 1.08;
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    container.appendChild(this.renderer.domElement);

    // Iluminación ambiental + direccional con sombras reales sobre la encimera reconstruida
    this.hemiLight = new THREE.HemisphereLight(0xf6f8ff, 0x3b3834, 1.25);
    this.scene.add(this.hemiLight);

    this.dirLight = new THREE.DirectionalLight(0xfffaf0, 1.85);
    this.dirLight.position.set(0.55, 1.45, 0.65);
    this.dirLight.castShadow = true;
    this.dirLight.shadow.mapSize.set(1024, 1024);
    this.dirLight.shadow.camera.near = 0.1;
    this.dirLight.shadow.camera.far = 4.5;
    const d = 0.75;
    this.dirLight.shadow.camera.left = -d;
    this.dirLight.shadow.camera.right = d;
    this.dirLight.shadow.camera.top = d;
    this.dirLight.shadow.camera.bottom = -d;
    this.dirLight.shadow.bias = -0.0005;
    this.scene.add(this.dirLight);

    const fillLight = new THREE.DirectionalLight(0xdcebff, 0.55);
    fillLight.position.set(-0.6, 0.8, -0.4);
    this.scene.add(fillLight);

    this.inpaintMaterial = createDiminishedCountertopMaterial(null);

    // Receptor de sombras de contacto URP/WebGL a ras de encimera (y = 0.0005 m)
    const shadowGeo = new THREE.PlaneGeometry(1.8, 1.4);
    shadowGeo.rotateX(-Math.PI / 2);
    this.shadowCatcherMesh = new THREE.Mesh(
      shadowGeo,
      new THREE.ShadowMaterial({ opacity: 0.28 })
    );
    this.shadowCatcherMesh.position.y = 0.0004;
    this.shadowCatcherMesh.receiveShadow = true;
    this.diminishedGroup.add(this.shadowCatcherMesh);

    this.anchorGroup.add(this.diminishedGroup);
    this.anchorGroup.add(this.assemblyOffsetGroup);
    this.scene.add(this.anchorGroup);

    // Canvas miniatura 16x16 pre-alocado para AR Light Estimation sin GC
    this.lightCanvas = document.createElement('canvas');
    this.lightCanvas.width = 16;
    this.lightCanvas.height = 16;
    this.lightCtx = this.lightCanvas.getContext('2d', { willReadFrequently: true });

    this.bindEvents();
    void this.loadModularAssemblyAndBuild40mmCutout();
    this.startLoop();
  }

  private updateCameraPose(): void {
    const x = Math.sin(this.camOrbitYaw) * Math.cos(this.camOrbitPitch) * this.camDistance;
    const y = Math.sin(this.camOrbitPitch) * this.camDistance;
    const z = Math.cos(this.camOrbitYaw) * Math.cos(this.camOrbitPitch) * this.camDistance;
    this.camera.position.set(x, y, z);
    this.camera.lookAt(0, -0.03, 0);
  }

  /**
   * Conecta el stream de vídeo trasero en directo del teléfono (iOS Safari / Android Chrome)
   * al shader de Diminished Reality Inpainting para muestrear en tiempo real la encimera del usuario.
   */
  public attachLiveCameraVideo(videoEl: HTMLVideoElement | null): void {
    this.videoElement = videoEl;
    if (this.videoTexture) {
      this.videoTexture.dispose();
      this.videoTexture = null;
    }

    if (videoEl) {
      const tex = new THREE.VideoTexture(videoEl);
      tex.colorSpace = THREE.SRGBColorSpace;
      tex.minFilter = THREE.LinearFilter;
      tex.magFilter = THREE.LinearFilter;
      this.videoTexture = tex;
      this.inpaintMaterial.uniforms.uCameraTex.value = tex;
      this.inpaintMaterial.uniforms.uHasLiveCamera.value = 1.0;
    } else {
      this.inpaintMaterial.uniforms.uCameraTex.value = null;
      this.inpaintMaterial.uniforms.uHasLiveCamera.value = 0.0;
    }
  }

  /**
   * Equivalente Web de iCLOMAssemblyLoader.cs + CountertopCutoutGenerator.cs:
   * Carga desde /models/GLB FULL ASSEMBLY RC35 2022/ omitiendo countertop 2020piece1 y countertop 2020piece 2,
   * encastra 2020sink a -40 mm (-0.04 m) y genera proceduralmente el canto vertical interior de 40 mm.
   */
  private async loadModularAssemblyAndBuild40mmCutout(): Promise<void> {
    const baseUrl = '/models/GLB FULL ASSEMBLY RC35 2022';
    let filesToLoad: string[] = ['iclom_rc35_MASTER_2026_definitivo.glb'];

    try {
      const res = await fetch(`${baseUrl}/assembly_manifest.json`);
      if (res.ok) {
        const data = (await res.json()) as { files?: string[] };
        if (Array.isArray(data.files) && data.files.length > 0) {
          const allowed = data.files.filter((f) => !isExcludedPartName(f));
          const master = allowed.find((f) => f.toLowerCase().includes('master_2026'));
          filesToLoad = master ? [master] : allowed;
        }
      }
    } catch {
      // Usa archivo maestro por defecto si el manifiesto no responde
    }

    const draco = new DRACOLoader();
    draco.setDecoderPath('https://www.gstatic.com/draco/versioned/decoders/1.5.7/');
    const loader = new GLTFLoader();
    loader.setDRACOLoader(draco);

    const matStoneV1 = new THREE.MeshStandardMaterial({
      name: 'iCLOM_SheetV1_PBR',
      color: new THREE.Color('#1b1c20'),
      metalness: 0.04,
      roughness: 0.16
    });

    const matSheetV2 = new THREE.MeshStandardMaterial({
      name: 'iCLOM_SheetV2_PBR',
      color: new THREE.Color('#26282e'),
      metalness: 0.12,
      roughness: 0.22
    });

    const matCncInox = new THREE.MeshStandardMaterial({
      name: 'iCLOM_CNC_Inox',
      color: new THREE.Color('#d2d7dd'),
      metalness: 0.92,
      roughness: 0.22
    });

    this.sheetV1Materials = [matStoneV1];
    this.sheetV2Materials = [matSheetV2];

    for (const fileName of filesToLoad) {
      if (isExcludedPartName(fileName)) continue;

      const gltf = await loader.loadAsync(`${baseUrl}/${encodeURIComponent(fileName)}`);
      const root = gltf.scene;

      // Eliminamos cualquier nodo interno de countertops, ext tube, fluids tube o conducciones ocultas
      const toRemove: THREE.Object3D[] = [];
      root.traverse((obj) => {
        if (isExcludedPartName(obj.name)) {
          toRemove.push(obj);
        }
      });
      for (const rem of toRemove) {
        rem.removeFromParent();
      }

      root.traverse((obj) => {
        const lower = obj.name.toLowerCase();
        if (!this.sink2020Obj && lower.includes('2020sink')) {
          this.sink2020Obj = obj;
        }
        if (obj.name === 'DOOR_PIVOT' || lower === 'sheet_v1') {
          this.doorPivot = obj;
        }
        if (obj.name === 'SPOUT_PIVOT' || lower === 'faucet') {
          this.spoutPivot = obj;
        }
        if (obj.name === 'LEFT_LEVER_PIVOT' || lower === 'crank_left') {
          this.leftLeverPivot = obj;
        }
        if (obj.name === 'RIGHT_LEVER_PIVOT' || lower === 'crank_right') {
          this.rightLeverPivot = obj;
        }

        if (obj instanceof THREE.Mesh) {
          const srcMatName = ((obj.material as THREE.Material)?.name || '').toLowerCase();
          obj.castShadow = true;
          obj.receiveShadow = true;

          const isSheetV1Mesh =
            srcMatName.includes('stone_cover') ||
            srcMatName.includes('door_panel') ||
            lower.includes('stonechassis') ||
            lower.includes('4+3 iclom stone chassis') ||
            lower.includes('sheet v1') ||
            lower === 'sheet_v1';

          const isSheetV2Mesh =
            srcMatName.includes('sheet_glass') ||
            srcMatName.includes('sheet_graphics') ||
            lower.includes('sheetv2') ||
            lower.includes('sheet for 5mm') ||
            lower.includes('v2.0sheet') ||
            lower === 'sheet_v2';

          const isFlushTopAccessory =
            lower.includes('17x25 power button') ||
            lower.includes('3mm aluminum board for 5mm frame');

          if (isSheetV1Mesh) {
            obj.material = matStoneV1;
          } else if (isSheetV2Mesh) {
            obj.material = matSheetV2;
          } else {
            obj.material = matCncInox;
          }

          if (!isSheetV1Mesh && !isSheetV2Mesh && !isFlushTopAccessory) {
            this.interiorSubsurfaceMeshes.push(obj);
            if (lower.includes('2020sink')) {
              // renderOrder = 2 para que el DepthPortalOccluder (renderOrder = 0) recorte todo el exterior
              // de la cubeta 2020sink y SOLO se vea mirando a través de la abertura del hueco de la encimera
              obj.renderOrder = 2;
              this.sink2020Meshes.push(obj);
            } else {
              obj.renderOrder = 3;
            }
          } else {
            obj.renderOrder = 3;
          }
        }
      });

      this.assemblyOffsetGroup.add(root);
    }

    draco.dispose();

    // Ponemos la puerta temporalmente cerrada (0° -> +90° en X sobre DOOR_PIVOT) para medir la cota exacta de enrasado
    this.applyRigidKinematics(0, 0, 0, 0);
    this.assemblyOffsetGroup.updateMatrixWorld(true);

    // Centramos horizontalmente sobre 2020sink y enrasamos la cara superior cerrada con y = 0.000 m
    let cutoutHalfX = 0.274;
    let cutoutHalfZ = 0.1985;

    if (this.sink2020Obj) {
      const sinkBox = new THREE.Box3().setFromObject(this.sink2020Obj);
      const sinkCenter = sinkBox.getCenter(new THREE.Vector3());
      const sinkSize = sinkBox.getSize(new THREE.Vector3());

      // Medimos cota superior y dimensiones físicas exactas de la puerta cerrada de iCLOM
      let topFlushY = sinkBox.max.y + 0.04;
      if (this.doorPivot) {
        const doorBox = new THREE.Box3().setFromObject(this.doorPivot);
        const doorSize = doorBox.getSize(new THREE.Vector3());
        topFlushY = doorBox.max.y;
        if (doorSize.x > 0.2 && doorSize.z > 0.15) {
          this.baseClosedDoorWidth = doorSize.x;
          this.baseClosedDoorDepth = doorSize.z;
        }
      }

      this.assemblyOffsetGroup.position.set(-sinkCenter.x, -topFlushY, -sinkCenter.z);
      this.assemblyOffsetGroup.updateMatrixWorld(true);

      // Verificamos que 2020sink quede encastrado exactamente a -40 mm (-0.04 m) bajo la superficie y = 0.000 m
      const adjustedSinkBox = new THREE.Box3().setFromObject(this.sink2020Obj);
      const desiredSinkTopY = -0.04; // -40 mm exactos bajo encimera
      const sinkDeltaY = desiredSinkTopY - adjustedSinkBox.max.y;
      if (Math.abs(sinkDeltaY) > 0.0005 && Math.abs(sinkDeltaY) < 0.08) {
        this.sink2020Obj.position.y += sinkDeltaY;
      }

      // Contorno exacto del hueco interior de 2020sink descontando el ala de montaje bajo encimera (21 mm)
      cutoutHalfX = Math.max(0.18, sinkSize.x * 0.5 - 0.021);
      cutoutHalfZ = Math.max(0.14, sinkSize.z * 0.5 - 0.021);
    }

    const cutoutDims = {
      halfWidthX: cutoutHalfX,
      halfDepthZ: cutoutHalfZ,
      centerX: 0,
      centerZ: 0,
      thicknessMeters: 0.04,
      cornerRadiusMeters: 0.032
    };

    // 0) Máscara Oclusora de Profundidad tipo Portal (colorWrite=false, depthWrite=true, renderOrder=0)
    // Oculta todo el exterior/panza de 2020sink bajo encimera para que el fregadero SOLO se vea a través del hueco
    const portalGeo = buildDepthPortalOccluderGeometry(cutoutDims, 2.8);
    const portalMat = new THREE.MeshBasicMaterial({
      colorWrite: false,
      depthWrite: true,
      depthTest: true,
      side: THREE.DoubleSide
    });
    this.depthPortalOccluderMesh = new THREE.Mesh(portalGeo, portalMat);
    this.depthPortalOccluderMesh.renderOrder = 0;
    this.diminishedGroup.add(this.depthPortalOccluderMesh);

    // 1) Malla con hueco abierto y canto vertical interior de 40 mm (visible cuando doorAngle > 1°)
    const cutoutGeo = build40mmUndermountCutoutGeometry(cutoutDims, 0.24, 0.18);
    this.open40mmCutoutMesh = new THREE.Mesh(cutoutGeo, this.inpaintMaterial);
    this.open40mmCutoutMesh.receiveShadow = true;
    this.open40mmCutoutMesh.renderOrder = 1;
    this.diminishedGroup.add(this.open40mmCutoutMesh);

    // 2) Malla de tapa continua cerrada sin hueco abierto (visible cuando doorAngle <= 1°)
    const closedCapGeo = buildClosedContinuousCountertopCapGeometry(cutoutDims, 0.24, 0.18);
    this.closedContinuousCapMesh = new THREE.Mesh(closedCapGeo, this.inpaintMaterial);
    this.closedContinuousCapMesh.receiveShadow = true;
    this.closedContinuousCapMesh.renderOrder = 1;
    this.diminishedGroup.add(this.closedContinuousCapMesh);

    // NOTA: Se ha eliminado el antiguo wallMesh rectangular vertical de 84x46 cm que creaba
    // un rectángulo difuminado brillante detrás de iCLOM; el borrado del grifo convencional ahora
    // se realiza de forma orgánica solo sobre la silueta detectada en KitchenVisionDetector.

    // Configuramos chorro laminar realista saliendo del aireador M24x1 del caño hacia el fondo de 2020sink (-40mm)
    this.setupWaterSimulation();

    // Aplicamos visibilidad inicial cerrada (0° <= 1°: oculta 2020sink, grifo, mecanismos y hueco; muestra tapa continua + láminas)
    this.syncClosedVsOpenVisibility(false);

    this.callbacks.onLoaded?.();
  }

  private setupWaterSimulation(): void {
    if (!this.spoutPivot) return;

    const waterDropLength = 0.265; // Llega al fondo interior de 2020sink encastrado a -40 mm
    const streamGeo = new THREE.CylinderGeometry(0.0065, 0.0046, waterDropLength, 20, 8, true);
    streamGeo.translate(0, -waterDropLength * 0.5, 0);

    this.waterMaterial = new THREE.MeshPhysicalMaterial({
      color: new THREE.Color('#dff4ff'),
      transparent: true,
      opacity: 0.68,
      roughness: 0.05,
      metalness: 0.04,
      transmission: 0.62,
      ior: 1.333,
      side: THREE.DoubleSide
    });

    this.waterStreamMesh = new THREE.Mesh(streamGeo, this.waterMaterial);
    this.waterStreamMesh.position.set(-0.0003, -0.0115, 0.191);
    this.waterStreamMesh.visible = false;
    this.spoutPivot.add(this.waterStreamMesh);

    const rippleGeo = new THREE.RingGeometry(0.008, 0.042, 28);
    rippleGeo.rotateX(-Math.PI / 2);
    this.waterRippleMesh = new THREE.Mesh(
      rippleGeo,
      new THREE.MeshBasicMaterial({
        color: 0xe6f7ff,
        transparent: true,
        opacity: 0.42,
        side: THREE.DoubleSide
      })
    );
    this.waterRippleMesh.position.set(-0.0003, -waterDropLength - 0.008, 0.191);
    this.waterRippleMesh.visible = false;
    this.spoutPivot.add(this.waterRippleMesh);
  }

  private applyRigidKinematics(
    doorDeg: number,
    spoutDeg: number,
    leftLeverDeg: number,
    rightLeverDeg: number
  ): void {
    if (this.doorPivot) {
      this.doorPivot.rotation.set(((90 - doorDeg) * Math.PI) / 180, 0, 0);
    }
    if (this.spoutPivot) {
      this.spoutPivot.rotation.set(0, ((90 - spoutDeg) * Math.PI) / 180, 0);
    }
    if (this.leftLeverPivot) {
      this.leftLeverPivot.rotation.set(0, 0, (leftLeverDeg * Math.PI) / 180);
    }
    if (this.rightLeverPivot) {
      this.rightLeverPivot.rotation.set(0, 0, (-rightLeverDeg * Math.PI) / 180);
    }
  }

  private startLoop(): void {
    const tick = (now: number) => {
      if (this.disposed) return;
      this.rafId = requestAnimationFrame(tick);

      const dt = Math.min((now - this.lastFrameTime) / 1000, 0.05);
      this.lastFrameTime = now;
      this.frameCounter++;

      // Interpolación suave de apertura/cierre, caño y manillas (0 alocaciones)
      const doorSpeed = 4.6 * dt;
      const partSpeed = 10.5 * dt;

      this.currentDoorAngle += (this.targetDoorAngle - this.currentDoorAngle) * Math.min(1, doorSpeed);
      this.currentSpoutAngle += (this.targetSpoutAngle - this.currentSpoutAngle) * Math.min(1, partSpeed);
      this.currentLeftCrank += (this.targetLeftCrank - this.currentLeftCrank) * Math.min(1, partSpeed);
      this.currentRightCrank += (this.targetRightCrank - this.currentRightCrank) * Math.min(1, partSpeed);

      this.applyRigidKinematics(
        this.currentDoorAngle,
        this.currentSpoutAngle,
        this.currentLeftCrank,
        this.currentRightCrank
      );

      // Conmutación automática en el umbral exacto de 1°:
      // <= 1° => Oculta 2020sink, grifo, manillas, mecanismos y hueco de 40 mm (tapa continua + láminas enrasadas)
      //  > 1° => Revela inmediatamente 2020sink a -40 mm, grifo, mecanismos y el hueco con canto vertical de 40 mm
      this.syncClosedVsOpenVisibility(this.currentDoorAngle > 1.0);

      // Cálculo físico del caudal de agua según apertura de Crank_Left y Crank_Right
      const safetyOpen = this.currentDoorAngle > 55 && this.currentSpoutAngle > 15;
      const leftNorm = safetyOpen ? Math.max(0, Math.min(1, this.currentLeftCrank / 90)) : 0;
      const rightNorm = safetyOpen ? Math.max(0, Math.min(1, this.currentRightCrank / 90)) : 0;
      const targetFlow = Math.min(1, Math.max(leftNorm, rightNorm) * 0.75 + (leftNorm + rightNorm) * 0.15);

      this.currentWaterFlow += (targetFlow - this.currentWaterFlow) * Math.min(1, 12 * dt);

      if (this.waterStreamMesh && this.waterRippleMesh && this.waterMaterial) {
        const showWater = this.isShowingAfterICLOM && this.currentWaterFlow > 0.015;
        this.waterStreamMesh.visible = showWater;
        this.waterRippleMesh.visible = showWater;

        if (showWater) {
          const pulse = 1 + Math.sin(now * 0.028) * 0.06;
          const radiusScale = (0.48 + this.currentWaterFlow * 0.56) * pulse;
          this.waterStreamMesh.scale.set(radiusScale, 1, radiusScale);
          this.waterMaterial.opacity = 0.35 + this.currentWaterFlow * 0.42;

          const rippleScale = (0.6 + ((now * 0.003) % 0.65)) * (0.5 + this.currentWaterFlow * 0.6);
          this.waterRippleMesh.scale.set(rippleScale, rippleScale, 1);
        }
      }

      // Estimación ligera de luz real (ARCameraManager Light Estimation equivalente) cada 20 frames
      if (this.frameCounter % 20 === 0) {
        this.sampleLiveCameraLightEstimation();
      }

      this.renderer.render(this.scene, this.camera);
    };

    this.rafId = requestAnimationFrame(tick);
  }

  private syncClosedVsOpenVisibility(revealInteriorAndCutout: boolean): void {
    if (this.isInteriorCurrentlyRevealed === revealInteriorAndCutout) {
      return;
    }
    this.isInteriorCurrentlyRevealed = revealInteriorAndCutout;

    for (let i = 0; i < this.interiorSubsurfaceMeshes.length; i++) {
      this.interiorSubsurfaceMeshes[i].visible = revealInteriorAndCutout;
    }

    if (this.open40mmCutoutMesh) {
      this.open40mmCutoutMesh.visible = revealInteriorAndCutout;
    }
    if (this.depthPortalOccluderMesh) {
      this.depthPortalOccluderMesh.visible = revealInteriorAndCutout;
    }
    if (this.closedContinuousCapMesh) {
      this.closedContinuousCapMesh.visible = !revealInteriorAndCutout;
    }
  }

  private sampleLiveCameraLightEstimation(): void {
    if (!this.videoElement || this.videoElement.readyState < 2 || !this.lightCtx) {
      return;
    }

    try {
      this.lightCtx.drawImage(this.videoElement, 0, 0, 16, 16);
      const data = this.lightCtx.getImageData(0, 0, 16, 16).data;
      let rSum = 0;
      let gSum = 0;
      let bSum = 0;
      const totalPixels = 256;

      for (let i = 0; i < data.length; i += 4) {
        rSum += data[i];
        gSum += data[i + 1];
        bSum += data[i + 2];
      }

      const rAvg = rSum / (totalPixels * 255);
      const gAvg = gSum / (totalPixels * 255);
      const bAvg = bSum / (totalPixels * 255);
      const luma = Math.max(0.35, Math.min(1.65, (rAvg * 0.299 + gAvg * 0.587 + bAvg * 0.114) * 1.9));

      this.tempColor.setRGB(
        0.65 + rAvg * 0.45,
        0.65 + gAvg * 0.45,
        0.65 + bAvg * 0.45
      );

      this.dirLight.intensity = 1.2 + luma * 0.85;
      this.dirLight.color.lerp(this.tempColor, 0.25);
      this.inpaintMaterial.uniforms.uLightColor.value.copy(this.dirLight.color);
      this.inpaintMaterial.uniforms.uLightIntensity.value = luma;

      // Si el usuario eligió "Mimetizar Encimera Real" en Sheet V1 o V2, sincroniza el tono muestreado
      if (this.sheetV1MimicLive || this.sheetV2MimicLive) {
        this.tempColor.setRGB(rAvg, gAvg, bAvg);
        if (this.sheetV1MimicLive) {
          for (const m of this.sheetV1Materials) m.color.lerp(this.tempColor, 0.35);
        }
        if (this.sheetV2MimicLive) {
          for (const m of this.sheetV2Materials) m.color.lerp(this.tempColor, 0.35);
        }
      }
    } catch {
      // Ignora si el frame de vídeo aún no está decodificado
    }
  }

  // ===========================================================================
  // CONTROLES PÚBLICOS PARA UIMANAGER (4 BOTONES FLOTANTES + SELECTORES PBR)
  // ===========================================================================

  public toggleOpenClose(): boolean {
    this.setOpenState(!this.isOpenTarget);
    return this.isOpenTarget;
  }

  public setOpenState(open: boolean): void {
    this.isOpenTarget = open;
    if (open) {
      this.targetDoorAngle = 90;
      if (this.targetSpoutAngle < 45) {
        this.targetSpoutAngle = 90;
      }
    } else {
      // Por seguridad física cerramos primero agua y plegamos el caño al cerrar iCLOM a ras
      this.targetLeftCrank = 0;
      this.targetRightCrank = 0;
      this.targetSpoutAngle = 0;
      this.targetDoorAngle = 0;
    }
    this.emitKinematics();
  }

  public setFocusMode(mode: FocusInteractionMode): void {
    this.focusMode = mode;
    if (mode === 'faucet' && !this.isOpenTarget) {
      this.setOpenState(true);
    }
  }

  public setSpoutAngle(deg: number): void {
    this.targetSpoutAngle = Math.max(-45, Math.min(135, deg));
    this.emitKinematics();
  }

  public setLeftCrankAngle(deg: number): void {
    if (!this.isOpenTarget) this.setOpenState(true);
    this.targetLeftCrank = Math.max(0, Math.min(90, deg));
    this.emitKinematics();
  }

  public setRightCrankAngle(deg: number): void {
    if (!this.isOpenTarget) this.setOpenState(true);
    this.targetRightCrank = Math.max(0, Math.min(90, deg));
    this.emitKinematics();
  }

  public applySheetV1Preset(preset: SheetPBRPreset): void {
    this.sheetV1MimicLive = Boolean(preset.mimicLiveCountertop);
    for (const mat of this.sheetV1Materials) {
      mat.color.set(preset.color);
      mat.metalness = preset.metalness;
      mat.roughness = preset.roughness;
      mat.needsUpdate = true;
    }
  }

  public applySheetV2Preset(preset: SheetPBRPreset): void {
    this.sheetV2MimicLive = Boolean(preset.mimicLiveCountertop);
    for (const mat of this.sheetV2Materials) {
      mat.color.set(preset.color);
      mat.metalness = preset.metalness;
      mat.roughness = preset.roughness;
      mat.needsUpdate = true;
    }
  }

  /**
   * Equivalente Web de ComparisonManager.cs:
   * Conmuta en 0 ms en memoria entre Estado A (Con iCLOM + hueco 40 mm + encimera limpia)
   * y Estado B (Cocina Original directa de cámara) sin detener vídeo ni perder posición AR.
   */
  public setComparisonAfterState(showWithICLOM: boolean): void {
    this.isShowingAfterICLOM = showWithICLOM;
    this.anchorGroup.visible = showWithICLOM && this.isPlacementReady;
    this.inpaintMaterial.uniforms.uGlobalWeight.value = showWithICLOM && this.isPlacementReady ? 1.0 : 0.0;
  }

  /**
   * Oculta por completo iCLOM (y 2020sink) mientras la cámara está escaneando/rastreando la encimera,
   * y lo revela únicamente cuando se ha detectado el lugar de colocación.
   */
  public setScanningHideState(isScanning: boolean): void {
    this.isPlacementReady = !isScanning;
    if (isScanning) {
      // Mientras busca el lugar reseteamos a estado cerrado (0°) para que al detectarlo aparezca cerrado tapando el hueco
      this.isOpenTarget = false;
      this.targetDoorAngle = 0;
      this.currentDoorAngle = 0;
      this.targetSpoutAngle = 0;
      this.currentSpoutAngle = 0;
      this.targetLeftCrank = 0;
      this.currentLeftCrank = 0;
      this.targetRightCrank = 0;
      this.currentRightCrank = 0;
      this.syncClosedVsOpenVisibility(false);
      this.emitKinematics();
    }
    this.anchorGroup.visible = this.isShowingAfterICLOM && this.isPlacementReady;
    this.inpaintMaterial.uniforms.uGlobalWeight.value = this.anchorGroup.visible ? 1.0 : 0.0;
  }

  /**
   * Posiciona automáticamente iCLOM cerrado sobre la coordenada normalizada (0..1) del fregadero/encimera detectado por visión.
   */
  public placeAtNormalizedScreenTarget(normX: number, normY: number, detectedNormWidth?: number): void {
    this.pointerNDC.x = normX * 2 - 1;
    this.pointerNDC.y = -(normY * 2 - 1);
    this.raycaster.setFromCamera(this.pointerNDC, this.camera);

    if (this.raycaster.ray.intersectPlane(this.countertopMathPlane, this.planeHitPoint)) {
      this.anchorGroup.position.x = THREE.MathUtils.clamp(this.planeHitPoint.x, -0.55, 0.55);
      this.anchorGroup.position.z = THREE.MathUtils.clamp(this.planeHitPoint.z, -0.45, 0.45);
    } else {
      this.anchorGroup.position.set(0, 0, 0);
    }

    if (typeof detectedNormWidth === 'number' && detectedNormWidth > 0.15) {
      // Escala proporcional suave para cubrir con holgura el hueco del fregadero detectado
      const adaptiveScale = THREE.MathUtils.clamp(detectedNormWidth / 0.44, 0.82, 1.28);
      this.anchorGroup.scale.setScalar(adaptiveScale);
    } else {
      this.anchorGroup.scale.setScalar(1.0);
    }

    this.setScanningHideState(false);
  }

  /**
   * Aplica micro-desplazamiento del seguimiento óptico para mantener el anclaje en cámara en vivo.
   */
  public applyOpticalTrackingDelta(deltaNormX: number, deltaNormY: number): void {
    if (!this.isPlacementReady) return;

    // Proyectamos la posición 3D actual a pantalla, sumamos el delta óptico y reproyectamos al plano y=0
    const projected = this.anchorGroup.position.clone().project(this.camera);
    const nextNormX = THREE.MathUtils.clamp((projected.x * 0.5 + 0.5) + deltaNormX, 0.12, 0.88);
    const nextNormY = THREE.MathUtils.clamp((-projected.y * 0.5 + 0.5) + deltaNormY, 0.18, 0.86);

    this.pointerNDC.x = nextNormX * 2 - 1;
    this.pointerNDC.y = -(nextNormY * 2 - 1);
    this.raycaster.setFromCamera(this.pointerNDC, this.camera);
    if (this.raycaster.ray.intersectPlane(this.countertopMathPlane, this.planeHitPoint)) {
      this.anchorGroup.position.x = THREE.MathUtils.lerp(this.anchorGroup.position.x, this.planeHitPoint.x, 0.65);
      this.anchorGroup.position.z = THREE.MathUtils.lerp(this.anchorGroup.position.z, this.planeHitPoint.z, 0.65);
    }
  }

  /**
   * Calibra la cámara 3D y coloca iCLOM cerrado sobre una fotografía capturada:
   * 1) Aplica distancia focal, altura de trípode, distancia y ángulos X (pitch), Y (yaw) y Z (roll).
   * 2) Desproyecta las 4 esquinas en perspectiva del hueco detectado (sinkQuad) sobre el plano de encimera y = 0.
   * 3) Ajusta centro, orientación Y paralela al hueco real y escala X/Z exacta al tamaño del hueco + 5 % de margen (× 1.05).
   */
  public calibrateAndPlaceOnCapturedPhoto(
    analysis: KitchenPhotoAnalysis,
    cleanPhotoCanvas: HTMLCanvasElement
  ): {
    tripodHeightM: number;
    distanceM: number;
    pitchXDeg: number;
    yawYDeg: number;
    rollZDeg: number;
    scaleMarginPct: number;
  } {
    this.isPhotoCalibratedMode = true;

    // 1. Vinculamos la foto limpia (sin grifería) al shader de encimera para muestreo 1:1 en el canto de 40 mm y tapa
    if (this.photoTexture) {
      this.photoTexture.dispose();
    }
    this.photoTexture = new THREE.CanvasTexture(cleanPhotoCanvas);
    this.photoTexture.colorSpace = THREE.SRGBColorSpace;
    this.photoTexture.minFilter = THREE.LinearFilter;
    this.photoTexture.magFilter = THREE.LinearFilter;
    this.inpaintMaterial.uniforms.uCameraTex.value = this.photoTexture;
    this.inpaintMaterial.uniforms.uHasLiveCamera.value = 1.0;

    // Sincronizamos el tono real de encimera reconocido por IA
    this.inpaintMaterial.uniforms.uBaseStoneColor.value.set(analysis.countertopColorHex);
    for (let i = 0; i < this.sheetV1Materials.length; i++) {
      if (this.sheetV1MimicLive) {
        this.sheetV1Materials[i].color.set(analysis.countertopColorHex);
      }
    }

    const viewW = Math.max(1, this.container.clientWidth);
    const viewH = Math.max(1, this.container.clientHeight);
    const aspect = viewW / viewH;

    const geom = analysis.cameraGeometry;
    const pitchRad = THREE.MathUtils.degToRad(THREE.MathUtils.clamp(geom.angleX_pitchDeg, 12, 78));
    const rollRad = THREE.MathUtils.degToRad(THREE.MathUtils.clamp(geom.angleZ_rollDeg, -18, 18));
    const dist = THREE.MathUtils.clamp(geom.distanceMeters, 0.55, 3.2);

    // Conversión de focal equivalente 35mm a FOV vertical respetando orientación vertical móvil o apaisada
    const sensorVerticalMm = aspect < 1 ? 36 : 24;
    const fovDeg = THREE.MathUtils.clamp(
      (2 * Math.atan(sensorVerticalMm / (2 * Math.max(18, geom.focalLengthMm))) * 180) / Math.PI,
      30,
      74
    );

    this.camera.fov = fovDeg;
    this.camera.aspect = aspect;
    this.camera.updateProjectionMatrix();

    // Posicionamos la cámara virtual según la altura sobre encimera (pitch + distancia de trípode) mirando a y=0
    const camY = Math.max(0.18, Math.sin(pitchRad) * dist);
    const camHorizZ = Math.max(0.22, Math.cos(pitchRad) * dist);

    this.camera.up.set(Math.sin(rollRad), Math.cos(rollRad), 0).normalize();
    this.camera.position.set(0, camY, camHorizZ);
    this.camera.lookAt(0, 0, 0);
    this.camera.updateMatrixWorld(true);

    // 2. Transformamos las 4 esquinas normalizadas de la foto (0..1) a NDC de pantalla (-1..+1) respetando object-fit: cover
    const imgW = cleanPhotoCanvas.width;
    const imgH = cleanPhotoCanvas.height;
    const imgAspect = imgW / imgH;

    const imageUVToScreenNDC = (pt: Point2D): THREE.Vector2 => {
      let screenU = pt.x;
      let screenV = pt.y;
      if (imgAspect > aspect) {
        // La foto es más ancha que la pantalla: recortada lateralmente
        const visibleWidthRatio = aspect / imgAspect;
        const leftCrop = (1 - visibleWidthRatio) * 0.5;
        screenU = (pt.x - leftCrop) / visibleWidthRatio;
      } else {
        // La foto es más alta que la pantalla: recortada arriba/abajo
        const visibleHeightRatio = imgAspect / aspect;
        const topCrop = (1 - visibleHeightRatio) * 0.5;
        screenV = (pt.y - topCrop) / visibleHeightRatio;
      }
      return new THREE.Vector2(screenU * 2 - 1, -(screenV * 2 - 1));
    };

    const unprojectToCountertopPlane = (pt: Point2D, fallback: THREE.Vector3): THREE.Vector3 => {
      const ndc = imageUVToScreenNDC(pt);
      this.raycaster.setFromCamera(ndc, this.camera);
      const out = new THREE.Vector3();
      const hit = this.raycaster.ray.intersectPlane(this.countertopMathPlane, out);
      if (!hit || out.length() > 6.5) {
        return fallback.clone();
      }
      return out;
    };

    const pFL = unprojectToCountertopPlane(analysis.sinkQuad.frontLeft, new THREE.Vector3(-0.28, 0, 0.2));
    const pBL = unprojectToCountertopPlane(analysis.sinkQuad.backLeft, new THREE.Vector3(-0.28, 0, -0.2));
    const pBR = unprojectToCountertopPlane(analysis.sinkQuad.backRight, new THREE.Vector3(0.28, 0, -0.2));
    const pFR = unprojectToCountertopPlane(analysis.sinkQuad.frontRight, new THREE.Vector3(0.28, 0, 0.2));

    // 3. Centro 3D exacto del hueco del fregadero sobre el plano de la encimera
    const center3D = new THREE.Vector3()
      .add(pFL)
      .add(pBL)
      .add(pBR)
      .add(pFR)
      .multiplyScalar(0.25);

    // 4. Orientación horizontal exacta (ángulo Y) paralela a los bordes delantero y trasero del fregadero real
    const frontEdge = new THREE.Vector3().subVectors(pFR, pFL);
    const backEdge = new THREE.Vector3().subVectors(pBR, pBL);
    const avgRight = new THREE.Vector3().addVectors(frontEdge, backEdge);

    let computedYawRad = THREE.MathUtils.degToRad(-geom.angleY_yawDeg * 0.35);
    if (avgRight.lengthSq() > 0.0004) {
      avgRight.normalize();
      computedYawRad = -Math.atan2(avgRight.z, avgRight.x);
    }

    // 5. Escala exacta para cubrir el ancho y fondo 3D del hueco detectado + MARGEN EXACTO DEL +5 % (× 1.05)
    const MARGIN_5_PERCENT = 1.05;
    const measuredWidth3D = Math.max(0.24, (pFL.distanceTo(pFR) + pBL.distanceTo(pBR)) * 0.5);
    const measuredDepth3D = Math.max(0.18, (pFL.distanceTo(pBL) + pFR.distanceTo(pBR)) * 0.5);

    const scaleX = THREE.MathUtils.clamp(
      (measuredWidth3D / Math.max(0.2, this.baseClosedDoorWidth)) * MARGIN_5_PERCENT,
      0.45,
      2.35
    );
    const scaleZ = THREE.MathUtils.clamp(
      (measuredDepth3D / Math.max(0.15, this.baseClosedDoorDepth)) * MARGIN_5_PERCENT,
      0.45,
      2.15
    );
    const scaleY = (scaleX + scaleZ) * 0.5;

    this.anchorGroup.position.set(center3D.x, 0, center3D.z);
    this.anchorGroup.rotation.set(0, computedYawRad, 0);
    this.anchorGroup.scale.set(scaleX, scaleY, scaleZ);

    // 6. Colocamos iCLOM estrictamente CERRADO (0°) tapando el hueco (2020sink permanece 100% oculto hasta abrir)
    this.setOpenState(false);
    this.currentDoorAngle = 0;
    this.targetDoorAngle = 0;
    this.syncClosedVsOpenVisibility(false);
    this.setScanningHideState(false);

    return {
      tripodHeightM: Number(geom.tripodHeightMeters.toFixed(2)),
      distanceM: Number(dist.toFixed(2)),
      pitchXDeg: Math.round(geom.angleX_pitchDeg),
      yawYDeg: Math.round(THREE.MathUtils.radToDeg(computedYawRad)),
      rollZDeg: Number(geom.angleZ_rollDeg.toFixed(1)),
      scaleMarginPct: 5
    };
  }

  /**
   * Sale del Modo Foto calibrada restaurando los parámetros estándar de cámara orbital / AR en vivo.
   */
  public exitCapturedPhotoMode(): void {
    this.isPhotoCalibratedMode = false;
    if (this.photoTexture) {
      this.photoTexture.dispose();
      this.photoTexture = null;
    }
    this.camera.up.set(0, 1, 0);
    this.camera.fov = 46;
    this.camera.updateProjectionMatrix();
    this.anchorGroup.position.set(0, 0, 0);
    this.anchorGroup.rotation.set(0, 0, 0);
    this.anchorGroup.scale.setScalar(1);
    this.updateCameraPose();

    if (this.videoTexture) {
      this.inpaintMaterial.uniforms.uCameraTex.value = this.videoTexture;
      this.inpaintMaterial.uniforms.uHasLiveCamera.value = 1.0;
    } else {
      this.inpaintMaterial.uniforms.uCameraTex.value = null;
      this.inpaintMaterial.uniforms.uHasLiveCamera.value = 0.0;
    }
  }
  public getAnchorScreenNormalized(): { normX: number; normY: number } {
    const projected = this.anchorGroup.position.clone().project(this.camera);
    return {
      normX: projected.x * 0.5 + 0.5,
      normY: -projected.y * 0.5 + 0.5
    };
  }

  private emitKinematics(): void {
    this.callbacks.onKinematicsSync?.({
      isOpen: this.isOpenTarget,
      spoutAngle: Math.round(this.targetSpoutAngle),
      leftCrankAngle: Math.round(this.targetLeftCrank),
      rightCrankAngle: Math.round(this.targetRightCrank),
      waterFlow: this.currentWaterFlow
    });
  }

  // ===========================================================================
  // INTERACCIÓN TÁCTIL (CAÑO, MANILLAS, ARRASTRE EN PLANO Y ROTACIÓN Y)
  // ===========================================================================

  private bindEvents(): void {
    const dom = this.renderer.domElement;
    dom.addEventListener('pointerdown', this.onPointerDown);
    dom.addEventListener('pointermove', this.onPointerMove);
    dom.addEventListener('pointerup', this.onPointerUp);
    dom.addEventListener('pointercancel', this.onPointerUp);
    window.addEventListener('resize', this.onResize);
  }

  private onResize = (): void => {
    if (!this.container) return;
    const w = Math.max(1, this.container.clientWidth);
    const h = Math.max(1, this.container.clientHeight);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
    this.renderer.setSize(w, h);
    this.inpaintMaterial.uniforms.uViewportSize.value.set(w, h);
  };

  private onPointerDown = (ev: PointerEvent): void => {
    this.activePointers.set(ev.pointerId, { x: ev.clientX, y: ev.clientY });

    if (this.activePointers.size === 2) {
      const pts = Array.from(this.activePointers.values());
      this.prevTwoFingerAngle = Math.atan2(pts[1].y - pts[0].y, pts[1].x - pts[0].x);
      this.wasTwoFinger = true;
      this.hit3DOnDown = true;
      this.dragMode = 'none';
      return;
    }

    this.prevPointerX = ev.clientX;
    this.prevPointerY = ev.clientY;
    this.downX = ev.clientX;
    this.downY = ev.clientY;
    this.downTimestamp = performance.now();
    this.hit3DOnDown = false;
    this.dragMode = 'none';

    if (!this.isShowingAfterICLOM) {
      return;
    }

    const rect = this.renderer.domElement.getBoundingClientRect();
    this.pointerNDC.x = ((ev.clientX - rect.left) / rect.width) * 2 - 1;
    this.pointerNDC.y = -((ev.clientY - rect.top) / rect.height) * 2 + 1;
    this.raycaster.setFromCamera(this.pointerNDC, this.camera);

    const hits = this.raycaster.intersectObject(this.anchorGroup, true);
    if (hits.length > 0) {
      this.hit3DOnDown = true;

      for (const hit of hits) {
        if (!hit.object.visible) {
          continue;
        }
        if (this.isDescendantOf(hit.object, this.leftLeverPivot)) {
          this.dragMode = 'crankLeft';
          return;
        }
        if (this.isDescendantOf(hit.object, this.rightLeverPivot)) {
          this.dragMode = 'crankRight';
          return;
        }
        if (this.isDescendantOf(hit.object, this.spoutPivot)) {
          this.dragMode = 'spout';
          return;
        }
      }

      this.dragMode = this.focusMode === 'faucet' ? 'orbit' : 'placement';
    }
  };

  private onPointerMove = (ev: PointerEvent): void => {
    if (!this.activePointers.has(ev.pointerId)) return;
    this.activePointers.set(ev.pointerId, { x: ev.clientX, y: ev.clientY });

    // Rotación a 2 dedos en eje Y sobre la encimera
    if (this.activePointers.size >= 2) {
      const pts = Array.from(this.activePointers.values());
      const angle = Math.atan2(pts[1].y - pts[0].y, pts[1].x - pts[0].x);
      if (this.wasTwoFinger) {
        const delta = angle - this.prevTwoFingerAngle;
        this.anchorGroup.rotation.y -= delta;
      }
      this.prevTwoFingerAngle = angle;
      this.wasTwoFinger = true;
      return;
    }

    const dx = ev.clientX - this.prevPointerX;
    const dy = ev.clientY - this.prevPointerY;
    this.prevPointerX = ev.clientX;
    this.prevPointerY = ev.clientY;

    if (this.dragMode === 'spout') {
      this.setSpoutAngle(this.targetSpoutAngle + dx * 0.45);
    } else if (this.dragMode === 'crankLeft') {
      const delta = Math.abs(dy) > Math.abs(dx) ? -dy : dx;
      this.setLeftCrankAngle(this.targetLeftCrank + delta * 0.55);
    } else if (this.dragMode === 'crankRight') {
      const delta = Math.abs(dy) > Math.abs(dx) ? -dy : -dx;
      this.setRightCrankAngle(this.targetRightCrank + delta * 0.55);
    } else if (this.dragMode === 'placement') {
      const rect = this.renderer.domElement.getBoundingClientRect();
      this.pointerNDC.x = ((ev.clientX - rect.left) / rect.width) * 2 - 1;
      this.pointerNDC.y = -((ev.clientY - rect.top) / rect.height) * 2 + 1;
      this.raycaster.setFromCamera(this.pointerNDC, this.camera);
      if (this.raycaster.ray.intersectPlane(this.countertopMathPlane, this.planeHitPoint)) {
        this.anchorGroup.position.x = THREE.MathUtils.clamp(this.planeHitPoint.x, -0.55, 0.55);
        this.anchorGroup.position.z = THREE.MathUtils.clamp(this.planeHitPoint.z, -0.45, 0.45);
        const norm = this.getAnchorScreenNormalized();
        this.callbacks.onManualAnchorMove?.(norm.normX, norm.normY);
      }
    } else if (this.dragMode === 'orbit' && !this.isPhotoCalibratedMode) {
      // En modo Foto Calibrada bloqueamos la órbita de cámara para no romper la perspectiva fotogramétrica del trípode
      this.camOrbitYaw -= dx * 0.006;
      this.camOrbitPitch = THREE.MathUtils.clamp(this.camOrbitPitch + dy * 0.005, 0.2, 1.25);
      this.updateCameraPose();
    }
  };

  private onPointerUp = (ev: PointerEvent): void => {
    this.activePointers.delete(ev.pointerId);
    if (this.activePointers.size < 2) {
      this.wasTwoFinger = false;
    }

    const elapsed = performance.now() - this.downTimestamp;
    const moved = Math.hypot(ev.clientX - this.downX, ev.clientY - this.downY);

    // Modo Vista Limpia: toque limpio en el fondo (fuera de UI y fuera del modelo 3D)
    if (this.downTimestamp > 0 && !this.hit3DOnDown && elapsed < 290 && moved < 18) {
      this.callbacks.onBackgroundCleanTap?.();
    }

    if (this.activePointers.size === 0) {
      this.dragMode = 'none';
      this.downTimestamp = 0;
    }
  };

  private isDescendantOf(obj: THREE.Object3D | null, targetParent: THREE.Object3D | null): boolean {
    if (!obj || !targetParent) return false;
    let cur: THREE.Object3D | null = obj;
    while (cur) {
      if (cur === targetParent) return true;
      cur = cur.parent;
    }
    return false;
  }

  public dispose(): void {
    this.disposed = true;
    cancelAnimationFrame(this.rafId);
    const dom = this.renderer.domElement;
    dom.removeEventListener('pointerdown', this.onPointerDown);
    dom.removeEventListener('pointermove', this.onPointerMove);
    dom.removeEventListener('pointerup', this.onPointerUp);
    dom.removeEventListener('pointercancel', this.onPointerUp);
    window.removeEventListener('resize', this.onResize);

    this.videoTexture?.dispose();
    this.inpaintMaterial.dispose();
    this.renderer.dispose();
    if (dom.parentNode) {
      dom.parentNode.removeChild(dom);
    }
  }
}
