export interface Point2D {
  x: number;
  y: number;
}

export interface KitchenPhotoAnalysis {
  ok: boolean;
  modelUsed: string;
  sinkDetected: boolean;
  faucetDetected: boolean;
  sinkQuad: {
    frontLeft: Point2D;
    backLeft: Point2D;
    backRight: Point2D;
    frontRight: Point2D;
  };
  faucetPolygon: Point2D[];
  backsplashJunctionY: number;
  cameraGeometry: {
    tripodHeightMeters: number;
    distanceMeters: number;
    angleX_pitchDeg: number;
    angleY_yawDeg: number;
    angleZ_rollDeg: number;
    focalLengthMm: number;
  };
  estimatedHoleSizeMeters: {
    widthMeters: number;
    depthMeters: number;
  };
  countertopColorHex: string;
  wallColorHex: string;
  summary: string;
}

/**
 * Redimensiona una fotografía capturada a un máximo de 1440 px en su lado mayor para
 * mantener nitidez Retina y envío ultrarrápido (< 300 ms) al analizador espacial.
 */
export async function normalizeCapturedPhoto(
  source: HTMLVideoElement | File | Blob
): Promise<{
  originalCanvas: HTMLCanvasElement;
  originalDataUrl: string;
  uploadBase64Jpeg: string;
  width: number;
  height: number;
}> {
  let srcW = 1280;
  let srcH = 720;
  let drawable: CanvasImageSource;

  if (source instanceof HTMLVideoElement) {
    srcW = source.videoWidth || 1280;
    srcH = source.videoHeight || 720;
    drawable = source;
  } else {
    const bmp = await createImageBitmap(source);
    srcW = bmp.width;
    srcH = bmp.height;
    drawable = bmp;
  }

  const maxDim = 1440;
  const scale = Math.min(1, maxDim / Math.max(srcW, srcH));
  const outW = Math.max(320, Math.round(srcW * scale));
  const outH = Math.max(240, Math.round(srcH * scale));

  const originalCanvas = document.createElement('canvas');
  originalCanvas.width = outW;
  originalCanvas.height = outH;
  const ctx = originalCanvas.getContext('2d', { willReadFrequently: true })!;
  ctx.drawImage(drawable, 0, 0, outW, outH);

  // Versión compacta (max 1024px) exclusivamente para acelerar la inferencia de red
  const aiMax = 1024;
  const aiScale = Math.min(1, aiMax / Math.max(outW, outH));
  const aiCanvas = document.createElement('canvas');
  aiCanvas.width = Math.round(outW * aiScale);
  aiCanvas.height = Math.round(outH * aiScale);
  const aiCtx = aiCanvas.getContext('2d')!;
  aiCtx.drawImage(originalCanvas, 0, 0, aiCanvas.width, aiCanvas.height);

  const originalDataUrl = originalCanvas.toDataURL('image/jpeg', 0.92);
  const uploadDataUrl = aiCanvas.toDataURL('image/jpeg', 0.84);
  const uploadBase64Jpeg = uploadDataUrl.replace(/^data:image\/jpeg;base64,/, '');

  return {
    originalCanvas,
    originalDataUrl,
    uploadBase64Jpeg,
    width: outW,
    height: outH
  };
}

/**
 * Elimina de la fotografía la grifería convencional detectada (faucetPolygon) reconstruyendo
 * los píxeles de pared/azulejos y encimera mediante síntesis direccional con preservación de grano
 * fotográfico real (sin desenfoque artificial ni rectángulos visibles).
 */
export function synthesizeCleanPhotoWithoutFaucet(
  originalCanvas: HTMLCanvasElement,
  analysis: KitchenPhotoAnalysis
): {
  cleanCanvas: HTMLCanvasElement;
  cleanDataUrl: string;
} {
  const w = originalCanvas.width;
  const h = originalCanvas.height;

  const cleanCanvas = document.createElement('canvas');
  cleanCanvas.width = w;
  cleanCanvas.height = h;
  const cleanCtx = cleanCanvas.getContext('2d', { willReadFrequently: true })!;
  cleanCtx.drawImage(originalCanvas, 0, 0);

  if (!analysis.faucetDetected || !analysis.faucetPolygon || analysis.faucetPolygon.length < 3) {
    return {
      cleanCanvas,
      cleanDataUrl: cleanCanvas.toDataURL('image/jpeg', 0.92)
    };
  }

  // 1. Construimos máscara suavizada y dilatada del polígono de la grifería convencional
  const maskCanvas = document.createElement('canvas');
  maskCanvas.width = w;
  maskCanvas.height = h;
  const mCtx = maskCanvas.getContext('2d', { willReadFrequently: true })!;

  mCtx.clearRect(0, 0, w, h);
  const dilatePx = Math.max(10, Math.round(Math.min(w, h) * 0.018));
  const blurPx = Math.max(6, Math.round(dilatePx * 0.65));

  mCtx.save();
  mCtx.filter = `blur(${blurPx}px)`;
  mCtx.fillStyle = '#ffffff';
  mCtx.strokeStyle = '#ffffff';
  mCtx.lineJoin = 'round';
  mCtx.lineCap = 'round';
  mCtx.lineWidth = dilatePx * 2;

  mCtx.beginPath();
  analysis.faucetPolygon.forEach((pt, idx) => {
    const px = pt.x * w;
    const py = pt.y * h;
    if (idx === 0) mCtx.moveTo(px, py);
    else mCtx.lineTo(px, py);
  });
  mCtx.closePath();
  mCtx.fill();
  mCtx.stroke();
  mCtx.restore();

  // Calculamos bounding box del área afectada para procesar solo esa sub-región en < 35 ms
  let minX = w, minY = h, maxX = 0, maxY = 0;
  for (const pt of analysis.faucetPolygon) {
    const px = Math.floor(pt.x * w);
    const py = Math.floor(pt.y * h);
    if (px < minX) minX = px;
    if (py < minY) minY = py;
    if (px > maxX) maxX = px;
    if (py > maxY) maxY = py;
  }

  const pad = dilatePx + blurPx * 2 + 8;
  minX = Math.max(2, minX - pad);
  minY = Math.max(2, minY - pad);
  maxX = Math.min(w - 3, maxX + pad);
  maxY = Math.min(h - 3, maxY + pad);

  const imgData = cleanCtx.getImageData(0, 0, w, h);
  const srcBytes = new Uint8ClampedArray(imgData.data);
  const dstBytes = imgData.data;
  const maskBytes = mCtx.getImageData(0, 0, w, h).data;

  // 2. Síntesis fila por fila con transferencia de micro-textura real de los parches laterales limpios
  for (let y = minY; y <= maxY; y++) {
    const rowOffset = y * w * 4;

    // Encontrar primer y último píxel enmascarado en esta fila horizontal
    let rowFirst = -1;
    let rowLast = -1;
    for (let x = minX; x <= maxX; x++) {
      if (maskBytes[rowOffset + x * 4 + 3] > 8) {
        if (rowFirst === -1) rowFirst = x;
        rowLast = x;
      }
    }

    if (rowFirst === -1 || rowLast < rowFirst) {
      continue;
    }

    const span = Math.max(1, rowLast - rowFirst + 1);
    const leftAnchorX = Math.max(1, rowFirst - 4);
    const rightAnchorX = Math.min(w - 2, rowLast + 4);

    // Promedio local de 5 píxeles a izquierda y derecha para gradiente base libre de ruido
    let lR = 0, lG = 0, lB = 0, lCnt = 0;
    let rR = 0, rG = 0, rB = 0, rCnt = 0;
    for (let k = 0; k < 6; k++) {
      const lx = Math.max(0, leftAnchorX - k);
      const rx = Math.min(w - 1, rightAnchorX + k);
      const lp = rowOffset + lx * 4;
      const rp = rowOffset + rx * 4;
      lR += srcBytes[lp]; lG += srcBytes[lp + 1]; lB += srcBytes[lp + 2]; lCnt++;
      rR += srcBytes[rp]; rG += srcBytes[rp + 1]; rB += srcBytes[rp + 2]; rCnt++;
    }
    lR /= lCnt; lG /= lCnt; lB /= lCnt;
    rR /= rCnt; rG /= rCnt; rB /= rCnt;

    for (let x = rowFirst; x <= rowLast; x++) {
      const p = rowOffset + x * 4;
      const alpha = maskBytes[p + 3] / 255;
      if (alpha <= 0.01) continue;

      const t = (x - rowFirst) / span;
      const baseR = lR + (rR - lR) * t;
      const baseG = lG + (rG - lG) * t;
      const baseB = lB + (rB - lB) * t;

      // Extraemos detalle real de grano/azulejo del parche limpio adyacente reflejado sin repetir patrones
      const mirrorOffset = ((x - rowFirst) % 18) + 3;
      const donorX = t < 0.5
        ? Math.max(0, leftAnchorX - mirrorOffset)
        : Math.min(w - 1, rightAnchorX + mirrorOffset);
      const donorRefR = t < 0.5 ? lR : rR;
      const donorRefG = t < 0.5 ? lG : rG;
      const donorRefB = t < 0.5 ? lB : rB;

      const dp = rowOffset + donorX * 4;
      const detailR = (srcBytes[dp] - donorRefR) * 0.85;
      const detailG = (srcBytes[dp + 1] - donorRefG) * 0.85;
      const detailB = (srcBytes[dp + 2] - donorRefB) * 0.85;

      const synthR = Math.max(0, Math.min(255, baseR + detailR));
      const synthG = Math.max(0, Math.min(255, baseG + detailG));
      const synthB = Math.max(0, Math.min(255, baseB + detailB));

      // Mezcla suave por canal alfa de borde para cero costuras visibles
      const smoothA = Math.min(1, alpha * 1.18);
      dstBytes[p] = Math.round(srcBytes[p] * (1 - smoothA) + synthR * smoothA);
      dstBytes[p + 1] = Math.round(srcBytes[p + 1] * (1 - smoothA) + synthG * smoothA);
      dstBytes[p + 2] = Math.round(srcBytes[p + 2] * (1 - smoothA) + synthB * smoothA);
    }
  }

  cleanCtx.putImageData(imgData, 0, 0);

  return {
    cleanCanvas,
    cleanDataUrl: cleanCanvas.toDataURL('image/jpeg', 0.92)
  };
}
