#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using Core;
using Tools;
using UnityEngine;

namespace StarCompanion.Features {
    /// <summary>只保存已经合成并验证过的完整怪物像素，不保存图集、模型或游戏资源句柄。</summary>
    internal static class MonsterPortraitCache {
        // 独立于 Mod 版本：只有截图/缓存格式改变时才递增，避免无关更新使所有图片失效。
        internal const string Format = "v5";
        internal const int MaxSize = 512;
        private const int HeaderSize = 16;
        private const uint Magic = 0x35504353; // SCP5

        internal sealed class Pixels {
            internal readonly int Width, Height;
            internal readonly byte[] Rgba;
            internal Pixels(int width, int height, byte[] rgba) {
                Width = width; Height = height; Rgba = rgba;
            }
        }

        // ID 不属于图片内容。同一资源与相同有效缩放共享一份图片；仍按资源版本隔离。
        internal static string ResourceLabel(SkinStandingPaintingConfigureItem skin) {
            string label = skin.GetCharacterLabel();
            if (string.IsNullOrWhiteSpace(label)) throw new InvalidOperationException("怪物资源名称为空");
            return label;
        }

        internal static string Key(SkinStandingPaintingConfigureItem skin) => BuildKey("resource", skin);

        // v0.1.31～0.1.34 的 v5 文件字节格式没有变化，首次读取时可迁移原 ID 键。
        internal static string LegacyKey(int monsterId, SkinStandingPaintingConfigureItem skin) =>
            BuildKey(monsterId.ToString(CultureInfo.InvariantCulture), skin);

        private static string BuildKey(string identity, SkinStandingPaintingConfigureItem skin) {
            string app = GameSettings.APP_VERSION ?? "";
            string res = GameSettings.RES_VERSION ?? "";
            float scale = skin.SkinScale.Count > 0 ? skin.SkinScale[0] : 1f;
            return Format + "|" + app + "|" + res + "|" + GameSettings.HarmonyType + "|" +
                AddressableLabel.GetPlatformLabel() + "|" + identity + "|" + ResourceLabel(skin) +
                "|" + scale.ToString("R", CultureInfo.InvariantCulture);
        }

        // 优先复用已经成功读取 companions.xml 的目录。图片和桌宠配置完全独立。
        internal static string CacheDirectory(string? rosterPath) {
            string? root = string.IsNullOrEmpty(rosterPath) ? null : Path.GetDirectoryName(rosterPath);
            if (string.IsNullOrEmpty(root)) root = Path.Combine(RawPersistentPath(), "StarCompanion");
            return Path.Combine(Path.Combine(root, "MonsterPortraitCache"), Format);
        }

        private static string PathFor(string key, string? rosterPath) {
            if (string.IsNullOrEmpty(GameSettings.APP_VERSION) || string.IsNullOrEmpty(GameSettings.RES_VERSION))
                throw new InvalidOperationException("游戏资源版本尚未就绪");
            // 不依赖 Path.Combine(params string[]) 或 ulong 格式化重载，减少 AOT 兼容风险。
            const string hex = "0123456789abcdef";
            ulong hash = HashKey(key);
            var name = new char[16];
            for (int i = 15; i >= 0; i--) { name[i] = hex[(int)(hash & 15UL)]; hash >>= 4; }
            return Path.Combine(CacheDirectory(rosterPath), new string(name) + ".rgba");
        }

        private static ulong HashKey(string value) {
            unchecked {
                ulong hash = 14695981039346656037UL;
                foreach (char ch in value) { hash ^= ch; hash *= 1099511628211UL; }
                return hash;
            }
        }

        private static uint Checksum(byte[] bytes, int start, int length) {
            unchecked {
                uint hash = 2166136261U;
                for (int i = start; i < start + length; i++) { hash ^= bytes[i]; hash *= 16777619U; }
                return hash;
            }
        }

        private static void Put(byte[] bytes, int offset, uint value) {
            for (int i = 0; i < 4; i++) bytes[offset + i] = (byte)(value >> (i * 8));
        }
        private static uint Get(byte[] bytes, int offset) => (uint)bytes[offset] |
            ((uint)bytes[offset + 1] << 8) | ((uint)bytes[offset + 2] << 16) | ((uint)bytes[offset + 3] << 24);

        private static bool ValidDimensions(int width, int height) =>
            width > 0 && width <= MaxSize && height > 0 && height <= MaxSize;

        internal static bool HasVisiblePixels(byte[] rgba) {
            int count = 0;
            for (int i = 3; i < rgba.Length; i += 4)
                if (rgba[i] > 8 && ++count >= 16) return true;
            return false;
        }

        // Unity 的像素行从左下角开始。仅去掉完全透明外边缘，保留半透明阴影和抗锯齿像素。
        // 内容外留约 2%（最少 2 px）透明边距；FairyGUI 已有卡片内边距，不再强制补为正方形。
        internal static Pixels? Crop(Pixels source, out int left, out int bottom) {
            left = bottom = 0;
            int width = source.Width, height = source.Height;
            if (!ValidDimensions(width, height) || source.Rgba.Length != width * height * 4 ||
                !HasVisiblePixels(source.Rgba)) return null;
            int x0 = width, y0 = height, x1 = -1, y1 = -1;
            byte[] rgba = source.Rgba;
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    if (rgba[(y * width + x) * 4 + 3] <= 8) continue;
                    x0 = Math.Min(x0, x); y0 = Math.Min(y0, y);
                    x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                }
            }
            int padding = Math.Max(2, (int)Math.Ceiling(Math.Max(x1 - x0 + 1, y1 - y0 + 1) * .02));
            x0 = Math.Max(0, x0 - padding); y0 = Math.Max(0, y0 - padding);
            x1 = Math.Min(width - 1, x1 + padding); y1 = Math.Min(height - 1, y1 + padding);
            left = x0; bottom = y0;
            int croppedWidth = x1 - x0 + 1, croppedHeight = y1 - y0 + 1;
            if (croppedWidth == width && croppedHeight == height) return source;
            var cropped = new byte[croppedWidth * croppedHeight * 4];
            int stride = croppedWidth * 4;
            for (int row = 0; row < croppedHeight; row++)
                Array.Copy(rgba, ((y0 + row) * width + x0) * 4, cropped, row * stride, stride);
            return new Pixels(croppedWidth, croppedHeight, cropped);
        }

        // 预加载检查只读取文件头和长度，不上传纹理或分配整张 RGBA。
        // 完整校验仍由正常 Read 在显示时执行；损坏的正文届时自动重建。
        internal static bool HasFile(string key, string? rosterPath) {
            try { return RawHasFile(PathFor(key, rosterPath)); }
            catch (Exception) {
                // 少数 HybridCLR 版本不支持 FileStream 的部分成员；不要因此全量重建。
                // 退回已经在旧版本正常使用的 File.Exists，正文仍由 Read 验证。
                try { return File.Exists(PathFor(key, rosterPath)); } catch (Exception) { return false; }
            }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool RawHasFile(string path) {
            if (!File.Exists(path)) return false;
            using (var stream = File.OpenRead(path)) {
                var header = new byte[HeaderSize];
                int read = 0;
                while (read < HeaderSize) {
                    int n = stream.Read(header, read, HeaderSize - read);
                    if (n <= 0) return false;
                    read += n;
                }
                if (Get(header, 0) != Magic) return false;
                int width = (int)Get(header, 4), height = (int)Get(header, 8);
                return ValidDimensions(width, height) && stream.Length == HeaderSize + width * height * 4L;
            }
        }

        internal static Pixels? Read(string key, string? rosterPath, out string reason) {
            reason = "";
            try {
                string path = PathFor(key, rosterPath);
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length < HeaderSize || bytes.Length > HeaderSize + MaxSize * MaxSize * 4 ||
                    Get(bytes, 0) != Magic) { reason = "缓存头或长度无效"; return null; }
                int width = (int)Get(bytes, 4), height = (int)Get(bytes, 8);
                if (!ValidDimensions(width, height)) { reason = "缓存尺寸无效"; return null; }
                int size = width * height * 4;
                if (bytes.Length != HeaderSize + size || Get(bytes, 12) != Checksum(bytes, HeaderSize, size)) {
                    reason = "缓存校验失败"; return null;
                }
                var rgba = new byte[size];
                Array.Copy(bytes, HeaderSize, rgba, 0, size);
                if (!HasVisiblePixels(rgba)) { reason = "缓存没有有效像素"; return null; }
                return new Pixels(width, height, rgba);
            } catch (Exception ex) { reason = "缓存读取失败：" + ex.Message; return null; }
        }

        internal static bool Write(string key, string? rosterPath, Pixels pixels, out string reason) {
            reason = "";
            try {
                string path = PathFor(key, rosterPath);
                if (!ValidDimensions(pixels.Width, pixels.Height) ||
                    pixels.Rgba.Length != pixels.Width * pixels.Height * 4 || !HasVisiblePixels(pixels.Rgba)) {
                    reason = "图片数据无效"; return false;
                }
                var bytes = new byte[HeaderSize + pixels.Rgba.Length];
                Put(bytes, 0, Magic); Put(bytes, 4, (uint)pixels.Width); Put(bytes, 8, (uint)pixels.Height);
                Put(bytes, 12, Checksum(pixels.Rgba, 0, pixels.Rgba.Length));
                Array.Copy(pixels.Rgba, 0, bytes, HeaderSize, pixels.Rgba.Length);
                Directory.CreateDirectory(CacheDirectory(rosterPath));
                // 每个怪物独立保存；中断写入的文件会被长度与校验值拒绝。
                File.WriteAllBytes(path, bytes);
                return true;
            } catch (Exception ex) { reason = "缓存写入失败：" + ex.Message; return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string RawPersistentPath() => Application.persistentDataPath;
    }
}
