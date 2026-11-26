#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Core.Unit;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UnityEngine;
using UnityEngine.Playables;

namespace StarCompanion.Features {
    /// <summary>使用游戏原生预览对象和完整动画姿态；不从图集中提取身体碎片。</summary>
    internal static class CompanionIdlePortraitRenderer {
        private const int PortraitSize = MonsterPortraitCache.MaxSize;

        // 快照无法验证时，保留完全相同的冻结姿态，交由原生 GoWrapper 在卡片中绘制。
        // 只有这个回退路径需要继续持有动画资源与预制体句柄。
        internal sealed class FrozenPose {
            internal readonly GameObject Instance;
            internal readonly Animator Animator;
            internal readonly GoWrapper Wrapper;
            internal Rect Bounds;
            internal string LastFailure = "";
            internal string SourceDescription = "";
            private const int MaxPoseFrames = 12;
            private PlayableGraph _graph;
            private bool _hasGraph;
            private bool _disposed;
            private float _animatorSpeed = 1f;
            private bool _animatorFrozen;

            internal FrozenPose(GameObject instance, Animator animator, GoWrapper wrapper) {
                Instance = instance;
                Animator = animator;
                Wrapper = wrapper;
            }

            internal async UniTask<bool> SetClip(AnimationClip clip, float fraction, Func<bool> stillVisible) {
                ResetPlayback();
                LastFailure = "";
                SourceDescription = "片段 " + CompanionUnityCalls.Name(clip);
                float seconds = Math.Max(0f, CompanionUnityCalls.ClipLength(clip) * fraction);
                // 包装器必须处于激活状态；在 Hidden VUI 层播放，避免污染首页画面。
                if (CompanionUnityCalls.PlayBattleClip(Animator, clip, out _graph)) {
                    _hasGraph = true;
                    await UniTask.NextFrame();
                    if (!stillVisible()) return false;
                    if (CompanionUnityCalls.HoldGraph(_graph, seconds)) {
                        await UniTask.NextFrame();
                        if (stillVisible() && Measure()) return true;
                    }
                    ResetPlayback();
                }
                // 某些 HybridCLR 版本裁剪了图的 Seek/Evaluate，尝试 Clip 本身的采样入口。
                try {
                    if (CompanionUnityCalls.TryFreezeAnimator(Animator, out _animatorSpeed)) {
                        _animatorFrozen = true;
                        RawSample(clip, RawGameObject(Animator), seconds);
                        await UniTask.NextFrame();
                        if (stillVisible() && Measure()) return true;
                    }
                } catch (Exception ex) { LastFailure = "片段采样失败：" + ex.Message; }
                ResetPlayback();
                if (!stillVisible()) return false;
                // 求值接口不可用时，允许完整待机片段自然播放几帧后再停止。
                if (CompanionUnityCalls.PlayBattleClip(Animator, clip, out _graph)) {
                    _hasGraph = true;
                    for (int frame = 0; frame < MaxPoseFrames; frame++) {
                        await UniTask.NextFrame();
                        if (!stillVisible()) return false;
                        if (frame < 1 || !Measure()) continue;
                        try { RawStopGraph(_graph); }
                        catch (Exception ex) { LastFailure = "停止片段失败：" + ex.Message; break; }
                        return true;
                    }
                } else if (string.IsNullOrEmpty(LastFailure)) LastFailure = "无法播放待机片段";
                if (string.IsNullOrEmpty(LastFailure)) LastFailure = "片段未生成可见姿态";
                ResetPlayback();
                return false;
            }

            // 怪物在原版地图由 CharacterAsset.animationController 驱动；并不保证存在
            // 名为 Idle 的独立资源，甚至控制器的默认状态也不一定叫 Idle。
            internal async UniTask<bool> SetIdleState(RuntimeAnimatorController controller, float fraction,
                Func<bool> stillVisible) {
                ResetPlayback();
                LastFailure = "";
                string controllerName = CompanionUnityCalls.Name(controller);
                if (!CompanionUnityCalls.SetController(Animator, controller)) {
                    LastFailure = "无法绑定控制器 " + controllerName;
                    return false;
                }
                // 新实例上绑定控制器本身就会初始化。Rebind/Update 不可用时仍可自然更新。
                CompanionUnityCalls.Rebind(Animator);
                try { RawUpdate(Animator); } catch (Exception) { }
                int hash = 0;
                foreach (string name in new[] { "Idle", "Stand", "Standby" }) {
                    hash = CompanionUnityCalls.FindState(Animator, name);
                    if (hash != 0) break;
                }
                bool explicitIdle = false;
                if (hash != 0) {
                    try { RawPlay(Animator, hash, fraction); explicitIdle = true; }
                    catch (Exception) { /* 自然进入原版默认状态。 */ }
                    try { RawUpdate(Animator); } catch (Exception) { }
                }
                // 首选明确待机状态；无该名称/失败时按原版初始化后的默认状态采样。
                for (int attempt = 0; attempt < (explicitIdle ? 2 : 1); attempt++) {
                    if (attempt == 1) {
                        ResetPlayback();
                        if (!CompanionUnityCalls.SetController(Animator, controller)) {
                            LastFailure = "无法重新绑定控制器 " + controllerName;
                            return false;
                        }
                        CompanionUnityCalls.Rebind(Animator);
                        try { RawUpdate(Animator); } catch (Exception) { }
                    }
                    string source = explicitIdle && attempt == 0 ? "明确待机状态" : "默认状态";
                    SourceDescription = "控制器 " + controllerName + " / " + source;
                    for (int frame = 0; frame < MaxPoseFrames; frame++) {
                        await UniTask.NextFrame();
                        if (!stillVisible()) return false;
                        if (frame < 1 || !Measure()) continue;
                        int state = CompanionUnityCalls.CurrentState(Animator);
                        // 需要实际进入控制器状态，不能把未求值的预制体当成待机画面。
                        if (state == 0) { LastFailure = "控制器尚未进入有效状态"; continue; }
                        if (explicitIdle && attempt == 0 && state != hash) {
                            // FindState 可能返回 shortNameHash；用 IsName 判断避免只比较完整路径。
                            bool isIdle = false;
                            foreach (string name in new[] { "Idle", "Stand", "Standby" })
                                if (CompanionUnityCalls.TryActionProgress(Animator, name, out _, out _)) {
                                    isIdle = true; break;
                                }
                            if (!isIdle) { LastFailure = "明确待机状态已退出"; break; }
                        }
                        if (!CompanionUnityCalls.TryFreezeAnimator(Animator, out _animatorSpeed)) {
                            LastFailure = "无法冻结控制器姿态";
                            break;
                        }
                        _animatorFrozen = true;
                        await UniTask.NextFrame();
                        if (!stillVisible()) return false;
                        if (Measure()) {
                            AnimationClip? current = CompanionUnityCalls.MotionClip(Animator, false);
                            SourceDescription += " / state=" + state + (current == null ? "" :
                                " / clip=" + CompanionUnityCalls.Name(current));
                            return true;
                        }
                        break;
                    }
                }
                if (string.IsNullOrEmpty(LastFailure)) LastFailure = "控制器未生成可见姿态";
                ResetPlayback();
                return false;
            }

            internal bool Measure() {
                if (!TryPoseRect(Instance, Wrapper.cachedTransform, out Rect rect, out string reason)) {
                    LastFailure = reason;
                    return false;
                }
                Bounds = rect;
                LastFailure = "";
                return true;
            }

            private void ResetPlayback() {
                if (_hasGraph) CompanionUnityCalls.DestroyBattleGraph(_graph);
                _hasGraph = false;
                _graph = default;
                if (_animatorFrozen) CompanionUnityCalls.RestoreAnimatorSpeed(Animator, _animatorSpeed);
                _animatorFrozen = false;
                CompanionUnityCalls.ClearController(Animator);
            }

            internal void Dispose(GGraph? graph = null) {
                if (_disposed) return;
                _disposed = true;
                ResetPlayback();
                // GGraph/GoWrapper 负责销毁临时角色实例。
                try {
                    if (graph != null && !graph.isDisposed) graph.Dispose();
                    else Wrapper.Dispose();
                } catch (Exception) { CompanionUnityCalls.Destroy(Instance); }
            }
        }

        internal static FrozenPose? CreatePose(GameObject instance, Animator animator, out string reason) {
            reason = "";
            GoWrapper? wrapper = null;
            try {
                wrapper = new GoWrapper(instance);
                // FairyGUI.DisplayObject.CreateGameObject 明确调用 SetActive(false)。
                // 普通桌宠挂入 GGraph 后会自动激活；离屏包装器没有父容器，不会自动激活。
                // 必须先切到隐藏层并远离舞台，再显式启用包装器与预览实例。
                wrapper.layer = CaptureCamera.hiddenLayer;
                wrapper.SetPosition(2048f, 2048f, 0f);
                RawSetActive(wrapper.gameObject, true);
                RawSetActive(instance, true);
                if (!RawActiveInHierarchy(wrapper.gameObject) || !RawActiveInHierarchy(instance))
                    throw new InvalidOperationException("离屏包装器或预览实例未激活");
                try { RawAlwaysAnimate(animator); } catch (Exception) { }
                CompanionUnityCalls.ClearController(animator);
                return new FrozenPose(instance, animator, wrapper);
            } catch (Exception ex) {
                reason = ex.Message;
                if (wrapper != null) { try { wrapper.Dispose(); } catch (Exception) { } }
                return null;
            }
        }

        internal static IEnumerable<AnimationClip> IdleClips(IEnumerable<AnimationClip>? clips) {
            if (clips == null) yield break;
            var preferred = new List<AnimationClip>();
            var alternatives = new List<AnimationClip>();
            foreach (AnimationClip clip in clips) {
                if (clip == null) continue;
                string name = CompanionUnityCalls.Name(clip);
                if (name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) preferred.Add(clip);
                else if (IsIdleName(name)) alternatives.Add(clip);
            }
            foreach (AnimationClip clip in preferred) yield return clip;
            foreach (AnimationClip clip in alternatives) yield return clip;
        }

        private static bool IsIdleName(string name) {
            // 只接受实际待机名称/常见带前后缀的命名，不拿任意战斗动作代替。
            return name.StartsWith("Idle", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("_Idle", StringComparison.OrdinalIgnoreCase) ||
                name.IndexOf("_Idle_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.Equals("Stand", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Stand_", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("_Stand", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Standby", StringComparison.OrdinalIgnoreCase);
        }

        internal static AnimationClip[] ControllerClips(RuntimeAnimatorController? controller) {
            if (controller == null) return Array.Empty<AnimationClip>();
            try { return RawControllerClips(controller) ?? Array.Empty<AnimationClip>(); }
            catch (Exception) { return Array.Empty<AnimationClip>(); }
        }

        internal static NTexture? Capture(FrozenPose pose, out MonsterPortraitCache.Pixels? pixels,
            out string reason, bool allowNative = true) {
            NTexture? image = CaptureDirect(pose, out pixels, out reason);
            if (image != null || pixels != null || !allowNative || pose.Wrapper.parent != null) return image;
            // 游戏自身 DisplayObject.GetScreenShot 使用原生 ReadPixels/Apply，作为 Mod 直接读回失败时的备用路径。
            string directError = reason;
            image = CaptureViaFairyGui(pose, out pixels, out string nativeError);
            reason = image != null ? nativeError : directError + "；原版截图：" + nativeError;
            return image;
        }

        private static void CaptureDimensions(Rect rect, out int width, out int height,
            out float contentWidth, out float contentHeight) {
            float longest = Math.Max(.001f, Math.Max(rect.width, rect.height));
            width = Math.Max(1, Math.Min(PortraitSize, (int)Math.Ceiling(PortraitSize * rect.width / longest)));
            height = Math.Max(1, Math.Min(PortraitSize, (int)Math.Ceiling(PortraitSize * rect.height / longest)));
            float unitsPerPixel = longest * 1.06f / PortraitSize;
            contentWidth = width * unitsPerPixel;
            contentHeight = height * unitsPerPixel;
        }

        private static NTexture? CaptureDirect(FrozenPose pose, out MonsterPortraitCache.Pixels? pixels, out string reason) {
            pixels = null;
            reason = "";
            RenderTexture? target = null, oldTarget = null;
            Camera? captureCamera = null;
            RenderTexture? previousCameraTarget = null;
            bool saved = false, layerSaved = false;
            int previousLayer = CaptureCamera.hiddenLayer;
            try {
                if (!pose.Measure()) { reason = "完整姿态没有可见范围：" + pose.LastFailure; return null; }
                Rect rect = pose.Bounds;
                CaptureDimensions(rect, out int width, out int height, out float contentWidth, out float contentHeight);
                // 先以真实姿态长宽比生成矩形截图，再按 Alpha 裁剪。不是固定 256×256 方图。
                target = CaptureCamera.CreateRenderTexture(width, height, true);
                oldTarget = RawActive(); saved = true;
                try {
                    CaptureCamera.CheckMain();
                    captureCamera = RawCaptureCamera();
                    if (captureCamera != null) previousCameraTarget = RawCameraTarget(captureCamera);
                } catch (Exception) { captureCamera = null; }
                previousLayer = pose.Wrapper.layer; layerSaved = true;
                pose.Wrapper.layer = CaptureCamera.layer;
                var offset = new Vector2(contentWidth * .5f - rect.center.x, contentHeight * .5f - rect.center.y);
                CaptureCamera.Capture(pose.Wrapper, target, contentHeight, offset);
                if (!TryReadPixels(target, width, height, out var full, out reason) || full == null) return null;
                pixels = MonsterPortraitCache.Crop(full, out int left, out int bottom);
                if (pixels == null) { reason = "裁剪后的待机姿态无有效像素"; return null; }
                NTexture? result = CreateImage(pixels, out string uploadError);
                if (result != null) return result;
                // 静态纹理上传失败时仍显示已验证的 GPU 截图，并保存裁剪后的 CPU 像素。
                var region = new Rect(left, height - bottom - pixels.Height, pixels.Width, pixels.Height);
                result = new NTexture(target, region) { destroyMethod = DestroyMethod.None };
                target = null;
                reason = "静态纹理上传失败，使用裁剪后的 GPU 图片：" + uploadError;
                return result;
            } catch (Exception ex) { reason = "原生截图失败：" + ex.Message; return null; }
            finally {
                if (layerSaved) { try { pose.Wrapper.layer = previousLayer; } catch (Exception) { } }
                if (captureCamera != null) { try { RawSetCameraTarget(captureCamera, previousCameraTarget); } catch (Exception) { } }
                if (saved) { try { RawSetActive(oldTarget); } catch (Exception) { } }
                if (target != null) DestroyTexture(target);
            }
        }

        private static NTexture? CaptureViaFairyGui(FrozenPose pose, out MonsterPortraitCache.Pixels? pixels,
            out string reason) {
            pixels = null; reason = "";
            Container? frame = null;
            Texture2D? bitmap = null;
            RenderTexture? oldTarget = null, oldCameraTarget = null;
            Camera? camera = null;
            bool saved = false, moved = false;
            try {
                if (!pose.Measure()) { reason = pose.LastFailure; return null; }
                Rect rect = pose.Bounds;
                CaptureDimensions(rect, out int width, out int height, out float contentWidth, out float contentHeight);
                // 原版 GetScreenShot 自身会保存和恢复 RenderTexture.active；Mod 侧读不到
                // 该属性时仍允许尝试原版入口，不能再次被同一个 ECall 阻断。
                try { oldTarget = RawActive(); saved = true; } catch (Exception) { }
                // 脱离临时容器时 FairyGUI 会停用包装器，先确保冻结控制器状态可以保留。
                // 若该接口不可用，跳过需要重新挂载的备用路径，保住原先可显示的姿态。
                RawKeepAnimatorState(pose.Animator);
                try {
                    CaptureCamera.CheckMain(); camera = RawCaptureCamera();
                    if (camera != null) oldCameraTarget = RawCameraTarget(camera);
                } catch (Exception) { camera = null; }
                // 独立临时容器，不改动卡片/首页的可见控件。先移到屏幕外再激活。
                frame = new Container("StarCompanion_PortraitCapture");
                frame.layer = CaptureCamera.hiddenLayer;
                frame.SetPosition(2048f, 2048f, 0f);
                frame.SetSize(contentWidth, contentHeight);
                RawSetActive(frame.gameObject, true);
                frame.AddChild(pose.Wrapper);
                moved = true;
                pose.Wrapper.SetPosition(contentWidth * .5f - rect.center.x,
                    contentHeight * .5f - rect.center.y, 0f);
                // Container.SetChildrenLayer 只改包装器自身层，显式同步怪物全部部件。
                pose.Wrapper.layer = CaptureCamera.layer;
                RawSetActive(pose.Wrapper.gameObject, true);
                bitmap = frame.GetScreenShot(null, height / contentHeight);
                if (bitmap == null) { reason = "原版截图未返回纹理"; return null; }
                int w = RawWidth(bitmap), h = RawHeight(bitmap);
                if (w < 1 || h < 1 || w > PortraitSize || h > PortraitSize) {
                    reason = "原版截图尺寸无效：" + w + "x" + h; return null;
                }
                if (!TryExtractPixels(bitmap, w, h, out var full, out reason) || full == null) return null;
                pixels = MonsterPortraitCache.Crop(full, out int left, out int bottom);
                if (pixels == null) { reason = "原版截图裁剪失败"; return null; }
                NTexture? result = CreateImage(pixels, out string uploadError);
                if (result != null) return result;
                // 原版截图已得到可用 Texture2D，即使重新上传失败也可用 UV 裁剪来显示。
                result = new NTexture(bitmap, new Rect(left, h - bottom - pixels.Height,
                    pixels.Width, pixels.Height)) { destroyMethod = DestroyMethod.None };
                bitmap = null;
                reason = "静态纹理上传失败，使用原版裁剪纹理：" + uploadError;
                return result;
            } catch (Exception ex) { reason = ex.Message; return null; }
            finally {
                if (frame != null) {
                    // 不让临时容器销毁仍要作为备用显示的完整怪物。
                    try {
                        if (pose.Wrapper.parent == frame) {
                            moved = true;
                            frame.RemoveChild(pose.Wrapper, false);
                        }
                    } catch (Exception) { }
                    try { if (pose.Wrapper.parent != frame) frame.Dispose(); } catch (Exception) { }
                }
                if (moved) {
                    try {
                        pose.Wrapper.layer = CaptureCamera.hiddenLayer;
                        pose.Wrapper.SetPosition(2048f, 2048f, 0f);
                        RawSetActive(pose.Wrapper.gameObject, true);
                    } catch (Exception) { }
                }
                if (camera != null) { try { RawSetCameraTarget(camera, oldCameraTarget); } catch (Exception) { } }
                if (saved) { try { RawSetActive(oldTarget); } catch (Exception) { } }
                if (bitmap != null) DestroyTexture(bitmap);
            }
        }

        private static bool TryReadPixels(RenderTexture target, int width, int height,
            out MonsterPortraitCache.Pixels? pixels, out string reason) {
            pixels = null;
            Texture2D? bitmap = null;
            try {
                RawSetActive(target);
                bitmap = NewBitmap(width, height);
                RawRead(bitmap, width, height);
                return TryExtractPixels(bitmap, width, height, out pixels, out reason);
            } catch (Exception ex) { reason = "GPU 读回不可用：" + ex.Message; return false; }
            finally { if (bitmap != null) DestroyTexture(bitmap); }
        }

        private static bool TryExtractPixels(Texture2D bitmap, int width, int height,
            out MonsterPortraitCache.Pixels? pixels, out string reason) {
            pixels = null;
            int count = width * height;
            string rawError = "", colorError = "", color32Error = "";
            // 优先非泛型 RGBA32 数据接口，避免生成大量 Color 对象；裁剪后直接保存同一数组。
            try {
                byte[] bytes = RawBytes(bitmap);
                if (bytes != null && bytes.Length == count * 4 && MonsterPortraitCache.HasVisiblePixels(bytes)) {
                    pixels = new MonsterPortraitCache.Pixels(width, height, bytes); reason = ""; return true;
                }
                rawError = "无有效 RGBA 像素";
            } catch (Exception ex) { rawError = ex.Message; }
            var rgba = new byte[count * 4];
            // 游戏 ErasureMasker 原生使用 GetPixels；优先使用已知存在的接口作为回退。
            try {
                Color[] colors = RawColors(bitmap);
                if (colors == null || colors.Length != count) throw new InvalidOperationException("像素数不符");
                for (int i = 0; i < count; i++) {
                    int k = i * 4;
                    rgba[k] = ToByte(colors[i].r); rgba[k + 1] = ToByte(colors[i].g);
                    rgba[k + 2] = ToByte(colors[i].b); rgba[k + 3] = ToByte(colors[i].a);
                }
                if (MonsterPortraitCache.HasVisiblePixels(rgba)) {
                    pixels = new MonsterPortraitCache.Pixels(width, height, rgba); reason = ""; return true;
                }
                colorError = "截图完全透明或有效像素过少";
            } catch (Exception ex) { colorError = ex.Message; }
            try {
                Color32[] colors = RawPixels(bitmap);
                if (colors == null || colors.Length != count) throw new InvalidOperationException("像素数不符");
                for (int i = 0; i < count; i++) {
                    int k = i * 4;
                    rgba[k] = colors[i].r; rgba[k + 1] = colors[i].g;
                    rgba[k + 2] = colors[i].b; rgba[k + 3] = colors[i].a;
                }
                if (MonsterPortraitCache.HasVisiblePixels(rgba)) {
                    pixels = new MonsterPortraitCache.Pixels(width, height, rgba); reason = ""; return true;
                }
                color32Error = "截图完全透明或有效像素过少";
            } catch (Exception ex) { color32Error = ex.Message; }
            reason = "像素读取失败：Raw=" + rawError + "；Color=" + colorError + "；Color32=" + color32Error;
            return false;
        }

        private static Texture2D NewBitmap(int width, int height) {
            // 游戏 DisplayObject/ShadowTextureCreator 使用显式 linear 参数的 RGBA32 构造函数。
            try { return RawNewBitmap(width, height); }
            catch (Exception) { return RawNewBitmapLegacy(width, height); }
        }

        private static byte ToByte(float value) => (byte)(Math.Max(0f, Math.Min(1f, value)) * 255f + .5f);

        // 缓存命中只上传最终静态纹理，完全绕过 Addressables、Animator、CaptureCamera。
        internal static NTexture? CreateImage(MonsterPortraitCache.Pixels pixels, out string reason) {
            reason = "";
            Texture2D? bitmap = null;
            try {
                bitmap = NewBitmap(pixels.Width, pixels.Height);
                int count = pixels.Width * pixels.Height;
                byte[] rgba = pixels.Rgba;
                try { RawLoadBytes(bitmap, rgba); }
                catch (Exception) {
                    try {
                        var colors = new Color[count];
                        for (int i = 0; i < count; i++) {
                            int k = i * 4;
                            colors[i] = new Color(rgba[k] / 255f, rgba[k + 1] / 255f,
                                rgba[k + 2] / 255f, rgba[k + 3] / 255f);
                        }
                        RawSetColors(bitmap, colors);
                    } catch (Exception) {
                        var colors = new Color32[count];
                        for (int i = 0; i < count; i++) {
                            int k = i * 4;
                            colors[i] = new Color32(rgba[k], rgba[k + 1], rgba[k + 2], rgba[k + 3]);
                        }
                        RawSetPixels(bitmap, colors);
                    }
                }
                RawApply(bitmap);
                try { RawClamp(bitmap); } catch (Exception) { }
                try { RawBilinear(bitmap); } catch (Exception) { }
                var image = new NTexture(bitmap) { destroyMethod = DestroyMethod.None };
                bitmap = null;
                return image;
            } catch (Exception ex) { reason = ex.Message; return null; }
            finally { if (bitmap != null) DestroyTexture(bitmap); }
        }

        internal static bool AttachFrozenPose(FrozenPose pose, GLoader slot, out GGraph? graph) {
            graph = null;
            if (slot.isDisposed || slot.parent == null || !pose.Measure()) return false;
            try {
                var view = new GGraph { name = "StarCompanion_FrozenMonsterPortrait", touchable = false };
                graph = view;
                view.SetNativeObject(pose.Wrapper);
                return PlaceFrozenPose(pose, view, slot, false);
            } catch (Exception) { return false; }
        }

        private static bool PlaceFrozenPose(FrozenPose pose, GGraph view, GLoader slot, bool remeasure) {
            GComponent card = slot.parent;
            card.AddChildAt(view, card.GetChildIndex(slot) + 1);
            // 显式切回卡片所在 UI 层，避免此前设置 Hidden VUI 后父层无法覆盖。
            pose.Wrapper.layer = slot.displayObject.layer;
            if (remeasure && !pose.Measure()) return false;
            Rect rect = pose.Bounds;
            float scale = Math.Min(slot.width / Math.Max(.001f, rect.width),
                slot.height / Math.Max(.001f, rect.height)) / 1.04f;
            view.displayObject.scale = Vector2.one * scale;
            view.SetXY(slot.x + slot.width * .5f - rect.center.x * scale,
                slot.y + slot.height * .5f - rect.center.y * scale);
            slot.visible = false;
            return true;
        }

        internal static bool ParkFrozenPose(FrozenPose pose, GGraph view) {
            if (view.isDisposed || view.parent == null) return false;
            try {
                // FairyGUI 脱离父节点会停用 GameObject。只有原生 Animator 支持保存状态时
                // 才允许会话复用冻结实例；否则保持旧版释放路径，避免恢复成未采样姿态。
                RawKeepAnimatorState(pose.Animator);
                pose.Wrapper.layer = CaptureCamera.hiddenLayer;
                view.RemoveFromParent();
                return view.parent == null;
            } catch (Exception) { return false; }
        }

        internal static bool ReattachFrozenPose(FrozenPose pose, GGraph view, GLoader slot) {
            if (view.isDisposed || view.parent != null || slot.isDisposed || slot.parent == null) return false;
            try {
                if (PlaceFrozenPose(pose, view, slot, true)) return true;
            } catch (Exception) { }
            // 调用方释放无效的旧实例及其资源，再按正常待机流程重新生成。
            try { slot.visible = true; } catch (Exception) { }
            return false;
        }

        private static bool TryPoseRect(GameObject instance, Transform relative, out Rect rect, out string reason) {
            rect = default;
            reason = "";
            try {
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                if (!RawActiveInHierarchy(instance)) { reason = "预览实例未激活"; return false; }
                int total = 0, active = 0, visible = 0;
                foreach (Renderer renderer in RawRenderers(instance)) {
                    total++;
                    if (renderer == null || !RawEnabled(renderer) || !RawActiveInHierarchy(RawGameObject(renderer))) continue;
                    active++;
                    if (renderer is SpriteRenderer sprite) {
                        if (RawSprite(sprite) == null) continue;
                        try { if (RawAlpha(sprite) <= .01f) continue; } catch (Exception) { }
                    } else if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                    Bounds bounds = RawBounds(renderer);
                    if (bounds.size.x <= .0001f || bounds.size.y <= .0001f) continue;
                    visible++;
                    // 优先使用每个 Renderer 的本地包围盒，避免先转世界 AABB
                    // 再转回 UI 坐标造成旋转部件的边界重复膨胀。接口不可用仍保留完整世界边界。
                    try {
                        Bounds local = RawLocalBounds(renderer);
                        if (local.size.x > .0001f && local.size.y > .0001f) {
                            Transform tr = RawTransform(renderer);
                            Rect localRect = ProjectBounds(local, relative, tr);
                            x0 = Math.Min(x0, localRect.xMin); x1 = Math.Max(x1, localRect.xMax);
                            y0 = Math.Min(y0, localRect.yMin); y1 = Math.Max(y1, localRect.yMax);
                            continue;
                        }
                    } catch (Exception) { }
                    Rect worldRect = ProjectBounds(bounds, relative, null);
                    x0 = Math.Min(x0, worldRect.xMin); x1 = Math.Max(x1, worldRect.xMax);
                    y0 = Math.Min(y0, worldRect.yMin); y1 = Math.Max(y1, worldRect.yMax);
                }
                if (x1 <= x0 || y1 <= y0 || float.IsNaN(x0) || float.IsNaN(y0) ||
                    float.IsInfinity(x1) || float.IsInfinity(y1)) {
                    reason = "无有效渲染边界（Renderer=" + total + "，激活=" + active + "，有图=" + visible + "）";
                    return false;
                }
                rect = Rect.MinMaxRect(x0, y0, x1, y1);
                return true;
            } catch (Exception ex) {
                // 已有桌宠点击范围使用同一完整 SpriteRenderer 集合，作为兼容路径。
                if (CompanionUnityCalls.TrySpriteRect(instance, relative, out rect)) return true;
                reason = "渲染边界读取失败：" + ex.Message;
                return false;
            }
        }

        private static Rect ProjectBounds(Bounds bounds, Transform relative, Transform? source) {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            for (int i = 0; i < 8; i++) {
                var p = new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x,
                    (i & 2) == 0 ? bounds.min.y : bounds.max.y, (i & 4) == 0 ? bounds.min.z : bounds.max.z);
                Vector3 v = RawInverse(relative, source != null ? RawTransformPoint(source, p) : p);
                x0 = Math.Min(x0, v.x); x1 = Math.Max(x1, v.x);
                y0 = Math.Min(y0, -v.y); y1 = Math.Max(y1, -v.y);
            }
            if (float.IsNaN(x0) || float.IsNaN(y0) || float.IsInfinity(x1) || float.IsInfinity(y1))
                throw new InvalidOperationException("无效的渲染边界");
            return Rect.MinMaxRect(x0, y0, x1, y1);
        }

        internal static bool IsUsable(NTexture image) {
            if (image.disposed) return false;
            Texture? texture = image.nativeTexture;
            if (texture == null) return false;
            if (texture is RenderTexture rt) {
                try { return RawCreated(rt); } catch (Exception) { }
            }
            return true;
        }

        internal static void Release(NTexture image) {
            Texture? texture = null;
            try { texture = image.nativeTexture; } catch (Exception) { }
            try { image.Dispose(); } catch (Exception) { }
            if (texture != null) DestroyTexture(texture);
        }
        private static void DestroyTexture(Texture texture) { try { RawDestroy(texture); } catch (Exception) { } }

        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetActive(GameObject obj, bool value) => obj.SetActive(value);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawKeepAnimatorState(Animator a) => a.keepAnimatorControllerStateOnDisable = true;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawAlwaysAnimate(Animator a) => a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Camera? RawCaptureCamera() => GameObject.Find(CaptureCamera.Name)?.GetComponent<CaptureCamera>()?.cachedCamera;
        [MethodImpl(MethodImplOptions.NoInlining)] private static RenderTexture? RawCameraTarget(Camera camera) => camera.targetTexture;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetCameraTarget(Camera camera, RenderTexture? target) => camera.targetTexture = target;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawPlay(Animator a, int hash, float t) => a.Play(hash, 0, t);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawUpdate(Animator a) => a.Update(0f);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSample(AnimationClip c, GameObject obj, float t) => c.SampleAnimation(obj, t);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawStopGraph(PlayableGraph graph) => graph.Stop();
        [MethodImpl(MethodImplOptions.NoInlining)] private static AnimationClip[] RawControllerClips(RuntimeAnimatorController c) => c.animationClips;
        [MethodImpl(MethodImplOptions.NoInlining)] private static GameObject RawGameObject(Component c) => c.gameObject;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Renderer[] RawRenderers(GameObject obj) => obj.GetComponentsInChildren<Renderer>(true);
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawEnabled(Renderer r) => r.enabled;
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawActiveInHierarchy(GameObject obj) => obj.activeInHierarchy;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Sprite RawSprite(SpriteRenderer r) => r.sprite;
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RawAlpha(SpriteRenderer r) => r.color.a;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Bounds RawBounds(Renderer r) => r.bounds;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Vector3 RawInverse(Transform t, Vector3 p) => t.InverseTransformPoint(p);
        [MethodImpl(MethodImplOptions.NoInlining)] private static RenderTexture RawActive() => RenderTexture.active;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetActive(RenderTexture? rt) => RenderTexture.active = rt;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Texture2D RawNewBitmap(int width, int height) => new Texture2D(width, height, TextureFormat.RGBA32, false, false);
        [MethodImpl(MethodImplOptions.NoInlining)] private static Texture2D RawNewBitmapLegacy(int width, int height) => new Texture2D(width, height, TextureFormat.RGBA32, false);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawRead(Texture2D t, int width, int height) => t.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
        [MethodImpl(MethodImplOptions.NoInlining)] private static byte[] RawBytes(Texture2D t) => t.GetRawTextureData();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawLoadBytes(Texture2D t, byte[] bytes) => t.LoadRawTextureData(bytes);
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawWidth(Texture t) => t.width;
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawHeight(Texture t) => t.height;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Bounds RawLocalBounds(Renderer r) => r.localBounds;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Transform RawTransform(Component c) => c.transform;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Vector3 RawTransformPoint(Transform t, Vector3 p) => t.TransformPoint(p);
        [MethodImpl(MethodImplOptions.NoInlining)] private static Color32[] RawPixels(Texture2D t) => t.GetPixels32();
        [MethodImpl(MethodImplOptions.NoInlining)] private static Color[] RawColors(Texture2D t) => t.GetPixels();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetPixels(Texture2D t, Color32[] pixels) => t.SetPixels32(pixels);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetColors(Texture2D t, Color[] pixels) => t.SetPixels(pixels);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawApply(Texture2D t) => t.Apply();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawClamp(Texture2D t) => t.wrapMode = TextureWrapMode.Clamp;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawBilinear(Texture2D t) => t.filterMode = FilterMode.Bilinear;
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawCreated(RenderTexture texture) => texture.IsCreated();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawDestroy(UnityEngine.Object obj) => UnityEngine.Object.Destroy(obj);
    }
}
