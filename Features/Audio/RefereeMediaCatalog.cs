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
        private static bool _embeddedInvalid;
        private static readonly HashSet<string> MappingWarnings = new HashSet<string>(StringComparer.Ordinal);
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

        internal static List<Line> GetLines(int configId, uint eventId, string eventName) {
            EnsureLoaded();
            var unique = new Dictionary<uint, Line>();
            foreach (Line line in Records) {
                if (line.ConfigId != configId || line.EventId != eventId ||
                    !string.Equals(line.EventName, eventName, StringComparison.Ordinal)) continue;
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
            try {
                line = WithEventName(new Line(line.ConfigId, line.EventId, line.AudioNodeId, line.MediaId, eventName));
                ValidateMapping(line, Records);
            } catch (Exception ex) {
                if (MappingWarnings.Add(ex.Message)) {
                    SdkLog.Warn("StarCompanion", "裁判素材映射不一致，未收集：" + ex.Message);
                }
                return false;
            }
            bool added = Add(line);
            if (added && log) {
                try {
                    SdkLog.Info("StarCompanion", "裁判语音素材名单条目：" + CesiumJson.SerializePretty(GroupCatalog(new List<Line> { line })));
                    SdkLog.Info("StarCompanion", "裁判台词本地化键：" + line.TranslationKey(line.EventName));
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

        // EventName、配置 ID、事件 ID 必须对应同一事件；冲突不能静默合并。
        private static void ValidateMapping(Line line, List<Line> known) {
            foreach (Line previous in known) {
                bool sameName = string.Equals(line.EventName, previous.EventName, StringComparison.Ordinal);
                bool sameConfig = line.ConfigId == previous.ConfigId;
                bool sameEvent = line.EventId == previous.EventId;
                if ((sameName || sameConfig || sameEvent) && !(sameName && sameConfig && sameEvent)) {
                    throw new FormatException("事件名称与 ID 不再一一对应：" + line.EventName + " / " + previous.EventName);
                }
            }
        }

        private static Line WithEventName(Line line) {
            if (!string.IsNullOrWhiteSpace(line.EventName)) return line;
            // 旧版清单可能没有 event_name。仅在当前配表同时匹配两个 ID 时补全。
            var events = StaticConfigure.Audio?.EventDict;
            if (events != null && events.TryGetValue(line.ConfigId, out var audio) && audio != null &&
                audio.EventID == line.EventId && !string.IsNullOrWhiteSpace(audio.EventName)) {
                return new Line(line.ConfigId, line.EventId, line.AudioNodeId, line.MediaId, audio.EventName);
            }
            throw new FormatException("无法确定配置 " + line.ConfigId + " 的 EventName");
        }

        private static Dictionary<string, object> GroupCatalog(List<Line> records) {
            var sorted = new List<Line>(records);
            sorted.Sort((a, b) => {
                int result = StringComparer.Ordinal.Compare(a.EventName, b.EventName);
                if (result != 0) return result;
                result = a.MediaId.CompareTo(b.MediaId);
                return result != 0 ? result : a.AudioNodeId.CompareTo(b.AudioNodeId);
            });
            var groups = new Dictionary<string, object>(StringComparer.Ordinal);
            var known = new List<Line>();
            foreach (Line raw in sorted) {
                Line line = WithEventName(raw);
                ValidateMapping(line, known);
                if (known.Exists(previous => SameRecord(previous, line))) continue;
                known.Add(line);
                if (!groups.TryGetValue(line.EventName, out object value)) {
                    value = new Dictionary<string, object> {
                        { "config_id", line.ConfigId }, { "event_id", (double)line.EventId },
                        { "audio_node_id", new List<object>() }, { "media_id", new List<object>() }
                    };
                    groups.Add(line.EventName, value);
                }
                var group = (Dictionary<string, object>)value;
                // 两个数组必须成对追加；不能各自去重或排序。
                ((List<object>)group["audio_node_id"]).Add((double)line.AudioNodeId);
                ((List<object>)group["media_id"]).Add((double)line.MediaId);
            }
            return groups;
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
                List<Line> existing = ParseCatalog(File.ReadAllText(path, Encoding.UTF8), out bool legacy);
                var merged = new List<Line>(Records);
                foreach (Line line in existing) {
                    int index = merged.FindIndex(previous => SameRecord(previous, line));
                    ValidateMapping(line, merged);
                    if (index < 0) {
                        merged.Add(line);
                    } else if (string.IsNullOrWhiteSpace(merged[index].EventName) && !string.IsNullOrWhiteSpace(line.EventName)) {
                        merged[index] = line;
                    }
                    if (merged.Count > MaxRecords) throw new FormatException("收集名单超过容量上限");
                }
                foreach (Line line in merged) Add(line);
                if (!legacy && existing.Count == Records.Count && Records.TrueForAll(line => existing.Exists(x =>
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
            if (path == null || _collectionFailed || _embeddedInvalid || _savedRevision == _revision) return;
            try {
                string json = CesiumJson.SerializePretty(GroupCatalog(Records));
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

        private static bool ReadUInt(object raw, out uint value) {
            value = 0u;
            if (raw is string text) return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            if (!(raw is double number) || double.IsNaN(number) || number < 0 || number > uint.MaxValue ||
                number != Math.Floor(number)) return false;
            value = (uint)number;
            return true;
        }

        private static bool ReadUInt(Dictionary<string, object> item, string key, out uint value) {
            value = 0u;
            return item.TryGetValue(key, out object raw) && ReadUInt(raw, out value);
        }

        private static List<Line> ParseCatalog(string json, out bool legacy) {
            if (!CesiumJson.TryDeserialize(json, out object parsed) || !(parsed is Dictionary<string, object> source)) {
                throw new FormatException("语音素材名单应为 JSON 对象");
            }
            var result = new List<Line>();
            void Append(Line line) {
                line = WithEventName(line);
                ValidateMapping(line, result);
                if (result.Exists(previous => SameRecord(previous, line))) return;
                if (result.Count >= MaxRecords) throw new FormatException("素材名单超过容量上限");
                result.Add(line);
            }
            legacy = source.TryGetValue("media_catalog", out object catalog) && catalog is List<object>;
            if (legacy) {
                if (source.Count != 1) throw new FormatException("旧名单包含意外字段");
                foreach (object value in (List<object>)catalog) {
                    if (!(value is Dictionary<string, object> item) ||
                        !ReadUInt(item, "config_id", out uint config) || config == 0u || config > int.MaxValue ||
                        !ReadUInt(item, "event_id", out uint evt) || evt == 0u ||
                        !ReadUInt(item, "audio_node_id", out uint node) ||
                        !ReadUInt(item, "media_id", out uint media) || media == 0u) {
                        throw new FormatException("旧素材名单存在无效条目");
                    }
                    string name = item.TryGetValue("event_name", out object rawName) && rawName is string text ? text : "";
                    Append(new Line((int)config, evt, node, media, name));
                }
                return result;
            }
            foreach (var pair in source) {
                if (string.IsNullOrWhiteSpace(pair.Key) || !(pair.Value is Dictionary<string, object> group) ||
                    !ReadUInt(group, "config_id", out uint config) || config == 0u || config > int.MaxValue ||
                    !ReadUInt(group, "event_id", out uint evt) || evt == 0u ||
                    !group.TryGetValue("audio_node_id", out object rawNodes) || !(rawNodes is List<object> nodes) ||
                    !group.TryGetValue("media_id", out object rawMedia) || !(rawMedia is List<object> media) ||
                    nodes.Count != media.Count) {
                    throw new FormatException("事件组格式错误或节点、素材数组长度不一致：" + pair.Key);
                }
                for (int i = 0; i < nodes.Count; i++) {
                    if (!ReadUInt(nodes[i], out uint node) || !ReadUInt(media[i], out uint id) || id == 0u) {
                        throw new FormatException("事件组包含无效编号：" + pair.Key);
                    }
                    Append(new Line((int)config, evt, node, id, pair.Key));
                }
            }
            return result;
        }

        private static void EnsureLoaded() {
            if (_loaded) return;
            _loaded = true;
            try {
                foreach (Line line in ParseCatalog(CompiledRefereeVoiceMedia.Json, out _)) Add(line);
            } catch (Exception ex) {
                _embeddedInvalid = true;
                SdkLog.Warn("StarCompanion", "读取裁判素材名单失败，暂停保存收集文件：" + ex.Message);
            }
        }
    }
}
