#nullable enable
using System;
using System.Runtime.CompilerServices;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features {
    /// <summary>
    /// 怪物待机缩略图：采样整只怪物的姿态，再统一渲染所有可见部件。
    /// 单独读取 SpriteRenderer.sprite 只会得到身体/头部等拆分精灵。
    /// 每次只生成一张小图，窗口关闭时释放；不修改游戏的共享图集。
    /// </summary>
    internal static class CompanionIdlePortraitRenderer {
        private const int PortraitSize = 256;
        private const int IsolatedLayer = 31;

        internal static NTexture? Capture(GameObject instance, AnimationClip idle) {
            try {
                Texture2D? bitmap = CaptureNative(instance, idle);
                if (bitmap == null) return null;
                return new NTexture(bitmap) { destroyMethod = DestroyMethod.None };
            } catch (Exception) {
                // 资源被裁剪或渲染管线不支持临时摄像机时宁可留空，也不显示碎片。
                return null;
            }
        }

        // 与其它 Unity ECall 一样隔离原生调用，避免热更新方法内联问题。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Texture2D? CaptureNative(GameObject instance, AnimationClip idle) {
            GameObject? cameraObject = null;
            RenderTexture? target = null;
            Texture2D? bitmap = null;
            RenderTexture? oldTarget = RenderTexture.active;
            try {
                idle.SampleAnimation(instance, Math.Min(0.08f,
                    Math.Max(0f, idle.length * 0.05f)));
                // 采样之后再移动副本，避免动画曲线把根节点移动回游戏场景。
                instance.transform.position = new Vector3(8192f, 8192f, 0f);

                Renderer[] renderers = instance.GetComponentsInChildren<Renderer>(true);
                Bounds bounds = default;
                bool found = false;
                foreach (Renderer renderer in renderers) {
                    if (renderer == null || !renderer.enabled ||
                        !renderer.gameObject.activeInHierarchy ||
                        !(renderer is SpriteRenderer || renderer is SkinnedMeshRenderer ||
                          renderer is MeshRenderer)) continue;
                    Bounds part = renderer.bounds;
                    if (part.size.x < 0.0001f || part.size.y < 0.0001f) continue;
                    if (!found) { bounds = part; found = true; }
                    else bounds.Encapsulate(part);
                }
                if (!found) return null;

                // 预览副本独占一个渲染层，按原有 Renderer 排序整体拍摄。
                // 只改变副本，不接触场景内的真实怪物和全局层级设置。
                foreach (Transform t in instance.GetComponentsInChildren<Transform>(true))
                    t.gameObject.layer = IsolatedLayer;

                cameraObject = new GameObject("StarCompanion_MonsterPortraitCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = Math.Max(0.1f,
                    Math.Max(bounds.extents.x, bounds.extents.y) * 1.12f);
                camera.cullingMask = 1 << IsolatedLayer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                camera.allowHDR = false;
                camera.allowMSAA = false;
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = 256f;
                cameraObject.transform.position = new Vector3(bounds.center.x,
                    bounds.center.y, bounds.max.z + 16f);
                cameraObject.transform.rotation = Quaternion.identity;

                target = RenderTexture.GetTemporary(PortraitSize, PortraitSize, 24,
                    RenderTextureFormat.ARGB32);
                camera.targetTexture = target;
                RenderTexture.active = target;
                GL.Clear(true, true, Color.clear);
                camera.Render();

                bitmap = new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32,
                    false);
                bitmap.ReadPixels(new Rect(0, 0, PortraitSize, PortraitSize), 0, 0);
                bitmap.Apply();
                Texture2D result = bitmap;
                bitmap = null;
                return result;
            } finally {
                RenderTexture.active = oldTarget;
                if (cameraObject != null) {
                    Camera? camera = cameraObject.GetComponent<Camera>();
                    if (camera != null) camera.targetTexture = null;
                    UnityEngine.Object.Destroy(cameraObject);
                }
                if (target != null) RenderTexture.ReleaseTemporary(target);
                if (bitmap != null) UnityEngine.Object.Destroy(bitmap);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseNative(NTexture image) {
            Texture? bitmap = image.nativeTexture;
            image.Dispose();
            if (bitmap != null) UnityEngine.Object.Destroy(bitmap);
        }

        internal static void Release(NTexture image) {
            try { ReleaseNative(image); } catch (Exception) { }
        }
    }
}
