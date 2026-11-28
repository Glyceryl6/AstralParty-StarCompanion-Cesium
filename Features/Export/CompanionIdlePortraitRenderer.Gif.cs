#nullable enable
using System;
using System.IO;
using System.Runtime.CompilerServices;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UnityEngine;
using UnityEngine.Playables;

namespace StarCompanion.Features {
    internal static partial class CompanionIdlePortraitRenderer {
        internal static float GifClipLength(AnimationClip clip) {
            try { float length = RawGifLength(clip); return length > 0f && !float.IsInfinity(length) ? length : 0f; }
            catch (Exception) { return 0f; }
        }
        internal static bool SetGifAnimationEvents(Animator animator, bool enabled, out bool previous) {
            previous = true;
            try { previous = RawGifEvents(animator); RawGifSetEvents(animator, enabled); return true; }
            catch (Exception) { return false; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RawGifLength(AnimationClip clip) => clip.length;
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawGifEvents(Animator animator) => animator.fireEvents;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawGifSetEvents(Animator animator, bool enabled) => animator.fireEvents = enabled;

        // 对混合 PPU 的拼接动画，取可见部件中最大的名义 PPU 为统一参考，
        // 保留动画关键帧的相对缩放，不套用桌宠 UI 缩放，也不按帧更换采样倍率。
        private static float GifSourceDensity(GameObject instance) {
            float density = 0f;
            foreach (Renderer renderer in RawRenderers(instance)) {
                if (!(renderer is SpriteRenderer sr) || !RawEnabled(sr) || !RawActiveInHierarchy(RawGameObject(sr))) continue;
                Sprite sprite = RawSprite(sr);
                if (sprite == null) continue;
                try { if (RawAlpha(sr) <= .01f) continue; } catch (Exception) { }
                float ppu = 0f;
                try { ppu = RawGifPixelsPerUnit(sprite); } catch (Exception) { }
                if (!(ppu > 0f) || float.IsInfinity(ppu))
                    throw new InvalidOperationException("无法读取可见精灵的原始像素密度，已停止以免错误缩放");
                density = Math.Max(density, ppu);
            }
            return density;
        }
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RawGifPixelsPerUnit(Sprite sprite) => sprite.pixelsPerUnit;
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawGifMaxTextureSize() => SystemInfo.maxTextureSize;

        private static bool GifTouchesEdge(MonsterPortraitCache.Pixels image) {
            int w = image.Width, h = image.Height;
            byte[] rgba = image.Rgba;
            // GIF 只能存储二值透明；同编码器阈值，忽略黑白恢复引入的低 Alpha 噪点。
            for (int x = 0; x < w; x++)
                if (rgba[x * 4 + 3] >= 128 || rgba[((h - 1) * w + x) * 4 + 3] >= 128) return true;
            for (int y = 0; y < h; y++)
                if (rgba[y * w * 4 + 3] >= 128 || rgba[(y * w + w - 1) * 4 + 3] >= 128) return true;
            return false;
        }

        // 先遍历一次周期测量所有帧的联合边界，再以固定相机和画布逐帧输出。
        // 不能逐帧调用静态缩略图 Crop：否则 GIF 每帧的比例、中心都会跳动。
        internal static async UniTask CaptureGifAsync(FrozenPose pose, AnimationClip clip, bool faceLeft,
            Stream stream, GifExportPlan plan, Func<bool> active, Action<float,string> report) {
            int frames = plan.Frames;
            PlayableGraph graph = default; bool hasGraph = false;
            GameObject? cameraObject = null; Camera? camera = null; RenderTexture? target = null; Texture2D? readback = null;
            try {
                SetGifAnimationEvents(pose.Animator, false, out _);
                if (!CompanionUnityCalls.PlayBattleClip(pose.Animator, clip, out graph))
                    throw new InvalidOperationException("无法创建 GIF 动画播放图");
                hasGraph = true;
                if (!CompanionUnityCalls.HoldGraph(graph, 0)) throw new InvalidOperationException("当前游戏不支持动画定时求值");
                // 不与共享缩略图相机共用拍摄位置；原版 UI 摄像机也不会看见该处。
                pose.Wrapper.SetPosition(8192f, 8192f, 0f);
                Rect union = default; bool measured = false;
                float pixelsPerUnit = 0f;
                for (int i=0;i<frames;i++) {
                    if (!active()) throw new OperationCanceledException();
                    if (!CompanionUnityCalls.SeekGraph(graph, plan.Time(i)))
                        throw new InvalidOperationException("动画定位失败");
                    CompanionUnityCalls.SetFacing(pose.Instance, faceLeft);
                    await UniTask.NextFrame();
                    if (!active()) throw new OperationCanceledException();
                    if (pose.Measure()) {
                        Rect r = pose.Bounds;
                        union = measured ? Rect.MinMaxRect(Math.Min(union.xMin,r.xMin), Math.Min(union.yMin,r.yMin),
                            Math.Max(union.xMax,r.xMax), Math.Max(union.yMax,r.yMax)) : r;
                        measured = true;
                        pixelsPerUnit = Math.Max(pixelsPerUnit, GifSourceDensity(pose.Instance));
                    }
                    // 取景属于准备阶段，不冒充已导出的帧数。
                    report(0f, "测量动画范围 " + (i+1) + "/" + frames);
                }
                if (!measured) throw new InvalidOperationException("整个动画均无有效画面");
                if (!(pixelsPerUnit > 0f) || float.IsInfinity(pixelsPerUnit))
                    throw new InvalidOperationException("无法读取原始精灵像素密度，已停止以免错误缩放");
                Transform root = pose.Wrapper.cachedTransform;
                Vector3 center = RawTransformPoint(root, new Vector3(union.center.x, -union.center.y, 0));
                Vector3 right = RawTransformPoint(root, new Vector3(union.center.x+1, -union.center.y, 0))-center;
                Vector3 up = RawTransformPoint(root, new Vector3(union.center.x, -union.center.y+1, 0))-center;
                Vector3 forward = RawTransformPoint(root, new Vector3(union.center.x, -union.center.y, 1))-center;
                // 固定源素材像素密度：画布随动画实际世界尺寸而变，绝不套用缩略图的512限制。
                // 预留测量余量给黑白底色校验；最终由编码器按所有可见像素的并集裁掉。
                double sourceWidth = union.width * (double)right.magnitude * pixelsPerUnit;
                double sourceHeight = union.height * (double)up.magnitude * pixelsPerUnit;
                if (!(sourceWidth > 0 && sourceHeight > 0 && forward.sqrMagnitude > 0) ||
                    double.IsInfinity(sourceWidth) || double.IsInfinity(sourceHeight) ||
                    sourceWidth > GifExportPlan.MaxSide || sourceHeight > GifExportPlan.MaxSide)
                    throw new InvalidOperationException("原始 GIF 尺寸无效或超出安全范围，已停止而不缩放原图");
                int padding = Math.Max(4, (int)Math.Ceiling(Math.Max(sourceWidth, sourceHeight) * .06));
                int width = (int)Math.Ceiling(sourceWidth) + 2 * padding;
                int height = (int)Math.Ceiling(sourceHeight) + 2 * padding;
                GifExportPlan.CheckDimensions(width, height);
                int deviceLimit = 0;
                try { deviceLimit = RawGifMaxTextureSize(); } catch (Exception) { }
                if (deviceLimit > 0 && (width > deviceLimit || height > deviceLimit))
                    throw new InvalidOperationException("原始尺寸超出设备纹理上限，已停止而不缩放原图");
                float ww = width / pixelsPerUnit, wh = height / pixelsPerUnit;
                report(0f, "原始取景 " + width + "×" + height + "，准备采集 " + frames + " 帧");
                float distance = Math.Max(10f,Math.Max(ww,wh)*2f);
                target = CaptureCamera.CreateRenderTexture(width,height,true);
                readback = RawNewLinearBitmap(width,height);
                bool srgb; try { srgb=RawSrgb(target); } catch (Exception) { srgb=RawLinearProject(); }
                bool linear=srgb; try { linear=RawLinearProject(); } catch (Exception) { }
                cameraObject=RawNewCameraObject(); RawSetActive(cameraObject,false);
                camera=RawAddCamera(cameraObject); RawCameraEnabled(camera,false);
                RawSetCameraTarget(camera,target); RawCameraClear(camera); RawCameraOrthographic(camera);
                RawCameraSize(camera,wh*.5f); RawCameraAspect(camera,(float)width/height);
                RawCameraNear(camera,.01f); RawCameraFar(camera,distance*2+100f);
                RawCameraHdr(camera,false); RawCameraMsaa(camera,false);
                try { RawCameraOcclusion(camera,false); } catch (Exception) { }
                Transform tr=RawTransform(camera);
                RawWorldPosition(tr,center-forward.normalized*distance); RawWorldRotation(tr,RawLookRotation(forward,up));
                RawSetActive(cameraObject,true);
                using(var writer=new LoopingGifWriter(stream,width,height)) {
                    int renderer=0; bool visibleFrame=false;
                    for(int i=0;i<frames;i++) {
                        if(!active()) throw new OperationCanceledException();
                        if(!CompanionUnityCalls.SeekGraph(graph,plan.Time(i))) throw new InvalidOperationException("动画定位失败");
                        CompanionUnityCalls.SetFacing(pose.Instance,faceLeft);
                        await UniTask.NextFrame();
                        if(!active()) throw new OperationCanceledException();
                        bool expectVisible=pose.Measure();
                        MonsterPortraitCache.Pixels? pixels=null;
                        string failure="";
                        report((float)i/frames,"采集帧 "+(i+1)+"/"+frames);
                        // 若该帧确实没有渲染部件，允许透明帧（例如消失动画）；
                        // 有完整部件却读到空图则重试原版另一渲染器，不能静默输出空图。
                        int preferred=renderer==0?_preferredPortraitRenderer:renderer;
                        foreach(int candidate in new[]{preferred,preferred==3?2:3}) {
                            if(!active()) throw new OperationCanceledException();
                            try {
                                int layer=RawNamedLayer(candidate==3?"UI":"MiniMap");
                                if(layer<0||layer>31) throw new InvalidOperationException("原版渲染层不存在");
                                pose.Wrapper.layer=layer;RawCameraMask(camera,1<<layer);RawUrpRenderer(camera,candidate);
                                var pair=await ReadPairAsync(camera,target,width,height,linear,srgb,active,!expectVisible,readback);
                                if(!active()) throw new OperationCanceledException();
                                if(pair.Pixels==null){failure=pair.Reason;continue;}
                                if(expectVisible && !MonsterPortraitCache.HasVisiblePixels(pair.Pixels.Rgba)){failure="存在渲染部件但截图为空";continue;}
                                pixels=pair.Pixels;renderer=candidate;break;
                            } catch(OperationCanceledException){throw;}
                              catch(Exception ex){failure=ex.Message;}
                            finally { try{RawCameraEnabled(camera,false);}catch(Exception){} try{pose.Wrapper.layer=CaptureCamera.hiddenLayer;}catch(Exception){} }
                        }
                        if(pixels==null)throw new InvalidOperationException("第 "+(i+1)+" 帧渲染失败："+failure);
                        report((float)i/frames,"颜色量化与编码 "+(i+1)+"/"+frames);
                        await UniTask.NextFrame();
                        if(!active())throw new OperationCanceledException();
                        if (GifTouchesEdge(pixels))
                            throw new InvalidOperationException("第 " + (i+1) + " 帧触及取景边缘，已停止以免裁掉人物部件");
                        visibleFrame |= writer.AddFrame(pixels.Rgba,plan.Delay(i));
                        report((float)(i+1)/frames,"已处理帧 "+(i+1)+"/"+frames);
                        await UniTask.NextFrame();
                    }
                    if(!visibleFrame)throw new InvalidOperationException("导出结果全部透明");
                    if(!active())throw new OperationCanceledException();
                    report(1f,"裁剪整段动画透明边缘…");await UniTask.NextFrame();
                    if(!active())throw new OperationCanceledException();
                    writer.Finish();
                    report(1f,"完成 " + writer.OutputWidth + "×" + writer.OutputHeight + "，" + frames + " 帧");
                }
            } finally {
                if(camera!=null){try{RawCameraEnabled(camera,false);}catch(Exception){}}
                if(cameraObject!=null){try{RawSetActive(cameraObject,false);}catch(Exception){}try{RawDestroy(cameraObject);}catch(Exception){}}
                if(readback!=null)DestroyTexture(readback);
                if(target!=null)DestroyTexture(target);
                if(hasGraph)CompanionUnityCalls.DestroyBattleGraph(graph);
                try{pose.Wrapper.layer=CaptureCamera.hiddenLayer;}catch(Exception){}
            }
        }
    }
}
