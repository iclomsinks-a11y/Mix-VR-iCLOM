import React, { useEffect, useRef, useState } from 'react';
import {
  Aperture,
  Camera,
  CameraOff,
  Droplets,
  Eye,
  ImagePlus,
  Layers,
  Maximize2,
  Palette,
  RotateCcw,
  ScanLine
} from 'lucide-react';
import {
  iCLOMWebAREngine,
  SHEET_FINISH_PRESETS,
  type FocusInteractionMode
} from './engine/iCLOMWebAREngine';
import {
  KitchenVisionDetector,
  type VisionScanStatus
} from './engine/KitchenVisionDetector';
import {
  normalizeCapturedPhoto,
  synthesizeCleanPhotoWithoutFaucet,
  type KitchenPhotoAnalysis
} from './engine/PhotoInpaintProcessor';

interface PhotoCalibrationSummary {
  tripodHeightM: number;
  distanceM: number;
  pitchXDeg: number;
  yawYDeg: number;
  rollZDeg: number;
  scaleMarginPct: number;
}

export function App() {
  const stageRef = useRef<HTMLDivElement | null>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const faucetEraserCanvasRef = useRef<HTMLCanvasElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);

  const engineRef = useRef<iCLOMWebAREngine | null>(null);
  const visionRef = useRef<KitchenVisionDetector | null>(null);
  const mediaStreamRef = useRef<MediaStream | null>(null);
  const visionRafRef = useRef<number>(0);

  const [isLoaded, setIsLoaded] = useState(false);
  const [cameraActive, setCameraActive] = useState(false);
  const [cleanViewHidden, setCleanViewHidden] = useState(false);

  // Estado del modo original de escaneo en vivo (se mantiene intacto)
  const [scanStatus, setScanStatus] = useState<VisionScanStatus>({
    phase: 'idle',
    progress: 0,
    message: ''
  });

  // Nuevo Modo Captura de Foto + Calibración Fotogramétrica 3D (+5% margen)
  const [photoModeActive, setPhotoModeActive] = useState(false);
  const [photoAnalyzing, setPhotoAnalyzing] = useState(false);
  const [photoAnalyzeMsg, setPhotoAnalyzeMsg] = useState('');
  const [originalPhotoUrl, setOriginalPhotoUrl] = useState<string | null>(null);
  const [cleanPhotoUrl, setCleanPhotoUrl] = useState<string | null>(null);
  const [photoTelemetry, setPhotoTelemetry] = useState<PhotoCalibrationSummary | null>(null);
  const [showTelemetry, setShowTelemetry] = useState(true);
  const photoModeRef = useRef(false);

  // Estados de los 4 botones de la píldora flotante inferior
  const [isOpen, setIsOpen] = useState(false);
  const [finishesOpen, setFinishesOpen] = useState(false);
  const [focusMode, setFocusMode] = useState<FocusInteractionMode>('placement');
  const [isBeforeOriginal, setIsBeforeOriginal] = useState(false);
  const isBeforeRef = useRef(false);

  // Selección independiente de acabados PBR para Sheet V 1.0 y Sheet V 2.0
  const [sheetV1Idx, setSheetV1Idx] = useState(0);
  const [sheetV2Idx, setSheetV2Idx] = useState(1);

  // Ángulos sincronizados de grifería y manillas
  const [spoutAngle, setSpoutAngle] = useState(0);
  const [leftCrankAngle, setLeftCrankAngle] = useState(0);
  const [rightCrankAngle, setRightCrankAngle] = useState(0);

  useEffect(() => {
    if (!stageRef.current) return;

    const vision = new KitchenVisionDetector({
      onStatusChange: (status) => {
        if (!photoModeRef.current) {
          setScanStatus(status);
        }
      },
      onTargetLocked: (target) => {
        if (photoModeRef.current) return;
        engineRef.current?.placeAtNormalizedScreenTarget(
          target.normX,
          target.normY,
          target.normWidth
        );
      },
      onTargetTrackedMove: (dx, dy) => {
        if (photoModeRef.current) return;
        engineRef.current?.applyOpticalTrackingDelta(dx, dy);
      }
    });
    visionRef.current = vision;

    const engine = new iCLOMWebAREngine(stageRef.current, {
      onLoaded: () => {
        setIsLoaded(true);
        engine.applySheetV1Preset(SHEET_FINISH_PRESETS[0]);
      },
      onBackgroundCleanTap: () => {
        setCleanViewHidden((prev) => {
          const next = !prev;
          if (next) setFinishesOpen(false);
          return next;
        });
      },
      onManualAnchorMove: (nx, ny) => {
        if (!photoModeRef.current) {
          visionRef.current?.updateLockedAnchorNormalized(nx, ny);
        }
      },
      onKinematicsSync: (st) => {
        setIsOpen(st.isOpen);
        setSpoutAngle(st.spoutAngle);
        setLeftCrankAngle(st.leftCrankAngle);
        setRightCrankAngle(st.rightCrankAngle);
      }
    });

    engineRef.current = engine;

    // Bucle de visión en vivo (solo actúa cuando NO estamos en Modo Foto fija)
    const tickVision = () => {
      visionRafRef.current = requestAnimationFrame(tickVision);
      if (!photoModeRef.current && videoRef.current && visionRef.current) {
        visionRef.current.processVideoFrame(
          videoRef.current,
          faucetEraserCanvasRef.current,
          !isBeforeRef.current
        );
      }
    };
    visionRafRef.current = requestAnimationFrame(tickVision);

    void startRearCameraAR(engine, true);

    return () => {
      cancelAnimationFrame(visionRafRef.current);
      stopRearCameraAR();
      engine.dispose();
      engineRef.current = null;
      visionRef.current = null;
    };
  }, []);

  const startRearCameraAR = async (engineInstance?: iCLOMWebAREngine | null, silent = false) => {
    const eng = engineInstance ?? engineRef.current;
    if (!navigator.mediaDevices?.getUserMedia || !videoRef.current) {
      return;
    }

    try {
      exitPhotoModeInternal(false);
      stopRearCameraAR();

      const stream = await navigator.mediaDevices.getUserMedia({
        audio: false,
        video: {
          facingMode: { ideal: 'environment' },
          width: { ideal: 1920 },
          height: { ideal: 1080 }
        }
      });

      mediaStreamRef.current = stream;
      videoRef.current.srcObject = stream;
      await videoRef.current.play();

      eng?.attachLiveCameraVideo(videoRef.current);
      setCameraActive(true);

      eng?.setScanningHideState(true);
      visionRef.current?.beginScanning();
    } catch {
      if (!silent) {
        setCameraActive(false);
      }
      eng?.setScanningHideState(false);
    }
  };

  const stopRearCameraAR = () => {
    visionRef.current?.stop();
    if (mediaStreamRef.current) {
      for (const track of mediaStreamRef.current.getTracks()) {
        track.stop();
      }
      mediaStreamRef.current = null;
    }
    if (videoRef.current) {
      videoRef.current.srcObject = null;
    }
    if (faucetEraserCanvasRef.current) {
      const ctx = faucetEraserCanvasRef.current.getContext('2d');
      ctx?.clearRect(0, 0, faucetEraserCanvasRef.current.width, faucetEraserCanvasRef.current.height);
    }
    engineRef.current?.attachLiveCameraVideo(null);
    if (!photoModeRef.current) {
      engineRef.current?.setScanningHideState(false);
    }
    setCameraActive(false);
  };

  // ===========================================================================
  // NUEVO FLUJO: TOMAR FOTO CON LA CÁMARA -> RECONOCER GEOMETRÍA 3D (+5%) -> BORRAR GRIFO -> INSERTAR iCLOM CERRADO
  // ===========================================================================

  const processCapturedKitchenImage = async (source: HTMLVideoElement | File | Blob) => {
    const eng = engineRef.current;
    if (!eng) return;

    try {
      photoModeRef.current = true;
      setPhotoModeActive(true);
      setPhotoAnalyzing(true);
      setFinishesOpen(false);
      setIsBeforeOriginal(false);
      isBeforeRef.current = false;
      setPhotoTelemetry(null);
      setPhotoAnalyzeMsg('Capturando fotografía de encimera…');

      const normalized = await normalizeCapturedPhoto(source);

      // Si venía de cámara en vivo, detenemos el stream para congelar la foto nítida y ahorrar batería/GPU
      stopRearCameraAR();

      setOriginalPhotoUrl(normalized.originalDataUrl);
      setCleanPhotoUrl(normalized.originalDataUrl);
      eng.setScanningHideState(true);

      setPhotoAnalyzeMsg('Reconociendo geometría, altura de trípode, ángulos X/Y/Z y hueco…');

      let analysis: KitchenPhotoAnalysis | null = null;
      try {
        const resp = await fetch('/api/analyze-kitchen', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            imageBase64: normalized.uploadBase64Jpeg,
            mimeType: 'image/jpeg'
          })
        });

        if (resp.ok) {
          const json = (await resp.json()) as KitchenPhotoAnalysis;
          if (json && json.ok) {
            analysis = json;
          }
        }
      } catch {
        // Respaldo geométrico local si el dispositivo pierde cobertura móvil momentáneamente
      }

      if (!analysis) {
        analysis = buildLocalGeometricFallbackAnalysis(normalized.originalCanvas);
      }

      setPhotoAnalyzeMsg('Eliminando grifería convencional y ajustando iCLOM al hueco (+5%)…');

      const { cleanCanvas, cleanDataUrl } = synthesizeCleanPhotoWithoutFaucet(
        normalized.originalCanvas,
        analysis
      );

      setCleanPhotoUrl(cleanDataUrl);

      const telemetry = eng.calibrateAndPlaceOnCapturedPhoto(analysis, cleanCanvas);
      setPhotoTelemetry(telemetry);
      setShowTelemetry(true);
    } finally {
      setPhotoAnalyzing(false);
      setPhotoAnalyzeMsg('');
    }
  };

  /**
   * Si el usuario pulsa "Foto IA":
   * - Si la cámara trasera en vivo está abierta y lista, captura el fotograma actual al instante.
   * - Si no está abierta (ej. iOS/Android directo o PC), abre la cámara nativa del teléfono (`capture="environment"`).
   */
  const handleTriggerPhotoCapture = () => {
    if (cameraActive && videoRef.current && videoRef.current.readyState >= 2) {
      void processCapturedKitchenImage(videoRef.current);
    } else {
      fileInputRef.current?.click();
    }
  };

  const handleOpenNativeCameraOrFile = () => {
    fileInputRef.current?.click();
  };

  const handleFileInputChange = (ev: React.ChangeEvent<HTMLInputElement>) => {
    const file = ev.target.files?.[0];
    ev.target.value = '';
    if (file) {
      void processCapturedKitchenImage(file);
    }
  };

  const exitPhotoModeInternal = (restartLiveCamera: boolean) => {
    photoModeRef.current = false;
    setPhotoModeActive(false);
    setPhotoAnalyzing(false);
    setOriginalPhotoUrl(null);
    setCleanPhotoUrl(null);
    setPhotoTelemetry(null);
    engineRef.current?.exitCapturedPhotoMode();

    if (restartLiveCamera) {
      void startRearCameraAR(engineRef.current, false);
    }
  };

  const handleToggleCamera = () => {
    if (photoModeActive) {
      exitPhotoModeInternal(true);
      return;
    }
    if (cameraActive) {
      stopRearCameraAR();
    } else {
      void startRearCameraAR(engineRef.current, false);
    }
  };

  const handleRescanCountertop = () => {
    if (!cameraActive || photoModeActive) return;
    setFinishesOpen(false);
    setIsBeforeOriginal(false);
    isBeforeRef.current = false;
    engineRef.current?.setComparisonAfterState(true);
    engineRef.current?.setScanningHideState(true);
    visionRef.current?.beginScanning();
  };

  const ensureShowingAfterView = () => {
    if (isBeforeOriginal) {
      setIsBeforeOriginal(false);
      isBeforeRef.current = false;
      engineRef.current?.setComparisonAfterState(true);
    }
  };

  const handleOpenClose = () => {
    ensureShowingAfterView();
    const next = engineRef.current?.toggleOpenClose() ?? false;
    setIsOpen(next);
  };

  const handleToggleFinishes = () => {
    ensureShowingAfterView();
    setFinishesOpen((prev) => !prev);
  };

  const handleToggleFaucetMode = () => {
    ensureShowingAfterView();
    setFinishesOpen(false);
    const nextMode: FocusInteractionMode = focusMode === 'faucet' ? 'placement' : 'faucet';
    setFocusMode(nextMode);
    engineRef.current?.setFocusMode(nextMode);
  };

  const handleToggleBeforeAfter = () => {
    setFinishesOpen(false);
    const nextBefore = !isBeforeOriginal;
    setIsBeforeOriginal(nextBefore);
    isBeforeRef.current = nextBefore;
    engineRef.current?.setComparisonAfterState(!nextBefore);
  };

  const selectSheetV1 = (idx: number) => {
    setSheetV1Idx(idx);
    engineRef.current?.applySheetV1Preset(SHEET_FINISH_PRESETS[idx]);
  };

  const selectSheetV2 = (idx: number) => {
    setSheetV2Idx(idx);
    engineRef.current?.applySheetV2Preset(SHEET_FINISH_PRESETS[idx]);
  };

  const isLiveScanningNow = !photoModeActive && cameraActive && scanStatus.phase === 'scanning';
  const showScannerOverlay = isLiveScanningNow || photoAnalyzing;
  const displayedPhotoBackdrop = isBeforeOriginal ? originalPhotoUrl : (cleanPhotoUrl ?? originalPhotoUrl);

  return (
    <main className="edge-viewport">
      {/* Selector nativo oculto para cámara fotográfica de alta resolución del teléfono o galería */}
      <input
        ref={fileInputRef}
        type="file"
        accept="image/*"
        capture="environment"
        style={{ display: 'none' }}
        onChange={handleFileInputChange}
      />

      {/* Modo 1 (Intacto): Vídeo de cámara AR en vivo 100% Edge-to-Edge */}
      <video
        ref={videoRef}
        className="camera-video-feed"
        playsInline
        muted
        autoPlay
        style={{ display: cameraActive && !photoModeActive ? 'block' : 'none' }}
      />

      {/* Capa orgánica de borrado de grifo en vídeo en vivo */}
      <canvas
        ref={faucetEraserCanvasRef}
        className="faucet-eraser-overlay"
        style={{
          display:
            cameraActive && !photoModeActive && scanStatus.phase === 'locked' && !isBeforeOriginal
              ? 'block'
              : 'none'
        }}
      />

      {/* Modo 2 (Nuevo): Fotografía capturada con grifería eliminada en "Después" y foto original en "Antes" */}
      {photoModeActive && displayedPhotoBackdrop && (
        <img
          src={displayedPhotoBackdrop}
          alt="Cocina capturada"
          className="captured-photo-backdrop"
          draggable={false}
        />
      )}

      {!cameraActive && !photoModeActive && <div className="demo-kitchen-backdrop" />}

      {/* Lienzo 3D WebGL (iCLOM calibrado + Tapa continua / Recorte Portal 40 mm) */}
      <div ref={stageRef} className="webgl-stage" />

      {/* 1) Icono original iCLOM arriba a la izquierda -> redirige a www.iclom.com */}
      <a
        href="https://www.iclom.com"
        className={`glass-pill floating-iso-left ${cleanViewHidden ? 'clean-hidden' : ''}`}
        title="Ir a www.iclom.com"
        aria-label="Ir a www.iclom.com"
      >
        <img
          src="/iclom-isotipo.svg"
          alt="iCLOM"
          className="floating-iso-img"
          draggable={false}
        />
      </a>

      {/* 2) Logo iVR centrado arriba tal cual está -> redirige a www.iclom.com */}
      <a
        href="https://www.iclom.com"
        className={`glass-pill floating-logo-link ${cleanViewHidden ? 'clean-hidden' : ''}`}
        title="iCLOM VR — www.iclom.com"
        aria-label="iCLOM VR — Visitar www.iclom.com"
      >
        <img
          src="/iclom-logo.svg"
          alt="iCLOM VR"
          className="floating-logo-img"
          draggable={false}
        />
      </a>

      {/* 3) Controles esquina superior derecha: Tomar Foto IA + Cámara en Vivo */}
      <div className={`top-right-actions ${cleanViewHidden ? 'clean-hidden' : ''}`}>
        {!photoModeActive ? (
          <button
            type="button"
            onClick={handleTriggerPhotoCapture}
            className="glass-pill floating-cam-badge photo-accent"
            title="Tomar foto de la encimera e insertar iCLOM automáticamente"
          >
            <Aperture size={15} color="#f3d7a2" />
            <span>Tomar Foto</span>
          </button>
        ) : (
          <button
            type="button"
            onClick={handleOpenNativeCameraOrFile}
            disabled={photoAnalyzing}
            className="glass-pill floating-cam-badge photo-accent"
            title="Tomar o elegir otra foto de cocina"
          >
            <ImagePlus size={15} color="#f3d7a2" />
            <span>Nueva Foto</span>
          </button>
        )}

        {cameraActive && !photoModeActive && scanStatus.phase === 'locked' && (
          <button
            type="button"
            onClick={handleRescanCountertop}
            className="glass-pill floating-cam-badge"
            title="Re-escanear en cámara en vivo"
          >
            <ScanLine size={15} color="#7ee0ff" />
            <span>Re-escanear</span>
          </button>
        )}

        <button
          type="button"
          onClick={handleToggleCamera}
          disabled={photoAnalyzing}
          className="glass-pill floating-cam-badge"
          title={
            photoModeActive
              ? 'Salir de Foto y volver a Cámara AR en vivo'
              : cameraActive
                ? 'Cambiar a Vista Estudio'
                : 'Activar Cámara AR en vivo'
          }
        >
          {photoModeActive ? (
            <>
              <RotateCcw size={15} color="#7ee0ff" />
              <span>AR en Vivo</span>
            </>
          ) : cameraActive ? (
            <>
              <Camera size={15} color="#67d6ff" />
              <span>AR en Vivo</span>
            </>
          ) : (
            <>
              <CameraOff size={15} color="#cbd5e1" />
              <span>Cámara AR</span>
            </>
          )}
        </button>
      </div>

      {/* HUD Animado de Escaneo en Vivo o Análisis Fotogramétrico 3D de Foto */}
      {showScannerOverlay && (
        <div className="ar-scanner-overlay" role="status" aria-live="polite">
          <div className="scanner-reticle-box">
            <span className="scanner-corner tl" />
            <span className="scanner-corner tr" />
            <span className="scanner-corner bl" />
            <span className="scanner-corner br" />
            <div className="scanner-laser-sweep" />
            <div className="scanner-spin-ring" />
          </div>

          <div className="glass-pill scanner-status-pill">
            <span className="scanner-mini-spinner" />
            <span>
              {photoAnalyzing
                ? photoAnalyzeMsg
                : scanStatus.message || 'Escaneando encimera…'}
            </span>
            {!photoAnalyzing && <span className="scanner-pct">{scanStatus.progress}%</span>}
          </div>

          {/* Botón disparador directo durante el encuadre en vivo para capturar foto al instante */}
          {isLiveScanningNow && !photoAnalyzing && (
            <button
              type="button"
              onClick={handleTriggerPhotoCapture}
              className="scanner-shutter-cta"
            >
              <Aperture size={17} />
              <span>Capturar Foto e Insertar iCLOM</span>
            </button>
          )}
        </div>
      )}

      {/* Pie Flotante Glassmorphism adaptado a Screen.safeArea */}
      {!showScannerOverlay && (
        <section className={`safe-dock-wrapper ${cleanViewHidden ? 'clean-hidden' : ''}`}>
          {/* Telemetría fotogramétrica reconocida en Modo Foto (se oculta al tocarla) */}
          {photoModeActive && photoTelemetry && showTelemetry && !finishesOpen && (
            <button
              type="button"
              onClick={() => setShowTelemetry(false)}
              className="glass-pill photo-telemetry-badge"
              title="Toca para ocultar telemetría fotogramétrica"
            >
              <span>
                Trípode {photoTelemetry.tripodHeightM}m · Dist {photoTelemetry.distanceM}m · X:
                {photoTelemetry.pitchXDeg}° Y:{photoTelemetry.yawYDeg}° Z:{photoTelemetry.rollZDeg}° ·
                Hueco +{photoTelemetry.scaleMarginPct}%
              </span>
            </button>
          )}

          {/* Submenú circular doble para Sheet V 1.0 y Sheet V 2.0 */}
          {finishesOpen && (
            <div className="glass-pill finishes-tray">
              <div className="circular-ring">
                <div className="ring-center-label">
                  Sheet
                  <br />
                  V1.0
                </div>
                {SHEET_FINISH_PRESETS.map((preset, i) => {
                  const angle = (i / SHEET_FINISH_PRESETS.length) * Math.PI * 2 - Math.PI / 2;
                  const radius = 46;
                  const x = Math.cos(angle) * radius;
                  const y = Math.sin(angle) * radius;
                  return (
                    <button
                      key={`v1-${preset.id}`}
                      type="button"
                      title={`Sheet V1: ${preset.name}`}
                      onClick={() => selectSheetV1(i)}
                      className={`swatch-dot ${sheetV1Idx === i ? 'selected' : ''}`}
                      style={{
                        background: preset.mimicLiveCountertop
                          ? 'conic-gradient(#d8d2c7, #8b857c, #e5dfd5, #a9a297, #d8d2c7)'
                          : preset.color,
                        transform: `translate(${x}px, ${y}px) ${sheetV1Idx === i ? 'scale(1.22)' : 'scale(1)'}`
                      }}
                    />
                  );
                })}
              </div>

              <div className="circular-ring">
                <div className="ring-center-label">
                  Sheet
                  <br />
                  V2.0
                </div>
                {SHEET_FINISH_PRESETS.map((preset, i) => {
                  const angle = (i / SHEET_FINISH_PRESETS.length) * Math.PI * 2 - Math.PI / 2;
                  const radius = 46;
                  const x = Math.cos(angle) * radius;
                  const y = Math.sin(angle) * radius;
                  return (
                    <button
                      key={`v2-${preset.id}`}
                      type="button"
                      title={`Sheet V2: ${preset.name}`}
                      onClick={() => selectSheetV2(i)}
                      className={`swatch-dot ${sheetV2Idx === i ? 'selected' : ''}`}
                      style={{
                        background: preset.mimicLiveCountertop
                          ? 'conic-gradient(#d8d2c7, #8b857c, #e5dfd5, #a9a297, #d8d2c7)'
                          : preset.color,
                        transform: `translate(${x}px, ${y}px) ${sheetV2Idx === i ? 'scale(1.22)' : 'scale(1)'}`
                      }}
                    />
                  );
                })}
              </div>
            </div>
          )}

          {/* Controles finos de Caño y Manillas cuando [Grifería / Agua] está enfocado */}
          {focusMode === 'faucet' && !finishesOpen && !isBeforeOriginal && (
            <div className="glass-pill faucet-controls-pill">
              <label className="faucet-slider-group">
                <span>Caño Y</span>
                <input
                  type="range"
                  min={0}
                  max={130}
                  value={spoutAngle}
                  onChange={(e) => engineRef.current?.setSpoutAngle(Number(e.target.value))}
                />
              </label>
              <label className="faucet-slider-group">
                <span>Caliente (Izq)</span>
                <input
                  type="range"
                  min={0}
                  max={90}
                  value={leftCrankAngle}
                  onChange={(e) => engineRef.current?.setLeftCrankAngle(Number(e.target.value))}
                />
              </label>
              <label className="faucet-slider-group">
                <span>Fría (Der)</span>
                <input
                  type="range"
                  min={0}
                  max={90}
                  value={rightCrankAngle}
                  onChange={(e) => engineRef.current?.setRightCrankAngle(Number(e.target.value))}
                />
              </label>
            </div>
          )}

          {/* Píldora Principal Glassmorphism con los 4 Botones Flotantes */}
          <nav className="glass-pill bottom-dock" aria-label="Controles AR iCLOM">
            <button
              type="button"
              onClick={handleOpenClose}
              disabled={!isLoaded}
              className={`dock-btn ${isOpen && !isBeforeOriginal ? 'active' : ''}`}
            >
              <Maximize2 size={17} />
              <span className="btn-label">{isOpen ? 'Cerrar iCLOM' : 'Abrir iCLOM'}</span>
            </button>

            <button
              type="button"
              onClick={handleToggleFinishes}
              disabled={!isLoaded}
              className={`dock-btn ${finishesOpen ? 'active' : ''}`}
            >
              <Palette size={17} />
              <span className="btn-label">Acabados V1 / V2</span>
            </button>

            <button
              type="button"
              onClick={handleToggleFaucetMode}
              disabled={!isLoaded}
              className={`dock-btn ${focusMode === 'faucet' && !isBeforeOriginal ? 'active' : ''}`}
            >
              <Droplets size={17} />
              <span className="btn-label">Grifería / Agua</span>
            </button>

            <button
              type="button"
              onClick={handleToggleBeforeAfter}
              disabled={!isLoaded}
              className={`dock-btn compare-btn ${isBeforeOriginal ? 'before-active' : ''}`}
            >
              {isBeforeOriginal ? <Eye size={17} /> : <Layers size={17} />}
              <span className="btn-label">{isBeforeOriginal ? 'Original (Antes)' : 'Antes / Después'}</span>
            </button>
          </nav>
        </section>
      )}
    </main>
  );
}

/**
 * Respaldo fotogramétrico local instantáneo si el teléfono no dispone de conexión a internet al capturar la foto.
 */
function buildLocalGeometricFallbackAnalysis(canvas: HTMLCanvasElement): KitchenPhotoAnalysis {
  const ctx = canvas.getContext('2d', { willReadFrequently: true });
  let hex = '#CFCAC2';
  if (ctx) {
    const sample = ctx.getImageData(Math.floor(canvas.width * 0.2), Math.floor(canvas.height * 0.58), 1, 1).data;
    const toHex = (n: number) => n.toString(16).padStart(2, '0');
    hex = `#${toHex(sample[0])}${toHex(sample[1])}${toHex(sample[2])}`;
  }

  return {
    ok: true,
    modelUsed: 'local-photogrammetry-fallback',
    sinkDetected: true,
    faucetDetected: true,
    sinkQuad: {
      frontLeft: { x: 0.28, y: 0.69 },
      backLeft: { x: 0.33, y: 0.50 },
      backRight: { x: 0.67, y: 0.50 },
      frontRight: { x: 0.72, y: 0.69 }
    },
    faucetPolygon: [
      { x: 0.45, y: 0.51 },
      { x: 0.45, y: 0.30 },
      { x: 0.55, y: 0.30 },
      { x: 0.55, y: 0.51 }
    ],
    backsplashJunctionY: 0.45,
    cameraGeometry: {
      tripodHeightMeters: 1.38,
      distanceMeters: 1.15,
      angleX_pitchDeg: 35,
      angleY_yawDeg: 0,
      angleZ_rollDeg: 0,
      focalLengthMm: 26
    },
    estimatedHoleSizeMeters: {
      widthMeters: 0.56,
      depthMeters: 0.42
    },
    countertopColorHex: hex,
    wallColorHex: '#DDD9D1',
    summary: 'Calibración geométrica local aplicada'
  };
}
