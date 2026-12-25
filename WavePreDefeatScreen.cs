using BrilliantSkies.Ui.Displayer;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// Pre-defeat overlay shown in escalating wave mode when a wave is failed (or stopped while the
    /// player craft are crippled). Offers "Try Again", which gives a free repair and restarts the
    /// same difficulty with half reward, and "Abandon".
    /// </summary>
    public static class WavePreDefeatScreen
    {
        public static bool Active { get; private set; }
        public static float Difficulty { get; private set; }
        public static bool IsEscalation { get; private set; }
        public static string Note { get; private set; } = "";

        private static Texture2D _whiteTexture;
        private static GUIStyle _titleStyle;
        private static GUIStyle _textStyle;
        private static GUIStyle _buttonStyle;
        private static float _lastActionTime = -999f;
        private static CursorLockMode _previousCursorLock;
        private static bool _previousCursorVisible;

        public static void Show(float difficulty, bool isEscalation = true, string note = "")
        {
            if (!Active)
            {
                _previousCursorLock = Cursor.lockState;
                _previousCursorVisible = Cursor.visible;
            }
            Active = true;
            Difficulty = difficulty;
            IsEscalation = isEscalation;
            Note = note ?? "";
            _lastActionTime = Time.unscaledTime;
        }

        public static void Clear()
        {
            if (Active)
            {
                Cursor.lockState = _previousCursorLock;
                Cursor.visible = _previousCursorVisible;
            }
            Active = false;
            Difficulty = 0f;
            IsEscalation = false;
            Note = "";
        }

        private static void EnsureStyles()
        {
            if (_whiteTexture == null)
            {
                _whiteTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _whiteTexture.SetPixel(0, 0, Color.white);
                _whiteTexture.Apply();
            }
            if (_titleStyle == null)
            {
                _titleStyle = new GUIStyle();
                _titleStyle.alignment = TextAnchor.MiddleCenter;
                _titleStyle.fontSize = 30;
                _titleStyle.fontStyle = FontStyle.Bold;
                _titleStyle.normal.textColor = new Color(1f, 0.35f, 0.3f, 1f);
            }
            if (_textStyle == null)
            {
                _textStyle = new GUIStyle();
                _textStyle.alignment = TextAnchor.UpperCenter;
                _textStyle.fontSize = 15;
                _textStyle.wordWrap = true;
                _textStyle.normal.textColor = Color.white;
            }
            if (_buttonStyle == null)
            {
                _buttonStyle = new GUIStyle(GUI.skin.button);
                _buttonStyle.fontSize = 17;
                _buttonStyle.fontStyle = FontStyle.Bold;
            }
        }

        public static void Draw()
        {
            if (!Active) return;
            if (!GuiDisplayBase.displayGUIs) return;
            if (Event.current == null) return;
            try
            {
                // Let the player click the buttons even while normal gameplay has the cursor locked.
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                EnsureStyles();

                float panelWidth = Mathf.Min(560f, Screen.width - 60f);
                float panelHeight = 300f;
                float x = (Screen.width - panelWidth) * 0.5f;
                float y = (Screen.height - panelHeight) * 0.5f;
                Rect panelRect = new Rect(x, y, panelWidth, panelHeight);
                Rect tryRect = new Rect(x + 60f, y + panelHeight - 78f, (panelWidth - 140f) * 0.5f, 46f);
                Rect abandonRect = new Rect(x + panelWidth * 0.5f + 10f, y + panelHeight - 78f, (panelWidth - 140f) * 0.5f, 46f);

                Matrix4x4 oldMatrix = GUI.matrix;
                Color oldColor = GUI.color;
                GUI.matrix = Matrix4x4.identity;
                try
                {
                    if (Event.current.type == EventType.Repaint)
                    {
                        GUI.color = new Color(0f, 0f, 0f, 0.6f);
                        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _whiteTexture);
                        GUI.color = new Color(0.10f, 0.10f, 0.12f, 0.97f);
                        GUI.DrawTexture(panelRect, _whiteTexture);
                        GUI.color = new Color(0.75f, 0.18f, 0.15f, 0.95f);
                        GUI.DrawTexture(new Rect(panelRect.x, panelRect.y, panelRect.width, 4f), _whiteTexture);
                        GUI.color = oldColor;

                        GUI.Label(new Rect(x + 20f, y + 18f, panelWidth - 40f, 44f), "PRE-DEFEAT", _titleStyle);
                        string message;
                        if (IsEscalation)
                        {
                            message =
                                $"Escalating difficulty {Difficulty:F0} was not beaten.\n" +
                                "Your craft lost too much firepower or health and stopped dealing damage.\n\n" +
                                "The difficulty did not increase.\n" +
                                (string.IsNullOrEmpty(Note) ? "" : Note + "\n") +
                                "Try Again gives a free repair of all allied craft and retries this difficulty\n" +
                                "with half the reward that would have been given.";
                        }
                        else
                        {
                            message =
                                "Wave Defense defeat was intercepted.\n" +
                                (string.IsNullOrEmpty(Note) ? "Your craft was restored." : Note) + "\n\n" +
                                "Try Again gives a free repair of all allied craft and restarts the wave.\n" +
                                "Abandon closes this screen without restarting the wave.";
                        }
                        GUI.Label(new Rect(x + 34f, y + 68f, panelWidth - 68f, 140f), message, _textStyle);
                    }

                    bool tryAgain = GUI.Button(tryRect, "Try Again", _buttonStyle);
                    bool abandon = GUI.Button(abandonRect, "Abandon", _buttonStyle);
                    if (tryAgain)
                    {
                        RequestTryAgain();
                    }
                    else if (abandon)
                    {
                        RequestAbandon();
                    }
                    else if (Event.current.type == EventType.KeyDown
                             && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter))
                    {
                        RequestTryAgain();
                        Event.current.Use();
                    }
                }
                finally
                {
                    GUI.color = oldColor;
                    GUI.matrix = oldMatrix;
                }
            }
            catch
            {
                // Never let the overlay interfere with the game's HUD drawing.
            }
        }

        public static void RequestTryAgain()
        {
            if (Time.unscaledTime - _lastActionTime < 0.5f) return;
            _lastActionTime = Time.unscaledTime;
            AP_SyncRpc.TriggerActivation(AP_Activation.PreDefeatTryAgain);
        }

        public static void RequestAbandon()
        {
            if (Time.unscaledTime - _lastActionTime < 0.5f) return;
            _lastActionTime = Time.unscaledTime;
            AP_SyncRpc.TriggerActivation(AP_Activation.PreDefeatAbandon);
        }
    }
}
