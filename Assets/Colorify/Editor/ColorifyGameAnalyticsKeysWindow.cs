using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Colorify.EditorTools
{
    // COLORIFY > Analytics > Configurar claves de GameAnalytics
    // Ventana para pegar la Game Key y la Secret Key una sola vez por ordenador. Se guardan en
    // %USERPROFILE%\KovusPride\gameanalytics.json, fuera del proyecto y de Git (el repositorio es público).
    // De ahí las lee GameAnalyticsBuildSetup al compilar para Android. La build de Google Play abre esta ventana
    // si las claves no están.
    public class ColorifyGameAnalyticsKeysWindow : EditorWindow
    {
        [Serializable]
        private class Keys { public string gameKey = ""; public string secretKey = ""; }

        public static string KeysFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "KovusPride", "gameanalytics.json");

        public static bool HasKeys()
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KP_GA_GAME_KEY")) &&
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KP_GA_SECRET_KEY")))
                return true;
            try
            {
                if (!File.Exists(KeysFile)) return false;
                var k = JsonUtility.FromJson<Keys>(File.ReadAllText(KeysFile));
                return k != null && !string.IsNullOrWhiteSpace(k.gameKey) && !string.IsNullOrWhiteSpace(k.secretKey);
            }
            catch { return false; }
        }

        private string gameKey = "", secretKey = "";

        [MenuItem("COLORIFY/Analytics/Configurar claves de GameAnalytics")]
        public static void Open()
        {
            var w = GetWindow<ColorifyGameAnalyticsKeysWindow>(true, "Claves de GameAnalytics");
            w.minSize = new Vector2(460, 190);
            try
            {
                if (File.Exists(KeysFile))
                {
                    var k = JsonUtility.FromJson<Keys>(File.ReadAllText(KeysFile));
                    if (k != null) { w.gameKey = k.gameKey; w.secretKey = k.secretKey; }
                }
            }
            catch { }
            w.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox("Pega las claves del juego Colorify (GameAnalytics > Game settings). " +
                                    "Se guardan solo en este ordenador, fuera del proyecto y de Git.", MessageType.Info);
            gameKey = EditorGUILayout.TextField("Game Key", gameKey).Trim();
            secretKey = EditorGUILayout.TextField("Secret Key", secretKey).Trim();
            GUILayout.Space(8);
            using (new EditorGUI.DisabledScope(gameKey.Length == 0 || secretKey.Length == 0))
                if (GUILayout.Button("Guardar", GUILayout.Height(30)))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(KeysFile));
                    File.WriteAllText(KeysFile, JsonUtility.ToJson(new Keys { gameKey = gameKey, secretKey = secretKey }, true));
                    Debug.Log("[GameAnalytics] Claves guardadas en " + KeysFile);
                    EditorUtility.DisplayDialog("GameAnalytics", "Claves guardadas. Las builds de Android llevarán GameAnalytics.", "Vale");
                    Close();
                }
        }
    }
}
