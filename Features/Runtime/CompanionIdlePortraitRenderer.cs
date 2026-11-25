#nullable enable
using System;
using System.Runtime.CompilerServices;
using CesiumLoader.SDK.Cameras;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features {
    /// <summary>只拍摄临时动画实例的完整姿态，不从图集抽取单个 Sprite。</summary>
    internal static class CompanionIdlePortraitRenderer {
        private const int PortraitSize = 256;
        private static readonly Vector3 CapturePosition = new Vector3(8192f, 8192f, 0f);

        internal static NTexture? Capture(GameObject instance, Animator animator, AnimationClip? idle) {
            // 先走 Animator 状态（包括控制器默认值），再尝试直接采样正确的 Animator 节点。
            // 不同资源在第 0 帧可能还未出现，优先取待机循环内部的姿态。
            int state = CompanionUnityCalls.FindState(animator, "Idle");
            if (state == 0 && idle != null)
                state = CompanionUnityCalls.FindState(animator, CompanionUnityCalls.Name(idle));
            foreach (float fraction in new[] { .20f, .50f, .05f }) {
                bool sampled = false;
                if (state != 0) {
                    try { RawPlay(animator, state, fraction); RawUpdate(animator); sampled = true; }
                    catch (Exception) { /* 某些运行环境没有 Animator.Update 的原生入口。 */ }
                }
                if (sampled) {
                    NTexture? image = CaptureFrame(instance);
                    if (image != null) return image;
                }
                if (idle == null) continue;
                try {
                    GameObject node = RawGameObject(animator);
                    RawSample(idle, node, CompanionUnityCalls.ClipLength(idle) * fraction);
                } catch (Exception) { continue; }
                NTexture? fallback = CaptureFrame(instance);
                if (fallback != null) return fallback;
            }
            return null;
        }

        private static NTexture? CaptureFrame(GameObject instance) {
            GameObject? cameraObject = null;
            Camera? camera = null;
            RenderTexture? target = null;
            RenderTexture? oldTarget = null;
            Texture2D? bitmap = null;
            bool activeSaved = false;
            try {
                // FairyGUI 的 Hidden VUI 是游戏原生用于隔离绘制的层。副本远离场景和 UI。
                RawSetPosition(RawTransform(instance), CapturePosition);
                foreach (Transform t in RawTransforms(instance))
                    RawLayer(RawGameObject(t), CaptureCamera.hiddenLayer);
                if (!TryGetBounds(instance, out Bounds bounds)) return null;

                cameraObject = RawNewCameraObject();
                camera = RawAddCamera(cameraObject);
                if (!CameraService.SetEnabled(camera, false) ||
                    !CameraService.SetOrthographic(camera, true) ||
                    !CameraService.SetOrthographicSize(camera, Math.Max(.1f,
                        Math.Max(bounds.extents.x, bounds.extents.y) * 1.12f)) ||
                    !CameraService.SetAspect(camera, 1f) ||
                    !CameraService.SetCullingMask(camera, 1 << CaptureCamera.hiddenLayer) ||
                    !CameraService.SetClearFlags(camera, (int)CameraClearFlags.SolidColor) ||
                    !CameraService.SetBackgroundColor(camera, Color.clear) ||
                    !CameraService.SetNearClipPlane(camera, .01f) ||
                    !CameraService.SetFarClipPlane(camera, Math.Max(32f, bounds.size.z + 24f)) ||
                    // Unity 的 identity 相机朝 +Z，必须放在模型的 -Z 一侧。
                    // 与 FairyGUI 的正面预览方向保持一致，不会镜像精灵。
                    !CameraService.SetPosition(camera, new Vector3(bounds.center.x,
                        bounds.center.y, bounds.min.z - 8f)) ||
                    !CameraService.SetRotation(camera, Quaternion.identity)) return null;
                RawHdr(camera); RawMsaa(camera);
                target = CaptureCamera.CreateRenderTexture(PortraitSize, PortraitSize, true);
                oldTarget = RawActive(); activeSaved = true;
                RawTarget(camera, target);
                RawSetActive(target);
                RawClear();
                RawRender(camera);
                // 部分管线在 Render 后会切换 active RT，读回前重新绑定。
                RawSetActive(target);
                bitmap = RawNewBitmap();
                RawRead(bitmap); RawApply(bitmap);
                if (!HasVisiblePixels(bitmap)) return null;
                var image = new NTexture(bitmap) { destroyMethod = DestroyMethod.None };
                bitmap = null; // 由列表持有并释放。
                return image;
            } finally {
                // 每项独立清理，某个被裁剪的 Unity API 不阻断其他资源回收。
                if (camera != null) { try { RawTarget(camera, null); } catch (Exception) { } }
                if (activeSaved) { try { RawSetActive(oldTarget); } catch (Exception) { } }
                CompanionUnityCalls.Destroy(cameraObject);
                if (target != null) DestroyTexture(target);
                if (bitmap != null) DestroyTexture(bitmap);
            }
        }

        private static bool TryGetBounds(GameObject instance, out Bounds bounds) {
            bounds = default;
            bool found = false;
            foreach (Renderer renderer in RawRenderers(instance)) {
                if (renderer == null || !RawEnabled(renderer) || !RawActiveInHierarchy(RawGameObject(renderer)) ||
                    !(renderer is SpriteRenderer || renderer is SkinnedMeshRenderer || renderer is MeshRenderer)) continue;
                if (renderer is SpriteRenderer sprite && RawSprite(sprite) == null) continue;
                Bounds part = RawBounds(renderer);
                if (part.size.x < .0001f || part.size.y < .0001f) continue;
                if (!found) { bounds = part; found = true; }
                else bounds.Encapsulate(part);
            }
            return found;
        }

        private static bool HasVisiblePixels(Texture2D bitmap) {
            // 防止将完全透明的截图缓存成成功结果。某些精灵只有局部透明，
            // 不根据颜色猜测完整度，也不截取或替换为单个身体部件。
            try {
                int count = 0;
                foreach (Color32 pixel in RawPixels(bitmap))
                    if (pixel.a > 8 && ++count >= 16) return true;
                return false;
            } catch (Exception) {
                // GetPixels32 可能被 AOT 裁剪；改用另一读像素入口。
                // 两种均不可用时不把未经验证的空图记入缓存。
                int count = 0;
                foreach (Color pixel in RawColors(bitmap))
                    if (pixel.a > 8f / 255f && ++count >= 16) return true;
                return false;
            }
        }

        internal static void Release(NTexture image) {
            Texture? bitmap = image.nativeTexture;
            try { image.Dispose(); } catch (Exception) { } finally { if (bitmap != null) DestroyTexture(bitmap); }
        }

        private static void DestroyTexture(Texture value) {
            try { RawDestroy(value); } catch (Exception) { }
        }

        // CesiumLoader 4.1.4：将引擎入口放在不可内联的独立方法中，
        // 捕获层在调用者，避免 HybridCLR 在 JIT 阶段绕过 try/catch。
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawPlay(Animator a, int hash, float t) => a.Play(hash, 0, t);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawUpdate(Animator a) => a.Update(0f);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSample(AnimationClip clip, GameObject obj, float t) => clip.SampleAnimation(obj, t);
        [MethodImpl(MethodImplOptions.NoInlining)] private static GameObject RawGameObject(Component c) => c.gameObject;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Transform RawTransform(GameObject obj) => obj.transform;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetPosition(Transform t, Vector3 p) => t.position = p;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Transform[] RawTransforms(GameObject obj) => obj.GetComponentsInChildren<Transform>(true);
        [MethodImpl(MethodImplOptions.NoInlining)] private static Renderer[] RawRenderers(GameObject obj) => obj.GetComponentsInChildren<Renderer>(true);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawLayer(GameObject obj, int layer) => obj.layer = layer;
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawEnabled(Renderer r) => r.enabled;
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawActiveInHierarchy(GameObject obj) => obj.activeInHierarchy;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Sprite RawSprite(SpriteRenderer r) => r.sprite;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Bounds RawBounds(Renderer r) => r.bounds;
        [MethodImpl(MethodImplOptions.NoInlining)] private static GameObject RawNewCameraObject() => new GameObject("StarCompanion_MonsterPortraitCamera");
        [MethodImpl(MethodImplOptions.NoInlining)] private static Texture2D RawNewBitmap() => new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32, false);
        [MethodImpl(MethodImplOptions.NoInlining)] private static Camera RawAddCamera(GameObject obj) => obj.AddComponent<Camera>();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawHdr(Camera c) => c.allowHDR = false;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawMsaa(Camera c) => c.allowMSAA = false;
        [MethodImpl(MethodImplOptions.NoInlining)] private static RenderTexture RawActive() => RenderTexture.active;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetActive(RenderTexture? rt) => RenderTexture.active = rt;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawTarget(Camera c, RenderTexture? rt) => c.targetTexture = rt;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawClear() => GL.Clear(true, true, Color.clear);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawRender(Camera c) => c.Render();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawRead(Texture2D t) => t.ReadPixels(new Rect(0, 0, PortraitSize, PortraitSize), 0, 0);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawApply(Texture2D t) => t.Apply();
        [MethodImpl(MethodImplOptions.NoInlining)] private static Color32[] RawPixels(Texture2D t) => t.GetPixels32();
        [MethodImpl(MethodImplOptions.NoInlining)] private static Color[] RawColors(Texture2D t) => t.GetPixels();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawDestroy(UnityEngine.Object obj) => UnityEngine.Object.Destroy(obj);
    }
}
