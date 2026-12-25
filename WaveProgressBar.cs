using BrilliantSkies.Core;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Ui.Displayer;
using HarmonyLib;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// HUD progress bar for kill quota waves, shown to players who run the mod.
    /// Players without the mod cannot draw it and keep receiving the periodic HUD notifications instead.
    ///
    /// The bar shows progress towards winning the round: the destroyed enemy material cost relative
    /// to the required destruction threshold (e.g. 13% of a 50% target displays as 26% Complete).
    ///
    /// Implemented as a Harmony postfix on the gameplay HUD's IMGUI draw method
    /// (BrilliantSkies.Ftd.Avatar.HUD.cHud.OnGuiInternal), drawing with the same IMGUI API the HUD
    /// itself uses. The host owns the wave state and broadcasts it to modded clients via
    /// AP_SyncRpc.AP_Client_ReceiveWaveProgress.
    /// </summary>
    public static class WaveProgressBar
    {
        public static bool Active { get; private set; }
        /// <summary>0..1 progress towards winning the round (100% = threshold reached).</summary>
        public static float Progress { get; private set; }
        public static int WaveNumber { get; private set; }
        /// <summary>Host-provided label (includes wave type, survival time or escalation difficulty/kills).</summary>
        public static string Detail { get; private set; } = "";

        private static int _lastBroadcastPercent = -1;
        private static int _lastBroadcastWave = -1;
        private static string _lastBroadcastDetail = "";
        private static bool _lastBroadcastActive;
        private static float _lastBroadcastTime;
        private static Texture2D _whiteTexture;
        private static GUIStyle _labelStyle;

        static WaveProgressBar()
        {
            try
            {
                GameEvents.SceneChange.RegWithEvent(Clear);
            }
            catch
            {
            }
        }

        /// <summary>Hides the bar locally (scene change / disconnect) without broadcasting.</summary>
        public static void Clear()
        {
            Active = false;
            Progress = 0f;
            WaveNumber = 0;
            Detail = "";
            _lastBroadcastActive = false;
            _lastBroadcastPercent = -1;
            _lastBroadcastWave = -1;
            _lastBroadcastDetail = "";
            WavePreDefeatScreen.Clear();
        }

        /// <summary>Host/local state update. On the server, changes are broadcast to modded clients.</summary>
        public static void SetHostState(bool active, int percentComplete, int waveNumber, string detail)
        {
            ApplyState(active, percentComplete, waveNumber, detail);
            if (!Net.IsServer) return;

            detail = detail ?? "";
            bool changed = active != _lastBroadcastActive
                || percentComplete != _lastBroadcastPercent
                || waveNumber != _lastBroadcastWave
                || detail != _lastBroadcastDetail;
            // Periodic refresh (1s) lets late joiners and missed packets converge.
            if (changed || Time.time - _lastBroadcastTime >= 1f)
            {
                _lastBroadcastActive = active;
                _lastBroadcastPercent = percentComplete;
                _lastBroadcastWave = waveNumber;
                _lastBroadcastDetail = detail;
                _lastBroadcastTime = Time.time;
                AP_SyncRpc.SendWaveProgressToClients(active, percentComplete, waveNumber, detail);
            }
        }

        /// <summary>Client side: apply the state received from the host.</summary>
        public static void ApplyFromHost(bool active, int percentComplete, int waveNumber, string detail)
        {
            if (Net.IsServer) return;
            ApplyState(active, percentComplete, waveNumber, detail);
        }

        private static void ApplyState(bool active, int percentComplete, int waveNumber, string detail)
        {
            Active = active;
            Progress = Mathf.Clamp01(percentComplete / 100f);
            WaveNumber = waveNumber;
            Detail = detail ?? "";
        }

        /// <summary>Draws the bar; called from the cHud.OnGuiInternal postfix.</summary>
        public static void DrawHud()
        {
            if (!Active) return;
            if (!GuiDisplayBase.displayGUIs) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            try
            {
                float screenWidth = Screen.width;
                float barWidth = Mathf.Min(480f, Mathf.Max(220f, screenWidth - 80f));
                float barHeight = 20f;
                float x = (screenWidth - barWidth) * 0.5f;
                // Further down than the top-centre vehicle nameplate/focus label.
                float y = Mathf.Max(140f, Mathf.Round(Screen.height * 0.2f));

                if (_whiteTexture == null)
                {
                    _whiteTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    _whiteTexture.SetPixel(0, 0, Color.white);
                    _whiteTexture.Apply();
                }
                if (_labelStyle == null)
                {
                    _labelStyle = new GUIStyle();
                    _labelStyle.alignment = TextAnchor.MiddleCenter;
                    _labelStyle.fontSize = 13;
                    _labelStyle.fontStyle = FontStyle.Bold;
                    _labelStyle.normal.textColor = Color.white;
                }

                Matrix4x4 oldMatrix = GUI.matrix;
                Color oldColor = GUI.color;
                GUI.matrix = Matrix4x4.identity;
                try
                {
                    // backdrop
                    GUI.color = new Color(0f, 0f, 0f, 0.7f);
                    GUI.DrawTexture(new Rect(x - 2f, y - 2f, barWidth + 4f, barHeight + 4f), _whiteTexture);
                    // progress towards winning the round
                    GUI.color = new Color(0.85f, 0.28f, 0.2f, 0.95f);
                    GUI.DrawTexture(new Rect(x, y, barWidth * Mathf.Clamp01(Progress), barHeight), _whiteTexture);
                    GUI.color = oldColor;

                    int percent = Mathf.FloorToInt(Progress * 100f);
                    string text = string.IsNullOrEmpty(Detail)
                        ? $"Wave {WaveNumber}: {percent}% Complete"
                        : Detail;
                    GUI.Label(new Rect(x, y - 1f, barWidth, barHeight + 2f), text, _labelStyle);
                }
                finally
                {
                    GUI.color = oldColor;
                    GUI.matrix = oldMatrix;
                }
            }
            catch
            {
                // Never let the optional HUD bar interfere with the game's HUD drawing.
            }
        }
    }

    /// <summary>Draws the kill quota progress bar and the optional debug panel after the gameplay HUD each frame.</summary>
    [HarmonyPatch(typeof(BrilliantSkies.Ftd.Avatar.HUD.cHud), "OnGuiInternal")]
    public static class HudWaveProgressBarPatch
    {
        static void Postfix()
        {
            WaveProgressBar.DrawHud();
            WaveDebugPanel.Draw();
            WavePreDefeatScreen.Draw();
        }
    }
}
