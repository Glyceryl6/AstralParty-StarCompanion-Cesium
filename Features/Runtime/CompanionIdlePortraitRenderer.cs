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
        // 直接使用完整动画的冻结姿态，由原生 GoWrapper 在卡片中绘制。
        internal sealed class FrozenPose {
            internal readonly GameObject Instance;
            internal readonly Animator Animator;
            private readonly CharacterAnimator _character;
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
            private bool _nativePaused;

            internal FrozenPose(GameObject instance, CharacterAnimator character, GoWrapper wrapper) {
                Instance = instance;
                _character = character;
                Animator = character.animator;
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
                    // 首帧直接求值并停住，不先自然播放一帧。
                    if (CompanionUnityCalls.HoldGraph(_graph, seconds)) {
                        await UniTask.NextFrame();
                        if (stillVisible() && Measure()) return true;
                    }
                    ResetPlayback();
                }
                if (!stillVisible()) return false;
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
                if (!stillVisible() || fraction == 0f) return false;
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
                if (fraction == 0f) {
                    // 默认待机可能有不同名称：初始化后使用当前完整状态哈希重新从 0 求值。
                    int firstState = hash != 0 ? hash : CompanionUnityCalls.CurrentState(Animator);
                    try {
                        if (firstState == 0) {
                            await UniTask.NextFrame();
                            if (!stillVisible()) return false;
                            firstState = CompanionUnityCalls.CurrentState(Animator);
                        }
                        if (firstState == 0) throw new InvalidOperationException("尚未进入待机状态");
                        RawPlay(Animator, firstState, 0f);
                        if (!FreezeController()) throw new InvalidOperationException("无法暂停待机动画");
                        RawUpdate(Animator);
                        await UniTask.NextFrame();
                        if (!stillVisible()) return false;
                        int current = CompanionUnityCalls.CurrentState(Animator);
                        bool sameState = current == firstState;
                        if (!sameState && hash != 0) {
                            foreach (string name in new[] { "Idle", "Stand", "Standby" })
                                if (CompanionUnityCalls.TryActionProgress(Animator, name, out _, out _)) {
                                    sameState = true; break;
                                }
                        }
                        if (sameState && Math.Abs(RawNormalizedTime(Animator)) < .001f && Measure()) {
                            SourceDescription = "控制器 " + controllerName + " / 待机首帧";
                            return true;
                        }
                        LastFailure = "待机首帧无有效姿态或状态已切换";
                    } catch (Exception ex) { LastFailure = "待机首帧求值失败：" + ex.Message; }
                    ResetPlayback();
                    return false;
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
                        if (!FreezeController()) {
                            LastFailure = "无法冻结控制器姿态";
                            break;
                        }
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

            private bool FreezeController() {
                if (!CompanionUnityCalls.TryFreezeAnimator(Animator, out _animatorSpeed)) return false;
                _animatorFrozen = true;
                // 原版 PauseAnimation 同步维护 _isPaused，避免游戏速度变化时重新启动动画。
                try { _character.PauseAnimation(); _nativePaused = true; } catch (Exception) { }
                return true;
            }

            private void ResetPlayback() {
                if (_hasGraph) CompanionUnityCalls.DestroyBattleGraph(_graph);
                _hasGraph = false;
                _graph = default;
                if (_nativePaused) { try { _character.ResumeAnimation(); } catch (Exception) { } }
                _nativePaused = false;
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
        internal static FrozenPose? CreatePose(GameObject instance, CharacterAnimator character, out string reason) {
            reason = "";
            Animator animator = character.animator;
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
                return new FrozenPose(instance, character, wrapper);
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
        internal static bool AttachFrozenPose(FrozenPose pose, GLoader slot, out GGraph? graph) {
            graph = null;
            if (slot.isDisposed || slot.parent == null || !pose.Measure()) return false;
            try {
                var view = new GGraph { name = "StarCompanion_FrozenMonsterPortrait", touchable = false };
                graph = view;
                view.SetNativeObject(pose.Wrapper);
                return PlaceFrozenPose(pose, view, slot);
            } catch (Exception) { return false; }
        }
        private static bool PlaceFrozenPose(FrozenPose pose, GGraph view, GLoader slot) {
            GComponent card = slot.parent;
            card.AddChildAt(view, card.GetChildIndex(slot) + 1);
            // 显式切回卡片所在 UI 层，避免此前设置 Hidden VUI 后父层无法覆盖。
            pose.Wrapper.layer = slot.displayObject.layer;
            Rect rect = pose.Bounds;
            float scale = Math.Min(slot.width / Math.Max(.001f, rect.width),
                slot.height / Math.Max(.001f, rect.height)) / 1.04f;
            view.displayObject.scale = Vector2.one * scale;
            view.SetXY(slot.x + slot.width * .5f - rect.center.x * scale,
                slot.y + slot.height * .5f - rect.center.y * scale);
            slot.visible = false;
            return true;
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
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetActive(GameObject obj, bool value) => obj.SetActive(value);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawAlwaysAnimate(Animator a) => a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawPlay(Animator a, int hash, float t) => a.Play(hash, 0, t);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawUpdate(Animator a) => a.Update(0f);
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RawNormalizedTime(Animator a) => a.GetCurrentAnimatorStateInfo(0).normalizedTime;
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
        [MethodImpl(MethodImplOptions.NoInlining)] private static Bounds RawLocalBounds(Renderer r) => r.localBounds;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Transform RawTransform(Component c) => c.transform;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Vector3 RawTransformPoint(Transform t, Vector3 p) => t.TransformPoint(p);
    }
}
