using UnityEngine;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Adaptador automático de Screen.safeArea para el contenedor UI flotante en iOS (Dynamic Island / Home Indicator)
    /// y Android (cutouts / barra de gestos), manteniendo la cámara AR 100% Edge-to-Edge a pantalla completa.
    /// Cero alocaciones de memoria en Update(): solo recalcula anclas cuando cambian las dimensiones o la orientación.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    [ExecuteAlways]
    public class SafeAreaFitter : MonoBehaviour
    {
        [Header("Bordes Seguros a Respetar")]
        [Tooltip("Respetar margen inferior seguro (imprescindible para la píldora flotante en el pie de pantalla).")]
        [SerializeField] private bool conformBottom = true;

        [Tooltip("Desactivado por defecto para permitir vista Edge-to-Edge pura sin cabeceras superiores.")]
        [SerializeField] private bool conformTop = false;

        [Tooltip("Respetar márgenes laterales en modo apaisado o pantallas curvas.")]
        [SerializeField] private bool conformLeft = true;

        [SerializeField] private bool conformRight = true;

        [Header("Respiro Visual Flotante")]
        [Tooltip("Margen adicional inferior en píxeles por encima del indicador nativo del sistema.")]
        [SerializeField] private float extraBottomPaddingPixels = 16f;

        private RectTransform _rectTransform;
        private Rect _lastSafeArea = Rect.zero;
        private int _lastScreenWidth = -1;
        private int _lastScreenHeight = -1;
        private ScreenOrientation _lastOrientation = ScreenOrientation.AutoRotation;

        private void Awake()
        {
            _rectTransform = GetComponent<RectTransform>();
            ApplySafeAreaIfNeeded(true);
        }

        private void OnEnable()
        {
            if (_rectTransform == null)
            {
                _rectTransform = GetComponent<RectTransform>();
            }
            ApplySafeAreaIfNeeded(true);
        }

        private void Update()
        {
            ApplySafeAreaIfNeeded(false);
        }

        private void ApplySafeAreaIfNeeded(bool force)
        {
            int width = Screen.width;
            int height = Screen.height;
            if (width <= 0 || height <= 0 || _rectTransform == null)
            {
                return;
            }

            Rect safeArea = Screen.safeArea;
            ScreenOrientation orientation = Screen.orientation;

            if (!force &&
                safeArea == _lastSafeArea &&
                width == _lastScreenWidth &&
                height == _lastScreenHeight &&
                orientation == _lastOrientation)
            {
                return;
            }

            _lastSafeArea = safeArea;
            _lastScreenWidth = width;
            _lastScreenHeight = height;
            _lastOrientation = orientation;

            float xMin = conformLeft ? safeArea.xMin : 0f;
            float xMax = conformRight ? safeArea.xMax : width;
            float yMin = conformBottom ? (safeArea.yMin + extraBottomPaddingPixels) : 0f;
            float yMax = conformTop ? safeArea.yMax : height;

            Vector2 anchorMin = new Vector2(
                Mathf.Clamp01(xMin / width),
                Mathf.Clamp01(yMin / height));

            Vector2 anchorMax = new Vector2(
                Mathf.Clamp01(xMax / width),
                Mathf.Clamp01(yMax / height));

            _rectTransform.anchorMin = anchorMin;
            _rectTransform.anchorMax = anchorMax;
            _rectTransform.offsetMin = Vector2.zero;
            _rectTransform.offsetMax = Vector2.zero;
        }
    }
}
