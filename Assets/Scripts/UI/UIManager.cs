using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Gestor de interfaz móvil Edge-to-Edge con píldora flotante inferior estilo Glassmorphism (UIBlurGlass.shader):
    /// 1) Vista 100% pantalla completa sin marcos ni barras superiores opacas.
    /// 2) Barra flotante inferior con 4 controles principales:
    ///    - [Abrir / Cerrar iCLOM]
    ///    - [Acabados Sheet V1 / V2] (despliega dos selectores circulares compactos justo encima de la barra)
    ///    - [Grifería / Agua]
    ///    - [Antes / Después] (botón destacado conectado a ComparisonManager)
    /// 3) Modo Vista Limpia: toque en el fondo limpio oculta/muestra suavemente los controles flotantes.
    /// Cero alocaciones de memoria en Update() para sostener 60 FPS constantes.
    /// </summary>
    public class UIManager : MonoBehaviour
    {
        [Header("Controladores del Dominio")]
        [SerializeField] private iCLOMInteractionController iclomController;
        [SerializeField] private ComparisonManager comparisonManager;

        [Header("Marca y Enlace Corporativo iCLOM VR (Centrado Arriba)")]
        [Tooltip("Botón flotante centrado en el borde superior (Anchor Top-Center) con Assets/Textures/iclom_logo.png.")]
        [SerializeField] private Button brandLogoButton;

        [Tooltip("URL corporativa oficial abierta al pulsar el logotipo iCLOM.")]
        [SerializeField] private string brandWebsiteUrl = "https://www.iclom.com";

        [Header("Contenedor Flotante Inferior (Glassmorphism Dock)")]
        [Tooltip("RectTransform de la píldora flotante inferior (dentro del contenedor con SafeAreaFitter).")]
        [SerializeField] private RectTransform bottomFloatingDock;

        [Tooltip("CanvasGroup del pie flotante completo para desvanecimiento suave en Modo Vista Limpia.")]
        [SerializeField] private CanvasGroup floatingHudCanvasGroup;

        [Tooltip("Imagen de fondo de la píldora inferior que utiliza un Material con el shader iCLOM/UI/UIBlurGlass.")]
        [SerializeField] private Image dockGlassBackgroundImage;

        [Header("Los 4 Botones de la Barra Flotante Inferior")]
        [Tooltip("1. Alterna entre modo cerrado continuo y modo fregadero abierto.")]
        [SerializeField] private Button openCloseButton;

        [Tooltip("2. Despliega/oculta encima de la barra los dos selectores circulares de acabado para Sheet_V1 y Sheet_V2.")]
        [SerializeField] private Button finishesToggleButton;

        [Tooltip("3. Enfoca o habilita el control táctil directo de caño (Faucet) y manillas (Crank_Left / Crank_Right).")]
        [SerializeField] private Button faucetWaterButton;

        [Tooltip("4. Botón destacado que alterna al instante entre Cocina Original (Antes) y Cocina con iCLOM (Después).")]
        [SerializeField] private Button beforeAfterButton;

        [Header("Indicadores Visuales de Estado (Sin texto dinámico en Update)")]
        [SerializeField] private Graphic openCloseIconGraphic;
        [SerializeField] private Graphic finishesIconGraphic;
        [SerializeField] private Graphic faucetWaterIconGraphic;
        [SerializeField] private Graphic beforeAfterHighlightGraphic;

        [SerializeField] private Color iconIdleColor = new Color(0.92f, 0.94f, 0.97f, 0.86f);
        [SerializeField] private Color iconActiveAccentColor = new Color(0.38f, 0.84f, 1.00f, 1.00f);
        [SerializeField] private Color beforeAfterActiveColor = new Color(1.00f, 0.78f, 0.32f, 1.00f);

        [Header("Selectores Circulares Independientes (Sheet_V1 y Sheet_V2)")]
        [Tooltip("Panel flotante situado justo encima del dock inferior (sin tapar nunca el centro de la pantalla).")]
        [SerializeField] private RectTransform finishesPopupPanel;

        [Tooltip("CanvasGroup del panel desplegable de selectores circulares.")]
        [SerializeField] private CanvasGroup finishesPopupCanvasGroup;

        [Tooltip("Contenedor circular izquierdo para las muestras de color/material de Sheet_V1.")]
        [SerializeField] private RectTransform sheetV1CircularSelectorRoot;

        [Tooltip("Contenedor circular derecho para las muestras de color/material de Sheet_V2.")]
        [SerializeField] private RectTransform sheetV2CircularSelectorRoot;

        [Tooltip("Botones circulares preasignados para Sheet_V1 (si está vacío, se generan automáticamente al inicio).")]
        [SerializeField] private Button[] sheetV1PresetButtons;

        [Tooltip("Botones circulares preasignados para Sheet_V2 (si está vacío, se generan automáticamente al inicio).")]
        [SerializeField] private Button[] sheetV2PresetButtons;

        [Tooltip("Sprite circular vectorial opcional para las muestras generadas automáticamente.")]
        [SerializeField] private Sprite circularSwatchSprite;

        [Tooltip("Radio en píxeles de la corona circular de muestras para Sheet_V1 y Sheet_V2.")]
        [SerializeField] private float circularSelectorRadiusPx = 54f;

        [Tooltip("Tamaño en píxeles de cada botón circular de material.")]
        [SerializeField] private float swatchDiameterPx = 34f;

        [Header("Animación Fluida 60 FPS (Modo Vista Limpia y Submenús)")]
        [Tooltip("Duración de transición suave al ocultar/mostrar la barra flotante.")]
        [SerializeField] private float cleanViewFadeSmoothTime = 0.18f;

        [Tooltip("Desplazamiento vertical en píxeles al deslizar la píldora flotante fuera de vista.")]
        [SerializeField] private float cleanViewSlideOffsetPx = 42f;

        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");

        private Material _runtimeDockGlassMaterial;
        private Vector2 _dockVisibleAnchoredPos;
        private bool _isCleanViewHidden;
        private bool _isFinishesPopupOpen;

        private float _currentHudAlpha = 1f;
        private float _hudAlphaVelocity;
        private float _currentPopupAlpha;
        private float _popupAlphaVelocity;

        private int _selectedSheetV1Index;
        private int _selectedSheetV2Index;

        // Seguimiento táctil de respaldo cuando iCLOM está oculto en modo "Antes (Cocina Original)"
        private float _fallbackTapStartTime;
        private Vector2 _fallbackTapStartPos;
        private bool _fallbackStartedOverUI;

        private void Awake()
        {
            ConfigureEdgeToEdgeFullScreen();
            EnsureBrandLogoTopCentered();

            if (bottomFloatingDock != null)
            {
                _dockVisibleAnchoredPos = bottomFloatingDock.anchoredPosition;
            }

            SetupGlassMaterialAspectRatio();
            SetupFinishesCircularSelectors();
            BindButtonCallbacks();
            RefreshButtonVisualStates();
        }

        private void OnEnable()
        {
            if (iclomController != null)
            {
                iclomController.OnBackgroundCleanTap += ToggleCleanViewMode;
                iclomController.OnOpenStateChanged += HandleOpenStateChanged;
            }

            if (comparisonManager != null)
            {
                comparisonManager.OnComparisonStateChanged += HandleComparisonStateChanged;
            }
        }

        private void OnDisable()
        {
            if (iclomController != null)
            {
                iclomController.OnBackgroundCleanTap -= ToggleCleanViewMode;
                iclomController.OnOpenStateChanged -= HandleOpenStateChanged;
            }

            if (comparisonManager != null)
            {
                comparisonManager.OnComparisonStateChanged -= HandleComparisonStateChanged;
            }
        }

        private void OnDestroy()
        {
            if (_runtimeDockGlassMaterial != null)
            {
                Destroy(_runtimeDockGlassMaterial);
            }
        }

        /// <summary>
        /// Garantiza que el botón del logotipo iCLOM VR quede anclado exactamente en el centro superior (Top-Center).
        /// </summary>
        private void EnsureBrandLogoTopCentered()
        {
            if (brandLogoButton == null)
            {
                return;
            }

            RectTransform rt = brandLogoButton.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(0.5f, 1.0f);
                rt.anchorMax = new Vector2(0.5f, 1.0f);
                rt.pivot = new Vector2(0.5f, 1.0f);
                rt.anchoredPosition = new Vector2(0f, -28f);
            }
        }

        /// <summary>
        /// Garantiza visualización 100% Edge-to-Edge de la cámara AR sin marcos superiores opacos.
        /// </summary>
        private static void ConfigureEdgeToEdgeFullScreen()
        {
            Screen.fullScreen = true;
        }

        /// <summary>
        /// Ajusta la relación de aspecto real de la píldora en UIBlurGlass.shader para esquinas SDF perfectamente circulares.
        /// </summary>
        private void SetupGlassMaterialAspectRatio()
        {
            if (dockGlassBackgroundImage == null || dockGlassBackgroundImage.material == null)
            {
                return;
            }

            _runtimeDockGlassMaterial = new Material(dockGlassBackgroundImage.material)
            {
                name = "M_UIBlurGlass_DockInstance"
            };
            dockGlassBackgroundImage.material = _runtimeDockGlassMaterial;

            Rect rect = dockGlassBackgroundImage.rectTransform.rect;
            if (rect.height > 1f)
            {
                _runtimeDockGlassMaterial.SetFloat(PropAspectRatio, rect.width / rect.height);
            }
        }

        private void BindButtonCallbacks()
        {
            if (brandLogoButton != null)
            {
                brandLogoButton.onClick.AddListener(OnBrandLogoClicked);
            }

            if (openCloseButton != null)
            {
                openCloseButton.onClick.AddListener(OnOpenCloseClicked);
            }

            if (finishesToggleButton != null)
            {
                finishesToggleButton.onClick.AddListener(OnFinishesToggleClicked);
            }

            if (faucetWaterButton != null)
            {
                faucetWaterButton.onClick.AddListener(OnFaucetWaterClicked);
            }

            if (beforeAfterButton != null)
            {
                beforeAfterButton.onClick.AddListener(OnBeforeAfterClicked);
            }
        }

        /// <summary>
        /// Configura los dos selectores circulares de color/material para Sheet_V1 y Sheet_V2 justo encima del dock.
        /// Se ejecuta una sola vez al inicio para mantener 0 alocaciones durante el bucle de juego.
        /// </summary>
        private void SetupFinishesCircularSelectors()
        {
            if (finishesPopupCanvasGroup != null)
            {
                finishesPopupCanvasGroup.alpha = 0f;
                finishesPopupCanvasGroup.interactable = false;
                finishesPopupCanvasGroup.blocksRaycasts = false;
            }

            if (iclomController == null || iclomController.FinishPresets == null || iclomController.FinishPresets.Length == 0)
            {
                return;
            }

            SheetFinishPreset[] presets = iclomController.FinishPresets;

            // Selector circular 1: Sheet_V1
            if (sheetV1PresetButtons != null && sheetV1PresetButtons.Length > 0)
            {
                BindExistingSwatchButtons(sheetV1PresetButtons, presets, true);
            }
            else if (sheetV1CircularSelectorRoot != null)
            {
                sheetV1PresetButtons = BuildCircularSwatchRing(sheetV1CircularSelectorRoot, presets, true);
            }

            // Selector circular 2: Sheet_V2
            if (sheetV2PresetButtons != null && sheetV2PresetButtons.Length > 0)
            {
                BindExistingSwatchButtons(sheetV2PresetButtons, presets, false);
            }
            else if (sheetV2CircularSelectorRoot != null)
            {
                sheetV2PresetButtons = BuildCircularSwatchRing(sheetV2CircularSelectorRoot, presets, false);
            }
        }

        private void BindExistingSwatchButtons(Button[] buttons, SheetFinishPreset[] presets, bool isSheetV1)
        {
            int count = Mathf.Min(buttons.Length, presets.Length);
            for (int i = 0; i < count; i++)
            {
                Button btn = buttons[i];
                if (btn == null)
                {
                    continue;
                }

                if (btn.targetGraphic != null)
                {
                    btn.targetGraphic.color = presets[i].albedoColor;
                }

                int capturedIndex = i;
                if (isSheetV1)
                {
                    btn.onClick.AddListener(() => SelectSheetV1Finish(capturedIndex));
                }
                else
                {
                    btn.onClick.AddListener(() => SelectSheetV2Finish(capturedIndex));
                }
            }
        }

        /// <summary>
        /// Construye en Awake() una corona circular minimalista de muestras de material PBR sin tapar la vista central.
        /// </summary>
        private Button[] BuildCircularSwatchRing(RectTransform ringRoot, SheetFinishPreset[] presets, bool isSheetV1)
        {
            int count = presets.Length;
            Button[] created = new Button[count];

            for (int i = 0; i < count; i++)
            {
                float angleRad = (i / (float)count) * Mathf.PI * 2f + (Mathf.PI * 0.5f);
                Vector2 radialPos = new Vector2(
                    Mathf.Cos(angleRad) * circularSelectorRadiusPx,
                    Mathf.Sin(angleRad) * circularSelectorRadiusPx);

                GameObject swatchObj = new GameObject(isSheetV1 ? $"Swatch_V1_{i}" : $"Swatch_V2_{i}");
                RectTransform rt = swatchObj.AddComponent<RectTransform>();
                rt.SetParent(ringRoot, false);
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(swatchDiameterPx, swatchDiameterPx);
                rt.anchoredPosition = radialPos;

                Image img = swatchObj.AddComponent<Image>();
                if (circularSwatchSprite != null)
                {
                    img.sprite = circularSwatchSprite;
                }
                img.color = presets[i].albedoColor;

                Button btn = swatchObj.AddComponent<Button>();
                btn.targetGraphic = img;

                int capturedIndex = i;
                if (isSheetV1)
                {
                    btn.onClick.AddListener(() => SelectSheetV1Finish(capturedIndex));
                }
                else
                {
                    btn.onClick.AddListener(() => SelectSheetV2Finish(capturedIndex));
                }

                created[i] = btn;
            }

            return created;
        }

        private void Update()
        {
            // Si el modelo aún no se ha posado o está oculto en modo "Antes (Cocina Original)",
            // gestionamos aquí el toque de fondo para que el Modo Vista Limpia funcione en cualquier estado.
            bool modelHandlesBackgroundTap = iclomController != null &&
                                             iclomController.IsPlacedOnCountertop &&
                                             (comparisonManager == null || comparisonManager.IsShowingICLOM);

            if (!modelHandlesBackgroundTap)
            {
                DetectFallbackCleanBackgroundTapZeroAlloc();
            }

            AnimateHudAndPopupsZeroAlloc();
        }

        /// <summary>
        /// Animación por interpolación amortiguada de CanvasGroup y posición sin corrutinas ni alocaciones.
        /// </summary>
        private void AnimateHudAndPopupsZeroAlloc()
        {
            float targetHudAlpha = _isCleanViewHidden ? 0f : 1f;
            _currentHudAlpha = Mathf.SmoothDamp(_currentHudAlpha, targetHudAlpha, ref _hudAlphaVelocity, cleanViewFadeSmoothTime, Mathf.Infinity, Time.unscaledDeltaTime);

            if (floatingHudCanvasGroup != null)
            {
                floatingHudCanvasGroup.alpha = _currentHudAlpha;
                bool hudInteractive = !_isCleanViewHidden && _currentHudAlpha > 0.5f;
                floatingHudCanvasGroup.interactable = hudInteractive;
                floatingHudCanvasGroup.blocksRaycasts = hudInteractive;
            }

            if (bottomFloatingDock != null)
            {
                float slideFactor = 1f - _currentHudAlpha;
                bottomFloatingDock.anchoredPosition = new Vector2(
                    _dockVisibleAnchoredPos.x,
                    _dockVisibleAnchoredPos.y - slideFactor * cleanViewSlideOffsetPx);
            }

            float targetPopupAlpha = (!_isCleanViewHidden && _isFinishesPopupOpen) ? 1f : 0f;
            _currentPopupAlpha = Mathf.SmoothDamp(_currentPopupAlpha, targetPopupAlpha, ref _popupAlphaVelocity, 0.14f, Mathf.Infinity, Time.unscaledDeltaTime);

            if (finishesPopupCanvasGroup != null)
            {
                finishesPopupCanvasGroup.alpha = _currentPopupAlpha;
                bool popupInteractive = !_isCleanViewHidden && _isFinishesPopupOpen && _currentPopupAlpha > 0.6f;
                finishesPopupCanvasGroup.interactable = popupInteractive;
                finishesPopupCanvasGroup.blocksRaycasts = popupInteractive;
            }

            if (finishesPopupPanel != null)
            {
                float scale = Mathf.Lerp(0.90f, 1.0f, _currentPopupAlpha);
                finishesPopupPanel.localScale = new Vector3(scale, scale, 1f);
            }
        }

        private void DetectFallbackCleanBackgroundTapZeroAlloc()
        {
            Touchscreen ts = Touchscreen.current;
            if (ts != null && ts.primaryTouch != null)
            {
                var touch = ts.primaryTouch;
                UnityEngine.InputSystem.TouchPhase phase = touch.phase.ReadValue();
                Vector2 pos = touch.position.ReadValue();

                if (phase == UnityEngine.InputSystem.TouchPhase.Began)
                {
                    _fallbackTapStartTime = Time.unscaledTime;
                    _fallbackTapStartPos = pos;
                    _fallbackStartedOverUI = EventSystem.current != null &&
                                             EventSystem.current.IsPointerOverGameObject(touch.touchId.ReadValue());
                }
                else if (phase == UnityEngine.InputSystem.TouchPhase.Ended && _fallbackTapStartTime > 0f)
                {
                    if (!_fallbackStartedOverUI &&
                        (Time.unscaledTime - _fallbackTapStartTime) < 0.30f &&
                        Vector2.Distance(pos, _fallbackTapStartPos) < 24f)
                    {
                        ToggleCleanViewMode();
                    }
                    _fallbackTapStartTime = 0f;
                }
                return;
            }

            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.wasPressedThisFrame)
                {
                    _fallbackTapStartTime = Time.unscaledTime;
                    _fallbackTapStartPos = mouse.position.ReadValue();
                    _fallbackStartedOverUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
                }
                else if (mouse.leftButton.wasReleasedThisFrame && _fallbackTapStartTime > 0f)
                {
                    Vector2 pos = mouse.position.ReadValue();
                    if (!_fallbackStartedOverUI &&
                        (Time.unscaledTime - _fallbackTapStartTime) < 0.30f &&
                        Vector2.Distance(pos, _fallbackTapStartPos) < 24f)
                    {
                        ToggleCleanViewMode();
                    }
                    _fallbackTapStartTime = 0f;
                }
            }
        }

        // ==============================================================================
        // ACCIONES DE LOS 4 BOTONES FLOTANTES Y MODO VISTA LIMPIA
        // ==============================================================================

        /// <summary>
        /// Redirige al navegador externo hacia la web oficial www.iclom.com al pulsar el logotipo.
        /// </summary>
        public void OnBrandLogoClicked()
        {
            if (!string.IsNullOrEmpty(brandWebsiteUrl))
            {
                Application.OpenURL(brandWebsiteUrl);
            }
        }

        /// <summary>
        /// Botón 1: [Abrir / Cerrar iCLOM]
        /// </summary>
        public void OnOpenCloseClicked()
        {
            if (iclomController == null)
            {
                return;
            }

            EnsureShowingAfterView();
            iclomController.ToggleOpenClose();
            RefreshButtonVisualStates();
        }

        /// <summary>
        /// Botón 2: [Acabados Sheet V1 / V2]
        /// </summary>
        public void OnFinishesToggleClicked()
        {
            EnsureShowingAfterView();
            _isFinishesPopupOpen = !_isFinishesPopupOpen;
            RefreshButtonVisualStates();
        }

        /// <summary>
        /// Botón 3: [Grifería / Agua]
        /// </summary>
        public void OnFaucetWaterClicked()
        {
            if (iclomController == null)
            {
                return;
            }

            EnsureShowingAfterView();
            _isFinishesPopupOpen = false;

            iCLOMInteractionController.InteractionFocusMode nextMode =
                iclomController.CurrentFocusMode == iCLOMInteractionController.InteractionFocusMode.FaucetAndWater
                    ? iCLOMInteractionController.InteractionFocusMode.PlacementAndSheets
                    : iCLOMInteractionController.InteractionFocusMode.FaucetAndWater;

            iclomController.SetInteractionFocusMode(nextMode);
            RefreshButtonVisualStates();
        }

        /// <summary>
        /// Botón 4: [Antes / Después]
        /// </summary>
        public void OnBeforeAfterClicked()
        {
            if (comparisonManager == null)
            {
                return;
            }

            _isFinishesPopupOpen = false;
            comparisonManager.ToggleBeforeAfter();
            RefreshButtonVisualStates();
        }

        public void SelectSheetV1Finish(int presetIndex)
        {
            _selectedSheetV1Index = presetIndex;
            if (iclomController != null)
            {
                iclomController.ApplyFinishToSheetV1(presetIndex);
            }
            UpdateSwatchRingScaleHighlight(sheetV1PresetButtons, _selectedSheetV1Index);
        }

        public void SelectSheetV2Finish(int presetIndex)
        {
            _selectedSheetV2Index = presetIndex;
            if (iclomController != null)
            {
                iclomController.ApplyFinishToSheetV2(presetIndex);
            }
            UpdateSwatchRingScaleHighlight(sheetV2PresetButtons, _selectedSheetV2Index);
        }

        private static void UpdateSwatchRingScaleHighlight(Button[] buttons, int activeIndex)
        {
            if (buttons == null)
            {
                return;
            }

            for (int i = 0; i < buttons.Length; i++)
            {
                if (buttons[i] != null)
                {
                    float s = (i == activeIndex) ? 1.24f : 1.0f;
                    buttons[i].transform.localScale = new Vector3(s, s, 1f);
                }
            }
        }

        /// <summary>
        /// Alterna el Modo Vista Limpia al tocar el fondo de la pantalla (fuera de botones y del modelo 3D).
        /// </summary>
        public void ToggleCleanViewMode()
        {
            _isCleanViewHidden = !_isCleanViewHidden;
            if (_isCleanViewHidden)
            {
                _isFinishesPopupOpen = false;
            }
        }

        private void EnsureShowingAfterView()
        {
            if (comparisonManager != null && !comparisonManager.IsShowingICLOM)
            {
                comparisonManager.SetViewState(ComparisonManager.KitchenViewState.WithICLOM);
            }
        }

        private void HandleOpenStateChanged(bool isOpen)
        {
            RefreshButtonVisualStates();
        }

        private void HandleComparisonStateChanged(ComparisonManager.KitchenViewState state)
        {
            RefreshButtonVisualStates();
        }

        private void RefreshButtonVisualStates()
        {
            if (openCloseIconGraphic != null && iclomController != null)
            {
                openCloseIconGraphic.color = iclomController.IsOpen ? iconActiveAccentColor : iconIdleColor;
            }

            if (finishesIconGraphic != null)
            {
                finishesIconGraphic.color = _isFinishesPopupOpen ? iconActiveAccentColor : iconIdleColor;
            }

            if (faucetWaterIconGraphic != null && iclomController != null)
            {
                bool faucetFocused = iclomController.CurrentFocusMode == iCLOMInteractionController.InteractionFocusMode.FaucetAndWater;
                faucetWaterIconGraphic.color = faucetFocused ? iconActiveAccentColor : iconIdleColor;
            }

            if (beforeAfterHighlightGraphic != null && comparisonManager != null)
            {
                beforeAfterHighlightGraphic.color = comparisonManager.IsShowingICLOM
                    ? iconIdleColor
                    : beforeAfterActiveColor;
            }
        }
    }
}
