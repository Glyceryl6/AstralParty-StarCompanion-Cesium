#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using UnityEngine;

namespace StarCompanion.Features {
    /// <summary>
    /// 桌宠个体配置。读写的是受控、固定结构的 XML 子集，而不是通用 XML 文档：
    /// 游戏 IL2CPP 构建可能裁剪了 System.Xml.XmlReader.Create/XmlWriter.Create。
    /// 保留原 companions.xml 路径与旧格式，避免升级时丢失用户数据。
    /// 验证失败只抛 System.FormatException，避免引用游戏裁剪掉的 InvalidDataException。
    /// </summary>
    internal sealed class CompanionRosterStore {
        internal sealed class Profile {
            internal string Id = Guid.NewGuid().ToString("N");
            internal string Kind = "hero";
            internal int HeroId;
            internal int MonsterId;
            internal int SkinId;
            internal int PositionX = -1;
            internal int PositionY = -1;
            internal int VisualX = -1;
            internal int VisualY = -1;
            internal int ScalePercent = 100;
            internal bool FaceLeft;
            internal bool VoiceEnabled = true;
        }

        internal readonly List<Profile> Profiles = new List<Profile>();
        private readonly string _file;
        private bool _writesAllowed = true;
        internal string FilePath => _file;

        private CompanionRosterStore(string file) { _file = file; }

        internal static CompanionRosterStore Open(ModConfig? legacy) {
            string path = Path.Combine(Application.persistentDataPath,
                "StarCompanion", "companions.xml");
            var result = new CompanionRosterStore(path);
            if (File.Exists(path)) {
                try {
                    // 无 System.Xml 依赖，避免 HybridCLR MethodNotFind；同时不接受 DTD/实体声明。
                    string contents = File.ReadAllText(path, Encoding.UTF8);
                    if (contents.IndexOf("<!", StringComparison.Ordinal) >= 0 ||
                        contents.IndexOf("<companions", StringComparison.Ordinal) < 0 ||
                        contents.IndexOf("</companions>", StringComparison.Ordinal) < 0)
                        throw new FormatException("桌宠配置不是有效的 companions 文件");
                    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int scan = 0;
                    while (true) {
                        int start = contents.IndexOf("<pet", scan, StringComparison.Ordinal);
                        if (start < 0) break;
                        int after = start + 4;
                        if (after >= contents.Length || !char.IsWhiteSpace(contents[after])) {
                            scan = after;
                            continue;
                        }
                        int end = contents.IndexOf('>', after);
                        if (end < 0) throw new FormatException("桌宠数据标签不完整");
                        string attributes = contents.Substring(after, end - after);
                        if (!attributes.TrimEnd().EndsWith("/", StringComparison.Ordinal))
                            throw new FormatException("桌宠数据标签必须自闭合");
                        Profile profile = ReadProfile(ParseAttributes(attributes));
                        if (!ids.Add(profile.Id)) profile.Id = Guid.NewGuid().ToString("N");
                        result.Profiles.Add(profile);
                        scan = end + 1;
                    }
                    if (result.Profiles.Count == 0) result.Profiles.Add(new Profile());
                    result.NormalizeSubjects();
                    return result;
                } catch (Exception ex) {
                    // 禁止损坏文件覆盖，允许在本次会话中使用旧配置临时运行。
                    result._writesAllowed = false;
                    SdkLog.Warn("StarCompanion", "读取桌宠列表失败，原文件已保留：" + ex.Message);
                }
            }
            result.MigrateLegacy(legacy);
            result.NormalizeSubjects();
            if (result._writesAllowed) result.Save();
            return result;
        }

        private void NormalizeSubjects() {
            var heroes = new HashSet<int>();
            var monsters = new HashSet<int>();
            foreach (Profile profile in Profiles) {
                bool monster = profile.Kind == "monster";
                int id = monster ? profile.MonsterId : profile.HeroId;
                if (id <= 0 || (monster ? monsters : heroes).Add(id)) continue;
                // 保留位置、大小、朝向与语音设置；重复身份在首页分配空闲桌宠。
                profile.HeroId = profile.MonsterId = profile.SkinId = 0;
                profile.Kind = "hero";
            }
        }

        private void MigrateLegacy(ModConfig? config) {
            int count = Math.Max(1, config?.GetInt("companion.count", 1) ?? 1);
            for (int index = 0; index < count; index++) {
                string key = index == 0 ? "companion." : "companion.slot" + index + ".";
                var profile = new Profile();
                if (config != null) {
                    profile.HeroId = config.GetInt(key + "heroId", 0);
                    profile.SkinId = config.GetInt(key + "skinId", 0);
                    profile.PositionX = config.GetInt(key + "positionX", -1);
                    profile.PositionY = config.GetInt(key + "positionY", -1);
                    profile.VisualX = config.GetInt(key + "positionVisualX", -1);
                    profile.VisualY = config.GetInt(key + "positionVisualY", -1);
                    profile.ScalePercent = Math.Max(50, Math.Min(200,
                        config.GetInt(key + "scalePercent", 100)));
                    profile.FaceLeft = config.GetBool(key + "faceLeft", false);
                    profile.VoiceEnabled = config.GetBool(
                        "companion.voice.slot" + index + ".enabled", true);
                }
                Profiles.Add(profile);
            }
        }

        private static Dictionary<string, string> ParseAttributes(string input) {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            int i = 0;
            while (i < input.Length) {
                while (i < input.Length && (char.IsWhiteSpace(input[i]) || input[i] == '/')) i++;
                if (i >= input.Length) break;
                int nameStart = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_')) i++;
                if (nameStart == i) throw new FormatException("无效的桌宠属性名");
                string name = input.Substring(nameStart, i - nameStart);
                while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
                if (i >= input.Length || input[i++] != '=') throw new FormatException("桌宠属性缺少等号");
                while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
                if (i >= input.Length || (input[i] != '\"' && input[i] != '\''))
                    throw new FormatException("桌宠属性缺少引号");
                char quote = input[i++];
                int valueStart = i;
                while (i < input.Length && input[i] != quote) i++;
                if (i >= input.Length) throw new FormatException("桌宠属性未闭合");
                result[name] = DecodeXml(input.Substring(valueStart, i - valueStart));
                i++;
            }
            return result;
        }

        private static string DecodeXml(string value) => value.Replace("&quot;", "\"")
            .Replace("&apos;", "'").Replace("&lt;", "<").Replace("&gt;", ">")
            .Replace("&amp;", "&");
        private static string EncodeXml(string value) => value.Replace("&", "&amp;")
            .Replace("\"", "&quot;").Replace("'", "&apos;")
            .Replace("<", "&lt;").Replace(">", "&gt;");

        private static Profile ReadProfile(Dictionary<string, string> data) => new Profile {
            Id = string.IsNullOrWhiteSpace(Attr(data, "id")) ?
                Guid.NewGuid().ToString("N") : Attr(data, "id"),
            Kind = Attr(data, "kind") == "monster" ? "monster" : "hero",
            HeroId = Int(data, "hero", 0), MonsterId = Int(data, "monster", 0),
            SkinId = Int(data, "skin", 0),
            PositionX = Int(data, "x", -1), PositionY = Int(data, "y", -1),
            VisualX = Int(data, "visualX", -1), VisualY = Int(data, "visualY", -1),
            ScalePercent = Math.Max(50, Math.Min(200, Int(data, "scale", 100))),
            FaceLeft = Bool(data, "faceLeft", false), VoiceEnabled = Bool(data, "voice", true)
        };

        private static string Attr(Dictionary<string, string> data, string key) =>
            data.TryGetValue(key, out string? value) ? value : "";
        private static int Int(Dictionary<string, string> data, string key, int fallback) =>
            int.TryParse(Attr(data, key), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int value) ? value : fallback;
        private static bool Bool(Dictionary<string, string> data, string key, bool fallback) =>
            bool.TryParse(Attr(data, key), out bool value) ? value : fallback;
        private static void AppendAttr(StringBuilder sb, string name, object value) {
            sb.Append(' ').Append(name).Append("=\"").Append(EncodeXml(
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")).Append('"');
        }

        internal void Save() {
            if (!_writesAllowed) return;
            string temp = _file + ".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var sb = new StringBuilder(512 + Profiles.Count * 170);
                sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<companions version=\"3\">\n");
                foreach (Profile p in Profiles) {
                    sb.Append("  <pet");
                    AppendAttr(sb, "id", p.Id);
                    AppendAttr(sb, "kind", p.Kind == "monster" ? "monster" : "hero");
                    AppendAttr(sb, "hero", p.HeroId);
                    AppendAttr(sb, "monster", p.MonsterId);
                    AppendAttr(sb, "skin", p.SkinId);
                    AppendAttr(sb, "x", p.PositionX); AppendAttr(sb, "y", p.PositionY);
                    AppendAttr(sb, "visualX", p.VisualX); AppendAttr(sb, "visualY", p.VisualY);
                    AppendAttr(sb, "scale", p.ScalePercent);
                    AppendAttr(sb, "faceLeft", p.FaceLeft.ToString().ToLowerInvariant());
                    AppendAttr(sb, "voice", p.VoiceEnabled.ToString().ToLowerInvariant());
                    sb.Append(" />\n");
                }
                sb.Append("</companions>\n");
                File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(_file)) {
                    try { File.Replace(temp, _file, _file + ".bak"); }
                    catch (PlatformNotSupportedException) { File.Copy(temp, _file, true); File.Delete(temp); }
                    catch (IOException) { File.Copy(temp, _file, true); File.Delete(temp); }
                } else File.Move(temp, _file);
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "保存桌宠列表失败：" + ex.Message);
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception) { /* 保留原始文件。 */ }
            }
        }
    }
}
