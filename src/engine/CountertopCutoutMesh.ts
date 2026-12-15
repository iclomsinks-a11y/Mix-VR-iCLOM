import * as THREE from 'three';

export interface UndermountCutoutDimensions {
  halfWidthX: number;
  halfDepthZ: number;
  centerX: number;
  centerZ: number;
  thicknessMeters: number; // 0.04 m = 40 mm exactos
  cornerRadiusMeters: number;
}

/**
 * Construye la tapa continua de encimera limpia (sin hueco abierto) utilizada cuando iCLOM está
 * completamente cerrado (doorAngle <= 1°). Se sitúa a y = -0.001 m (-1 mm) para eliminar cualquier
 * parpadeo (Z-fighting) con Sheet V 1.0 y Sheet V 2.0 enrasadas a 0.00 mm, cubriendo al 100 % el
 * fregadero antiguo del usuario con transición perimetral suave hacia la encimera real.
 */
export function buildClosedContinuousCountertopCapGeometry(
  dims: UndermountCutoutDimensions,
  outerMarginX = 0.34,
  outerMarginZ = 0.26,
  cornerSubdivisions = 10
): THREE.BufferGeometry {
  const ptsPerCorner = Math.max(3, cornerSubdivisions + 1);
  const ringCount = ptsPerCorner * 4 + 1;

  const r = Math.min(dims.cornerRadiusMeters, Math.min(dims.halfWidthX, dims.halfDepthZ) * 0.85);
  const boxX = dims.halfWidthX - r;
  const boxZ = dims.halfDepthZ - r;

  const perimPts: Array<[number, number]> = [];
  const outNormals: Array<[number, number]> = [];

  for (let c = 0; c < 4; c++) {
    const startAngle = c * (Math.PI * 0.5);
    const cx = c === 0 || c === 3 ? boxX : -boxX;
    const cz = c === 0 || c === 1 ? boxZ : -boxZ;

    for (let s = 0; s < ptsPerCorner; s++) {
      const t = s / (ptsPerCorner - 1);
      const ang = startAngle + t * (Math.PI * 0.5);
      const dx = Math.cos(ang);
      const dz = Math.sin(ang);
      perimPts.push([dims.centerX + cx + dx * r, dims.centerZ + cz + dz * r]);
      outNormals.push([dx, dz]);
    }
  }

  perimPts.push([perimPts[0][0], perimPts[0][1]]);
  outNormals.push([outNormals[0][0], outNormals[0][1]]);

  const capY = -0.001; // -1 mm evita Z-fighting bajo Sheet V 1.0 / V 2.0 cerradas a 0.00 mm
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const rimAnchors: number[] = [];
  const vFlags: number[] = [];
  const indices: number[] = [];

  // Vértice central (índice 0) para abanico sólido continuo sin hueco
  positions.push(dims.centerX, capY, dims.centerZ);
  normals.push(0, 1, 0);
  uvs.push(dims.centerX, dims.centerZ);
  rimAnchors.push(dims.centerX, capY, dims.centerZ);
  vFlags.push(1.0, 0.0, 0.0, 0.0);

  // Anillo interior opaco (alpha = 1) y anillo exterior con fundido invisible (alpha = 0)
  const ringBase = 1;
  for (let i = 0; i < ringCount; i++) {
    const [px, pz] = perimPts[i];
    const [nx, nz] = outNormals[i];

    const ox = px + nx * outerMarginX;
    const oz = pz + nz * outerMarginZ;

    positions.push(px, capY, pz);
    normals.push(0, 1, 0);
    uvs.push(px, pz);
    rimAnchors.push(px, capY, pz);
    vFlags.push(1.0, 0.0, 0.0, 0.0);

    positions.push(ox, capY, oz);
    normals.push(0, 1, 0);
    uvs.push(ox, oz);
    rimAnchors.push(ox, capY, oz);
    vFlags.push(0.0, 0.0, 0.0, 0.0);
  }

  for (let i = 0; i < ringCount - 1; i++) {
    const innerCurr = ringBase + i * 2;
    const outerCurr = innerCurr + 1;
    const innerNext = innerCurr + 2;
    const outerNext = innerCurr + 3;

    // Disco central continuo (cierra por completo el hueco cuando iCLOM está a <= 1°)
    indices.push(0, innerNext, innerCurr);

    // Faldón perimetral de fusión limpia hacia la encimera del usuario
    indices.push(innerCurr, innerNext, outerCurr);
    indices.push(innerNext, outerNext, outerCurr);
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geo.setAttribute('normal', new THREE.Float32BufferAttribute(normals, 3));
  geo.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
  geo.setAttribute('rimAnchor', new THREE.Float32BufferAttribute(rimAnchors, 3));
  geo.setAttribute('vFlags', new THREE.Float32BufferAttribute(vFlags, 4));
  geo.setIndex(indices);
  geo.computeBoundingSphere();

  return geo;
}

/**
 * Equivalente WebGL de CountertopCutoutGenerator.cs (activo cuando doorAngle > 1°):
 * 1) Genera la corona superior de encimera limpia (y = 0.000 m) dejando abierto el hueco exacto de 2020sink.
 * 2) Extruye proceduralmente el micro-bisel superior de 2 mm + el canto vertical interior de 40 mm (0.04 m)
 *    hasta y = -0.0408 m para sellar herméticamente con la pieza 2020sink encastrada a -40 mm.
 */
export function build40mmUndermountCutoutGeometry(
  dims: UndermountCutoutDimensions,
  outerMarginX = 0.34,
  outerMarginZ = 0.26,
  cornerSubdivisions = 10
): THREE.BufferGeometry {
  const ptsPerCorner = Math.max(3, cornerSubdivisions + 1);
  const ringCount = ptsPerCorner * 4 + 1;

  const r = Math.min(dims.cornerRadiusMeters, Math.min(dims.halfWidthX, dims.halfDepthZ) * 0.85);
  const boxX = dims.halfWidthX - r;
  const boxZ = dims.halfDepthZ - r;

  const perimPts: Array<[number, number]> = [];
  const outNormals: Array<[number, number]> = [];
  const arcLengths: number[] = [0];

  for (let c = 0; c < 4; c++) {
    const startAngle = c * (Math.PI * 0.5);
    const cx = c === 0 || c === 3 ? boxX : -boxX;
    const cz = c === 0 || c === 1 ? boxZ : -boxZ;

    for (let s = 0; s < ptsPerCorner; s++) {
      const t = s / (ptsPerCorner - 1);
      const ang = startAngle + t * (Math.PI * 0.5);
      const dx = Math.cos(ang);
      const dz = Math.sin(ang);
      perimPts.push([dims.centerX + cx + dx * r, dims.centerZ + cz + dz * r]);
      outNormals.push([dx, dz]);
    }
  }

  perimPts.push([perimPts[0][0], perimPts[0][1]]);
  outNormals.push([outNormals[0][0], outNormals[0][1]]);

  for (let i = 1; i < ringCount; i++) {
    const dx = perimPts[i][0] - perimPts[i - 1][0];
    const dz = perimPts[i][1] - perimPts[i - 1][1];
    arcLengths.push(arcLengths[i - 1] + Math.hypot(dx, dz));
  }

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const rimAnchors: number[] = [];
  const vFlags: number[] = [];
  const indices: number[] = [];

  const topBevel = 0.002; // 2 mm bisel pulido
  const thickness = dims.thicknessMeters; // 0.04 m = 40 mm

  // 1. Corona horizontal superior de encimera limpia (y = 0.000 m)
  const deckBase = 0;
  for (let i = 0; i < ringCount; i++) {
    const [px, pz] = perimPts[i];
    const [nx, nz] = outNormals[i];

    const ix = px + nx * topBevel;
    const iz = pz + nz * topBevel;
    const ox = px + nx * outerMarginX;
    const oz = pz + nz * outerMarginZ;

    positions.push(ix, 0, iz);
    normals.push(0, 1, 0);
    uvs.push(ix, iz);
    rimAnchors.push(ix, 0, iz);
    vFlags.push(1.0, 0.0, 0.0, 0.0);

    positions.push(ox, 0, oz);
    normals.push(0, 1, 0);
    uvs.push(ox, oz);
    rimAnchors.push(ox, 0, oz);
    vFlags.push(0.0, 0.0, 0.0, 0.0);
  }

  for (let i = 0; i < ringCount - 1; i++) {
    const i0 = deckBase + i * 2;
    const i1 = i0 + 1;
    const i2 = i0 + 2;
    const i3 = i0 + 3;
    indices.push(i0, i2, i1, i2, i3, i1);
  }

  // 2. Micro-bisel + Canto vertical interior de 40 mm (0.04 m) con proyección UV plegada
  const rimBase = positions.length / 3;
  const bevelY = -topBevel;
  const bottomY = -(thickness + 0.0008);

  for (let i = 0; i < ringCount; i++) {
    const [px, pz] = perimPts[i];
    const [nx, nz] = outNormals[i];
    const arcU = arcLengths[i];

    const inX = -nx;
    const inZ = -nz;
    const bLen = Math.hypot(inX, 1, inZ);

    const lipX = px + nx * topBevel;
    const lipZ = pz + nz * topBevel;

    const a0x = px + nx * 0.02;
    const a0z = pz + nz * 0.02;
    const a1x = px + nx * (0.02 + topBevel);
    const a1z = pz + nz * (0.02 + topBevel);
    const a2x = px + nx * (0.02 + thickness);
    const a2z = pz + nz * (0.02 + thickness);

    positions.push(lipX, 0, lipZ);
    normals.push(inX / bLen, 1 / bLen, inZ / bLen);
    uvs.push(arcU, 0);
    rimAnchors.push(a0x, 0, a0z);
    vFlags.push(1.0, 1.0, 0.0, 0.0);

    positions.push(px, bevelY, pz);
    normals.push(inX, 0, inZ);
    uvs.push(arcU, topBevel / thickness);
    rimAnchors.push(a1x, 0, a1z);
    vFlags.push(1.0, 1.0, topBevel / thickness, 0.0);

    positions.push(px, bottomY, pz);
    normals.push(inX, 0, inZ);
    uvs.push(arcU, 1.0);
    rimAnchors.push(a2x, 0, a2z);
    vFlags.push(1.0, 1.0, 1.0, 0.0);
  }

  for (let i = 0; i < ringCount - 1; i++) {
    const c0 = rimBase + i * 3;
    const n0 = c0 + 3;

    indices.push(c0, c0 + 1, n0);
    indices.push(c0 + 1, n0 + 1, n0);

    indices.push(c0 + 1, c0 + 2, n0 + 1);
    indices.push(c0 + 2, n0 + 2, n0 + 1);
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geo.setAttribute('normal', new THREE.Float32BufferAttribute(normals, 3));
  geo.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
  geo.setAttribute('rimAnchor', new THREE.Float32BufferAttribute(rimAnchors, 3));
  geo.setAttribute('vFlags', new THREE.Float32BufferAttribute(vFlags, 4));
  geo.setIndex(indices);
  geo.computeBoundingSphere();

  return geo;
}

/**
 * Construye la Máscara Oclusora de Profundidad Invisible (Depth-Only Portal Occluder):
 * Se extiende ampliamente alrededor del perímetro exacto del hueco recortado con colorWrite=false y depthWrite=true.
 * No dibuja ningún píxel ni altera el vídeo real de la cocina, pero recorta en el Z-Buffer toda la cara exterior
 * e inferior de la cubeta 2020sink para que el fregadero SOLO pueda verse mirando a través del hueco de la encimera.
 */
export function buildDepthPortalOccluderGeometry(
  dims: UndermountCutoutDimensions,
  outerExtent = 2.4,
  cornerSubdivisions = 10
): THREE.BufferGeometry {
  const ptsPerCorner = Math.max(3, cornerSubdivisions + 1);
  const ringCount = ptsPerCorner * 4 + 1;

  const r = Math.min(dims.cornerRadiusMeters, Math.min(dims.halfWidthX, dims.halfDepthZ) * 0.85);
  const boxX = dims.halfWidthX - r;
  const boxZ = dims.halfDepthZ - r;

  const positions: number[] = [];
  const indices: number[] = [];

  // y ligeramente por debajo de 0 (-0.0004 m) para no interferir con las láminas superiores
  // pero tapar en profundidad cualquier geometría exterior de 2020sink que esté bajo encimera (<= -0.04 m)
  const occY = -0.0004;

  for (let c = 0; c < 4; c++) {
    const startAngle = c * (Math.PI * 0.5);
    const cx = c === 0 || c === 3 ? boxX : -boxX;
    const cz = c === 0 || c === 1 ? boxZ : -boxZ;

    for (let s = 0; s < ptsPerCorner; s++) {
      const t = s / (ptsPerCorner - 1);
      const ang = startAngle + t * (Math.PI * 0.5);
      const dx = Math.cos(ang);
      const dz = Math.sin(ang);

      const ix = dims.centerX + cx + dx * r;
      const iz = dims.centerZ + cz + dz * r;
      const ox = ix + dx * outerExtent;
      const oz = iz + dz * outerExtent;

      positions.push(ix, occY, iz);
      positions.push(ox, occY, oz);
    }
  }

  // Cerramos costura con el primer par de vértices
  positions.push(positions[0], positions[1], positions[2]);
  positions.push(positions[3], positions[4], positions[5]);

  for (let i = 0; i < ringCount - 1; i++) {
    const i0 = i * 2;
    const i1 = i0 + 1;
    const i2 = i0 + 2;
    const i3 = i0 + 3;
    indices.push(i0, i2, i1, i2, i3, i1);
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geo.setIndex(indices);
  geo.computeBoundingSphere();
  return geo;
}
