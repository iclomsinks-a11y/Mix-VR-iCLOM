# Informe Exhaustivo de Experiencia de Usuario (UX) e Interacción — Mix VR iCLOM

> [!NOTE]
> Este documento detalla de principio a fin **cómo se percibe, cómo se usa, cómo responde y qué espera del usuario** la aplicación **Mix VR iCLOM** (tanto en la experiencia **WebAR móvil/escritorio** desplegada en `https://iCLOMvr.gestarian.com` como en la arquitectura nativa **Unity 6 iOS/Android**). Está redactado para servir como manual de producto, guía de pruebas de usuario y documento de contexto UX para **Google AI**.

---

## 1. Filosofía UX: "La Cocina del Usuario es la Interfaz"

A diferencia de un configurador 3D tradicional encerrado en menús laterales, barras de título y paneles técnicos, **Mix VR iCLOM** sigue tres principios de diseño espacial móvil:

1. **Inmersión Edge-to-Edge (Cero Marcos):** El vídeo en vivo de la cocina real ocupa el **100 % de los píxeles de la pantalla** (`100dvw × 100dvh`), incluyendo la zona superior junto al *notch* o *Dynamic Island*. No existe ninguna cabecera opaca que rompa la ilusión óptica de estar mirando tu propia encimera a través de un cristal.
2. **Ergonomía de Pulgar (*One-Handed Thumb Zone*):** Mientras el usuario sujeta el teléfono apuntando a su encimera, el 95 % de las acciones ocurren en el **tercio inferior de la pantalla** mediante una única píldora flotante translúcida (*Glassmorphism*) situada justo encima del área segura del sistema (`Screen.safeArea` / `safe-area-inset-bottom`).
3. **Foco Central Intocable:** Ningún menú desplegable invade jamás el centro de la pantalla. Tanto las coronas circulares de materiales como los controles finos de grifería emergen **inmediatamente por encima de la barra inferior**, dejando siempre despejada la visión del fregadero iCLOM, del canto recortado de `40 mm` y del chorro de agua.

---

## 2. Anatomía Visual: Cómo se Muestra la App en Pantalla

Al abrir la aplicación, la pantalla se organiza en **cinco capas visuales superpuestas** de atrás hacia delante:

| Orden | Capa Visual | Qué Muestra Exactamente al Usuario |
| :--- | :--- | :--- |
| **1 (Fondo)** | **Cámara AR en Vivo / Escena Estudio** | Imagen real a pantalla completa de la cocina del usuario capturada por la cámara trasera (o una encimera arquitectónica iluminada si el usuario entra desde un PC sin cámara trasera o decide no dar permiso de cámara). |
| **2 (Limpieza)** | **Superficie Reconstruida + Hueco de `40 mm`** | Parche invisiblemente integrado que borra el fregadero y el grifo antiguos del usuario utilizando la textura y color reales de su encimera y pared, perforando un hueco limpio con **canto interior vertical de `40 mm`** y bisel pulido de `2 mm`. |
| **3 (Producto)** | **Ensamblaje 3D iCLOM + Agua** | Cubeta `2020sink` encastrada `40 mm` bajo encimera, láminas `Sheet V 1.0` y `Sheet V 2.0` enrasadas a ras en estado cerrado, caño giratorio, manillas izquierda/derecha, sombras suaves proyectadas y columna de agua cristalina con ondas de impacto. |
| **4 (Esquinas Sup.)** | **Micro-píldoras Superiores Flotantes** | **Arriba a la izquierda:** Isotipo oficial plateado de **iCLOM** en cápsula de cristal ahumado (redirige a `https://www.iclom.com`). **Arriba a la derecha:** Cápsula discreta de estado `AR en Vivo` / `Activar Cámara AR`. |
| **5 (Pie Seguro)** | **Barra Flotante Inferior (Bottom Dock)** | Píldora principal *Glassmorphism* con los **4 botones de acción** y, solo cuando el usuario los despliega, los **2 anillos circulares de acabados** o la **cápsula de precisión de grifería** flotando justo encima. |

> [!TIP]
> **Adaptación automática móvil vs. escritorio:** En pantallas anchas o tablets los botones inferiores muestran **icono vectorial + etiqueta** (`Abrir iCLOM`, `Acabados V1 / V2`, `Grifería / Agua`, `Antes / Después`). En móviles verticales compactos (`<= 560 px`), los tres primeros botones se compactan a **iconos vectoriales puros de gran área táctil** mientras que el botón comercial clave **`Antes / Después`** conserva siempre su etiqueta visible para invitar a la comparación.

---

## 3. Viaje del Usuario Paso a Paso (*User Journey*)

```mermaid
flowchart TD
    Start["1. Usuario abre la App frente a su cocina"] --> CamPerm{"¿Concede permiso de cámara trasera?"}
    CamPerm -->|"Sí (Móvil en cocina)"| LiveAR["2A. Modo AR en Vivo: Muestrea encimera y pared reales del usuario"]
    CamPerm -->|"No / Entra desde PC"| Studio["2B. Modo Estudio Sin Bloqueo: Muestra encimera arquitectónica interactiva"]

    LiveAR --> Place["3. Aparición Inicial: iCLOM cerrado y enrasado a 0 mm (Fregadero viejo desaparece)"]
    Studio --> Place

    Place --> Adjust["4. Ajuste Espacial: Arrastra con 1 dedo / Gira con 2 dedos para alinear con su mueble"]
    Adjust --> Custom["5. Personalización: Abre Acabados V1/V2 o mimetiza con su propia encimera"]
    Custom --> OpenSink["6. Acción Mecánica: Pulsa Abrir iCLOM -> Descubre canto de 40 mm y cubeta 2020sink"]
    OpenSink --> WaterTest["7. Prueba de Agua: Gira caño y manillas (táctil 3D o controles) -> Cae agua real"]
    WaterTest --> Compare["8. Momento Decisivo: Alterna Antes / Después en 0 ms + Toca fondo para Vista Limpia"]
```

### Paso 1: Llegada Sin Fricción (Segundos `0` a `3`)
* **Cómo se muestra:** La app carga directamente a pantalla completa sin pantallas de login, formularios previos ni tutoriales bloqueantes.
* **Qué ocurre:** Solicita permiso para usar la cámara trasera (`environment`).
  * **Si acepta:** Se activa el vídeo real de su cocina (`AR en Vivo` con indicador azul cian arriba a la derecha).
  * **Si rechaza o está en ordenador:** La app **jamás se rompe ni bloquea al usuario**; activa instantáneamente el **Modo Estudio** con una encimera mineral realista para que pueda probar todas las funciones del producto en el acto, dejando disponible el botón superior derecho `Activar Cámara AR` por si desea encender la cámara en cualquier momento.

### Paso 2: El Primer Impacto — Continuidad Total (iCLOM Cerrado)
* **Cómo aparece iCLOM por defecto:** El producto nace en **estado cerrado (`0°`)**.
* **Por qué es clave para la UX:** La propuesta de valor diferencial de iCLOM es recuperar el 100 % de la superficie útil de la cocina cuando no se está fregando. Mostrarlo inicialmente cerrado y perfectamente enrasado con la encimera limpia hace que el usuario experimente primero la **desaparición visual de su viejo fregadero y su grifo alto**.

### Paso 3: Colocación y Alineación con la Cocina Real
* **Cómo interactúa el usuario:**
  * **Arrastrar con 1 dedo sobre el chasis/láminas:** Desliza iCLOM suavemente sobre el plano horizontal de la encimera para centrarlo exactamente donde estaba su fregadero actual.
  * **Girar con 2 dedos (gesto de compás):** Rota iCLOM sobre su eje vertical `Y` para dejarlo paralelo al borde frontal de su mueble y a la pared trasera.
* **Qué hace la app por debajo:** El hueco perforado, el canto vertical de `40 mm` y el parche de limpieza se mueven **solidariamente en tiempo real** junto con `2020sink`, recalculando al vuelo la proyección de la textura de la encimera real en la nueva posición.

### Paso 4: Personalización Estética con los Dos Selectores Circulares (`Acabados V1 / V2`)
* **Cómo se activa:** Al pulsar el segundo botón de la barra inferior (`[Acabados V1 / V2]`), se despliega una bandeja de cristal esmerilado con **dos coronas circulares gemelas** (`Sheet V1.0` a la izquierda y `Sheet V2.0` a la derecha), cada una con 6 esferas de acabado.
* **Qué puede hacer el usuario:**
  * Combinar acabados de forma **totalmente independiente** entre la lámina principal (`Sheet V 1.0`) y la lámina secundaria (`Sheet V 2.0`): *Mármol Negro Marquina*, *Cuarzo Blanco Calacatta*, *Acero Inox Cepillado*, *Granito Arena Cálido* y *Roble Natural Mate*.
  * **Selector especial multicolor ("Mimetizar Encimera Real"):** La primera esfera con gradiente cónico muestrea dinámicamente el tono y luminancia de la encimera real que está viendo la cámara del usuario y lo aplica a la lámina seleccionada para lograr un efecto camaleónico de encimera monolítica continua.
  * La esfera activa aumenta un `22–24 %` de escala con halo luminoso blanco/cian para confirmar visualmente la selección sin necesidad de textos largos.

### Paso 5: Apertura Motorizada y Descubrimiento del Hueco Bajo Encimera de `40 mm`
* **Cómo interactúa el usuario:** Pulsa el primer botón (`[Abrir iCLOM]`).
* **Qué ve en pantalla:**
  1. Las láminas superiores pivotan suavemente hasta `90°` verticales y el caño se despliega hacia el centro de la cubeta.
  2. Al abrirse, queda expuesto el **canto interior vertical de `40 mm`** tallado con la misma piedra o madera de la cocina del usuario, con bisel superior brillante de `2 mm` y sombreado interior, sellando exactamente contra la cubeta de acero inoxidable **`2020sink` encastrada `40 mm` por debajo**.
  3. El botón inferior cambia a estado iluminado cian (`Cerrar iCLOM`).

### Paso 6: Interacción con la Grifería y Simulación de Agua
El usuario dispone de **dos formas simultáneas y naturales** de controlar el grifo y el caudal:

1. **Manipulación Física Directa en 3D (Intuitiva):**
   * Tocar el **caño (`Faucet`)** y arrastrar horizontalmente a izquierda o derecha lo hace pivotar suavemente sobre su eje `Y`.
   * Tocar la **manilla izquierda (`Crank_Left` — Agua caliente)** o la **manilla derecha (`Crank_Right` — Agua fría)** y deslizar el dedo hacia arriba/abajo abre o cierra progresivamente esa válvula de `0°` a `90°`.
2. **Modo Enfocado `[Grifería / Agua]` (Precisión):**
   * Al pulsar el tercer botón de la barra inferior (`[Grifería / Agua]`), si iCLOM estaba cerrado, **la app lo abre automáticamente por el usuario** (evitando pasos innecesarios) y despliega justo encima del dock tres controles deslizantes compactos (`Caño Y`, `Caliente (Izq)`, `Fría (Der)`), además de permitir orbitar suavemente el ángulo de vista en modo Estudio para inspeccionar el aireador `M24x1` y el interior de `2020sink`.
* **Respuesta visual del agua:** En cuanto cualquiera de las dos manillas supera el umbral de apertura, nace un chorro laminar cristalino desde el aireador de la punta del caño que cae hasta el fondo real de `2020sink` (`-40 mm` + profundidad de cubeta), variando grosor, velocidad, espuma y ondas circulares de impacto según cuánto abra el usuario una o ambas manillas.

> [!IMPORTANT]
> **Enclavamiento de Seguridad Transparente para el Usuario (*Safety Interlock*):** Si el usuario deja el grifo abierto con agua corriendo y pulsa directamente **`[Cerrar iCLOM]`**, la aplicación no le muestra un mensaje de error ni hace que las láminas atraviesen el caño: **cierra automáticamente ambas manillas, corta el caudal de agua, pliega el caño a su alojamiento y abate las láminas hasta dejar la encimera enrasada a `0 mm`**, replicando la lógica de seguridad real de la electrónica iCLOM.

### Paso 7: Comparación Instantánea `[Antes / Después]` y `Modo Vista Limpia`
* **Botón `[Antes / Después]` (Cuarto botón, destacado en dorado):**
  * **Un toque pasa a `Original (Antes)`** (el botón se ilumina en ámbar sólido con icono de ojo): en `0 milisegundos` desaparecen iCLOM, el agua, el hueco de `40 mm` y la máscara de limpieza, revelando la imagen cruda de la cámara con el fregadero viejo, el grifo antiguo y los platos/objetos reales del usuario exactamente donde están.
  * **Otro toque vuelve a `Después`:** restaura en `0 milisegundos` la cocina limpia con iCLOM anclado en la misma coordenada milimétrica, sin tener que volver a escanear ni recolocar nada.
  * *Auto-recuperación inteligente:* Si el usuario está viendo el estado `Antes (Original)` y pulsa directamente `Abrir iCLOM`, `Acabados` o `Grifería`, la app vuelve automáticamente al estado `Después (Con iCLOM)` y ejecuta la acción pedida.
* **Modo Vista Limpia (Contemplación y Captura de Pantalla):**
  * **Qué hace el usuario:** Da un toque breve en cualquier zona libre de la pantalla (sobre la pared, el suelo, los muebles o el margen de la encimera, fuera de los botones y fuera del cuerpo 3D de iCLOM).
  * **Cómo responde la app:** Tanto la barra flotante inferior (y cualquier subpanel abierto) como las dos micro-píldoras superiores se deslizan suavemente fuera de plano y funden su opacidad a `0 %`, dejando **únicamente la cocina transformada a pantalla completa** lista para enseñársela a un cliente/familiar o hacer una captura de pantalla limpia. Un nuevo toque en cualquier punto de la pantalla devuelve todos los controles en `0.24 s`.

---

## 4. Mapa de Estados de Interacción UX

```mermaid
stateDiagram-v2
    [*] --> CerradoEnrasado: Inicio App (0° continuo)

    CerradoEnrasado --> SelectorAcabados: Pulsa [Acabados V1/V2]
    SelectorAcabados --> CerradoEnrasado: Elige material o cierra bandeja

    CerradoEnrasado --> AbiertoModoUso: Pulsa [Abrir iCLOM] o [Grifería / Agua]
    AbiertoModoUso --> AguaFluyendo: Gira Crank_Left o Crank_Right (> 5°)
    AguaFluyendo --> AbiertoModoUso: Cierra ambas manillas (0°)
    AguaFluyendo --> CerradoEnrasado: Pulsa [Cerrar iCLOM] (Auto-corte agua + pliegue caño)
    AbiertoModoUso --> CerradoEnrasado: Pulsa [Cerrar iCLOM]

    CerradoEnrasado --> CocinaOriginalAntes: Pulsa [Antes / Después]
    AbiertoModoUso --> CocinaOriginalAntes: Pulsa [Antes / Después]
    CocinaOriginalAntes --> CerradoEnrasado: Pulsa [Antes / Después] (restaura estado exacto)

    CerradoEnrasado --> ModoVistaLimpia: Toque breve en fondo vacío
    AbiertoModoUso --> ModoVistaLimpia: Toque breve en fondo vacío
    ModoVistaLimpia --> CerradoEnrasado: Nuevo toque en pantalla
```

---

## 5. Qué Espera la App del Usuario (Guía de Buenas Prácticas de Uso)

Aunque la interfaz está diseñada para requerir **cero conocimientos técnicos**, el motor de Realidad Disminuida e Inpainting ofrece su máximo fotorrealismo cuando el usuario cumple estas cuatro condiciones físicas naturales en su cocina:

| Qué Espera la App del Usuario | Por Qué lo Necesita el Motor Gráfico / IA | Qué Pasa si el Usuario No lo Cumple |
| :--- | :--- | :--- |
| **1. Dejar visible un tramo limpio de encimera a izquierda o derecha del fregadero viejo (`~20–30 cm`)** | El shader de *Inpainting* muestrea píxeles reales adyacentes fuera de la zona ocupada para clonar la veta exacta del mármol, granito, cuarzo o madera del usuario sobre el hueco antiguo y sobre el canto vertical de `40 mm`. | Si el 100 % de la encimera visible está tapado por bandejas o paños, el muestreo tomará colores de esos objetos en lugar de la piedra desnuda. |
| **2. Situarse a una distancia natural de trabajo (`0.75 m` a `1.35 m`) con inclinación de `30° a 55°`** | Permite ver simultáneamente la cara horizontal de la encimera, el **espesor interior de `40 mm`** cuando iCLOM se abre, y la pared trasera donde estaba el grifo antiguo. | Si apunta totalmente cenital (`90°` vertical) no apreciará la perspectiva del canto de `40 mm`; si apunta totalmente a ras (`0°`) no verá el fondo de `2020sink`. |
| **3. Iluminación doméstica normal y uniforme (evitar contraluz directo de ventana cegando la lente)** | `ARCameraManager` / el estimador lumínico lee el brillo y la temperatura de color de la cocina para igualar los reflejos del acero inox, las sombras suaves y el tono del agua. | Un contraluz extremo quema el vídeo de cámara a blanco puro y reduce el contraste de las vetas muestreadas en el canto de `40 mm`. |
| **4. En la app nativa iOS/Android: mover suavemente el teléfono `1–2 segundos` al inicio** | Permite a `ARPlaneManager` + sensor `LiDAR / Depth API` triangular la cota exacta en metros del plano horizontal de la encimera y del plano vertical del salpicadero. | En WebAR la colocación inicial es instantánea para no exigir barrido previo, permitiendo ajuste directo con 1 y 2 dedos. |

---

## 6. Referencia Rápida de Gestos y Acciones del Usuario

| Acción o Gesto del Usuario | Zona donde se Realiza | Respuesta Inmediata de la App |
| :--- | :--- | :--- |
| **Arrastrar con 1 dedo** | Sobre el cuerpo/láminas de iCLOM (modo normal) | Desplaza iCLOM + el hueco recortado de `40 mm` por el plano de la encimera. |
| **Girar con 2 dedos** | En cualquier zona fuera de botones UI | Rota iCLOM + el hueco de `40 mm` sobre el eje vertical `Y` para alinearlo con el mueble. |
| **Arrastrar horizontalmente con 1 dedo** | Directamente sobre el **caño (`Faucet`)** | Gira el caño sobre su eje `Y` de izquierda a derecha sobre la cubeta `2020sink`. |
| **Arrastrar verticalmente con 1 dedo** | Directamente sobre **manilla izq. o der.** | Abre o cierra progresivamente el paso de agua caliente (`Izq`) o fría (`Der`) y regula el caudal. |
| **Toque corto (`< 0.3 s`)** | En cualquier zona libre del fondo de pantalla | Activa o desactiva el **Modo Vista Limpia** (oculta/muestra toda la interfaz flotante). |
| **Toque en botón `[Abrir / Cerrar]`** | Barra flotante inferior (Botón 1) | Alterna entre superficie continua cerrada (`0°`) y fregadero abierto (`90°`). |
| **Toque en botón `[Acabados V1 / V2]`** | Barra flotante inferior (Botón 2) | Despliega/cierra los dos anillos circulares de materiales PBR para `Sheet V1.0` y `Sheet V2.0`. |
| **Toque en botón `[Grifería / Agua]`** | Barra flotante inferior (Botón 3) | Abre iCLOM si estaba cerrado y muestra los controles deslizantes de caño y manillas. |
| **Toque en botón `[Antes / Después]`** | Barra flotante inferior (Botón 4 dorado) | Alterna al instante (`0 ms`) entre la cocina original real del usuario y la cocina con iCLOM. |
| **Toque en logotipo `iCLOM`** | Píldora superior izquierda | Redirige directamente a la web oficial `https://www.iclom.com`. |

---

## 7. Oportunidades de Evolución UX (Para Debatir con Google AI)

Si quieres consultar a Google AI sobre cómo llevar la conversión comercial y la usabilidad al siguiente nivel, estas cuatro micro-extensiones encajan de forma nativa en la arquitectura actual sin ensuciar la pantalla:
1. **Micro-guía fantasma de `2.5 segundos` en el primer uso:** Un sutil icono translúcido de mano que se desvanece solo en cuanto el usuario toca la pantalla por primera vez, indicando que puede arrastrar iCLOM o tocar el fondo para vista limpia.
2. **Botón de Captura / Compartir "Antes vs. Después":** Permitir exportar en un toque una imagen dividida (mitad cocina original / mitad cocina con iCLOM y el acabado elegido) lista para enviar por WhatsApp al instalador o pareja.
3. **Respuesta Háptica Sutil (*Haptics* en iOS/Android):** Un micro-pulso táctil al alcanzar el tope de enrasado `0.00 mm` al cerrar iCLOM y al abrir el paso de las válvulas cerámicas de las manillas.
4. **Audio Espacial Minimalista (Opcional, silenciado por defecto):** Sonido suave de motor lineal silencioso al abrir/cerrar y murmullo laminar real de agua al accionar las manillas.
