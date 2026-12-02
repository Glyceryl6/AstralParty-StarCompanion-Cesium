#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    // 仅用于 1061 的逐动作语音名单，不恢复旧的通用 action_sounds.json。
    internal static class RefereeVoiceLists {
        private static readonly HashSet<string> Warnings = new HashSet<string>(StringComparer.Ordinal);

        internal static List<int>? ReadOrDiscover(string? rosterPath, string action, List<int> defaults) {
            if (string.IsNullOrEmpty(rosterPath)) return null;
            try {
                string? directory = Path.GetDirectoryName(rosterPath);
                if (string.IsNullOrEmpty(directory)) return null;
                string path = Path.Combine(directory, "referee_voices.json");
                var lists = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                string? original = null;
                if (File.Exists(path)) {
                    original = File.ReadAllText(path, Encoding.UTF8);
                    if (!CesiumJson.TryDeserialize(original, out object parsed) ||
                        !(parsed is Dictionary<string, object> saved)) {
                        Warn("裁判语音名单不是有效的 JSON 对象，保留原文件，使用当前配表候选。");
                        return null;
                    }
                    foreach (var pair in saved) lists.Add(pair.Key, pair.Value);
                }
                if (lists.TryGetValue(action, out object entry)) {
                    if (!(entry is List<object> raw)) {
                        Warn("裁判语音名单项必须为 ID 数组：" + action + "，本次使用当前配表候选。");
                        return null;
                    }
                    var ids = new List<int>();
                    var seen = new HashSet<int>();
                    foreach (object value in raw) {
                        if (value is double n && n >= 1 && n <= int.MaxValue && n == Math.Floor(n)) {
                            int id = (int)n;
                            if (seen.Add(id)) ids.Add(id);
                        } else {
                            Warn("裁判语音名单含无效配置 ID：" + action + "，已忽略无效项。");
                        }
                    }
                    return ids;
                }
                // 未匹配到声音不写入空名单，避免一次资源未就绪导致以后一直静音。
                if (defaults.Count == 0) return null;
                var generated = new List<object>();
                foreach (int id in defaults) generated.Add(id);
                lists[action] = generated;
                // 读/写只发生在开始一个动作时；已有动作的人工名单不覆盖。
                // 若编辑器在读取后修改了文件，下一次动作再读取，不覆盖外部修改。
                if (original == null ? File.Exists(path) : !File.Exists(path) ||
                    File.ReadAllText(path, Encoding.UTF8) != original) return null;
                Directory.CreateDirectory(directory);
                string temporary = path + ".tmp";
                try {
                    File.WriteAllText(temporary, CesiumJson.SerializePretty(lists), new UTF8Encoding(false));
                    if (original == null) {
                        File.Move(temporary, path);
                    } else {
                        if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != original) return null;
                        try {
                            File.Replace(temporary, path, path + ".bak");
                        } catch (PlatformNotSupportedException) {
                            // 与桌宠配置的保存方式一致，兼容不支持 File.Replace 的运行时。
                            File.Copy(path, path + ".bak", true);
                            File.Copy(temporary, path, true);
                        }
                    }
                    SdkLog.Info("StarCompanion", "已生成裁判动作语音名单：" + action + "，路径=" + path);
                } finally {
                    try { if (File.Exists(temporary)) File.Delete(temporary); } catch {}
                }
                return defaults;
            } catch (Exception ex) {
                // 文件损坏、写入失败等不能中断原版动作。不要覆盖损坏的名单。
                Warn("读取或保存裁判语音名单失败，使用当前配表候选：" + ex.Message);
                return null;
            }
        }

        private static void Warn(string message) {
            if (Warnings.Add(message)) SdkLog.Warn("StarCompanion", message);
        }
    }
}
