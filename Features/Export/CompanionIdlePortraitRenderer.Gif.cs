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

        // 先遍历一次周期测量所有帧的联合边界，再以固定相机和画布逐帧输出。
        // 不能逐帧调用静态缩略图 Crop：否则 GIF 每帧的比例、中心都会跳动。
        internal static async UniTask CaptureGifAsync(FrozenPose pose, AnimationClip clip, bool faceLeft,
            Stream stream, Func<bool> active, Action<float,string> report) {
            float duration = GifClipLength(clip);
            if (!(duration > 0f) || duration > 120f) throw new InvalidOperationException("动画时长无法读取或超过120秒");
            int frames = Math.Min(600, Math.Max(1, (int)Math.Ceiling(duration * 20f)));
            float sampleInterval = duration / frames;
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
                for (int i=0;i<frames;i++) {
                    if (!active()) throw new OperationCanceledException();
                    if (!CompanionUnityCalls.SeekGraph(graph, i * (double)sampleInterval))
                        throw new InvalidOperationException("动画定位失败");
                    CompanionUnityCalls.SetFacing(pose.Instance, faceLeft);
                    await UniTask.NextFrame();
                    if (!active()) throw new OperationCanceledException();
                    if (pose.Measure()) {
                        Rect r = pose.Bounds;
                        union = measured ? Rect.MinMaxRect(Math.Min(union.xMin,r.xMin), Math.Min(union.yMin,r.yMin),
                            Math.Max(union.xMax,r.xMax), Math.Max(union.yMax,r.yMax)) : r;
                        measured = true;
                    }
                    // 取景属于准备阶段，不冒充已导出的帧数。
                    report(0f, "测量动画范围 " + (i+1) + "/" + frames);
                }
                if (!measured) throw new InvalidOperationException("整个动画均无有效画面");
                CaptureDimensions(union, out int width, out int height, out float cw, out float ch);
                Transform root = pose.Wrapper.cachedTransform;
                Vector3 center = RawTransformPoint(root, new Vector3(union.center.x, -union.center.y, 0));
                Vector3 right = RawTransformPoint(root, new Vector3(union.center.x+1, -union.center.y, 0))-center;
                Vector3 up = RawTransformPoint(root, new Vector3(union.center.x, -union.center.y+1, 0))-center;
                Vector3 forward = RawTransformPoint(root, new Vector3(union.center.x, -union.center.y, 1))-center;
                float ww = cw*right.magnitude, wh = ch*up.magnitude;
                if (!(ww>0 && wh>0 && forward.sqrMagnitude>0) || float.IsInfinity(ww) || float.IsInfinity(wh))
                    throw new InvalidOperationException("无效的 GIF 取景范围");
                float distance = Math.Max(10f,Math.Max(ww,wh)*2f);
                target = CaptureCamera.CreateRenderTexture(width,height,true);
                readback = RawNewLinearBitmap(width,height);
                bool srgb; try { srgb=RawSrgb(target); } catch (Exception) { srgb=RawLinearProject(); }
                bool linear=srgb; try { linear=RawLinearProject(); } catch (Exception) { }
                cameraObject=RawNewCameraObject(); RawSetActive(cameraObject,false);
                camera=RawAddCamera(cameraObject); RawCameraEnabled(camera,false);
                RawSetCameraTarget(camera,target); RawCameraClear(camera); RawCameraOrthographic(camera);
                RawCameraSize(camera,wh*.5f); RawCameraAspect(camera,ww/wh);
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
                        if(!CompanionUnityCalls.SeekGraph(graph,i*(double)sampleInterval)) throw new InvalidOperationException("动画定位失败");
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
                        int start=(int)Math.Round(i*duration*100.0/frames), end=(int)Math.Round((i+1)*duration*100.0/frames);
                        visibleFrame |= writer.AddFrame(pixels.Rgba,Math.Max(1,end-start));
                        report((float)(i+1)/frames,"已处理帧 "+(i+1)+"/"+frames);
                        await UniTask.NextFrame();
                    }
                    if(!visibleFrame)throw new InvalidOperationException("导出结果全部透明");
                    if(!active())throw new OperationCanceledException();
                    report(1f,"写入 GIF 结束标记");await UniTask.NextFrame();
                    if(!active())throw new OperationCanceledException();
                    writer.Finish();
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
