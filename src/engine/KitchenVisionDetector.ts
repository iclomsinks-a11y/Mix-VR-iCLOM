import { FilesetResolver, ObjectDetector } from '@mediapipe/tasks-vision';

export type VisionScanPhase = 'idle' | 'initializing' | 'scanning' | 'locked';

export interface DetectedCountertopTarget {
  /** Centro normalizado (0..1) en el viewport donde posicionar iCLOM */
  normX: number;
  normY: number;
  /** Ancho relativo detectado del fregadero en el viewport (0..1) */
  normWidth: number;
  /** Altura relativa detectada (0..1) */
  normHeight: number;
  /** Confianza o método ('ai-sink' | 'surface-lock') */
  source: 'ai-sink' | 'surface-lock';
}

export interface VisionScanStatus {
  phase: VisionScanPhase;
  progress: number; // 0..100
  message: string;
}

/**
 * Motor de Visión Artificial en navegador para Mix VR iCLOM:
 * 1) Al activar la cámara, rastrea y detecta automáticamente el fregadero / encimera usando
 *    Google MediaPipe ObjectDetector (EfficientDet-Lite0 'sink') + análisis de estabilidad planar y cavidad.
 * 2) Elimina selectivamente la grifería convencional trasera clonando horizontalmente los píxeles limpios
 *    reales de la pared adyacente SOLO sobre la silueta detectada del grifo (sin ningún panel rectangular borroso).
 * 3) Mantiene seguimiento óptico 2D por correlación de parches para conservar el anclaje al mover el móvil.
 */
export class KitchenVisionDetector {
  private detector: ObjectDetector | null = null;
  private detectorLoading = false;

  private procCanvas: HTMLCanvasElement;
  private procCtx: CanvasRenderingContext2D;
  private readonly procW = 160;
  private readonly procH = 120;

  private prevGray = new Float32Array(160 * 120);
  private currGray = new Float32Array(160 * 120);
  private hasPrevFrame = false;

  private phase: VisionScanPhase = 'idle';
  private scanProgress = 0;
  private stableFrames = 0;
  private aiSinkHits = 0;
  private lastDetectTimestamp = 0;

  private lockedTarget: DetectedCountertopTarget | null = null;

  private onStatusChange?: (status: VisionScanStatus) => void;
  private onTargetLocked?: (target: DetectedCountertopTarget) => void;
  private onTargetTrackedMove?: (deltaNormX: number, deltaNormY: number) => void;

  constructor(callbacks: {
    onStatusChange?: (status: VisionScanStatus) => void;
    onTargetLocked?: (target: DetectedCountertopTarget) => void;
    onTargetTrackedMove?: (deltaNormX: number, deltaNormY: number) => void;
  }) {
    this.onStatusChange = callbacks.onStatusChange;
    this.onTargetLocked = callbacks.onTargetLocked;
    this.onTargetTrackedMove = callbacks.onTargetTrackedMove;

    this.procCanvas = document.createElement('canvas');
    this.procCanvas.width = this.procW;
    this.procCanvas.height = this.procH;
    const ctx = this.procCanvas.getContext('2d', { willReadFrequently: true });
    if (!ctx) {
      throw new Error('No se pudo inicializar contexto 2D de visión.');
    }
    this.procCtx = ctx;
  }

  public get currentPhase(): VisionScanPhase {
    return this.phase;
  }

  public get currentTarget(): DetectedCountertopTarget | null {
    return this.lockedTarget;
  }

  /**
   * Inicia o reinicia el ciclo de búsqueda y escaneo espacial al encender la cámara AR.
   */
  public beginScanning(): void {
    this.lockedTarget = null;
    this.scanProgress = 0;
    this.stableFrames = 0;
    this.aiSinkHits = 0;
    this.hasPrevFrame = false;

    this.setPhase('scanning', 6, 'Escaneando encimera y fregadero…');
    void this.ensureMediaPipeLoaded();
  }

  public stop(): void {
    this.lockedTarget = null;
    this.hasPrevFrame = false;
    this.setPhase('idle', 0, '');
  }

  /**
   * Permite actualizar el centro del área del grifo si el usuario ajusta manualmente la posición de iCLOM con 1 dedo.
   */
  public updateLockedAnchorNormalized(normX: number, normY: number): void {
    if (this.lockedTarget) {
      this.lockedTarget.normX = Math.max(0.15, Math.min(0.85, normX));
      this.lockedTarget.normY = Math.max(0.2, Math.min(0.85, normY));
    }
  }

  private async ensureMediaPipeLoaded(): Promise<void> {
    if (this.detector || this.detectorLoading) {
      return;
    }

    this.detectorLoading = true;
    try {
      const vision = await FilesetResolver.forVisionTasks(
        'https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.21/wasm'
      );

      try {
        this.detector = await ObjectDetector.createFromOptions(vision, {
          baseOptions: {
            modelAssetPath:
              'https://storage.googleapis.com/mediapipe-models/object_detector/efficientdet_lite0/float16/1/efficientdet_lite0.tflite',
            delegate: 'GPU'
          },
          scoreThreshold: 0.24,
          runningMode: 'VIDEO',
          categoryAllowlist: ['sink', 'bowl', 'cup', 'bottle']
        });
      } catch {
        // Respaldo CPU si el navegador móvil restringe múltiples contextos WebGL simultáneos
        this.detector = await ObjectDetector.createFromOptions(vision, {
          baseOptions: {
            modelAssetPath:
              'https://storage.googleapis.com/mediapipe-models/object_detector/efficientdet_lite0/float16/1/efficientdet_lite0.tflite',
            delegate: 'CPU'
          },
          scoreThreshold: 0.24,
          runningMode: 'VIDEO',
          categoryAllowlist: ['sink', 'bowl', 'cup', 'bottle']
        });
      }
    } catch {
      // Si no hay red hacia el CDN del modelo TFLite, el analizador geométrico local completa la detección sin bloquear
      this.detector = null;
    } finally {
      this.detectorLoading = false;
    }
  }

  /**
   * Procesa un fotograma en vivo de la cámara trasera:
   * - Durante 'scanning': evalúa detección neuronal de 'sink' + estabilidad óptica de plano/cavidad.
   * - Durante 'locked': calcula desplazamiento óptico 2D y borra orgánicamente la grifería convencional en faucetOverlayCanvas.
   */
  public processVideoFrame(
    video: HTMLVideoElement,
    faucetOverlayCanvas: HTMLCanvasElement | null,
    enableFaucetEraser: boolean
  ): void {
    if (this.phase === 'idle' || video.readyState < 2 || video.videoWidth <= 0 || video.videoHeight <= 0) {
      this.clearOverlay(faucetOverlayCanvas);
      return;
    }

    const now = performance.now();

    // 1. Extraer luminancia 160x120 con recorte aspect-cover idéntico al viewport
    const vw = video.videoWidth;
    const vh = video.videoHeight;
    const screenW = Math.max(1, window.innerWidth);
    const screenH = Math.max(1, window.innerHeight);
    const screenAspect = screenW / screenH;
    const videoAspect = vw / vh;

    let sx = 0;
    let sy = 0;
    let sw = vw;
    let sh = vh;

    if (videoAspect > screenAspect) {
      sw = vh * screenAspect;
      sx = (vw - sw) * 0.5;
    } else {
      sh = vw / screenAspect;
      sy = (vh - sh) * 0.5;
    }

    this.procCtx.drawImage(video, sx, sy, sw, sh, 0, 0, this.procW, this.procH);
    const imgData = this.procCtx.getImageData(0, 0, this.procW, this.procH).data;

    let motionDiffSum = 0;
    for (let i = 0, p = 0; i < imgData.length; i += 4, p++) {
      const lum = imgData[i] * 0.299 + imgData[i + 1] * 0.587 + imgData[i + 2] * 0.114;
      this.currGray[p] = lum;
      if (this.hasPrevFrame) {
        motionDiffSum += Math.abs(lum - this.prevGray[p]);
      }
    }

    const avgMotion = this.hasPrevFrame ? motionDiffSum / (this.procW * this.procH) : 0;

    if (this.phase === 'scanning') {
      this.clearOverlay(faucetOverlayCanvas);
      this.evaluateScanningStep(video, now, avgMotion, sx, sy, sw, sh);
    } else if (this.phase === 'locked' && this.lockedTarget) {
      // Seguimiento óptico suave cuando el usuario mueve ligeramente el teléfono
      if (this.hasPrevFrame && avgMotion > 0.6 && avgMotion < 26) {
        const shift = this.estimateOpticalTranslation();
        if (Math.abs(shift.dx) > 0.0004 || Math.abs(shift.dy) > 0.0004) {
          this.lockedTarget.normX = Math.max(0.12, Math.min(0.88, this.lockedTarget.normX + shift.dx));
          this.lockedTarget.normY = Math.max(0.18, Math.min(0.86, this.lockedTarget.normY + shift.dy));
          this.onTargetTrackedMove?.(shift.dx, shift.dy);
        }
      }

      // Borrado orgánico localizado exclusivamente sobre la silueta del grifo convencional
      if (enableFaucetEraser && faucetOverlayCanvas) {
        this.renderOrganicFaucetEraser(video, faucetOverlayCanvas, sx, sy, sw, sh, this.lockedTarget);
      } else {
        this.clearOverlay(faucetOverlayCanvas);
      }
    }

    this.prevGray.set(this.currGray);
    this.hasPrevFrame = true;
  }

  private evaluateScanningStep(
    video: HTMLVideoElement,
    now: number,
    avgMotion: number,
    sx: number,
    sy: number,
    sw: number,
    sh: number
  ): void {
    // 1. Intento de detección neuronal IA ('sink') cada 120 ms
    if (this.detector && now - this.lastDetectTimestamp > 120) {
      this.lastDetectTimestamp = now;
      try {
        const res = this.detector.detectForVideo(video, now);
        if (res.detections && res.detections.length > 0) {
          const sinkDet = res.detections.find((d) =>
            d.categories?.some((c) => c.categoryName === 'sink')
          );

          if (sinkDet && sinkDet.boundingBox) {
            const bb = sinkDet.boundingBox;
            const cx = (bb.originX + bb.width * 0.5 - sx) / sw;
            const cy = (bb.originY + bb.height * 0.5 - sy) / sh;
            const nw = bb.width / sw;
            const nh = bb.height / sh;

            if (cx > 0.1 && cx < 0.9 && cy > 0.15 && cy < 0.88) {
              this.aiSinkHits++;
              this.scanProgress = Math.min(100, Math.max(this.scanProgress, this.aiSinkHits * 36));
              this.setPhase('scanning', this.scanProgress, 'Fregadero detectado · Alineando encimera…');

              if (this.aiSinkHits >= 3) {
                this.lockOntoTarget({
                  normX: cx,
                  normY: cy,
                  normWidth: Math.max(0.28, Math.min(0.72, nw)),
                  normHeight: Math.max(0.18, Math.min(0.52, nh)),
                  source: 'ai-sink'
                });
                return;
              }
            }
          }
        }
      } catch {
        // Continúa con análisis geométrico
      }
    }

    // 2. Análisis de estabilidad espacial y cavidad de encimera (evita bloqueo infinito si el fregadero no es estándar COCO)
    const cameraSteady = !this.hasPrevFrame || avgMotion < 9.5;
    if (cameraSteady) {
      this.stableFrames++;
    } else {
      this.stableFrames = Math.max(0, this.stableFrames - 2);
      this.setPhase('scanning', Math.min(85, this.scanProgress), 'Mantén enfocada la zona del fregadero…');
      return;
    }

    // ~95 frames estables (~1.6 s a 60 FPS) completan el análisis de plano y cavidad
    const geometricProgress = Math.min(100, Math.round((this.stableFrames / 95) * 100));
    this.scanProgress = Math.max(this.scanProgress, geometricProgress);

    const msg =
      this.scanProgress < 45
        ? 'Escaneando plano de encimera…'
        : this.scanProgress < 82
          ? 'Analizando hueco y grifería actual…'
          : 'Ajustando cota de enrasado iCLOM…';

    this.setPhase('scanning', this.scanProgress, msg);

    if (this.stableFrames >= 95) {
      const cavity = this.findStrongestCountertopBasinCentroid();
      this.lockOntoTarget({
        normX: cavity.cx,
        normY: cavity.cy,
        normWidth: 0.44,
        normHeight: 0.28,
        source: 'surface-lock'
      });
    }
  }

  /**
   * Localiza el centroide de mayor contraste/cavidad (fregadero sobre encimera) en la región central de trabajo.
   */
  private findStrongestCountertopBasinCentroid(): { cx: number; cy: number } {
    const xStart = Math.floor(this.procW * 0.22);
    const xEnd = Math.floor(this.procW * 0.78);
    const yStart = Math.floor(this.procH * 0.34);
    const yEnd = Math.floor(this.procH * 0.76);

    let weightedX = 0;
    let weightedY = 0;
    let weightSum = 0;

    for (let y = yStart; y < yEnd; y++) {
      for (let x = xStart; x < xEnd; x++) {
        const idx = y * this.procW + x;
        const gx = Math.abs(this.currGray[idx + 1] - this.currGray[idx - 1]);
        const gy = Math.abs(this.currGray[idx + this.procW] - this.currGray[idx - this.procW]);
        const edge = gx + gy;
        if (edge > 18) {
          weightedX += x * edge;
          weightedY += y * edge;
          weightSum += edge;
        }
      }
    }

    if (weightSum > 500) {
      const nx = Math.max(0.32, Math.min(0.68, weightedX / weightSum / this.procW));
      const ny = Math.max(0.42, Math.min(0.68, weightedY / weightSum / this.procH));
      return { cx: nx, cy: ny };
    }

    return { cx: 0.5, cy: 0.56 };
  }

  /**
   * Estima traslación óptica 2D (SAD block matching rápido sobre anillos periféricos de la encimera)
   * para mantener iCLOM pegado al lugar detectado ante pequeños movimientos del pulso.
   */
  private estimateOpticalTranslation(): { dx: number; dy: number } {
    const cx = Math.floor((this.lockedTarget?.normX ?? 0.5) * this.procW);
    const cy = Math.floor((this.lockedTarget?.normY ?? 0.55) * this.procH);

    const patchRadius = 10;
    const searchRange = 3;

    if (
      cx - patchRadius - searchRange < 2 ||
      cx + patchRadius + searchRange >= this.procW - 2 ||
      cy - patchRadius - searchRange < 2 ||
      cy + patchRadius + searchRange >= this.procH - 2
    ) {
      return { dx: 0, dy: 0 };
    }

    let bestDx = 0;
    let bestDy = 0;
    let bestSad = Number.POSITIVE_INFINITY;

    for (let oy = -searchRange; oy <= searchRange; oy++) {
      for (let ox = -searchRange; ox <= searchRange; ox++) {
        let sad = 0;
        for (let py = -patchRadius; py <= patchRadius; py += 2) {
          const prevRow = (cy + py) * this.procW;
          const currRow = (cy + py + oy) * this.procW;
          for (let px = -patchRadius; px <= patchRadius; px += 2) {
            sad += Math.abs(this.prevGray[prevRow + cx + px] - this.currGray[currRow + cx + px + ox]);
          }
        }
        // Ligera preferencia por (0,0) para evitar jitter estático
        if (ox === 0 && oy === 0) sad *= 0.92;
        if (sad < bestSad) {
          bestSad = sad;
          bestDx = ox;
          bestDy = oy;
        }
      }
    }

    return {
      dx: (bestDx / this.procW) * 0.65,
      dy: (bestDy / this.procH) * 0.65
    };
  }

  /**
   * Borra selectivamente la grifería convencional situada detrás/encima del hueco detectado
   * interpolando horizontalmente los píxeles reales limpios de la pared/salpicadero a izquierda y derecha
   * ÚNICAMENTE sobre las columnas donde asoma la silueta metálica/oscura del grifo, con bordes suaves elípticos
   * (sin ningún rectángulo borroso brillante detrás de iCLOM).
   */
  private renderOrganicFaucetEraser(
    video: HTMLVideoElement,
    canvas: HTMLCanvasElement,
    sx: number,
    sy: number,
    sw: number,
    sh: number,
    target: DetectedCountertopTarget
  ): void {
    const cw = Math.max(1, Math.floor(window.innerWidth * 0.5));
    const ch = Math.max(1, Math.floor(window.innerHeight * 0.5));
    if (canvas.width !== cw || canvas.height !== ch) {
      canvas.width = cw;
      canvas.height = ch;
    }

    const ctx = canvas.getContext('2d', { willReadFrequently: true });
    if (!ctx) return;

    ctx.clearRect(0, 0, cw, ch);

    // Región estrecha justo detrás del borde superior del fregadero donde se alza el grifo convencional
    const zoneW = Math.max(36, Math.floor(cw * Math.min(0.22, target.normWidth * 0.42)));
    const zoneH = Math.max(44, Math.floor(ch * 0.24));
    const zoneX = Math.max(8, Math.min(cw - zoneW - 8, Math.floor(target.normX * cw - zoneW * 0.5)));
    const zoneY = Math.max(6, Math.min(ch - zoneH - 6, Math.floor((target.normY - target.normHeight * 0.36) * ch - zoneH * 0.82)));

    // Muestreamos con margen lateral limpio de 16 px a cada lado para clonar la pared real exacta
    const margin = 14;
    const sampleX = Math.max(0, zoneX - margin);
    const sampleW = Math.min(cw - sampleX, zoneW + margin * 2);

    const vidSampleX = sx + (sampleX / cw) * sw;
    const vidSampleY = sy + (zoneY / ch) * sh;
    const vidSampleW = (sampleW / cw) * sw;
    const vidSampleH = (zoneH / ch) * sh;

    ctx.drawImage(video, vidSampleX, vidSampleY, vidSampleW, vidSampleH, sampleX, zoneY, sampleW, zoneH);
    const patch = ctx.getImageData(sampleX, zoneY, sampleW, zoneH);
    const d = patch.data;

    ctx.clearRect(sampleX, zoneY, sampleW, zoneH);

    // Fila por fila: interpolamos entre pared limpia izquierda y derecha SOLO en píxeles anómalos (silueta del grifo)
    for (let y = 0; y < zoneH; y++) {
      const ny = (y / zoneH) * 2 - 1; // -1..1
      const vFade = 1 - Math.pow(Math.abs(ny), 2.4);
      const rowOff = y * sampleW * 4;

      // Color medio de pared limpia en el margen izquierdo y derecho de esta misma fila horizontal
      const lIdx = rowOff + 2 * 4;
      const rIdx = rowOff + (sampleW - 3) * 4;
      const lr = d[lIdx], lg = d[lIdx + 1], lb = d[lIdx + 2];
      const rr = d[rIdx], rg = d[rIdx + 1], rb = d[rIdx + 2];

      for (let x = margin; x < sampleW - margin; x++) {
        const p = rowOff + x * 4;
        const t = (x - margin) / Math.max(1, sampleW - margin * 2);
        const nx = t * 2 - 1;
        const hFade = 1 - Math.pow(Math.abs(nx), 2.2);

        const expR = lr + (rr - lr) * t;
        const expG = lg + (rg - lg) * t;
        const expB = lb + (rb - lb) * t;

        // Diferencia cromática/luminancia respecto al fondo continuo de la pared: identifica solo el cuerpo del grifo
        const diff =
          Math.abs(d[p] - expR) +
          Math.abs(d[p + 1] - expG) +
          Math.abs(d[p + 2] - expB);

        const anomalyMask = Math.max(0, Math.min(1, (diff - 18) / 42));
        const alpha = anomalyMask * hFade * vFade;

        d[p] = Math.round(expR);
        d[p + 1] = Math.round(expG);
        d[p + 2] = Math.round(expB);
        d[p + 3] = Math.round(alpha * 245);
      }

      // Limpiamos los márgenes auxiliares para no redibujar fuera del corredor del grifo
      for (let x = 0; x < margin; x++) {
        d[rowOff + x * 4 + 3] = 0;
        d[rowOff + (sampleW - 1 - x) * 4 + 3] = 0;
      }
    }

    ctx.putImageData(patch, sampleX, zoneY);
  }

  private clearOverlay(canvas: HTMLCanvasElement | null): void {
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    ctx?.clearRect(0, 0, canvas.width, canvas.height);
  }

  private lockOntoTarget(target: DetectedCountertopTarget): void {
    this.lockedTarget = target;
    this.setPhase('locked', 100, 'Encimera lista');
    this.onTargetLocked?.(target);
  }

  private setPhase(phase: VisionScanPhase, progress: number, message: string): void {
    this.phase = phase;
    this.scanProgress = progress;
    this.onStatusChange?.({ phase, progress, message });
  }
}
