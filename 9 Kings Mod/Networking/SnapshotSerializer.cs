using System;
using Gameplay;
using Il2CppInterop.Runtime;
using MultiplayerSystems;
using Newtonsoft.Json;

namespace _9_Kings_Mod.Networking
{
    /// <summary>
    /// Captures, serializes, deserializes, and validates Gameplay.GameSnapshot
    /// using 9 Kings' own unstripped Newtonsoft.Json overloads and Multiplayer serializer settings.
    /// </summary>
    public static class SnapshotSerializer
    {
        private static JsonSerializerSettings GetSettings()
        {
            return Multiplayer.m_SerializerSettings;
        }

        public static bool TryCaptureAndSerialize(out GameSnapshot snapshot, out string json, out string error)
        {
            snapshot = null;
            json = null;
            error = null;

            try
            {
                if (Core.Wave.Instance == null || Core.Wave.Data == null)
                {
                    error = "Not currently in an active gameplay run (Core.Wave.Instance/Data is null).";
                    return false;
                }

                snapshot = GameSnapshot.CaptureSnapshot();
                if (snapshot == null)
                {
                    error = "GameSnapshot.CaptureSnapshot() returned null.";
                    return false;
                }

                json = Serialize(snapshot);
                if (string.IsNullOrEmpty(json))
                {
                    error = "Serialized snapshot JSON was empty.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = $"Capture/Serialize failed: {ex.GetType().Name}: {ex.Message}";
                Plugin.Log?.LogError($"[SnapshotSerializer] {ex}");
                return false;
            }
        }

        public static string Serialize(GameSnapshot snapshot)
        {
            if (snapshot == null) return string.Empty;
            var settings = GetSettings();
            return settings != null
                ? JsonConvert.SerializeObject(snapshot, settings)
                : JsonConvert.SerializeObject(snapshot);
        }

        public static bool TryDeserializeAndValidate(string json, out GameSnapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Snapshot JSON is empty.";
                return false;
            }

            try
            {
                var settings = GetSettings();
                var il2cppType = Il2CppType.Of<GameSnapshot>();
                var boxed = JsonConvert.DeserializeObject(json, il2cppType, settings);
                snapshot = boxed?.TryCast<GameSnapshot>();

                if (snapshot == null)
                {
                    error = "JsonConvert.DeserializeObject returned null or could not cast to GameSnapshot.";
                    return false;
                }

                bool dataValid = GameSnapshotFiles.TryValidateSnapshotData(snapshot, out string validationError);
                bool hasRequired = MultiplayerGameSnapshots.HasRequiredSnapshotData(snapshot);

                if (!dataValid)
                {
                    error = $"TryValidateSnapshotData failed: {validationError}";
                    return false;
                }

                if (!hasRequired)
                {
                    error = "MultiplayerGameSnapshots.HasRequiredSnapshotData returned false.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = $"Deserialize failed: {ex.GetType().Name}: {ex.Message}";
                Plugin.Log?.LogError($"[SnapshotSerializer] {ex}");
                return false;
            }
        }

        public static string DescribeSnapshot(GameSnapshot snapshot)
        {
            if (snapshot == null) return "<null>";
            int wave = snapshot.WaveData?.WaveNumber ?? -1;
            string king = snapshot.Kings?.PlayerKing ?? "?";
            int totalAreas = snapshot.Areas?.Count ?? 0;
            int placedCount = 0;
            if (snapshot.Areas != null)
            {
                for (int i = 0; i < snapshot.Areas.Count; i++)
                {
                    var area = snapshot.Areas[i];
                    if (area != null && !string.IsNullOrEmpty(area.PlacedCardName))
                        placedCount++;
                }
            }
            return $"Year={wave}, King={king}, PlacedPlots={placedCount}/{totalAreas}";
        }
    }
}
