using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace iCLOM.MixVR
{
    /// <summary>
    /// Gestor central de seguridad, entorno de ejecución y presupuesto de 60 FPS para Mix VR iCLOM.
    /// Carga variables de configuración (como endpoints de catálogo Supabase o claves opcionales)
    /// dinámicamente en memoria sin almacenar jamás tokens ni credenciales hardcodeadas en el código fuente.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    public class SecureEnvironmentConfig : MonoBehaviour
    {
        public static SecureEnvironmentConfig Instance { get; private set; }

        [Header("Rendimiento Estricto Móvil (iOS / Android)")]
        [Tooltip("Tasa de fotogramas objetivo estricta para AR y UI fluida.")]
        [SerializeField] private int targetFrameRate = 60;

        [Tooltip("Impide que la pantalla se apague mientras el usuario inspecciona su cocina en AR.")]
        [SerializeField] private bool preventScreenSleep = true;

        [Header("Carga Segura de Variables de Entorno (.env)")]
        [Tooltip("En Unity Editor busca el archivo .env en el directorio padre del repositorio (sin empaquetarlo en la build).")]
        [SerializeField] private string editorRelativeEnvPath = "../.env";

        [Tooltip("Nombre opcional de archivo de configuración local en Application.persistentDataPath para pruebas en dispositivo.")]
        [SerializeField] private string persistentConfigFileName = "iclom_runtime.env";

        // Diccionario en memoria volátil (nunca serializado en escenas ni prefabs)
        private readonly Dictionary<string, string> _runtimeVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool IsInitialized { get; private set; }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            ConfigureMobilePerformance();
            LoadRuntimeEnvironmentSafely();
            IsInitialized = true;
        }

        /// <summary>
        /// Fija el pipeline de renderizado móvil a 60 FPS constantes y evita throttling innecesario.
        /// </summary>
        private void ConfigureMobilePerformance()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = targetFrameRate;

            if (preventScreenSleep)
            {
                Screen.sleepTimeout = SleepTimeout.NeverSleep;
            }
        }

        /// <summary>
        /// Carga variables de entorno desde variables del sistema operativo, archivo seguro en persistentDataPath
        /// o directorio padre en el Editor, sin imprimir valores sensibles en consola.
        /// </summary>
        private void LoadRuntimeEnvironmentSafely()
        {
            _runtimeVariables.Clear();

#if UNITY_EDITOR
            // En Editor leemos desde ../ (E:\ANTIGRAVITY\iCLOM\.env) fuera del repositorio Git si existe
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (!string.IsNullOrEmpty(projectRoot))
            {
                string candidateEnv = Path.GetFullPath(Path.Combine(projectRoot, editorRelativeEnvPath));
                if (File.Exists(candidateEnv))
                {
                    ParseEnvFileIntoMemory(candidateEnv);
                }
            }
#endif

            // En dispositivo móvil (iOS/Android), soporte opcional para inyección segura en sandbox privado de la app
            if (!string.IsNullOrEmpty(persistentConfigFileName))
            {
                string sandboxEnvPath = Path.Combine(Application.persistentDataPath, persistentConfigFileName);
                if (File.Exists(sandboxEnvPath))
                {
                    ParseEnvFileIntoMemory(sandboxEnvPath);
                }
            }
        }

        /// <summary>
        /// Parsea un archivo .env estándar clave=valor en memoria RAM sin exponer secretos en logs.
        /// </summary>
        private void ParseEnvFileIntoMemory(string fullPath)
        {
            try
            {
                string[] lines = File.ReadAllLines(fullPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    int separatorIndex = line.IndexOf('=');
                    if (separatorIndex <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, separatorIndex).Trim();
                    string value = line.Substring(separatorIndex + 1).Trim();

                    // Limpieza de comillas envolventes opcionales
                    if (value.Length >= 2 &&
                        ((value[0] == '"' && value[value.Length - 1] == '"') ||
                         (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    {
                        value = value.Substring(1, value.Length - 2);
                    }

                    if (!string.IsNullOrEmpty(key))
                    {
                        _runtimeVariables[key] = value;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SecureEnvironmentConfig] No se pudo leer archivo de configuración externo ({ex.GetType().Name}).");
            }
        }

        /// <summary>
        /// Obtiene de forma segura una variable de configuración (ej. SUPABASE_NNN_PROXY_URL) en tiempo de ejecución.
        /// Prioriza memoria cargada y recurre a Environment.GetEnvironmentVariable si no está presente.
        /// </summary>
        public bool TryGetVariable(string key, out string value)
        {
            if (string.IsNullOrEmpty(key))
            {
                value = null;
                return false;
            }

            if (_runtimeVariables.TryGetValue(key, out value) && !string.IsNullOrEmpty(value))
            {
                return true;
            }

            string envValue = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(envValue))
            {
                value = envValue;
                return true;
            }

            value = null;
            return false;
        }

        /// <summary>
        /// Permite inyectar en tiempo de ejecución un token efímero (p. ej. tras autenticación OAuth / Keychain nativo).
        /// </summary>
        public void SetEphemeralVariable(string key, string value)
        {
            if (!string.IsNullOrEmpty(key))
            {
                _runtimeVariables[key] = value ?? string.Empty;
            }
        }
    }
}
