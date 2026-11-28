#nullable enable
using System;

namespace StarCompanion.Features {
    // 纯托管计划：UI 和导出使用同一组限制，禁止静默缩放或降低所选帧率。
    internal sealed class GifExportPlan {
        internal const int MaxFrames = 600;
        internal const int MaxFps = 50;
        internal const int MaxSide = 4096;
        internal const int MaxPixels = 4 * 1024 * 1024;
        internal readonly double Duration;
        internal readonly int Frames;
        private readonly int _durationCs;

        private GifExportPlan(double duration, int frames, int durationCs) {
            Duration = duration; Frames = frames; _durationCs = durationCs;
        }

        internal static GifExportPlan Create(float duration, int value, bool exactFrames) {
            if (!(duration > 0f) || float.IsInfinity(duration) || duration > 120f)
                throw new ArgumentException("动画时长无法读取或超过120秒");
            int max = exactFrames ? MaxFrames : MaxFps;
            if (value < 1 || value > max)
                throw new ArgumentException(exactFrames ? "总帧数须为1～600" : "帧率须为1～50 FPS");
            int cs = Math.Max(1, (int)Math.Round(duration * 100.0, MidpointRounding.AwayFromZero));
            // GIF 延时的单位为百分之一秒。限制平均采样率为约 50 FPS，
            // 避免大量 1cs 帧被播放器按自己的下限拉长。极短动作允许单帧。
            int maxByTime = Math.Max(1, cs / 2);
            int frames = exactFrames ? value : Math.Min(maxByTime, Math.Max(1,
                (int)Math.Round(duration * (double)value, MidpointRounding.AwayFromZero)));
            if (frames > MaxFrames) throw new ArgumentException("预计超过600帧，请降低帧率或指定总帧数");
            if (frames > maxByTime) throw new ArgumentException("总帧数过多（该动作最多" + maxByTime + "帧）");
            return new GifExportPlan(duration, frames, cs);
        }

        // 最小/最大按钮使用与 Create 相同的帧数限制，避免最大值本身无法导出。
        internal static int MaximumSampleValue(float duration, bool exactFrames) {
            if (!(duration > 0f) || float.IsInfinity(duration) || duration > 120f)
                return exactFrames ? MaxFrames : MaxFps;
            int cs = Math.Max(1, (int)Math.Round(duration * 100.0, MidpointRounding.AwayFromZero));
            int maxByTime = Math.Max(1, cs / 2);
            if (exactFrames) return Math.Min(MaxFrames, maxByTime);
            for (int fps = MaxFps; fps >= 1; fps--) {
                int frames = Math.Min(maxByTime, Math.Max(1,
                    (int)Math.Round(duration * (double)fps, MidpointRounding.AwayFromZero)));
                if (frames <= MaxFrames) return fps;
            }
            return 1;
        }

        internal double Time(int index) => index * Duration / Frames;
        internal int Delay(int index) {
            int start = (int)((long)index * _durationCs / Frames);
            int end = (int)((long)(index + 1) * _durationCs / Frames);
            return Math.Max(1, end - start);
        }
        internal static void CheckDimensions(int width, int height) {
            if (width < 1 || height < 1 || width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
                throw new InvalidOperationException("原始尺寸 " + width + "×" + height +
                    " 超出安全导出范围（最长边4096、总像素4194304），已停止而不缩放原图");
        }
    }
}
