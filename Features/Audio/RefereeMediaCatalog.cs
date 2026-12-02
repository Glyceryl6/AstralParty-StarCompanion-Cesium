#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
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
            internal readonly string EventName;

            internal Line(int configId, uint eventId, uint audioNodeId, uint mediaId, string eventName = "") {
                ConfigId = configId;
                EventId = eventId;
                AudioNodeId = audioNodeId;
                MediaId = mediaId;
                EventName = eventName;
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
        private static string? _collectionPath;
        private static int _savedRevision = -1;
        private static bool _collectionFailed;
        private static bool _capacityWarned;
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
            if (!Valid(line)) return false;
            line = new Line(line.ConfigId, line.EventId, line.AudioNodeId, line.MediaId, eventName);
            bool added = Add(line);
            if (added && log) {
                try {
                    SdkLog.Info("StarCompanion", "裁判语音素材名单条目：" + CesiumJson.SerializePretty(ToJson(line)));
                    if (!string.IsNullOrWhiteSpace(eventName)) {
                        SdkLog.Info("StarCompanion", "裁判台词本地化键：" + line.TranslationKey(eventName));
                    }
                } catch (Exception) { /* 诊断输出失败不影响已收集素材。 */ }
            }
            // 与日志开关无关；重复回调不增加记录，也不重复写入已保存的清单。
            SaveCollection();
            return added;
        }

        private static bool Valid(Line line) => line.ConfigId > 0 && line.EventId != 0u && line.MediaId != 0u;

        private static bool SameRecord(Line a, Line b) => a.ConfigId == b.ConfigId && a.EventId == b.EventId &&
            a.MediaId == b.MediaId && a.AudioNodeId == b.AudioNodeId;

        private static bool Add(Line line) {
            if (!Valid(line)) return false;
            int index = Records.FindIndex(previous => SameRecord(previous, line));
            if (index >= 0) {
                // 旧版内嵌名单可能没有事件名称；补全元数据而不增加重复素材。
                if (string.IsNullOrWhiteSpace(Records[index].EventName) && !string.IsNullOrWhiteSpace(line.EventName)) {
                    Records[index] = line;
                    _revision++;
                }
                return false;
            }
            if (Records.Count >= MaxRecords) {
                if (!_capacityWarned) {
                    _capacityWarned = true;
                    SdkLog.Warn("StarCompanion", "裁判素材名单达到上限，已停止添加新条目。");
                }
                return false;
            }
            Records.Add(line);
            _revision++;
            return true;
        }

        private static Dictionary<string, object> ToJson(Line line) {
            var item = new Dictionary<string, object> {
                { "config_id", line.ConfigId }, { "event_id", (double)line.EventId },
                { "audio_node_id", (double)line.AudioNodeId }, { "media_id", (double)line.MediaId }
            };
            if (!string.IsNullOrWhiteSpace(line.EventName)) item["event_name"] = line.EventName;
            return item;
        }

        // 收集文件仅开发模式读取和写入。关闭配置时不再访问文件，不清空本次已发现的按钮。
        internal static void ConfigureCollection(string? rosterPath, bool enabled) {
            string? root = enabled && !string.IsNullOrEmpty(rosterPath) ? Path.GetDirectoryName(rosterPath) : null;
            string? path = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "referee_voice_media_collected.json");
            if (string.Equals(path, _collectionPath, StringComparison.Ordinal)) return;
            _collectionPath = path;
            _savedRevision = -1;
            _collectionFailed = false;
            if (path == null) return;
            EnsureLoaded();
            try {
                if (!File.Exists(path)) return;
                // 先验证整个旧文件再合并；损坏或超过容量时保留旧文件，不写入截断结果。
                List<Line> existing = ParseCatalog(File.ReadAllText(path, Encoding.UTF8), strict: true);
                var merged = new List<Line>(Records);
                foreach (Line line in existing) {
                    int index = merged.FindIndex(previous => SameRecord(previous, line));
                    if (index < 0) {
                        merged.Add(line);
                    } else if (string.IsNullOrWhiteSpace(merged[index].EventName) && !string.IsNullOrWhiteSpace(line.EventName)) {
                        merged[index] = line;
                    }
                    if (merged.Count > MaxRecords) throw new FormatException("收集名单超过容量上限");
                }
                foreach (Line line in merged) Add(line);
                if (existing.Count == Records.Count && Records.TrueForAll(line => existing.Exists(x =>
                    SameRecord(x, line) && string.Equals(x.EventName, line.EventName, StringComparison.Ordinal)))) {
                    _savedRevision = _revision;
                }
            } catch (Exception ex) {
                _collectionFailed = true;
                SdkLog.Warn("StarCompanion", "读取裁判临时素材名单失败，已保留原文件：" + ex.Message);
            }
        }

        private static void SaveCollection() {
            string? path = _collectionPath;
            if (path == null || _collectionFailed || _savedRevision == _revision) return;
            try {
                var sorted = new List<Line>(Records);
                sorted.Sort((a, b) => {
                    int result = a.ConfigId.CompareTo(b.ConfigId);
                    if (result != 0) return result;
                    result = a.EventId.CompareTo(b.EventId);
                    if (result != 0) return result;
                    result = a.MediaId.CompareTo(b.MediaId);
                    return result != 0 ? result : a.AudioNodeId.CompareTo(b.AudioNodeId);
                });
                var items = new List<object>();
                foreach (Line line in sorted) items.Add(ToJson(line));
                string json = CesiumJson.SerializePretty(new Dictionary<string, object> { { "media_catalog", items } });
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                if (File.Exists(path)) {
                    // 先写同目录临时文件，再替换原文件；失败时留存旧清单与临时文件供恢复。
                    try {
                        File.Replace(temp, path, null);
                    } catch (PlatformNotSupportedException) {
                        // 与原项目的桌宠存档兼容；不支持原子替换时先保留备份。
                        File.Copy(path, path + ".bak", true);
                        File.Copy(temp, path, true);
                        File.Delete(temp);
                    }
                } else {
                    File.Move(temp, path);
                }
                _savedRevision = _revision;
            } catch (Exception ex) {
                _collectionFailed = true;
                SdkLog.Warn("StarCompanion", "保存裁判临时素材名单失败，关闭再开启收集配置后可重试：" + ex.Message);
            }
        }

        private static bool ReadUInt(Dictionary<string, object> item, string key, out uint value) {
            value = 0u;
            if (!item.TryGetValue(key, out object raw) || !(raw is double number) ||
                double.IsNaN(number) || number < 0 || number > uint.MaxValue || number != Math.Floor(number)) return false;
            value = (uint)number;
            return true;
        }

        private static List<Line> ParseCatalog(string json, bool strict) {
            if (!CesiumJson.TryDeserialize(json, out object parsed) ||
                !(parsed is Dictionary<string, object> source) ||
                !source.TryGetValue("media_catalog", out object catalog) || !(catalog is List<object> items)) {
                throw new FormatException("语音名单格式错误：media_catalog 应为数组");
            }
            var result = new List<Line>();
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
                string eventName = item.TryGetValue("event_name", out object rawName) && rawName is string name ? name : "";
                result.Add(new Line((int)config, evt, node, media, eventName));
            }
            if (invalid) {
                if (strict) throw new FormatException("收集名单存在无效条目");
                SdkLog.Warn("StarCompanion", "裁判素材名单存在无效条目，已忽略。");
            }
            return result;
        }

        private static void EnsureLoaded() {
            if (_loaded) return;
            _loaded = true;
            try {
                foreach (Line line in ParseCatalog(CompiledRefereeVoiceMedia.Json, strict: false)) Add(line);
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "读取裁判素材名单失败：" + ex.Message);
            }
        }
    }
}
