#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    // 台词按素材编号区分；播放仍使用对应的音频节点，而不是把素材编号当作 EventID。
    // 只在主线程访问；实际回调的数据由 ActionVoicePlayback 复制后在 Tick 中传入。
    internal static class RefereeMediaCatalog {
        internal readonly struct Line {
            internal readonly int ConfigId;
            internal readonly uint EventId;
            internal readonly uint AudioNodeId;
            internal readonly uint MediaId;

            internal Line(int configId, uint eventId, uint audioNodeId, uint mediaId) {
                ConfigId = configId;
                EventId = eventId;
                AudioNodeId = audioNodeId;
                MediaId = mediaId;
            }

            internal string TranslationKey(string eventName) => "voice.star_companion.referee_amy." +
                eventName + "." + MediaId.ToString(CultureInfo.InvariantCulture);

            internal string LegacyTranslationKey => "voice.starcompanion.Monster1061." +
                ConfigId.ToString(CultureInfo.InvariantCulture) + "." + MediaId.ToString(CultureInfo.InvariantCulture);
        }

        private const int MaxRecords = 4096;
        private static readonly List<Line> Records = new List<Line>();
        private static bool _loaded;
        private static int _revision;
        internal static int Revision {
            get {
                EnsureLoaded();
                return _revision;
            }
        }

        internal static IEnumerable<int> ConfigIds() {
            EnsureLoaded();
            foreach (Line line in Records) {
                yield return line.ConfigId;
            }
        }

        internal static List<Line> GetLines(int configId, uint eventId) {
            EnsureLoaded();
            var unique = new Dictionary<uint, Line>();
            foreach (Line line in Records) {
                if (line.ConfigId != configId || line.EventId != eventId) continue;
                if (!unique.TryGetValue(line.MediaId, out Line previous) ||
                    (!CanSelect(previous) && CanSelect(line)) ||
                    (previous.AudioNodeId == 0u && line.AudioNodeId != 0u)) {
                    unique[line.MediaId] = line;
                }
            }
            var result = new List<Line>(unique.Values);
            result.Sort((a, b) => a.MediaId.CompareTo(b.MediaId));
            return result;
        }

        internal static bool CanSelect(Line line) {
            if (line.MediaId == 0u || line.AudioNodeId == 0u) return false;
            EnsureLoaded();
            bool found = false;
            foreach (Line known in Records) {
                if (known.AudioNodeId != line.AudioNodeId) continue;
                // 同一个节点已知能返回多个素材时，不能靠节点保证精确选择。
                if (known.MediaId != line.MediaId) return false;
                if (known.ConfigId == line.ConfigId && known.EventId == line.EventId) found = true;
            }
            return found;
        }

        internal static bool Observe(Line line, string eventName, bool log) {
            EnsureLoaded();
            if (!Add(line)) return false;
            if (log) {
                try {
                    var item = new Dictionary<string, object> {
                        { "config_id", line.ConfigId }, { "event_id", (double)line.EventId },
                        { "audio_node_id", (double)line.AudioNodeId }, { "media_id", (double)line.MediaId }
                    };
                    SdkLog.Info("StarCompanion", "裁判语音素材名单条目：" + CesiumJson.SerializePretty(item));
                    SdkLog.Info("StarCompanion", "裁判台词本地化键：" + line.TranslationKey(eventName));
                } catch (Exception) { /* 诊断输出失败不影响已收集素材。 */ }
            }
            return true;
        }

        private static bool Add(Line line) {
            if (line.ConfigId <= 0 || line.EventId == 0u || line.MediaId == 0u || Records.Count >= MaxRecords) return false;
            foreach (Line previous in Records) {
                if (previous.ConfigId == line.ConfigId && previous.EventId == line.EventId &&
                    previous.MediaId == line.MediaId && previous.AudioNodeId == line.AudioNodeId) return false;
            }
            Records.Add(line);
            _revision++;
            return true;
        }

        private static bool ReadUInt(Dictionary<string, object> item, string key, out uint value) {
            value = 0u;
            if (!item.TryGetValue(key, out object raw) || !(raw is double number) ||
                double.IsNaN(number) || number < 0 || number > uint.MaxValue || number != Math.Floor(number)) return false;
            value = (uint)number;
            return true;
        }

        private static void EnsureLoaded() {
            if (_loaded) return;
            _loaded = true;
            try {
                if (!CesiumJson.TryDeserialize(CompiledRefereeVoiceMedia.Json, out object parsed) ||
                    !(parsed is Dictionary<string, object> source)) throw new FormatException("语音名单格式错误");
                if (!source.TryGetValue("media_catalog", out object catalog)) return;
                if (!(catalog is List<object> items)) throw new FormatException("media_catalog 应为数组");
                bool invalid = false;
                foreach (object value in items) {
                    if (!(value is Dictionary<string, object> item) ||
                        !ReadUInt(item, "config_id", out uint config) || config == 0u || config > int.MaxValue ||
                        !ReadUInt(item, "event_id", out uint evt) || evt == 0u ||
                        !ReadUInt(item, "audio_node_id", out uint node) ||
                        !ReadUInt(item, "media_id", out uint media) || media == 0u) {
                        invalid = true;
                        continue;
                    }
                    Add(new Line((int)config, evt, node, media));
                }
                if (invalid) SdkLog.Warn("StarCompanion", "裁判素材名单存在无效条目，已忽略。");
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "读取裁判素材名单失败：" + ex.Message);
            }
        }
    }
}
