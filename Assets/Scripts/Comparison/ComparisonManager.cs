using System;
using UnityEngine;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Gestor del botón comparador instantáneo "Antes / Después" mediante capas de renderizado en memoria.
    /// Alterna en 0 ms entre:
    /// - Estado A (Con iCLOM): Máscara de limpieza Diminished Reality activa + modelo 3D de iCLOM interactivo y agua.
    /// - Estado B (Cocina Original): Imagen directa de la cámara con el fregadero, grifería convencional y objetos reales
    ///   del usuario en su posición exacta, sin reiniciar ARSession, sin perder el tracking ni volver a escanear.
    /// </summary>
    public class ComparisonManager : MonoBehaviour
    {
        public enum KitchenViewState
        {
            WithICLOM = 0,       // Estado A (Después: Cocina limpia + iCLOM)
            OriginalKitchen = 1  // Estado B (Antes: Cocina original directa de cámara)
        }

        [Header("Referencias del Ecosistema AR / iCLOM")]
        [Tooltip("Cámara AR principal cuya máscara de capas (cullingMask) se conmuta en memoria.")]
        [SerializeField] private Camera arCamera;

        [Tooltip("Controlador de limpieza y segmentación de encimera.")]
        [SerializeField] private ARCountertopCleaner countertopCleaner;

        [Tooltip("Generador procedural del hueco bajo encimera y canto biselado de 40 mm.")]
        [SerializeField] private CountertopCutoutGenerator cutoutGenerator;

        [Tooltip("Controlador 3D del ensamblaje iCLOM.")]
        [SerializeField] private iCLOMInteractionController iclomController;

        [Header("Capas de Renderizado en Memoria (Culling Mask)")]
        [Tooltip("Usar filtrado por Culling Mask de cámara además del conmutador de renderers/shader.")]
        [SerializeField] private bool useCameraCullingLayers = true;

        [Tooltip("Índice de capa (Layer 0..31) asignado a las superficies de limpieza Diminished Reality (0 = ignorar filtro de capa).")]
        [Range(0, 31)]
        [SerializeField] private int diminishedRealityLayerIndex = 8;

        [Tooltip("Índice de capa (Layer 0..31) asignado al producto 3D iCLOM y su simulación de agua (0 = ignorar filtro de capa).")]
        [Range(0, 31)]
        [SerializeField] private int iclomProductLayerIndex = 9;

        private int _baseCullingMask;
        public KitchenViewState CurrentState { get; private set; } = KitchenViewState.WithICLOM;
        public bool IsShowingICLOM => CurrentState == KitchenViewState.WithICLOM;

        /// <summary>
        /// Notifica a la UI cada vez que se alterna entre Estado A (Con iCLOM) y Estado B (Cocina Original).
        /// </summary>
        public event Action<KitchenViewState> OnComparisonStateChanged;

        private void Awake()
        {
            if (arCamera == null)
            {
                arCamera = Camera.main;
            }

            if (arCamera != null)
            {
                _baseCullingMask = arCamera.cullingMask;
            }
        }

        /// <summary>
        /// Alterna instantáneamente entre "Con iCLOM" (Después) y "Cocina Original" (Antes).
        /// </summary>
        public void ToggleBeforeAfter()
        {
            KitchenViewState nextState = CurrentState == KitchenViewState.WithICLOM
                ? KitchenViewState.OriginalKitchen
                : KitchenViewState.WithICLOM;

            SetViewState(nextState);
        }

        /// <summary>
        /// Activa de forma determinista el estado visual solicitado manteniendo activos todos los subsistemas de tracking AR.
        /// </summary>
        public void SetViewState(KitchenViewState targetState)
        {
            if (CurrentState == targetState)
            {
                return;
            }

            CurrentState = targetState;
            bool showAfterWithICLOM = CurrentState == KitchenViewState.WithICLOM;

            // 1. Conmutación instantánea por máscara de bits en la cámara URP (0 ms, 0 GC, ARAnchor intacto)
            if (useCameraCullingLayers && arCamera != null)
            {
                int mask = arCamera.cullingMask;
                int toggleBits = 0;

                if (diminishedRealityLayerIndex > 0)
                {
                    toggleBits |= (1 << diminishedRealityLayerIndex);
                }

                if (iclomProductLayerIndex > 0)
                {
                    toggleBits |= (1 << iclomProductLayerIndex);
                }

                if (toggleBits != 0)
                {
                    arCamera.cullingMask = showAfterWithICLOM
                        ? (mask | toggleBits)
                        : (mask & ~toggleBits);
                }
            }

            // 2. Desactivación/activación en memoria de la máscara de inpainting y de los renderers 3D
            // (funciona incluso si las capas aún están en Default Layer 0 durante pruebas rápidas)
            if (countertopCleaner != null)
            {
                countertopCleaner.SetCleaningLayerVisible(showAfterWithICLOM);
            }

            if (cutoutGenerator != null)
            {
                cutoutGenerator.SetCutoutVisibleInMemory(showAfterWithICLOM);
            }

            if (iclomController != null)
            {
                iclomController.SetProductVisibleInMemory(showAfterWithICLOM);
            }

            OnComparisonStateChanged?.Invoke(CurrentState);
        }
    }
}
