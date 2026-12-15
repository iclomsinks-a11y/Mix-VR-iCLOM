interface Env {
  GEMINI_API_KEY?: string;
  GEMINI_API_KEY_ALT?: string;
}

interface Point2D {
  x: number;
  y: number;
}

export interface KitchenPhotoAnalysisResult {
  ok: boolean;
  modelUsed: string;
  sinkDetected: boolean;
  faucetDetected: boolean;
  /** 4 esquinas en perspectiva del hueco del fregadero en coordenadas normalizadas (0..1) de la imagen */
  sinkQuad: {
    frontLeft: Point2D;
    backLeft: Point2D;
    backRight: Point2D;
    frontRight: Point2D;
  };
  /** Polígono (0..1) que envuelve ajustadamente la grifería convencional (cuello, caño, manillas y base) para borrarla */
  faucetPolygon: Point2D[];
  /** Línea normalizada Y aproximada donde la encimera horizontal se encuentra con la pared vertical / salpicadero */
  backsplashJunctionY: number;
  /** Parámetros fotogramétricos 3D reconocidos de la toma */
  cameraGeometry: {
    tripodHeightMeters: number;
    distanceMeters: number;
    angleX_pitchDeg: number;
    angleY_yawDeg: number;
    angleZ_rollDeg: number;
    focalLengthMm: number;
  };
  /** Dimensiones reales estimadas del hueco del fregadero detectado en metros */
  estimatedHoleSizeMeters: {
    widthMeters: number;
    depthMeters: number;
  };
  countertopColorHex: string;
  wallColorHex: string;
  summary: string;
}

const ANALYSIS_PROMPT = `Eres un motor experto en fotogrametría 3D arquitectónica y visión por computador para cocinas.
Observa detenidamente esta fotografía de una encimera de cocina donde hay que:
1) Eliminar por completo la grifería convencional existente (caño, cuello vertical, manillas y base, además de jaboneras/estropajos pegados al grifo si los hubiera).
2) Colocar el sistema iCLOM cerrado exactamente tapando el hueco completo del fregadero existente en la encimera.

Devuelve EXCLUSIVAMENTE un objeto JSON válido con esta estructura exacta y coordenadas normalizadas entre 0.0 y 1.0 respecto al ancho (x: 0 izq -> 1 der) y alto (y: 0 arriba -> 1 abajo) de la imagen:
{
  "sinkDetected": true,
  "faucetDetected": true,
  "sinkQuad": {
    "frontLeft":  { "x": 0.30, "y": 0.68 },
    "backLeft":   { "x": 0.34, "y": 0.50 },
    "backRight":  { "x": 0.66, "y": 0.50 },
    "frontRight": { "x": 0.70, "y": 0.68 }
  },
  "faucetPolygon": [
    { "x": 0.46, "y": 0.51 },
    { "x": 0.46, "y": 0.31 },
    { "x": 0.55, "y": 0.31 },
    { "x": 0.55, "y": 0.51 }
  ],
  "backsplashJunctionY": 0.46,
  "cameraGeometry": {
    "tripodHeightMeters": 1.38,
    "distanceMeters": 1.15,
    "angleX_pitchDeg": 34.0,
    "angleY_yawDeg": 0.0,
    "angleZ_rollDeg": 0.0,
    "focalLengthMm": 26.0
  },
  "estimatedHoleSizeMeters": {
    "widthMeters": 0.56,
    "depthMeters": 0.42
  },
  "countertopColorHex": "#CFCAC2",
  "wallColorHex": "#DEDAD3",
  "summary": "Fregadero y grifería localizados en perspectiva"
}

Reglas críticas de precisión geométrica:
- "sinkQuad" DEBE marcar las 4 esquinas exteriores reales en perspectiva (trapecio homográfico sobre el plano de la encimera) de todo el fregadero actual (incluyendo escurridor si forma una sola pieza metálica/cerámica sobre el hueco):
  * frontLeft = esquina delantera izquierda (más cercana a la cámara, lado izquierdo).
  * backLeft = esquina trasera izquierda (más cercana a la pared/salpicadero, lado izquierdo).
  * backRight = esquina trasera derecha (más cercana a la pared/salpicadero, lado derecho).
  * frontRight = esquina delantera derecha (más cercana a la cámara, lado derecho).
- "faucetPolygon" DEBE contener entre 6 y 14 vértices [x,y] trazando el contorno completo de todo el grifo convencional (y su sombra inmediata en la pared/encimera) para poder borrarlo limpiamente mediante inpainting. Si no hay grifo visible, devuelve [].
- "backsplashJunctionY": coordenada Y (0..1) de la línea de unión entre la encimera horizontal y la pared/ventana trasera detrás del grifo.
- "cameraGeometry":
  * tripodHeightMeters: altura estimada de la lente de la cámara respecto al suelo en metros (encimera estándar = 0.90m; ej. 1.25 a 1.65).
  * distanceMeters: distancia en línea recta desde la cámara al centro del fregadero en metros (ej. 0.65 a 2.50).
  * angleX_pitchDeg: ángulo de inclinación vertical X de la cámara mirando hacia abajo hacia la encimera en grados (0° = horizontal puro, 90° = cenital vertical; típico 18°..68°).
  * angleY_yawDeg: ángulo horizontal Y de orientación de la encimera respecto a la cámara en grados (0° = encimera frontal paralela a la cámara; positivo/negativo si la foto está tomada en diagonal desde la izquierda o derecha, -75°..+75°).
  * angleZ_rollDeg: inclinación lateral Z (alabeo del horizonte) de la cámara en grados (-15°..+15°).
  * focalLengthMm: distancia focal equivalente en 35mm (móvil angular típico = 24..28mm).
- "countertopColorHex": color hexadecimal medio real (#RRGGBB) de la superficie limpia de la encimera junto al fregadero.`;

function clamp(val: unknown, min: number, max: number, fallback: number): number {
  const n = Number(val);
  return Number.isFinite(n) ? Math.min(max, Math.max(min, n)) : fallback;
}

function clampPt(pt: any, fx: number, fy: number): Point2D {
  return {
    x: clamp(pt?.x, 0.01, 0.99, fx),
    y: clamp(pt?.y, 0.01, 0.99, fy)
  };
}

function cleanHex(val: unknown, fallback: string): string {
  const s = String(val || '').trim();
  return /^#[0-9a-fA-F]{6}$/.test(s) ? s : fallback;
}

export const onRequestPost = async (context: { request: Request; env: Env }) => {
  try {
    const body = (await context.request.json()) as {
      imageBase64?: string;
      mimeType?: string;
    };

    const rawBase64 = String(body?.imageBase64 || '').replace(/^data:image\/[a-zA-Z0-9+.-]+;base64,/, '');
    const mimeType = String(body?.mimeType || 'image/jpeg');

    if (!rawBase64 || rawBase64.length < 100) {
      return new Response(JSON.stringify({ ok: false, error: 'Imagen vacía o inválida' }), {
        status: 400,
        headers: { 'Content-Type': 'application/json' }
      });
    }

    const keys = [context.env.GEMINI_API_KEY, context.env.GEMINI_API_KEY_ALT].filter(
      (k): k is string => Boolean(k && k.trim().length > 10)
    );

    if (keys.length === 0) {
      return new Response(
        JSON.stringify({ ok: false, error: 'Servicio de visión no configurado en entorno' }),
        { status: 503, headers: { 'Content-Type': 'application/json' } }
      );
    }

    const models = ['gemini-3-flash-preview', 'gemini-3.1-flash-lite'];
    let parsed: any = null;
    let modelUsed = '';
    let lastError = '';

    outerLoop: for (const apiKey of keys) {
      for (const model of models) {
        try {
          const resp = await fetch(
            `https://generativelanguage.googleapis.com/v1beta/models/${model}:generateContent?key=${encodeURIComponent(apiKey)}`,
            {
              method: 'POST',
              headers: {
                'Content-Type': 'application/json',
                'User-Agent': 'aistudio-build'
              },
              body: JSON.stringify({
                contents: [
                  {
                    parts: [
                      { inlineData: { mimeType, data: rawBase64 } },
                      { text: ANALYSIS_PROMPT }
                    ]
                  }
                ],
                generationConfig: {
                  temperature: 0.1,
                  responseMimeType: 'application/json'
                }
              })
            }
          );

          if (!resp.ok) {
            const errTxt = await resp.text();
            lastError = `${model} (${resp.status}): ${errTxt.slice(0, 140)}`;
            continue;
          }

          const data = (await resp.json()) as any;
          const rawText = String(data?.candidates?.[0]?.content?.parts?.[0]?.text || '').trim();
          if (!rawText) {
            lastError = `${model}: respuesta vacía`;
            continue;
          }

          const cleanedJson = rawText
            .replace(/^```json\s*/i, '')
            .replace(/^```\s*/i, '')
            .replace(/```$/i, '')
            .trim();

          parsed = JSON.parse(cleanedJson);
          modelUsed = model;
          break outerLoop;
        } catch (err) {
          lastError = `${model}: ${err instanceof Error ? err.message : String(err)}`;
        }
      }
    }

    if (!parsed) {
      return new Response(
        JSON.stringify({ ok: false, error: `No se pudo analizar la fotografía (${lastError})` }),
        { status: 502, headers: { 'Content-Type': 'application/json' } }
      );
    }

    const sinkQuad = {
      frontLeft: clampPt(parsed?.sinkQuad?.frontLeft, 0.30, 0.68),
      backLeft: clampPt(parsed?.sinkQuad?.backLeft, 0.34, 0.50),
      backRight: clampPt(parsed?.sinkQuad?.backRight, 0.66, 0.50),
      frontRight: clampPt(parsed?.sinkQuad?.frontRight, 0.70, 0.68)
    };

    const rawPoly = Array.isArray(parsed?.faucetPolygon) ? parsed.faucetPolygon : [];
    const faucetPolygon: Point2D[] = rawPoly
      .slice(0, 20)
      .map((pt: any) => clampPt(pt, 0.5, 0.4));

    const result: KitchenPhotoAnalysisResult = {
      ok: true,
      modelUsed,
      sinkDetected: Boolean(parsed?.sinkDetected ?? true),
      faucetDetected: Boolean(parsed?.faucetDetected ?? faucetPolygon.length >= 3),
      sinkQuad,
      faucetPolygon,
      backsplashJunctionY: clamp(
        parsed?.backsplashJunctionY,
        0.05,
        0.9,
        Math.min(sinkQuad.backLeft.y, sinkQuad.backRight.y) - 0.04
      ),
      cameraGeometry: {
        tripodHeightMeters: clamp(parsed?.cameraGeometry?.tripodHeightMeters, 0.92, 2.4, 1.38),
        distanceMeters: clamp(parsed?.cameraGeometry?.distanceMeters, 0.45, 4.0, 1.15),
        angleX_pitchDeg: clamp(parsed?.cameraGeometry?.angleX_pitchDeg, 8, 82, 34),
        angleY_yawDeg: clamp(parsed?.cameraGeometry?.angleY_yawDeg, -80, 80, 0),
        angleZ_rollDeg: clamp(parsed?.cameraGeometry?.angleZ_rollDeg, -22, 22, 0),
        focalLengthMm: clamp(parsed?.cameraGeometry?.focalLengthMm, 16, 70, 26)
      },
      estimatedHoleSizeMeters: {
        widthMeters: clamp(parsed?.estimatedHoleSizeMeters?.widthMeters, 0.32, 1.35, 0.56),
        depthMeters: clamp(parsed?.estimatedHoleSizeMeters?.depthMeters, 0.25, 0.75, 0.42)
      },
      countertopColorHex: cleanHex(parsed?.countertopColorHex, '#CFCAC2'),
      wallColorHex: cleanHex(parsed?.wallColorHex, '#DEDAD3'),
      summary: String(parsed?.summary || 'Geometría de encimera y hueco calibrados')
    };

    return new Response(JSON.stringify(result), {
      status: 200,
      headers: {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'no-store'
      }
    });
  } catch (err) {
    return new Response(
      JSON.stringify({
        ok: false,
        error: err instanceof Error ? err.message : 'Error interno analizando fotografía'
      }),
      { status: 500, headers: { 'Content-Type': 'application/json' } }
    );
  }
};
