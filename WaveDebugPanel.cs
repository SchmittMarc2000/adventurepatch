using BrilliantSkies.PlayerProfiles;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// Permanent debug panel drawn on the left HUD area (where the InfoStore notifications
    /// appear) while the "DEBUG: Show spawn range panel" setting is enabled.
    /// </summary>
    public static class WaveDebugPanel
    {
        private static Texture2D _whiteTexture;
        private static GUIStyle _style;

        public static void Draw()
        {
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null || !config.showDebugPanel) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            try
            {
                if (_whiteTexture == null)
                {
                    _whiteTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    _whiteTexture.SetPixel(0, 0, Color.white);
                    _whiteTexture.Apply();
                }
                if (_style == null)
                {
                    _style = new GUIStyle();
                    _style.alignment = TextAnchor.UpperLeft;
                    _style.fontSize = 12;
                    _style.normal.textColor = Color.white;
                }

                string ranges = string.IsNullOrEmpty(SpawnWaveMode.DebugRangesText)
                    ? "ranges not calculated yet"
                    : SpawnWaveMode.DebugRangesText;
                AdventurePatchUtils.EnemyTypePreference preference = AdventurePatchUtils.GetEnemyTypePreference();
                string typeMultipliers = $"enemy type multipliers: ship {preference.Ship:F2}   flying {preference.Flying:F2}   submarine {preference.Submarine:F2}";
                string nextSpawn;
                if (!SpawnWaveMode.IsWaveActive)
                {
                    nextSpawn = "next spawn: - (wave inactive)";
                }
                else if (SpawnWaveMode.AllWaveEnemiesSpawned)
                {
                    nextSpawn = "next spawn: - (all spawned)";
                }
                else
                {
                    float countdown = SpawnWaveMode.NextSpawnCountdown;
                    if (countdown > 0.05f)
                    {
                        nextSpawn = $"next spawn: {countdown:F1}s";
                    }
                    else if (SpawnWaveMode.SpawnBlockedByEnemyCap)
                    {
                        nextSpawn = "next spawn: ready (enemy cap reached)";
                    }
                    else
                    {
                        nextSpawn = "next spawn: ready";
                    }
                }
                string nextEnemyName = SpawnWaveMode.NextEnemyName;
                float nextEnemyCost = SpawnWaveMode.NextEnemyCost;
                string nextEnemy = string.IsNullOrEmpty(nextEnemyName)
                    ? "next enemy: -"
                    : (nextEnemyCost >= 0f
                        ? $"next enemy: {nextEnemyName} cost {nextEnemyCost:F0}"
                        : $"next enemy: {nextEnemyName}");
                string[] lines =
                {
                    $"wave type: {SpawnWaveMode.WaveTypeName}   wave: {SpawnWaveMode.CurrentWave}   phase: {SpawnWaveMode.CurrentWavePhaseName}",
                    nextSpawn,
                    $"player craft cost: {SpawnWaveMode.PlayerCraftCost:F0}   effective: {SpawnWaveMode.EffectivePlayerCraftCost:F0}",
                    typeMultipliers,
                    ranges,
                    $"last spawned enemy cost: {SpawnWaveMode.LastSpawnedEnemyCost:F0}   {nextEnemy}",
                    SpawnWaveMode.DebugPhaseRangesText
                };

                const float lineHeight = 17f;
                const float padding = 6f;
                const float width = 540f;
                float height = padding * 2f + lines.Length * lineHeight;
                float x = 10f;
                float y = 10f;

                Matrix4x4 oldMatrix = GUI.matrix;
                Color oldColor = GUI.color;
                GUI.matrix = Matrix4x4.identity;
                try
                {
                    GUI.color = new Color(0f, 0f, 0f, 0.65f);
                    GUI.DrawTexture(new Rect(x, y, width, height), _whiteTexture);
                    GUI.color = oldColor;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        GUI.Label(new Rect(x + padding, y + padding + i * lineHeight, width - padding * 2f, lineHeight), lines[i], _style);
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
                // Never let the optional debug panel interfere with the HUD.
            }
        }
    }
}
