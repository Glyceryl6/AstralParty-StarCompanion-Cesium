#nullable enable
using System;
using System.IO;
using System.Runtime.CompilerServices;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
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

        internal static bool TryGifSampleClip(Animator animator, AnimationClip clip, double seconds) {
            try {
                CompanionUnityCalls.RestoreAnimatorSpeed(animator,0f);
                float length = GifClipLength(clip);
                RawSample(clip,RawGameObject(animator),(float)Math.Max(0d,Math.Min(length,seconds)));
                return true;
            } catch (Exception) { return false; }
        }

        // 对混合 PPU 的拼接动画，取可见部件中最大的名义 PPU 为统一参考，
        // 保留动画关键帧的相对缩放，不套用桌宠 UI 缩放，也不按帧更换采样倍率。
        private static float GifSourceDensity(GameObject instance) {
            float density = 0f;
            foreach (Renderer renderer in RawRenderers(instance)) {
                try {
                    if (!(renderer is SpriteRenderer sr) || !RawEnabled(sr) || !RawActiveInHierarchy(RawGameObject(sr))) continue;
                    Sprite sprite = RawSprite(sr);
                    if (sprite == null) continue;
                    try { if (RawAlpha(sr) <= .01f) continue; } catch (Exception) { }
                    float ppu = RawGifPixelsPerUnit(sprite);
                    // 允许只有部分精灵可读或部分部件尚未显示的特殊动作。
                    if (ppu > 0f && !float.IsInfinity(ppu)) density = Math.Max(density, ppu);
                } catch (Exception) { }
            }
            if (density <= 0f) {
                // 不可见的精灵也可能携带本角色的原始 PPU；只作为像素密度参考，不显示碎片。
                foreach (Renderer renderer in RawRenderers(instance)) {
                    try {
                        if (renderer is SpriteRenderer sr && RawSprite(sr) is Sprite sprite) {
                            float ppu = RawGifPixelsPerUnit(sprite);
                            if (ppu > 0f && !float.IsInfinity(ppu)) density = Math.Max(density, ppu);
                        }
                    } catch (Exception) { }
                }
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

        private static bool GifHasOpaquePixel(MonsterPortraitCache.Pixels image) {
            for (int k=3;k<image.Rgba.Length;k+=4) if(image.Rgba[k]>=128)return true;
            return false;
        }

        private static async UniTask<MonsterPortraitCache.Pixels?> ReadGifTransparentAsync(Camera camera,
            RenderTexture target,int width,int height,Texture2D readback,bool linear,bool srgb,Func<bool> active) {
            RawCameraBackground(camera,Color.clear);RawCameraEnabled(camera,true);
            await UniTask.NextFrame();await UniTask.NextFrame();
            RawCameraEnabled(camera,false);
            if(!active())return null;
            if(!TryReadFrame(target,width,height,out var pixels,out _,readback)||pixels==null)return null;
            byte[] rgba=pixels.Rgba;
            // 透明底必须确实有透明清屏区域，避免把 URP 写入的不透明整幅背景当成怪物。
            int clear=0;
            foreach(int i in new[]{0,width-1,(height-1)*width,width*height-1}) if(rgba[i*4+3]<=8)clear++;
            if(clear<3)return null;
            // 直接渲染路径只作兼容回退；不推测不存在的 alpha，不补齐缺失的部件。
            if(linear&&!srgb)for(int k=0;k<rgba.Length;k+=4)for(int c=0;c<3;c++)
                rgba[k+c]=ToByte(DisplayChannel(rgba[k+c]/255f,true));
            return pixels;
        }

        // 先遍历一次周期测量所有帧的联合边界，再以固定相机和画布逐帧输出。
        // 不能逐帧调用静态缩略图 Crop：否则 GIF 每帧的比例、中心都会跳动。
        internal static async UniTask CaptureGifAsync(FrozenPose pose, GifMotionSource motion, bool faceLeft,
            Stream stream, GifExportPlan plan, Func<bool> active, Action<float,string> report) {
            int frames = plan.Frames;
            PlayableGraph graph = default; bool hasGraph = false;
            GameObject? cameraObject = null; Camera? camera = null; RenderTexture? target = null; Texture2D? readback = null;
            try {
                SetGifAnimationEvents(pose.Animator, false, out _);
                if (motion.IsController) {
                    if (!motion.PrepareController(pose.Animator,true))
                        throw new InvalidOperationException("无法绑定或求值原版动画状态");
                } else if (motion.Clip != null && !motion.PreferDirectSample &&
                    CompanionUnityCalls.PlayBattleClip(pose.Animator,motion.Clip,out graph)) {
                    hasGraph = true;
                    if (!CompanionUnityCalls.HoldGraph(graph,0)) {
                        CompanionUnityCalls.DestroyBattleGraph(graph); hasGraph=false;
                    }
                }
                bool Seek(double seconds) => motion.IsController ? motion.SampleController(pose.Animator,seconds) :
                    hasGraph ? CompanionUnityCalls.SeekGraph(graph,seconds) :
                    motion.Clip != null && TryGifSampleClip(pose.Animator,motion.Clip,seconds);
                if (!Seek(0)) throw new InvalidOperationException("当前动画状态无法求值");
                // 不与共享缩略图相机共用拍摄位置；原版 UI 摄像机也不会看见该处。
                pose.Wrapper.SetPosition(8192f, 8192f, 0f);
                Rect union = default; bool measured = false;
                float pixelsPerUnit = 0f;
                for (int i=0;i<frames;i++) {
                    if (!active()) throw new OperationCanceledException();
                    if (!Seek(plan.Time(i)))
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
                int deviceLimit = 0;
                try { deviceLimit = RawGifMaxTextureSize(); } catch (Exception) { }
                int sideLimit = deviceLimit > 0 ? Math.Min(GifExportPlan.MaxSide,deviceLimit) : GifExportPlan.MaxSide;
                int baseWidth=(int)Math.Ceiling(sourceWidth), baseHeight=(int)Math.Ceiling(sourceHeight);
                int padding = Math.Max(8, (int)Math.Ceiling(Math.Max(sourceWidth, sourceHeight) * .10));
                // 大素材只减少额外留白，而不改变实际像素密度或让原本可导出的素材失败。
                while(padding>0 && (baseWidth+2*padding>sideLimit || baseHeight+2*padding>sideLimit ||
                    (long)(baseWidth+2*padding)*(baseHeight+2*padding)>GifExportPlan.MaxPixels)) padding--;
                int width = baseWidth + 2 * padding, height = baseHeight + 2 * padding;
                GifExportPlan.CheckDimensions(width, height);
                if(width>sideLimit||height>sideLimit)throw new InvalidOperationException("原始尺寸超出设备纹理上限，已停止而不缩放原图");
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
                    int renderer=0; bool visibleFrame=false, touchesEdge=false, directAlpha=false;
                    for(int i=0;i<frames;i++) {
                        if(!active()) throw new OperationCanceledException();
                        if(!Seek(plan.Time(i))) throw new InvalidOperationException("动画定位失败");
                        CompanionUnityCalls.SetFacing(pose.Instance,faceLeft);
                        await UniTask.NextFrame();
                        if(!active()) throw new OperationCanceledException();
                        MonsterPortraitCache.Pixels? pixels=null, emptyPixels=null;
                        string failure="";
                        report((float)i/frames,"采集帧 "+(i+1)+"/"+frames);
                        // GIF 不是怪物列表缩略图：部分部件、消失、仅几个像素的帧都是合法动作。
                        // 尽量尝试另一渲染器，但不再依据“完整姿态”或最少16像素拒绝一帧。
                        int preferred=renderer==0?_preferredPortraitRenderer:renderer;
                        foreach(int candidate in new[]{preferred,preferred==3?2:3}) {
                            if(!active()) throw new OperationCanceledException();
                            try {
                                int layer=RawNamedLayer(candidate==3?"UI":"MiniMap");
                                if(layer<0||layer>31) throw new InvalidOperationException("原版渲染层不存在");
                                pose.Wrapper.layer=layer;RawCameraMask(camera,1<<layer);RawUrpRenderer(camera,candidate);
                                var pair=await ReadPairAsync(camera,target,width,height,linear,srgb,active,true,readback);
                                if(!active()) throw new OperationCanceledException();
                                var frame=pair.Pixels;
                                if(frame==null || !GifHasOpaquePixel(frame)) {
                                    // 特殊混合材质不一定满足黑白底恢复公式，尝试直接读取透明底结果。
                                    var direct=await ReadGifTransparentAsync(camera,target,width,height,readback,linear,srgb,active);
                                    if(!active()) throw new OperationCanceledException();
                                    if(direct!=null && GifHasOpaquePixel(direct)) { frame=direct; directAlpha=true; }
                                    else if(frame==null) frame=direct;
                                }
                                if(frame==null){failure=pair.Reason;continue;}
                                if(!GifHasOpaquePixel(frame)){emptyPixels=frame;continue;}
                                pixels=frame;renderer=candidate;break;
                            } catch(OperationCanceledException){throw;}
                              catch(Exception ex){failure=ex.Message;}
                            finally { try{RawCameraEnabled(camera,false);}catch(Exception){} try{pose.Wrapper.layer=CaptureCamera.hiddenLayer;}catch(Exception){} }
                        }
                        pixels ??= emptyPixels;
                        if(pixels==null)throw new InvalidOperationException("第 "+(i+1)+" 帧渲染失败："+failure);
                        report((float)i/frames,"颜色量化与编码 "+(i+1)+"/"+frames);
                        await UniTask.NextFrame();
                        if(!active())throw new OperationCanceledException();
                        // 取景边缘接触并非资源不可用；保留实际捕获内容，输出一次诊断供用户判断。
                        touchesEdge |= GifTouchesEdge(pixels);
                        visibleFrame |= writer.AddFrame(pixels.Rgba,plan.Delay(i));
                        report((float)(i+1)/frames,"已处理帧 "+(i+1)+"/"+frames);
                        await UniTask.NextFrame();
                    }
                    if(!visibleFrame)throw new InvalidOperationException("导出结果全部透明");
                    if(!active())throw new OperationCanceledException();
                    report(1f,"裁剪整段动画透明边缘…");await UniTask.NextFrame();
                    if(!active())throw new OperationCanceledException();
                    writer.Finish();
                    if (touchesEdge) SdkLog.Warn("StarCompanion","GIF 有帧触及取景边缘，已保留实际渲染内容；可能存在边缘裁切。");
                    if (directAlpha) SdkLog.Info("StarCompanion","GIF 部分帧使用直接透明底渲染。");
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
