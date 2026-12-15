import { useEffect, useRef, useState } from 'react';
import {
  Camera,
  CameraOff,
  Droplets,
  Eye,
  Layers,
  Maximize2,
  Palette,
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

export function App() {
  const stageRef = useRef<HTMLDivElement | null>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const faucetEraserCanvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<iCLOMWebAREngine | null>(null);
  const visionRef = useRef<KitchenVisionDetector | null>(null);
  const mediaStreamRef = useRef<MediaStream | null>(null);
  const visionRafRef = useRef<number>(0);

  const [isLoaded, setIsLoaded] = useState(false);
  const [cameraActive, setCameraActive] = useState(false);
  const [cleanViewHidden, setCleanViewHidden] = useState(false);

  // Estado de búsqueda / escaneo espacial en vivo antes de instanciar iCLOM
  const [scanStatus, setScanStatus] = useState<VisionScanStatus>({
    phase: 'idle',
    progress: 0,
    message: ''
  });

  // Estados de los 4 botones de la píldora flotante inferior
  const [isOpen, setIsOpen] = useState(false);
  const [finishesOpen, setFinishesOpen] = useState(false);
  const [focusMode, setFocusMode] = useState<FocusInteractionMode>('placement');
  const [isBeforeOriginal, setIsBeforeOriginal] = useState(false);
  const isBeforeRef = useRef(false);

  // Selección independiente de acabados PBR para Sheet V 1.0 y Sheet V 2.0
  const [sheetV1Idx, setSheetV1Idx] = useState(0); // Por defecto mimetiza con la encimera real
  const [sheetV2Idx, setSheetV2Idx] = useState(1);

  // Ángulos sincronizados de grifería y manillas
  const [spoutAngle, setSpoutAngle] = useState(0);
  const [leftCrankAngle, setLeftCrankAngle] = useState(0);
  const [rightCrankAngle, setRightCrankAngle] = useState(0);

  useEffect(() => {
    if (!stageRef.current) return;

    const vision = new KitchenVisionDetector({
      onStatusChange: (status) => {
        setScanStatus(status);
      },
      onTargetLocked: (target) => {
        // Al detectar la encimera/fregadero, coloca automáticamente iCLOM cerrado tapando el hueco
        // (2020sink sigue oculto hasta que se abra la puerta > 1°)
        engineRef.current?.placeAtNormalizedScreenTarget(
          target.normX,
          target.normY,
          target.normWidth
        );
      },
      onTargetTrackedMove: (dx, dy) => {
        engineRef.current?.applyOpticalTrackingDelta(dx, dy);
      }
    });
    visionRef.current = vision;

    const engine = new iCLOMWebAREngine(stageRef.current, {
      onLoaded: () => {
        setIsLoaded(true);
        // Aplicamos mimetización con encimera real a Sheet V1 para fusión continua al cerrar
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
        visionRef.current?.updateLockedAnchorNormalized(nx, ny);
      },
      onKinematicsSync: (st) => {
        setIsOpen(st.isOpen);
        setSpoutAngle(st.spoutAngle);
        setLeftCrankAngle(st.leftCrankAngle);
        setRightCrankAngle(st.rightCrankAngle);
      }
    });

    engineRef.current = engine;

    // Bucle de visión sincronizado con los fotogramas de cámara
    const tickVision = () => {
      visionRafRef.current = requestAnimationFrame(tickVision);
      if (videoRef.current && visionRef.current) {
        visionRef.current.processVideoFrame(
          videoRef.current,
          faucetEraserCanvasRef.current,
          !isBeforeRef.current
        );
      }
    };
    visionRafRef.current = requestAnimationFrame(tickVision);

    // Intento automático de cámara trasera AR en móviles compatibles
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

      // Ocultamos iCLOM y 2020sink mientras escanea y localiza el hueco del fregadero y la encimera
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
    engineRef.current?.setScanningHideState(false);
    setCameraActive(false);
  };

  const handleToggleCamera = () => {
    if (cameraActive) {
      stopRearCameraAR();
    } else {
      void startRearCameraAR(engineRef.current, false);
    }
  };

  const handleRescanCountertop = () => {
    if (!cameraActive) return;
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

  // Botón 1: [Abrir / Cerrar iCLOM]
  const handleOpenClose = () => {
    ensureShowingAfterView();
    const next = engineRef.current?.toggleOpenClose() ?? false;
    setIsOpen(next);
  };

  // Botón 2: [Acabados Sheet V1 / V2]
  const handleToggleFinishes = () => {
    ensureShowingAfterView();
    setFinishesOpen((prev) => !prev);
  };

  // Botón 3: [Grifería / Agua]
  const handleToggleFaucetMode = () => {
    ensureShowingAfterView();
    setFinishesOpen(false);
    const nextMode: FocusInteractionMode = focusMode === 'faucet' ? 'placement' : 'faucet';
    setFocusMode(nextMode);
    engineRef.current?.setFocusMode(nextMode);
  };

  // Botón 4: [Antes / Después]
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

  const isScanningNow = cameraActive && scanStatus.phase === 'scanning';

  return (
    <main className="edge-viewport">
      {/* Vídeo de cámara AR 100% Edge-to-Edge */}
      <video
        ref={videoRef}
        className="camera-video-feed"
        playsInline
        muted
        autoPlay
        style={{ display: cameraActive ? 'block' : 'none' }}
      />

      {/* Capa orgánica de eliminación exclusiva de la silueta del grifo convencional (sin rectángulo borroso) */}
      <canvas
        ref={faucetEraserCanvasRef}
        className="faucet-eraser-overlay"
        style={{ display: cameraActive && scanStatus.phase === 'locked' && !isBeforeOriginal ? 'block' : 'none' }}
      />

      {!cameraActive && <div className="demo-kitchen-backdrop" />}

      {/* Lienzo 3D WebGL (Tapa continua / Recorte Portal 40 mm + Ensamblaje iCLOM) */}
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

      {/* 3) Controles discretos esquina superior derecha (Cámara AR y Re-escaneo espacial) */}
      <div className={`top-right-actions ${cleanViewHidden ? 'clean-hidden' : ''}`}>
        {cameraActive && scanStatus.phase === 'locked' && (
          <button
            type="button"
            onClick={handleRescanCountertop}
            className="glass-pill floating-cam-badge"
            title="Re-escanear ubicación en encimera"
          >
            <ScanLine size={15} color="#7ee0ff" />
            <span>Re-escanear</span>
          </button>
        )}

        <button
          type="button"
          onClick={handleToggleCamera}
          className="glass-pill floating-cam-badge"
          title={cameraActive ? 'Cambiar a Vista Estudio' : 'Activar Cámara AR de Cocina'}
        >
          {cameraActive ? <Camera size={15} color="#67d6ff" /> : <CameraOff size={15} color="#cbd5e1" />}
          <span>{cameraActive ? 'AR en Vivo' : 'Activar Cámara AR'}</span>
        </button>
      </div>

      {/* HUD Animado de Búsqueda / Escaneo Espacial (mientras localiza encimera y hueco del fregadero) */}
      {isScanningNow && (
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
            <span>{scanStatus.message || 'Escaneando encimera…'}</span>
            <span className="scanner-pct">{scanStatus.progress}%</span>
          </div>
        </div>
      )}

      {/* Pie Flotante Glassmorphism adaptado a Screen.safeArea (se oculta mientras escanea para máxima limpieza) */}
      {!isScanningNow && (
        <section className={`safe-dock-wrapper ${cleanViewHidden ? 'clean-hidden' : ''}`}>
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
