import * as THREE from 'three';

/**
 * Shader GLSL WebGL de Reconstrucción Limpia (Diminished Reality Inpainting) + Proyección UV en Canto de 40 mm.
 * Muestrea en tiempo real los píxeles limpios del vídeo de la cámara AR (o textura procedural de mármol/granito en modo estudio)
 * para cubrir el fregadero viejo, grifería antigua y objetos sobre la encimera, y proyecta la misma veta
 * de forma continua por la pared interior vertical de 40 mm alrededor de 2020sink.
 */
export function createDiminishedCountertopMaterial(videoTexture: THREE.Texture | null): THREE.ShaderMaterial {
  return new THREE.ShaderMaterial({
    transparent: true,
    depthWrite: true,
    side: THREE.DoubleSide,
    uniforms: {
      uCameraTex: { value: videoTexture },
      uHasLiveCamera: { value: videoTexture ? 1.0 : 0.0 },
      uViewportSize: { value: new THREE.Vector2(window.innerWidth, window.innerHeight) },
      uLightColor: { value: new THREE.Color(1, 1, 1) },
      uLightIntensity: { value: 1.0 },
      uLightDir: { value: new THREE.Vector3(0.35, 0.85, 0.4).normalize() },
      uBaseStoneColor: { value: new THREE.Color('#d8d3ca') },
      uVeinColor: { value: new THREE.Color('#9a9389') },
      uGlobalWeight: { value: 1.0 }
    },
    vertexShader: /* glsl */ `
      attribute vec3 rimAnchor;
      attribute vec4 vFlags; // x = edgeAlpha, y = is40mmVerticalRim, z = rimDepth01, w = isVerticalWall

      varying vec3 vWorldPos;
      varying vec3 vNormalWS;
      varying vec2 vUv;
      varying vec4 vScreenClip;
      varying vec4 vRimAnchorClip;
      varying vec4 vMeshFlags;

      void main() {
        vec4 worldPosition = modelMatrix * vec4(position, 1.0);
        vWorldPos = worldPosition.xyz;
        vNormalWS = normalize(mat3(modelMatrix) * normal);
        vUv = uv;
        vMeshFlags = vFlags;

        vec4 clipPos = projectionMatrix * viewMatrix * worldPosition;
        vScreenClip = clipPos;

        vec3 anchorLocal = vFlags.y > 0.5 ? rimAnchor : position;
        vec4 anchorWorld = modelMatrix * vec4(anchorLocal, 1.0);
        vRimAnchorClip = projectionMatrix * viewMatrix * anchorWorld;

        gl_Position = clipPos;
      }
    `,
    fragmentShader: /* glsl */ `
      uniform sampler2D uCameraTex;
      uniform float uHasLiveCamera;
      uniform vec2 uViewportSize;
      uniform vec3 uLightColor;
      uniform float uLightIntensity;
      uniform vec3 uLightDir;
      uniform vec3 uBaseStoneColor;
      uniform vec3 uVeinColor;
      uniform float uGlobalWeight;

      varying vec3 vWorldPos;
      varying vec3 vNormalWS;
      varying vec2 vUv;
      varying vec4 vScreenClip;
      varying vec4 vRimAnchorClip;
      varying vec4 vMeshFlags;

      float hash21(vec2 p) {
        p = fract(p * vec2(123.34, 456.21));
        p += dot(p, p + 45.32);
        return fract(p.x * p.y);
      }

      float noise2D(vec2 p) {
        vec2 i = floor(p);
        vec2 f = fract(p);
        f = f * f * (3.0 - 2.0 * f);
        float a = hash21(i);
        float b = hash21(i + vec2(1.0, 0.0));
        float c = hash21(i + vec2(0.0, 1.0));
        float d = hash21(i + vec2(1.0, 1.0));
        return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
      }

      float fbm(vec2 p) {
        float v = 0.0;
        float amp = 0.5;
        for (int i = 0; i < 4; i++) {
          v += amp * noise2D(p);
          p *= 2.03;
          amp *= 0.5;
        }
        return v;
      }

      // Síntesis multi-tap de píxeles limpios laterales de la cámara real (Diminished Reality Inpainting)
      vec3 sampleCleanCameraInpaint(vec2 baseScreenUV, bool isWall, vec2 metricCoord) {
        float jitter = (hash21(floor(metricCoord * 220.0)) - 0.5) * 0.015;
        float span = 0.19;

        vec2 o0 = isWall ? vec2(-0.85, 0.0) : vec2(-1.0, -0.06);
        vec2 o1 = isWall ? vec2( 0.85, 0.0) : vec2( 1.0, -0.06);
        vec2 o2 = isWall ? vec2(-1.35, 0.01) : vec2(-1.3,  0.14);
        vec2 o3 = isWall ? vec2( 1.35, 0.01) : vec2( 1.3,  0.14);

        vec3 c0 = texture2D(uCameraTex, clamp(baseScreenUV + o0 * span + jitter, 0.02, 0.98)).rgb;
        vec3 c1 = texture2D(uCameraTex, clamp(baseScreenUV + o1 * span + jitter, 0.02, 0.98)).rgb;
        vec3 c2 = texture2D(uCameraTex, clamp(baseScreenUV + o2 * span + jitter, 0.02, 0.98)).rgb;
        vec3 c3 = texture2D(uCameraTex, clamp(baseScreenUV + o3 * span + jitter, 0.02, 0.98)).rgb;

        // Micro-detalle mineral sutil para preservar nitidez de piedra/madera en la región reconstruida
        float grain = (fbm(metricCoord * 28.0) - 0.5) * 0.045;
        return (c0 * 0.30 + c1 * 0.30 + c2 * 0.20 + c3 * 0.20) + grain;
      }

      // Textura procedural realista de piedra/cuarzo arquitectónico cuando se inspecciona sin cámara en modo Estudio
      vec3 sampleStudioArchitecturalStone(vec2 metricCoord, bool isWall) {
        vec2 p = metricCoord * (isWall ? 3.2 : 4.2);
        float n1 = fbm(p);
        float vein = smoothstep(0.46, 0.52, abs(sin(p.x * 2.6 + n1 * 4.5)));
        float fineSpeck = (noise2D(metricCoord * 95.0) - 0.5) * 0.035;
        vec3 baseCol = isWall ? uBaseStoneColor * 0.92 : uBaseStoneColor;
        return mix(uVeinColor, baseCol, vein) + fineSpeck;
      }

      void main() {
        if (uGlobalWeight <= 0.001) {
          discard;
        }

        float edgeAlpha = vMeshFlags.x;
        bool is40mmRim = vMeshFlags.y > 0.5;
        float rimDepth01 = vMeshFlags.z;
        bool isWall = vMeshFlags.w > 0.5;

        // Proyección de pantalla usando el punto de anclaje exterior para que la veta doble continuamente por el canto de 40 mm
        vec4 targetClip = is40mmRim ? vRimAnchorClip : vScreenClip;
        vec2 ndc = targetClip.xy / max(targetClip.w, 0.0001);
        vec2 screenUV = ndc * 0.5 + 0.5;

        vec2 metricCoord = is40mmRim
          ? vec2(vUv.x, vUv.y * 0.04)
          : (isWall ? vec2(vWorldPos.x, vWorldPos.y) : vWorldPos.xz);

        vec3 surfaceRGB;
        if (uHasLiveCamera > 0.5) {
          surfaceRGB = sampleCleanCameraInpaint(screenUV, isWall && !is40mmRim, metricCoord);
        } else {
          surfaceRGB = sampleStudioArchitecturalStone(metricCoord, isWall && !is40mmRim);
        }

        // Iluminación ambiental estimada + relieve realista en la pared vertical interior de 40 mm
        vec3 N = normalize(vNormalWS);
        float ndotl = clamp(dot(N, normalize(uLightDir)) * 0.5 + 0.5, 0.0, 1.0);

        float shading = 1.0;
        float bevelSpec = 0.0;
        if (is40mmRim) {
          // Oclusión progresiva hacia la junta inferior a -40 mm donde sella con 2020sink
          float cavityAO = mix(1.0, 0.74, rimDepth01);
          shading = mix(0.78, 1.04, ndotl) * cavityAO;

          // Brillo pulido en el micro-bisel superior de 2 mm
          float topLip = 1.0 - smoothstep(0.0, 0.14, rimDepth01);
          bevelSpec = topLip * 0.16;
        } else if (!isWall) {
          // Ligera sombra suave de contacto ambiental
          shading = mix(0.92, 1.02, ndotl);
        }

        vec3 finalRGB = surfaceRGB * mix(vec3(1.0), uLightColor * uLightIntensity, 0.25) * shading + bevelSpec;
        float finalAlpha = clamp(edgeAlpha * uGlobalWeight, 0.0, 1.0);

        gl_FragColor = vec4(finalRGB, finalAlpha);
      }
    `
  });
}
