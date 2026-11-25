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
        private const int PortraitSize = 256;
        private const float Padding = 1.12f;

        // 快照无法验证时，保留完全相同的冻结姿态，交由原生 GoWrapper 在卡片中绘制。
        // 只有这个回退路径需要继续持有动画资源与预制体句柄。
        internal sealed class FrozenPose {
            internal readonly GameObject Instance;
            internal readonly Animator Animator;
            internal readonly GoWrapper Wrapper;
            internal Rect Bounds;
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

            internal async UniTask<bool> SetClip(AnimationClip clip, float fraction) {
                ResetPlayback();
                float seconds = Math.Max(0f, CompanionUnityCalls.ClipLength(clip) * fraction);
                // 游戏的 CharacterAnimator.PlayAnimationByPlayable 也使用同一个 PlayClip API。
                // 先让原生图真正求值，避免刚 Rebind 的 Animator 仍显示空 Sprite。
                if (CompanionUnityCalls.PlayBattleClip(Animator, clip, out _graph)) {
                    _hasGraph = true;
                    await UniTask.NextFrame();
                    if (CompanionUnityCalls.HoldGraph(_graph, seconds)) {
                        await UniTask.NextFrame();
                        if (Measure()) return true;
                    }
                    ResetPlayback();
                }
                // 某些 HybridCLR 版本裁剪了图的 Seek/Evaluate，尝试 Clip 本身的采样入口。
                try {
                    if (CompanionUnityCalls.TryFreezeAnimator(Animator, out _animatorSpeed)) {
                        _animatorFrozen = true;
                        RawSample(clip, RawGameObject(Animator), seconds);
                        await UniTask.NextFrame();
                        if (Measure()) return true;
                    }
                } catch (Exception) { }
                ResetPlayback();
                // 最后使用已经自然更新的完整动画帧，并停止图；不是 Sprite 碎片回退。
                if (CompanionUnityCalls.PlayBattleClip(Animator, clip, out _graph)) {
                    _hasGraph = true;
                    await UniTask.NextFrame();
                    await UniTask.NextFrame();
                    try { RawStopGraph(_graph); }
                    catch (Exception) { ResetPlayback(); return false; }
                    return Measure();
                }
                return false;
            }

            internal async UniTask<bool> SetIdleState(RuntimeAnimatorController controller, float fraction) {
                ResetPlayback();
                if (!CompanionUnityCalls.SetController(Animator, controller) ||
                    !CompanionUnityCalls.Rebind(Animator)) return false;
                int hash = 0;
                foreach (string name in new[] { "Idle", "Stand", "Standby" }) {
                    hash = CompanionUnityCalls.FindState(Animator, name);
                    if (hash != 0) break;
                }
                if (hash == 0) return false;
                try {
                    RawPlay(Animator, hash, fraction);
                    try { RawUpdate(Animator); } catch (Exception) { }
                    await UniTask.NextFrame();
                    if (!CompanionUnityCalls.TryFreezeAnimator(Animator, out _animatorSpeed)) return false;
                    _animatorFrozen = true;
                    return Measure();
                } catch (Exception) { return false; }
            }

            internal bool Measure() {
                if (!TryPoseRect(Instance, Wrapper.cachedTransform, out Rect rect)) return false;
                Bounds = rect;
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

        internal static FrozenPose? CreatePose(GameObject instance, Animator animator) {
            GoWrapper? wrapper = null;
            try {
                // 与 ExternalAssetManager.PlayAnimationInUI 使用完全相同的角色包装器。
                wrapper = new GoWrapper(instance);
                wrapper.layer = CaptureCamera.hiddenLayer;
                wrapper.SetPosition(2048f, 2048f, 0f);
                // 隐藏层中的 Animator 仍需更新精灵和骨骼，不能因相机不可见而裁剪动画。
                try { RawAlwaysAnimate(animator); } catch (Exception) { }
                CompanionUnityCalls.ClearController(animator);
                return new FrozenPose(instance, animator, wrapper);
            } catch (Exception) {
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

        internal static NTexture? Capture(FrozenPose pose, out string reason) {
            reason = "";
            RenderTexture? target = null;
            RenderTexture? oldTarget = null;
            Camera? captureCamera = null;
            RenderTexture? previousCameraTarget = null;
            bool saved = false;
            try {
                if (!pose.Measure()) { reason = "完整姿态没有可见范围"; return null; }
                Rect rect = pose.Bounds;
                float size = Math.Max(.001f, Math.Max(rect.width, rect.height) * Padding);
                // FairyGUI 原生 CaptureCamera.Capture 已经负责正交投影、透明背景、
                // UI 方向、RenderTexture 与 VUI 层，不再创建自定义 Camera 或逐项设置属性。
                target = CaptureCamera.CreateRenderTexture(PortraitSize, PortraitSize, true);
                oldTarget = RawActive(); saved = true;
                // 原生 Capture 会修改共享相机的目标纹理，结束后还原。
                try {
                    CaptureCamera.CheckMain();
                    captureCamera = RawCaptureCamera();
                    if (captureCamera != null) previousCameraTarget = RawCameraTarget(captureCamera);
                } catch (Exception) { captureCamera = null; }
                pose.Wrapper.layer = CaptureCamera.layer;
                var offset = new Vector2(size * .5f - rect.center.x, size * .5f - rect.center.y);
                CaptureCamera.Capture(pose.Wrapper, target, size, offset);
                // 可读回时检查透明图；GPU 纹理本身直接给 FairyGUI，不再二次生成贴图。
                // 读回接口不可用时，改走冻结 GoWrapper，避免把不可验证的空纹理缓存下来。
                if (!TryValidate(target, out reason)) return null;
                var result = new NTexture(target) { destroyMethod = DestroyMethod.None };
                target = null;
                return result;
            } catch (Exception ex) { reason = "原生截图失败：" + ex.Message; return null; }
            finally {
                try { pose.Wrapper.layer = CaptureCamera.hiddenLayer; } catch (Exception) { }
                if (captureCamera != null) { try { RawSetCameraTarget(captureCamera, previousCameraTarget); } catch (Exception) { } }
                if (saved) { try { RawSetActive(oldTarget); } catch (Exception) { } }
                if (target != null) DestroyTexture(target);
            }
        }

        private static bool TryValidate(RenderTexture target, out string reason) {
            Texture2D? bitmap = null;
            try {
                RawSetActive(target);
                bitmap = RawNewBitmap();
                RawRead(bitmap);
                int count = 0;
                try {
                    foreach (Color32 pixel in RawPixels(bitmap))
                        if (pixel.a > 8 && ++count >= 16) { reason = ""; return true; }
                } catch (Exception) {
                    count = 0;
                    foreach (Color pixel in RawColors(bitmap))
                        if (pixel.a > 8f / 255f && ++count >= 16) { reason = ""; return true; }
                }
                reason = "截图完全透明或有效像素过少";
                return false;
            } catch (Exception ex) { reason = "GPU 读回验证不可用：" + ex.Message; return false; }
            finally { if (bitmap != null) DestroyTexture(bitmap); }
        }

        internal static bool AttachFrozenPose(FrozenPose pose, GLoader slot, out GGraph? graph) {
            graph = null;
            if (slot.isDisposed || slot.parent == null || !pose.Measure()) return false;
            try {
                GComponent card = slot.parent;
                var view = new GGraph { name = "StarCompanion_FrozenMonsterPortrait", touchable = false };
                graph = view;
                view.SetNativeObject(pose.Wrapper);
                card.AddChildAt(view, card.GetChildIndex(slot) + 1);
                // 显式切回卡片所在 UI 层，避免此前设置 Hidden VUI 后父层无法覆盖。
                pose.Wrapper.layer = slot.displayObject.layer;
                Rect rect = pose.Bounds;
                float scale = Math.Min(slot.width / Math.Max(.001f, rect.width),
                    slot.height / Math.Max(.001f, rect.height)) / Padding;
                view.displayObject.scale = Vector2.one * scale;
                view.SetXY(slot.x + slot.width * .5f - rect.center.x * scale,
                    slot.y + slot.height * .5f - rect.center.y * scale);
                slot.visible = false;
                return true;
            } catch (Exception) { return false; }
        }

        private static bool TryPoseRect(GameObject instance, Transform relative, out Rect rect) {
            rect = default;
            try {
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                foreach (Renderer renderer in RawRenderers(instance)) {
                    if (renderer == null || !RawEnabled(renderer) || !RawActiveInHierarchy(RawGameObject(renderer))) continue;
                    if (renderer is SpriteRenderer sprite) {
                        if (RawSprite(sprite) == null) continue;
                        try { if (RawAlpha(sprite) <= .01f) continue; } catch (Exception) { }
                    } else if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                    Bounds bounds = RawBounds(renderer);
                    if (bounds.size.x <= .0001f || bounds.size.y <= .0001f) continue;
                    // 8 个包围盒角点全部转换到包装器的本地坐标，支持偏移/缩放不同的怪物。
                    for (int i = 0; i < 8; i++) {
                        Vector3 v = RawInverse(relative, new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x,
                            (i & 2) == 0 ? bounds.min.y : bounds.max.y, (i & 4) == 0 ? bounds.min.z : bounds.max.z));
                        x0 = Math.Min(x0, v.x); x1 = Math.Max(x1, v.x);
                        y0 = Math.Min(y0, -v.y); y1 = Math.Max(y1, -v.y);
                    }
                }
                if (x1 <= x0 || y1 <= y0 || float.IsNaN(x0) || float.IsNaN(y0) ||
                    float.IsInfinity(x1) || float.IsInfinity(y1)) return false;
                rect = Rect.MinMaxRect(x0, y0, x1, y1);
                return true;
            } catch (Exception) {
                // 已有桌宠点击范围使用同一完整 SpriteRenderer 集合，作为兼容路径。
                return CompanionUnityCalls.TrySpriteRect(instance, relative, out rect);
            }
        }

        internal static void Release(NTexture image) {
            Texture? texture = image.nativeTexture;
            try { image.Dispose(); } catch (Exception) { }
            if (texture != null) DestroyTexture(texture);
        }
        private static void DestroyTexture(Texture texture) { try { RawDestroy(texture); } catch (Exception) { } }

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
        [MethodImpl(MethodImplOptions.NoInlining)] private static Texture2D RawNewBitmap() => new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32, false);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawRead(Texture2D t) => t.ReadPixels(new Rect(0, 0, PortraitSize, PortraitSize), 0, 0);
        [MethodImpl(MethodImplOptions.NoInlining)] private static Color32[] RawPixels(Texture2D t) => t.GetPixels32();
        [MethodImpl(MethodImplOptions.NoInlining)] private static Color[] RawColors(Texture2D t) => t.GetPixels();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawDestroy(UnityEngine.Object obj) => UnityEngine.Object.Destroy(obj);
    }
}
