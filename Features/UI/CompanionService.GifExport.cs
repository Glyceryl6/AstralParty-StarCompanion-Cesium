#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using FairyGUI;
using Tools;
using UI;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private const float GifFooterHeight = 124f;
        private readonly List<CompanionMenuButton> _gifButtons = new List<CompanionMenuButton>();
        private CompanionMenuButton? _gifExportButton, _gifSelectedButton;
        private GTextInput? _gifInput, _gifSampleInput;
        private CompanionMenuButton? _gifSampleMode, _gifSampleMinus, _gifSamplePlus;
        private GTextField? _gifSampleInfo;
        private bool _gifUseFrameCount;
        private string _gifFpsText = "20", _gifCountText = "60";
        private GGraph? _gifTrack, _gifFill;
        private GTextField? _gifProgress;
        private float _gifTrackWidth;
        private string _gifPath = "";
        private AnimationClip? _gifSelectedClip;
        private string _gifActionName = "";
        private float _gifPreviewStart, _gifPreviewLength;
        private Animator? _gifEventsAnimator;
        private bool _gifPreviousEvents;
        private CompanionAction? _gifPendingAction;
        private CompanionMenuButton? _gifPendingButton;
        private int _gifProbeStartState;
        private float _gifProbeDeadline;
        private int _gifGeneration;
        private bool _gifExporting;
        // 各桌宠共享离屏渲染预算；防止两个导出任务同时抢占截图相机。
        private static bool _gifCaptureInProgress;

        private void BindGifActionButton(GComponent component, CompanionAction action) {
            if (!(component is CompanionMenuButton button)) return;
            _gifButtons.Add(button);
            button.onClick.Add(() => SelectGifAction(action, button));
        }
        private void BuildGifFooter(GComponent body, float y) {
            BuildGifSamplingControls(body, y);
            y += 50f;
            const float h=48f;
            float bw=138f, w=Math.Max(80f,body.width-bw-30f);
            _gifTrackWidth=w;
            _gifTrack=new GGraph{touchable=false};
            _gifTrack.SetXY(5f,y);
            _gifTrack.DrawRect(w,h,1,new Color(.68f,.56f,.66f),new Color(.28f,.28f,.30f,1));
            body.AddChild(_gifTrack);
            _gifInput=new GTextInput{singleLine=true,editable=true,promptText="输入已存在的导出目录（绝对路径）"};
            _gifInput.SetXY(12f,y+3f);_gifInput.SetSize(w-14f,h-6f);
            _gifInput.textFormat=new TextFormat{font=UIConfig.defaultFont,size=20,color=Color.white,align=AlignType.Left};
            _gifInput.verticalAlign=VertAlignType.Middle;_gifInput.text=_gifPath;
            body.AddChild(_gifInput);
            _gifFill=new GGraph{touchable=false,visible=false};_gifFill.SetXY(6f,y+1f);body.AddChild(_gifFill);
            _gifProgress=MakeLabel("",9f,y+2f,w-8f,h-4f,19);
            _gifProgress.align=AlignType.Center;_gifProgress.verticalAlign=VertAlignType.Middle;
            _gifProgress.autoSize=AutoSizeType.Shrink;_gifProgress.touchable=false;_gifProgress.visible=false;
            body.AddChild(_gifProgress);
            _gifExportButton=(CompanionMenuButton)AddButton(body,"导出",w+18f,y,bw,h,20);
            _gifExportButton.onClick.Add(BeginGifExport);
            RefreshGifControls();
        }
        private void BuildGifSamplingControls(GComponent body, float y) {
            const float h = 40f;
            _gifSampleMode = (CompanionMenuButton)AddButton(body, _gifUseFrameCount ? "总帧数" : "帧率 FPS", 5f, y, 116f, h, 18);
            _gifSampleMode.tooltips = "点击切换：按目标帧率或按指定总帧数导出一个完整动画周期";
            _gifSampleMinus = (CompanionMenuButton)AddButton(body, "−", 129f, y, 40f, h, 20);
            var background = new GGraph { touchable = false };
            background.SetXY(177f, y);
            background.DrawRect(76f, h, 1, new Color(.68f,.56f,.66f), new Color(.28f,.28f,.30f,1f));
            body.AddChild(background);
            _gifSampleInput = new GTextInput { singleLine = true, editable = true, restrict = "0-9", maxLength = 3 };
            _gifSampleInput.SetXY(181f, y+2f); _gifSampleInput.SetSize(68f, h-4f);
            _gifSampleInput.textFormat = new TextFormat { font = UIConfig.defaultFont, size = 20, color = Color.white, align = AlignType.Center };
            _gifSampleInput.verticalAlign = VertAlignType.Middle;
            _gifSampleInput.text = _gifUseFrameCount ? _gifCountText : _gifFpsText;
            body.AddChild(_gifSampleInput);
            _gifSamplePlus = (CompanionMenuButton)AddButton(body, "+", 261f, y, 40f, h, 20);
            _gifSampleInfo = MakeLabel("", 311f, y, Math.Max(60f, body.width-321f), h, 17);
            _gifSampleInfo.autoSize = AutoSizeType.Shrink;
            _gifSampleInfo.verticalAlign = VertAlignType.Middle;
            _gifSampleInfo.touchable = false;
            body.AddChild(_gifSampleInfo);
            _gifSampleInput.onChanged.Add(() => { SaveGifSampleText(); RefreshGifSampling(); });
            _gifSampleMinus.onClick.Add(() => AdjustGifSample(-1));
            _gifSamplePlus.onClick.Add(() => AdjustGifSample(1));
            _gifSampleMode.onClick.Add(() => {
                if (_gifExporting || _gifSampleInput == null) return;
                SaveGifSampleText();
                if (!_gifUseFrameCount && TryGifPlan(out GifExportPlan? current, out _) && current != null)
                    _gifCountText = current.Frames.ToString();
                _gifUseFrameCount = !_gifUseFrameCount;
                _gifSampleInput.text = _gifUseFrameCount ? _gifCountText : _gifFpsText;
                RefreshGifSampling();
            });
        }
        private void SaveGifSampleText() {
            if (_gifSampleInput == null || _gifSampleInput.isDisposed) return;
            if (_gifUseFrameCount) _gifCountText = _gifSampleInput.text;
            else _gifFpsText = _gifSampleInput.text;
        }
        private void AdjustGifSample(int direction) {
            if (_gifExporting || _gifSampleInput == null || _gifSampleInput.isDisposed) return;
            int value = int.TryParse(_gifSampleInput.text, out int parsed) ? parsed : (_gifUseFrameCount ? 60 : 20);
            int max = _gifUseFrameCount ? GifExportPlan.MaxFrames : GifExportPlan.MaxFps;
            _gifSampleInput.text = Math.Max(1, Math.Min(max, value + direction)).ToString();
            SaveGifSampleText(); RefreshGifSampling();
        }
        private bool TryGifPlan(out GifExportPlan? plan, out string reason) {
            plan = null; reason = "请先选择动作";
            if (_gifSelectedClip == null) return false;
            if (_gifSampleInput == null || !int.TryParse(_gifSampleInput.text, out int value)) {
                reason = "请输入有效的整数"; return false;
            }
            try {
                plan = GifExportPlan.Create(CompanionIdlePortraitRenderer.GifClipLength(_gifSelectedClip), value, _gifUseFrameCount);
                reason = ""; return true;
            } catch (ArgumentException ex) { reason = ex.Message; return false; }
        }
        private void RefreshGifSampling() {
            bool valid = TryGifPlan(out GifExportPlan? plan, out string reason);
            if (_gifSampleInfo != null && !_gifSampleInfo.isDisposed)
                _gifSampleInfo.text = valid && plan != null ? plan.Frames + " 帧 / " + plan.Duration.ToString("0.##") + " 秒" : reason;
            if (_gifSampleMode != null && !_gifSampleMode.isDisposed) {
                _gifSampleMode.SetCaption(_gifUseFrameCount ? "总帧数" : "帧率 FPS");
                _gifSampleMode.touchable = !_gifExporting; _gifSampleMode.grayed = _gifExporting;
                _gifSampleMode.SetActive(false);
            }
            foreach (var button in new[] { _gifSampleMinus, _gifSamplePlus }) if (button != null && !button.isDisposed) {
                button.touchable = !_gifExporting; button.grayed = _gifExporting; button.SetActive(false);
            }
            if (_gifSampleInput != null && !_gifSampleInput.isDisposed) {
                _gifSampleInput.editable = !_gifExporting; _gifSampleInput.touchable = !_gifExporting;
            }
            if (_gifExportButton != null && !_gifExportButton.isDisposed) {
                bool enabled = !_gifExporting && valid;
                _gifExportButton.touchable = enabled; _gifExportButton.grayed = !enabled;
                _gifExportButton.SetCaption(_gifExporting ? "导出中…" : "导出"); _gifExportButton.SetActive(false);
            }
        }
        private bool GifMenuAlive() => _submenuKind=="gif" && _submenu!=null && !_submenu.isDisposed && _submenu.parent!=null;
        private static void GifTip(string message) {
            SdkLog.Info("StarCompanion", message);
            // UIManager.tips 使用 UITipsWindow.common（UITips_Com_Common），不是 MessageBox/SystemTips。
            try { if(UIManager.hasInstance) UIManager.inst.tips.ShowTips(message,3f); }
            catch(Exception ex){SdkLog.Warn("StarCompanion","普通提示不可用："+ex.Message);}
        }
        private void RefreshGifControls() {
            foreach(var button in _gifButtons) if(!button.isDisposed) {
                button.touchable=!_gifExporting;
                button.SetActive(ReferenceEquals(button,_gifSelectedButton));
            }
            RefreshGifSampling();
            if(_gifInput!=null&&!_gifInput.isDisposed){_gifInput.visible=!_gifExporting;_gifInput.touchable=!_gifExporting;}
            if(_gifProgress!=null&&!_gifProgress.isDisposed)_gifProgress.visible=_gifExporting;
            if(_gifFill!=null&&!_gifFill.isDisposed)_gifFill.visible=_gifExporting;
        }
        private void ReportGifProgress(float fraction,string text){
            if(!GifMenuAlive()||_gifFill==null||_gifFill.isDisposed||_gifProgress==null||_gifProgress.isDisposed)return;
            float width=(_gifTrackWidth-2f)*Math.Max(0f,Math.Min(1f,fraction));
            _gifFill.visible=width>0f;
            if(width>0f)_gifFill.DrawRect(width,46f,0,Color.clear,new Color(.94f,.19f,.52f,1f));
            _gifProgress.text=text;
        }

        private AnimationClip? FindGifClip(string action) {
            if(_previewAnimator?.animator==null||_activeRoleAsset==null)return null;
            string[] names=action=="Die"||action=="Dead"||action=="Death"?new[]{"Die","Dead","Death"}:
                action=="Hit"?new[]{"Hit","Hit_01","Hit_02"}:action=="Cry"?new[]{"Cry","Lose"}:
                action=="Talent"?new[]{"Talent","Talenting"}:action=="Idle"?new[]{"Idle","Stand","Standby"}:new[]{action};
            // 与普通动作列表保持一致：战斗攻击、闪避、受击优先取人物轨道；死亡优先地图形态。
            if(action=="Attack"||action=="Dodge"||action=="Hit"){
                AnimationClip? battle=FindBattleAnimation(action);if(battle!=null)return battle;
            }
            var controller=CompanionUnityCalls.Clips(_previewAnimator.animator);
            foreach(string name in names){
                foreach(AnimationClip clip in controller)if(clip!=null&&string.Equals(CompanionUnityCalls.Name(clip),name,StringComparison.OrdinalIgnoreCase))return clip;
                if(_activeRoleAsset.animationClips!=null)foreach(AnimationClip clip in _activeRoleAsset.animationClips)
                    if(clip!=null&&string.Equals(CompanionUnityCalls.Name(clip),name,StringComparison.OrdinalIgnoreCase))return clip;
            }
            if(action=="Die"||action=="Dead"||action=="Death")return FindBattleAnimation("Die");
            return null;
        }
        private void SelectGifAction(CompanionAction action, CompanionMenuButton button) {
            try { SelectGifActionCore(action, button); }
            catch (Exception ex) {
                InvalidateGifSelection(true);
                GifTip("无法预览动作：" + ex.Message);
            }
        }

        private void SelectGifActionCore(CompanionAction action, CompanionMenuButton button) {
            if(!GifMenuAlive()||_gifExporting||_animationLoading||_previewAnimator?.animator==null)return;
            InvalidateGifSelection(true);
            // 停止普通动作计时及声音，预览模式只播放人物动画、不循环语音。
            StopOwnVoice();ClearCheerVoice();ClearMappedActionSound();ResetActionProgress();
            _resumeIdleAt=0;_desiredClip="Idle";_animationDirty=false;
            if(_walkActive||_walkPreviewLoading) {
                ReleaseWalkPreview();
                if (_animation != null && !_animation.isDisposed) _animation.visible = true;
            }
            RestoreControllerPose();
            AnimationClip? clip=FindGifClip(action.Clip);
            if(clip!=null){StartGifPreview(clip,action,button);return;}
            // 无同名片段的控制器动作：先走原版动作状态，再从实际进入的状态读取主片段。
            // 禁止把仍在播放的待机片段误当成用户选择的动作。
            Animator animator=_previewAnimator.animator;
            _gifProbeStartState=CompanionUnityCalls.CurrentState(animator);
            _gifPendingAction=action;_gifPendingButton=button;_gifProbeDeadline=Realtime()+2f;
            if(action.Clip!="Idle"&&!TryPlayControllerAction(action.Clip)){
                InvalidateGifSelection(true);GifTip("当前动作没有可导出的动画片段。");return;
            }
            RefreshGifControls();
        }
        private void StartGifPreview(AnimationClip clip,CompanionAction action,CompanionMenuButton button){
            _gifPendingAction=null;_gifPendingButton=null;
            float length=CompanionIdlePortraitRenderer.GifClipLength(clip);
            if(!(length>0f)||length>120f||_previewAnimator?.animator==null){
                RestoreControllerPose();GifTip("无法读取动画时长，或动画超过120秒。");return;
            }
            RestoreControllerPose();
            Animator animator=_previewAnimator.animator;
            if(CompanionIdlePortraitRenderer.SetGifAnimationEvents(animator,false,out _gifPreviousEvents))_gifEventsAnimator=animator;
            if(!PlayCharacterClip(clip,action.Clip)||!CompanionUnityCalls.HoldGraph(_battleGraph,0)){
                InvalidateGifSelection(true);RestoreControllerPose();GifTip("当前动画不支持定时循环预览。");return;
            }
            _gifSelectedClip=clip;_gifSelectedButton=button;_gifActionName=action.Clip;
            _gifPreviewLength=length;_gifPreviewStart=Realtime();_resumeIdleAt=0;_animationDirty=false;
            RefreshGifControls();
        }
        private bool TickGifPreview(float now) {
            try { return TickGifPreviewCore(now); }
            catch (Exception ex) {
                InvalidateGifSelection(true);
                GifTip("循环预览已停止：" + ex.Message);
                return false;
            }
        }

        private bool TickGifPreviewCore(float now){
            if(_gifPendingAction==null&&_gifSelectedClip==null)return false;
            if(!GifMenuAlive()||_previewAnimator?.animator==null){InvalidateGifSelection(true);return false;}
            if(_gifPendingAction!=null){
                CompanionAction action=_gifPendingAction;
                if(CompanionUnityCalls.TryMotionStates(_previewAnimator.animator,_runningClip,out var current,out var next)){
                    bool Matches(CompanionUnityCalls.MotionState state)=>state.Hash!=0&&
                        (action.Clip=="Idle"?state.Hash==_baseStateHash:
                         state.Hash!=_baseStateHash&&(state.Matches||state.Hash!=_gifProbeStartState));
                    bool useNext=Matches(next);bool useCurrent=Matches(current);
                    if(useNext||useCurrent){
                        AnimationClip? clip=CompanionUnityCalls.MotionClip(_previewAnimator.animator,useNext);
                        if(clip!=null&&_gifPendingButton!=null){StartGifPreview(clip,action,_gifPendingButton);return true;}
                    }
                }
                if(now>=_gifProbeDeadline){InvalidateGifSelection(true);GifTip("未找到该动作的独立人物动画片段。");}
                return true;
            }
            if(!_battleClipPlaying||!CompanionUnityCalls.SeekGraph(_battleGraph,Math.Max(0,now-_gifPreviewStart)%_gifPreviewLength)){
                InvalidateGifSelection(true);GifTip("循环预览已停止：动画求值失败。");return false;
            }
            return true;
        }
        private void InvalidateGifSelection(bool restore){
            bool had=_gifSelectedClip!=null||_gifPendingAction!=null||_gifEventsAnimator!=null;
            _gifGeneration++;
            _gifSelectedClip=null;_gifSelectedButton=null;_gifPendingAction=null;_gifPendingButton=null;_gifActionName="";
            if(_gifEventsAnimator!=null){CompanionIdlePortraitRenderer.SetGifAnimationEvents(_gifEventsAnimator,_gifPreviousEvents,out _);_gifEventsAnimator=null;}
            if(had&&restore){_resumeIdleAt=0;_desiredClip="Idle";_animationDirty=false;RestoreControllerPose();}
            RefreshGifControls();
        }
        private void CloseGifMenu(){
            SaveGifSampleText();
            if(_gifInput!=null&&!_gifInput.isDisposed)_gifPath=_gifInput.text;
            InvalidateGifSelection(true);
            _gifButtons.Clear();_gifExportButton=null;_gifInput=null;_gifTrack=null;_gifFill=null;_gifProgress=null;
            _gifSampleInput=null;_gifSampleMode=null;_gifSampleMinus=null;_gifSamplePlus=null;_gifSampleInfo=null;
        }
        private static string GifFilePart(string text){
            foreach(char invalid in Path.GetInvalidFileNameChars())text=text.Replace(invalid,'_');
            text=text.Trim().TrimEnd('.');return text.Length==0?"animation":text.Length>48?text.Substring(0,48):text;
        }
        private static string GifDirectory(string text){
            string path=text.Trim();
            if(path.Length>=2 && path[0]=='"' && path[path.Length-1]=='"') path=path.Substring(1,path.Length-2);
            if(string.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path)||
                (path.Length>=2&&path[1]==':'&&(path.Length<3||(path[2]!='\\'&&path[2]!='/'))))
                throw new ArgumentException("请输入完整的目录路径。");
            path=Path.GetFullPath(path);
            if(!Directory.Exists(path))throw new DirectoryNotFoundException("导出目录不存在。");
            return path;
        }
        private void BeginGifExport(){
            if(!GifMenuAlive()||_gifExporting||_gifSelectedClip==null||_skin==null||_gifInput==null)return;
            if (!TryGifPlan(out GifExportPlan? plan, out string samplingError) || plan == null) {
                GifTip(samplingError); return;
            }
            SaveGifSampleText();
            string directory;
            try{directory=GifDirectory(_gifInput.text);}catch(Exception ex){GifTip("路径无效："+ex.Message);return;}
            CompanionService root=_rootCompanion??this;
            if(_gifCaptureInProgress||root._portraitPreloadBusy||root._portraitPreloadStarted||root._monsterPortraitBusy||
                root._otherCompanions.Exists(pet=>pet._monsterPortraitBusy)){
                GifTip("其它资源正在加载，请稍后导出。");return;
            }
            try {
                _gifPath=_gifInput.text;
                string name=GifFilePart(CurrentSubjectName())+"_"+GifFilePart(_gifActionName)+"_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N").Substring(0,8)+".gif";
                string output=Path.Combine(directory,name);
                _gifExporting=true;_gifCaptureInProgress=true;
                int generation=++_gifGeneration;
                RefreshGifControls();ReportGifProgress(0,"准备导出资源…");
                ExportGifAsync(generation,_skin,_gifSelectedClip,_faceLeft,output,plan).Forget();
            } catch (Exception ex) {
                _gifExporting=false;_gifCaptureInProgress=false;
                RefreshGifControls();GifTip("无法开始 GIF 导出："+ex.Message);
            }
        }
        private async UniTaskVoid ExportGifAsync(int generation,SkinStandingPaintingConfigureItem skin,AnimationClip clip,bool left,string output,GifExportPlan plan){
            AsyncOperationHandle<UnityEngine.Object> prefab=default;AsyncOperationHandle<object> role=default;
            bool hasPrefab=false,hasRole=false;GameObject? instance=null;
            CompanionIdlePortraitRenderer.FrozenPose? pose=null;
            string temp=output+".part";bool createdTemp=false;
            DateTime deadline=DateTime.UtcNow.AddMinutes(10);
            bool Active() {
                try { return DateTime.UtcNow<deadline && generation==_gifGeneration&&GifMenuAlive()&&_gifExporting&&_home!=null&&UIManager.hasInstance&&ReferenceEquals(UIManager.inst.currentPanel,_home); }
                catch (Exception) { return false; }
            }
            try{
                if(!Active())throw new OperationCanceledException();
                prefab=Addressables.LoadAssetAsync<UnityEngine.Object>("ExternalAnimationInstance");hasPrefab=true;await prefab;
                if(!Active())throw new OperationCanceledException();
                role=Addressables.LoadAssetAsync<object>(skin.GetCharacterLabel()+"_"+AddressableLabel.GetPlatformLabel());hasRole=true;await role;
                if(!Active())throw new OperationCanceledException();
                if(!(prefab.Result is GameObject template)||!(role.Result is CharacterAsset))throw new InvalidOperationException("人物动画资源未就绪");
                instance=CompanionUnityCalls.Instantiate(template);if(instance==null)throw new InvalidOperationException("无法创建导出预览对象");
                CharacterAnimator? character=CompanionUnityCalls.Character(instance);if(character?.animator==null)throw new InvalidOperationException("导出对象缺少 Animator");
                // 只导出源素材尺度，不套用游戏 UI 的 SkinScale×4 或桌宠大小设置。
                // 角色动画内的关键帧缩放仍然正常保留。
                character.defaultAnimationScale=1f;
                pose=CompanionIdlePortraitRenderer.CreatePose(instance,character,out string reason);if(pose==null)throw new InvalidOperationException(reason);
                instance=null;
                // CreateNew：不覆盖任何已存在文件；仅在完整写出后将临时文件改名。
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    createdTemp=true;
                    await CompanionIdlePortraitRenderer.CaptureGifAsync(pose,clip,left,stream,plan,Active,ReportGifProgress);
                    if(!Active())throw new OperationCanceledException();
                    ReportGifProgress(1,"正在保存 GIF…");await UniTask.NextFrame();
                    if(!Active())throw new OperationCanceledException();stream.Flush();
                }
                if(!Active())throw new OperationCanceledException();
                File.Move(temp,output);createdTemp=false;
                GifTip("GIF 导出完成："+Path.GetFileName(output));
                SdkLog.Info("StarCompanion","GIF 已保存："+output);
            }catch(OperationCanceledException){
                // 关闭窗口、换角或离开首页：取消且不保留半成品。
                if (DateTime.UtcNow>=deadline && generation==_gifGeneration && GifMenuAlive()) GifTip("GIF 导出超时，请重新尝试。");
            }
            catch(Exception ex){if(Active())GifTip("GIF 导出失败："+ex.Message);else SdkLog.Warn("StarCompanion","GIF 导出中止："+ex.Message);}
            finally{
                if(pose!=null){try{pose.Dispose();}catch(Exception){}}
                if(instance!=null)CompanionUnityCalls.Destroy(instance);
                if(hasRole){try{Addressables.Release(role);}catch(Exception){}}
                if(hasPrefab){try{Addressables.Release(prefab);}catch(Exception){}}
                if(createdTemp){try{File.Delete(temp);}catch(Exception ex){SdkLog.Warn("StarCompanion","临时 GIF 清理失败："+ex.Message);}}
                _gifExporting=false;_gifCaptureInProgress=false;
                try { RefreshGifControls(); } catch (Exception) { /* 页面可能已销毁。 */ }
            }
        }
    }
}
