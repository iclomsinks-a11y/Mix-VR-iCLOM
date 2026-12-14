import { useEffect, useRef, useState } from 'react';
import {
  Camera,
  CameraOff,
  Droplets,
  Eye,
  Layers,
  Maximize2,
  Palette
} from 'lucide-react';
import {
  iCLOMWebAREngine,
  SHEET_FINISH_PRESETS,
  type FocusInteractionMode
} from './engine/iCLOMWebAREngine';

export function App() {
  const stageRef = useRef<HTMLDivElement | null>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const engineRef = useRef<iCLOMWebAREngine | null>(null);
  const mediaStreamRef = useRef<MediaStream | null>(null);

  const [isLoaded, setIsLoaded] = useState(false);
  const [cameraActive, setCameraActive] = useState(false);
  const [cleanViewHidden, setCleanViewHidden] = useState(false);

  // Estados de los 4 botones de la píldora flotante inferior
  const [isOpen, setIsOpen] = useState(false);
  const [finishesOpen, setFinishesOpen] = useState(false);
  const [focusMode, setFocusMode] = useState<FocusInteractionMode>('placement');
  const [isBeforeOriginal, setIsBeforeOriginal] = useState(false);

  // Selección independiente de acabados PBR para Sheet V 1.0 y Sheet V 2.0
  const [sheetV1Idx, setSheetV1Idx] = useState(1);
  const [sheetV2Idx, setSheetV2Idx] = useState(1);

  // Ángulos sincronizados de grifería y manillas
  const [spoutAngle, setSpoutAngle] = useState(0);
  const [leftCrankAngle, setLeftCrankAngle] = useState(0);
  const [rightCrankAngle, setRightCrankAngle] = useState(0);

  useEffect(() => {
    if (!stageRef.current) return;

    const engine = new iCLOMWebAREngine(stageRef.current, {
      onLoaded: () => setIsLoaded(true),
      onBackgroundCleanTap: () => {
        setCleanViewHidden((prev) => {
          const next = !prev;
          if (next) setFinishesOpen(false);
          return next;
        });
      },
      onKinematicsSync: (st) => {
        setIsOpen(st.isOpen);
        setSpoutAngle(st.spoutAngle);
        setLeftCrankAngle(st.leftCrankAngle);
        setRightCrankAngle(st.rightCrankAngle);
      }
    });

    engineRef.current = engine;

    // Intento automático de cámara trasera AR en móviles compatibles
    void startRearCameraAR(engine, true);

    return () => {
      stopRearCameraAR();
      engine.dispose();
      engineRef.current = null;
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
    } catch {
      if (!silent) {
        setCameraActive(false);
      }
    }
  };

  const stopRearCameraAR = () => {
    if (mediaStreamRef.current) {
      for (const track of mediaStreamRef.current.getTracks()) {
        track.stop();
      }
      mediaStreamRef.current = null;
    }
    if (videoRef.current) {
      videoRef.current.srcObject = null;
    }
    engineRef.current?.attachLiveCameraVideo(null);
    setCameraActive(false);
  };

  const handleToggleCamera = () => {
    if (cameraActive) {
      stopRearCameraAR();
    } else {
      void startRearCameraAR(engineRef.current, false);
    }
  };

  const ensureShowingAfterView = () => {
    if (isBeforeOriginal) {
      setIsBeforeOriginal(false);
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

      {!cameraActive && <div className="demo-kitchen-backdrop" />}

      {/* Lienzo 3D WebGL (Diminished Reality + Recorte 40 mm + Ensamblaje iCLOM) */}
      <div ref={stageRef} className="webgl-stage" />

      {/* Logo oficial flotante iCLOM (esquina superior izquierda) -> redirige a www.iclom.com */}
      <a
        href="https://www.iclom.com"
        className={`glass-pill floating-logo-link ${cleanViewHidden ? 'clean-hidden' : ''}`}
        title="Ir a www.iclom.com"
        aria-label="Visitar web oficial www.iclom.com"
      >
        <img
          src="/iclom-logo.png"
          alt="iCLOM"
          className="floating-logo-img"
          draggable={false}
        />
      </a>

      {/* Conmutador flotante minimalista de Cámara AR en esquina superior derecha (sin barras superiores) */}
      <button
        type="button"
        onClick={handleToggleCamera}
        className={`glass-pill floating-cam-badge ${cleanViewHidden ? 'clean-hidden' : ''}`}
        title={cameraActive ? 'Cambiar a Vista Estudio' : 'Activar Cámara AR de Cocina'}
      >
        {cameraActive ? <Camera size={15} color="#67d6ff" /> : <CameraOff size={15} color="#cbd5e1" />}
        <span>{cameraActive ? 'AR en Vivo' : 'Activar Cámara AR'}</span>
      </button>

      {/* Pie Flotante Glassmorphism adaptado a Screen.safeArea */}
      <section className={`safe-dock-wrapper ${cleanViewHidden ? 'clean-hidden' : ''}`}>
        {/* Submenú circular doble para Sheet V 1.0 y Sheet V 2.0 (justo encima de la barra sin tapar el centro) */}
        {finishesOpen && (
          <div className="glass-pill finishes-tray">
            {/* Selector Circular 1: Sheet V 1.0 */}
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

            {/* Selector Circular 2: Sheet V 2.0 */}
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
    </main>
  );
}
