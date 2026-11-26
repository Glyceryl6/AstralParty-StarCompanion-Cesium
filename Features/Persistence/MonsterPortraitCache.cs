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
        private const string Format = "v1";
        internal const int MaxSize = 256;
        private const int HeaderSize = 16;
        private const uint Magic = 0x31504353; // SCP1

        internal sealed class Pixels {
            internal readonly int Width, Height;
            internal readonly byte[] Rgba;
            internal Pixels(int width, int height, byte[] rgba) {
                Width = width; Height = height; Rgba = rgba;
            }
        }

        internal static string Key(int monsterId, SkinStandingPaintingConfigureItem skin) {
            // 资源版本、和谐模式、资源键及配置尺寸均参与缓存键，避免跨游戏更新错用旧图。
            string app = GameSettings.APP_VERSION ?? "";
            string res = GameSettings.RES_VERSION ?? "";
            float scale = skin.SkinScale.Count > 0 ? skin.SkinScale[0] : 1f;
            return Format + "|" + app + "|" + res + "|" + GameSettings.HarmonyType + "|" +
                AddressableLabel.GetPlatformLabel() + "|" + monsterId.ToString(CultureInfo.InvariantCulture) +
                "|" + skin.GetCharacterLabel() + "|" + scale.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string? PathFor(string key) {
            // 资源版本尚未就绪时仅允许本次会话回退，不能把不明版本写入持久缓存。
            if (string.IsNullOrEmpty(GameSettings.APP_VERSION) || string.IsNullOrEmpty(GameSettings.RES_VERSION))
                return null;
            return Path.Combine(RawPersistentPath(), "StarCompanion", "MonsterPortraitCache", Format,
                HashKey(key).ToString("x16", CultureInfo.InvariantCulture) + ".rgba");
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

        internal static Pixels? Read(string key) {
            try {
                string? path = PathFor(key);
                if (path == null || !File.Exists(path)) return null;
                long length = new FileInfo(path).Length;
                if (length < HeaderSize || length > HeaderSize + MaxSize * MaxSize * 4) return null;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length < HeaderSize || Get(bytes, 0) != Magic) return null;
                int width = (int)Get(bytes, 4), height = (int)Get(bytes, 8);
                if (!ValidDimensions(width, height)) return null;
                int size = width * height * 4;
                if (bytes.Length != HeaderSize + size || Get(bytes, 12) != Checksum(bytes, HeaderSize, size))
                    return null;
                var rgba = new byte[size];
                Array.Copy(bytes, HeaderSize, rgba, 0, size);
                return HasVisiblePixels(rgba) ? new Pixels(width, height, rgba) : null;
            } catch (Exception) { return null; } // 缓存损坏/无权限均视为未命中，不刷日志。
        }

        internal static bool Write(string key, Pixels pixels) {
            try {
                string? path = PathFor(key);
                if (path == null || !ValidDimensions(pixels.Width, pixels.Height) ||
                    pixels.Rgba.Length != pixels.Width * pixels.Height * 4 || !HasVisiblePixels(pixels.Rgba)) return false;
                var bytes = new byte[HeaderSize + pixels.Rgba.Length];
                Put(bytes, 0, Magic); Put(bytes, 4, (uint)pixels.Width); Put(bytes, 8, (uint)pixels.Height);
                Put(bytes, 12, Checksum(pixels.Rgba, 0, pixels.Rgba.Length));
                Array.Copy(pixels.Rgba, 0, bytes, HeaderSize, pixels.Rgba.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // 仅用游戏已使用的文件读写接口。若写入中断，下一次长度/校验检查会丢弃半成品。
                File.WriteAllBytes(path, bytes);
                return true;
            } catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string RawPersistentPath() => Application.persistentDataPath;
    }
}
