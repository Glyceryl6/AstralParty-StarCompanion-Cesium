#nullable enable
using System;
using System.Runtime.CompilerServices;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace StarCompanion.Features {
    internal static partial class CompanionIdlePortraitRenderer {
        internal sealed class CaptureResult {
            internal NTexture? Image;
            internal MonsterPortraitCache.Pixels? Pixels;
            internal string Reason = "";
        }

        private static int _preferredPortraitRenderer = 3;

        // 原版 StageCamera.CheckMainCamera 为 UI 指定 Renderer 3；
        // UI.RenderTextureManager.ShowRenderTexture 为独立预览指定 Renderer 2。
        // 不修改原版相机、RendererData 或主相机堆栈，独立 Base 相机只输出到自己的 RT。
        internal static async UniTask<CaptureResult> CaptureAsync(FrozenPose pose, Func<bool> stillVisible, bool createImage = true) {
            var result = new CaptureResult();
            GameObject? cameraObject = null;
            Camera? camera = null;
            RenderTexture? target = null;
            int previousLayer = CaptureCamera.hiddenLayer;
            bool layerSaved = false;
            try {
                if (!stillVisible()) return result;
                if (!pose.Measure()) { result.Reason = pose.LastFailure; return result; }
                Rect rect = pose.Bounds;
                CaptureDimensions(rect, out int width, out int height, out float cw, out float ch);
                previousLayer = pose.Wrapper.layer; layerSaved = true;
                pose.Wrapper.layer = CaptureCamera.hiddenLayer;
                // 以完整姿态的世界坐标定镜头。使用正的近裁剪面和足够的距离，
                // 不再依赖位于精灵平面上的共享 CaptureCamera 及其默认 Renderer。
                Transform root = pose.Wrapper.cachedTransform;
                Vector3 center = RawTransformPoint(root, new Vector3(rect.center.x, -rect.center.y, 0));
                Vector3 right = RawTransformPoint(root, new Vector3(rect.center.x + 1, -rect.center.y, 0)) - center;
                Vector3 up = RawTransformPoint(root, new Vector3(rect.center.x, -rect.center.y + 1, 0)) - center;
                Vector3 forward = RawTransformPoint(root, new Vector3(rect.center.x, -rect.center.y, 1)) - center;
                float worldWidth = cw * right.magnitude, worldHeight = ch * up.magnitude;
                if (!(worldWidth > 0 && worldHeight > 0 && forward.sqrMagnitude > 0) ||
                    float.IsInfinity(worldWidth) || float.IsInfinity(worldHeight))
                    throw new InvalidOperationException("无效的世界截图范围");
                float distance = Math.Max(10f, Math.Max(worldWidth, worldHeight) * 2f);
                // 原版 RT 构造路径已在游戏中使用。Default 模式的 sRGB 标志也可用于
                // 判断项目色彩空间，不把额外的 Linear 构造重载作为必须可用的 ECall。
                target = CaptureCamera.CreateRenderTexture(width, height, true);
                bool srgbTarget;
                try { srgbTarget = RawSrgb(target); }
                catch (Exception) { srgbTarget = RawLinearProject(); }
                bool linearProject = srgbTarget;
                try { linearProject = RawLinearProject(); } catch (Exception) { }
                cameraObject = RawNewCameraObject();
                RawSetActive(cameraObject, false);
                camera = RawAddCamera(cameraObject);
                RawCameraEnabled(camera, false);
                RawSetCameraTarget(camera, target);
                RawCameraClear(camera);
                RawCameraOrthographic(camera);
                RawCameraSize(camera, worldHeight * .5f);
                RawCameraAspect(camera, worldWidth / worldHeight);
                RawCameraNear(camera, .01f);
                RawCameraFar(camera, distance * 2f + 100f);
                RawCameraHdr(camera, false);
                RawCameraMsaa(camera, false);
                try { RawCameraOcclusion(camera, false); } catch (Exception) { }
                Transform cameraTransform = RawTransform(camera);
                RawWorldPosition(cameraTransform, center - forward.normalized * distance);
                RawWorldRotation(cameraTransform, RawLookRotation(forward, up));
                RawSetActive(cameraObject, true);

                foreach (int renderer in new[] { _preferredPortraitRenderer, _preferredPortraitRenderer == 3 ? 2 : 3 }) {
                    if (!stillVisible()) return result;
                    // URP 的 RendererData 也可以限制物体层，单改 cullingMask 不够。
                    // 使用原版 StageCamera 的 UI 层或 RenderTextureManager 的 MiniMap 层；
                    // 此时包装器仍在离舞台 2048 单位的独立位置，不会进入正常屏幕。
                    string layerName = renderer == 3 ? "UI" : "MiniMap";
                    string prefix = "Renderer " + renderer + "/" + layerName + "：";
                    try {
                        int layer = RawNamedLayer(layerName);
                        if (layer < 0 || layer > 31) throw new InvalidOperationException("原版渲染层不存在");
                        pose.Wrapper.layer = layer;
                        RawCameraMask(camera, 1 << layer);
                        RawUrpRenderer(camera, renderer);
                        // 让 URP 在完整的正常渲染帧中处理摄像机，而不是在 Update 中调用
                        // Camera.Render。黑/白背景两次渲染同时验证画面确实写进了 RT，
                        // 以及在某些 Shader/URP 路径没有保留 Alpha 时恢复覆盖率。
                        var first = await ReadPairAsync(camera, target, width, height,
                            linearProject, srgbTarget, stillVisible);
                        if (!stillVisible()) return result;
                        if (first.Pixels == null) { result.Reason += prefix + first.Reason + "；"; continue; }
                        var cropped = MonsterPortraitCache.Crop(first.Pixels, out int left, out int bottom);
                        if (cropped == null) { result.Reason += prefix + "有效姿态裁剪失败；"; continue; }
                        // 包围盒中可能有大量透明空间。裁剪只能去掉留白，不能恢复已丢失的采样细节。
                        // 有效图过小时，从实际像素范围重新取景并渲染；保留已成功的首张作为安全回退。
                        if (Math.Max(cropped.Width, cropped.Height) < PortraitSize * .80f &&
                            !TouchesCaptureEdge(first.Pixels)) {
                            var refined = await RecaptureTightAsync(camera, cameraTransform, target,
                                center, right, up, forward, distance, cw, ch, width, height,
                                cropped, left, bottom, linearProject, srgbTarget, stillVisible);
                            if (!stillVisible()) return result;
                            if (refined != null) cropped = refined;
                        }
                        result.Pixels = cropped;
                        _preferredPortraitRenderer = renderer;
                        if (createImage) {
                            result.Image = CreateImage(result.Pixels, out string uploadError);
                            result.Reason = result.Image == null ? prefix + "已取得静态像素，上传失败：" + uploadError : "";
                        }
                        // 即使上传失败也保存验证过的像素，由调用方保留冻结模型显示。
                        return result;
                    } catch (Exception ex) {
                        result.Reason += prefix + ex.Message + "；";
                    } finally {
                        try { RawCameraEnabled(camera, false); } catch (Exception) { }
                        try { pose.Wrapper.layer = CaptureCamera.hiddenLayer; } catch (Exception) { }
                    }
                }
                return result;
            } catch (Exception ex) {
                result.Reason += "独立预览相机：" + ex.Message;
                return result;
            } finally {
                if (camera != null) {
                    try { RawCameraEnabled(camera, false); } catch (Exception) { }
                }
                if (cameraObject != null) {
                    try { RawSetActive(cameraObject, false); } catch (Exception) { }
                    // 保持 RT 绑定直至相机停用/销毁，避免错误回退时把画面输出到屏幕。
                    try { RawDestroy(cameraObject); } catch (Exception) { }
                }
                if (target != null) DestroyTexture(target);
                if (layerSaved) { try { pose.Wrapper.layer = previousLayer; } catch (Exception) { } }
            }
        }

        private sealed class PairResult {
            internal MonsterPortraitCache.Pixels? Pixels;
            internal string Reason = "";
        }

        private static async UniTask<PairResult> ReadPairAsync(Camera camera, RenderTexture target,
            int width, int height, bool linearProject, bool srgbTarget, Func<bool> stillVisible, bool allowEmpty = false, Texture2D? reusableReadback = null) {
            var result = new PairResult();
            RawCameraBackground(camera, Color.black);
            RawCameraEnabled(camera, true);
            await UniTask.NextFrame();
            await UniTask.NextFrame();
            if (!stillVisible()) return result;
            RawCameraEnabled(camera, false);
            if (!TryReadFrame(target, width, height, out var black, out string blackError, reusableReadback) || black == null) {
                result.Reason = "黑底读回 " + blackError; return result;
            }
            RawCameraBackground(camera, Color.white);
            RawCameraEnabled(camera, true);
            await UniTask.NextFrame();
            await UniTask.NextFrame();
            if (!stillVisible()) return result;
            RawCameraEnabled(camera, false);
            if (!TryReadFrame(target, width, height, out var white, out string whiteError, reusableReadback) || white == null) {
                result.Reason = "白底读回 " + whiteError; return result;
            }
            result.Pixels = RecoverAlpha(black, white, linearProject, srgbTarget, out string reason, allowEmpty);
            result.Reason = reason;
            return result;
        }

        // 原始像素自左下角排列：用与首次投影一致的世界轴、比例和中心换算。
        // 第二次仍然完整渲染冻结模型，不缩放、插值或重新拼接旧图片。
        private static async UniTask<MonsterPortraitCache.Pixels?> RecaptureTightAsync(Camera camera,
            Transform cameraTransform, RenderTexture original, Vector3 center, Vector3 right, Vector3 up,
            Vector3 forward, float distance, float cw, float ch, int width, int height,
            MonsterPortraitCache.Pixels crop, int left, int bottom, bool linearProject,
            bool srgbTarget, Func<bool> stillVisible) {
            RenderTexture? tighter = null;
            try {
                if (!stillVisible()) return null;
                float contentW = cw * crop.Width / width;
                float contentH = ch * crop.Height / height;
                CaptureDimensions(new Rect(0, 0, contentW, contentH),
                    out int w, out int h, out float fitW, out float fitH);
                float worldWidth = fitW * right.magnitude, worldHeight = fitH * up.magnitude;
                if (!(worldWidth > 0 && worldHeight > 0)) return null;
                Vector3 newCenter = center + right * (cw * ((left + crop.Width * .5f) / width - .5f)) +
                    up * (ch * ((bottom + crop.Height * .5f) / height - .5f));
                tighter = CaptureCamera.CreateRenderTexture(w, h, true);
                bool newSrgb = srgbTarget;
                try { newSrgb = RawSrgb(tighter); } catch (Exception) { }
                RawSetCameraTarget(camera, tighter);
                RawCameraSize(camera, worldHeight * .5f);
                RawCameraAspect(camera, worldWidth / worldHeight);
                RawWorldPosition(cameraTransform, newCenter - forward.normalized * distance);
                var second = await ReadPairAsync(camera, tighter, w, h, linearProject, newSrgb, stillVisible);
                if (!stillVisible() || second.Pixels == null || TouchesCaptureEdge(second.Pixels)) return null;
                var improved = MonsterPortraitCache.Crop(second.Pixels, out _, out _);
                if (improved == null || Math.Max(improved.Width, improved.Height) <
                    Math.Max(crop.Width, crop.Height) * 1.10f) return null;
                // 明显改变长宽比往往意味着部件丢失/裁切；不覆盖首张已验证完整的姿态。
                float shapeRatio = (float)improved.Width * crop.Height / (improved.Height * crop.Width);
                return shapeRatio >= .80f && shapeRatio <= 1.25f ? improved : null;
            } catch (Exception) { return null; }
            finally {
                try { RawCameraEnabled(camera, false); } catch (Exception) { }
                try { RawSetCameraTarget(camera, original); } catch (Exception) { }
                try { RawCameraSize(camera, ch * up.magnitude * .5f); } catch (Exception) { }
                try { RawCameraAspect(camera, cw * right.magnitude / (ch * up.magnitude)); } catch (Exception) { }
                try { RawWorldPosition(cameraTransform, center - forward.normalized * distance); } catch (Exception) { }
                if (tighter != null) DestroyTexture(tighter);
            }
        }

        private static bool TouchesCaptureEdge(MonsterPortraitCache.Pixels image) {
            int w = image.Width, h = image.Height;
            byte[] rgba = image.Rgba;
            for (int x = 0; x < w; x++)
                if (rgba[x * 4 + 3] > 8 || rgba[((h - 1) * w + x) * 4 + 3] > 8) return true;
            for (int y = 0; y < h; y++)
                if (rgba[y * w * 4 + 3] > 8 || rgba[(y * w + w - 1) * 4 + 3] > 8) return true;
            return false;
        }

        private static bool TryReadFrame(RenderTexture target, int width, int height,
            out MonsterPortraitCache.Pixels? pixels, out string reason, Texture2D? reusableReadback = null) {
            pixels = null; reason = "";
            RenderTexture? previous = null;
            bool saved = false;
            Texture2D? bitmap = null;
            try {
                if (!RawCreated(target)) { reason = "渲染目标未创建"; return false; }
                previous = RawActive(); saved = true;
                RawSetActive(target);
                bitmap = reusableReadback ?? RawNewLinearBitmap(width, height);
                RawRead(bitmap, width, height);
                RawApply(bitmap);
                // 黑/白底图的 Alpha 本身不可靠；先读取 RGB，不用旧透明图判定丢弃它。
                return TryExtractPixels(bitmap, width, height, out pixels, out reason, false);
            } catch (Exception ex) { reason = ex.Message; return false; }
            finally {
                if (saved) { try { RawSetActive(previous); } catch (Exception) { } }
                if (bitmap != null && reusableReadback == null) DestroyTexture(bitmap);
            }
        }

        // black = foreground * alpha; white = black + (1-alpha)。
        // 仅当四角有真实黑白背景、至少有 16 个有效前景像素且大部分 RGB
        // 满足普通 Alpha 合成时才接受。避免把清屏、整张不透明图或不同画面误当缓存。
        internal static MonsterPortraitCache.Pixels? RecoverAlpha(MonsterPortraitCache.Pixels black,
            MonsterPortraitCache.Pixels white, bool linearProject, bool srgbTarget, out string reason, bool allowEmpty = false) {
            reason = "";
            int w = black.Width, h = black.Height;
            if (w != white.Width || h != white.Height || w < 1 || h < 1 ||
                black.Rgba.Length != w * h * 4 || white.Rgba.Length != w * h * 4) {
                reason = "黑白底图尺寸不一致"; return null;
            }
            int corners = 0;
            foreach (int i in new[] { 0, w - 1, (h - 1) * w, w * h - 1 }) {
                int k = i * 4;
                if (black.Rgba[k] <= 12 && black.Rgba[k+1] <= 12 && black.Rgba[k+2] <= 12 &&
                    white.Rgba[k] >= 243 && white.Rgba[k+1] >= 243 && white.Rgba[k+2] >= 243) corners++;
            }
            if (corners < 3) {
                reason = "黑白清屏校验失败（有效角=" + corners + "/4；" +
                    "黑首像素=" + black.Rgba[0] + "," + black.Rgba[1] + "," + black.Rgba[2] +
                    "；白首像素=" + white.Rgba[0] + "," + white.Rgba[1] + "," + white.Rgba[2] + "）";
                return null;
            }
            var rgba = new byte[w * h * 4];
            int visible = 0, inconsistent = 0;
            bool decode = linearProject && srgbTarget;
            for (int k = 0; k < rgba.Length; k += 4) {
                float r = Channel(black.Rgba[k], decode), g = Channel(black.Rgba[k+1], decode),
                    b = Channel(black.Rgba[k+2], decode);
                float dr = Channel(white.Rgba[k], decode) - r, dg = Channel(white.Rgba[k+1], decode) - g,
                    db = Channel(white.Rgba[k+2], decode) - b;
                float lo = Math.Min(dr, Math.Min(dg, db)), hi = Math.Max(dr, Math.Max(dg, db));
                if (hi - lo > .15f || lo < -.08f) inconsistent++;
                float alpha = Math.Max(0f, Math.Min(1f, 1f - (dr + dg + db - lo - hi)));
                byte a = ToByte(alpha);
                if (a <= 2) continue;
                rgba[k] = ToByte(DisplayChannel(r / alpha, linearProject));
                rgba[k+1] = ToByte(DisplayChannel(g / alpha, linearProject));
                rgba[k+2] = ToByte(DisplayChannel(b / alpha, linearProject));
                rgba[k+3] = a;
                if (a > 8) visible++;
            }
            if (inconsistent > Math.Max(16, w * h / 20)) {
                reason = "黑白底图颜色不一致（" + inconsistent + " 像素）"; return null;
            }
            if (visible < 16 && !allowEmpty) { reason = "相机仅绘制背景，完整姿态像素=" + visible; return null; }
            return new MonsterPortraitCache.Pixels(w, h, rgba);
        }

        private static readonly float[] LinearChannels = BuildLinearChannels();
        private static float[] BuildLinearChannels() {
            var values = new float[256];
            for (int i = 0; i < values.Length; i++) {
                float x = i / 255f;
                values[i] = x <= .04045f ? x / 12.92f : (float)Math.Pow((x + .055f) / 1.055f, 2.4);
            }
            return values;
        }
        private static float Channel(byte value, bool decode) => decode ? LinearChannels[value] : value / 255f;
        private static float DisplayChannel(float x, bool encode) {
            x = Math.Max(0f, Math.Min(1f, x));
            return !encode ? x : x <= .0031308f ? x * 12.92f : 1.055f * (float)Math.Pow(x, 1.0 / 2.4) - .055f;
        }

        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawLinearProject() => QualitySettings.activeColorSpace == ColorSpace.Linear;
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawNamedLayer(string name) => LayerMask.NameToLayer(name);
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawSrgb(RenderTexture t) => t.sRGB;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Texture2D RawNewLinearBitmap(int w, int h) => new Texture2D(w, h, TextureFormat.RGBA32, false, true);
        [MethodImpl(MethodImplOptions.NoInlining)] private static GameObject RawNewCameraObject() => new GameObject("StarCompanion_PortraitCamera");
        [MethodImpl(MethodImplOptions.NoInlining)] private static Camera RawAddCamera(GameObject obj) => obj.AddComponent<Camera>();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraEnabled(Camera cam, bool value) => cam.enabled = value;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraMask(Camera cam, int mask) => cam.cullingMask = mask;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraClear(Camera cam) => cam.clearFlags = CameraClearFlags.Color;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraOrthographic(Camera cam) => cam.orthographic = true;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraSize(Camera cam, float size) => cam.orthographicSize = size;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraAspect(Camera cam, float aspect) => cam.aspect = aspect;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraNear(Camera cam, float near) => cam.nearClipPlane = near;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraFar(Camera cam, float far) => cam.farClipPlane = far;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraHdr(Camera cam, bool value) => cam.allowHDR = value;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraMsaa(Camera cam, bool value) => cam.allowMSAA = value;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraOcclusion(Camera cam, bool value) => cam.useOcclusionCulling = value;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawCameraBackground(Camera cam, Color color) => cam.backgroundColor = color;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawWorldPosition(Transform t, Vector3 pos) => t.position = pos;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawWorldRotation(Transform t, Quaternion rot) => t.rotation = rot;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Quaternion RawLookRotation(Vector3 forward, Vector3 up) => Quaternion.LookRotation(forward, up);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawUrpRenderer(Camera cam, int index) {
            UniversalAdditionalCameraData data = CameraExtensions.GetUniversalAdditionalCameraData(cam);
            data.renderType = CameraRenderType.Base;
            data.SetRenderer(index);
            data.renderShadows = false;
            data.renderPostProcessing = false;
            data.antialiasing = AntialiasingMode.None;
            data.allowXRRendering = false;
            data.requiresDepthTexture = false;
            data.requiresColorTexture = false;
        }
    }
}
