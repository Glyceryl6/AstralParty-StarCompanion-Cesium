#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    /// <summary>
    /// 动态桌宠数据文件。SDK config.json 仅保留总开关和排序等全局选项；
    /// 每个桌宠使用稳定 ID 保存到独立文件，不再为每个 slot 注册配置项。
    /// </summary>
    internal sealed class CompanionRosterStore {
        internal sealed class Profile {
            internal string Id = Guid.NewGuid().ToString("N");
            internal int HeroId;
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
            // 不使用加载器根目录或 DLL.Location：Assembly.Load(bytes) 场景下 Location 可能为空。
            string path = Path.Combine(Application.persistentDataPath,
                "StarCompanion", "companions.xml");
            var result = new CompanionRosterStore(path);
            if (File.Exists(path)) {
                try {
                    var document = new XmlDocument { XmlResolver = null };
                    var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null, IgnoreComments = true };
                    using (XmlReader reader = XmlReader.Create(path, options)) document.Load(reader);
                    XmlElement? root = document.DocumentElement;
                    if (root == null || root.Name != "companions")
                        throw new InvalidDataException("桌宠配置根节点必须是 companions");
                    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (XmlNode node in root.ChildNodes) {
                        if (!(node is XmlElement element) || element.Name != "pet") continue;
                        Profile profile = ReadProfile(element);
                        if (!ids.Add(profile.Id)) profile.Id = Guid.NewGuid().ToString("N");
                        result.Profiles.Add(profile);
                    }
                    if (result.Profiles.Count == 0) result.Profiles.Add(new Profile());
                    return result;
                } catch (Exception ex) {
                    // 不覆盖损坏的文件，防止因游戏或磁盘异常导致玩家配置丢失。
                    result._writesAllowed = false;
                    SdkLog.Warn("StarCompanion", "读取桌宠列表失败，已保留原文件：" + ex.Message);
                }
            }
            result.MigrateLegacy(legacy);
            if (result._writesAllowed) result.Save();
            return result;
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

        private static Profile ReadProfile(XmlElement e) {
            return new Profile {
                Id = string.IsNullOrWhiteSpace(e.GetAttribute("id")) ?
                    Guid.NewGuid().ToString("N") : e.GetAttribute("id"),
                HeroId = Int(e, "hero", 0), SkinId = Int(e, "skin", 0),
                PositionX = Int(e, "x", -1), PositionY = Int(e, "y", -1),
                VisualX = Int(e, "visualX", -1), VisualY = Int(e, "visualY", -1),
                ScalePercent = Math.Max(50, Math.Min(200, Int(e, "scale", 100))),
                FaceLeft = Bool(e, "faceLeft", false),
                VoiceEnabled = Bool(e, "voice", true)
            };
        }

        private static int Int(XmlElement e, string attr, int otherwise) =>
            int.TryParse(e.GetAttribute(attr), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int value) ? value : otherwise;
        private static bool Bool(XmlElement e, string attr, bool otherwise) =>
            bool.TryParse(e.GetAttribute(attr), out bool value) ? value : otherwise;
        private static void Attr(XmlElement e, string name, object value) =>
            e.SetAttribute(name, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");

        internal void Save() {
            if (!_writesAllowed) return;
            string temp = _file + ".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var document = new XmlDocument { XmlResolver = null };
                XmlElement root = document.CreateElement("companions");
                root.SetAttribute("version", "2");
                document.AppendChild(root);
                foreach (Profile p in Profiles) {
                    XmlElement e = document.CreateElement("pet");
                    Attr(e, "id", p.Id);
                    Attr(e, "hero", p.HeroId); Attr(e, "skin", p.SkinId);
                    Attr(e, "x", p.PositionX); Attr(e, "y", p.PositionY);
                    Attr(e, "visualX", p.VisualX); Attr(e, "visualY", p.VisualY);
                    Attr(e, "scale", p.ScalePercent);
                    Attr(e, "faceLeft", p.FaceLeft.ToString().ToLowerInvariant());
                    Attr(e, "voice", p.VoiceEnabled.ToString().ToLowerInvariant());
                    root.AppendChild(e);
                }
                using (var writer = XmlWriter.Create(temp, new XmlWriterSettings {
                    Indent = true, Encoding = new System.Text.UTF8Encoding(false) }))
                    document.Save(writer);
                if (File.Exists(_file)) {
                    try { File.Replace(temp, _file, _file + ".bak"); }
                    catch (PlatformNotSupportedException) { File.Copy(temp, _file, true); File.Delete(temp); }
                    catch (IOException) { File.Copy(temp, _file, true); File.Delete(temp); }
                } else File.Move(temp, _file);
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "保存桌宠列表失败：" + ex.Message);
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception) { /* 忽略临时文件清理失败。 */ }
            }
        }
    }
}
