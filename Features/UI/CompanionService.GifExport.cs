#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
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
        private const float GifFooterHeight = 174f;
        private readonly List<CompanionMenuButton> _gifButtons = new List<CompanionMenuButton>();
        private CompanionMenuButton? _gifExportButton, _gifSelectedButton;
        private GTextInput? _gifInput, _gifSampleInput;
        private GComponent? _gifSampleMode, _gifSamplingHost, _gifNumberGroup, _gifFacingButton;
        private GTextField? _gifSampleModeLabel, _gifSampleInfo;
        private GButton? _gifSampleMin, _gifSampleMinus, _gifSamplePlus, _gifSampleMax;
        private bool _gifSamplingAwaitingNative;
        private static bool _gifPurchaseUiLoading, _gifPurchaseUiFailed;
        private bool _gifUseFrameCount;
        private string _gifFpsText = "20", _gifCountText = "60";
        private GGraph? _gifTrack, _gifFill;
        private GTextField? _gifProgress;
        private float _gifTrackWidth;
        private string _gifPath = "";
        private GifMotionSource? _gifSelectedMotion;
        private bool _gifPreviewSampleClip;
        private Animator? _gifFrozenAnimator;
        private float _gifSavedAnimatorSpeed = 1f;
        private string _gifActionName = "", _gifPreviewNote = "";
        private float _gifPreviewStart, _gifPreviewLength;
        private Animator? _gifEventsAnimator;
        private bool _gifPreviousEvents;
        private CompanionAction? _gifPendingAction;
        private CompanionMenuButton? _gifPendingButton;
        private int _gifProbeStartState;
        private float _gifProbeDeadline;
        private int _gifGeneration;
        private bool _gifExporting, _gifCancelRequested, _gifConfirming;
        // 各桌宠共享离屏渲染预算；防止两个导出任务同时抢占截图相机。
        private static bool _gifCaptureInProgress;

        private void BindGifActionButton(GComponent component, CompanionAction action) {
            if (!(component is CompanionMenuButton button)) return;
            _gifButtons.Add(button);
            button.onClick.Add(() => SelectGifAction(action, button));
        }
        private void BuildGifFooter(GComponent body, float y) {
            BuildGifSamplingControls(body, y);
            y += 102f;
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
            _gifExportButton.onClick.Add(() => {
                if (_gifExporting) CancelGifExport();
                else BeginGifExport();
            });
            RefreshGifControls();
        }
        private void BuildGifSamplingControls(GComponent body, float y) {
            const float h = 64f;
            float usable = Math.Max(1f, body.width - 10f);
            // 按最窄弹窗预留朝向按钮，数量控件紧靠左边的文字。
            float modeWidth = 120f, facingWidth = Math.Min(158f, usable * .27f);
            // 模式文字仍可点击切换，但只使用透明命中区域，不绘制按钮底图。
            _gifSampleMode = new GComponent { name = "StarCompanion_GifSampleMode", opaque = true };
            _gifSampleMode.SetXY(5f, y + 4f); _gifSampleMode.SetSize(modeWidth, h);
            _gifSampleModeLabel = MakeLabel(_gifUseFrameCount ? "总帧数" : "帧率 FPS", 0f, 0f, modeWidth, h, 26);
            var modeFormat = _gifSampleModeLabel.textFormat;
            modeFormat.color = Color.black; _gifSampleModeLabel.textFormat = modeFormat;
            _gifSampleModeLabel.stroke = 0f;
            _gifSampleModeLabel.align = AlignType.Left;
            _gifSampleModeLabel.verticalAlign = VertAlignType.Middle;
            _gifSampleModeLabel.touchable = false;
            _gifSampleMode.AddChild(_gifSampleModeLabel);
            _gifSampleMode.tooltips = "点击文字切换：帧率 FPS / 总帧数";
            body.AddChild(_gifSampleMode);
            _gifSampleMode.onClick.Add(ToggleGifSampleMode);

            _gifSamplingHost = new GComponent { name = "StarCompanion_GifSampleControls" };
            _gifSamplingHost.SetXY(5f + modeWidth + 6f, y + 4f);
            _gifSamplingHost.SetSize(Math.Max(1f, usable - modeWidth - facingWidth - 20f), h);
            body.AddChild(_gifSamplingHost);
            _gifFacingButton = AddButton(body, _faceLeft ? "朝向：左  ↔" : "朝向：右  ↔",
                body.width - facingWidth - 5f, y + 10f, facingWidth, 48f, 18);
            _gifFacingButton.onClick.Add(() => {
                if (_gifExporting) return;
                SetPetFacing(!_faceLeft);
                RefreshGifSampling();
            });
            _gifSampleInfo = MakeLabel("", 5f, y + h + 8f, Math.Max(1f, body.width - 15f), 22f, 17);
            _gifSampleInfo.autoSize = AutoSizeType.Shrink;
            _gifSampleInfo.align = AlignType.Center;
            _gifSampleInfo.verticalAlign = VertAlignType.Middle;
            _gifSampleInfo.touchable = false;
            body.AddChild(_gifSampleInfo);

            _gifSamplingAwaitingNative = false;
            bool packageReady = !_gifPurchaseUiLoading && UIPackage.GetByName("Purchase") != null;
            GifSampleWidgets? widgets = packageReady ? TryCreatePurchaseGifControls() : null;
            if (widgets == null || !InstallGifSampleWidgets(widgets))
                InstallGifSampleWidgets(CreateFallbackGifControls());
            if (!packageReady) {
                _gifSamplingAwaitingNative = true;
                if (!_gifPurchaseUiLoading) LoadGifPurchaseUiAsync().Forget();
            }
        }

        private void ToggleGifSampleMode() {
            if (_gifSampleInput == null || _gifSampleInput.isDisposed) return;
            // 导出已持有不可变的 plan；这里只修改下一次导出的设置。
            SaveGifSampleText();
            if (!_gifUseFrameCount && TryGifPlan(out GifExportPlan? current, out _) && current != null)
                _gifCountText = current.Frames.ToString();
            _gifUseFrameCount = !_gifUseFrameCount;
            _gifSampleInput.text = _gifUseFrameCount ? _gifCountText : _gifFpsText;
            RefreshGifSampling();
        }

        private int GifSampleMaximum() => _gifSelectedMotion != null
            ? GifExportPlan.MaximumSampleValue(_gifPreviewLength, _gifUseFrameCount)
            : (_gifUseFrameCount ? GifExportPlan.MaxFrames : GifExportPlan.MaxFps);

        private void SetGifSampleValue(int value) {
            if (_gifExporting || _gifSampleInput == null || _gifSampleInput.isDisposed) return;
            _gifSampleInput.text = Math.Max(1, Math.Min(GifSampleMaximum(), value)).ToString();
            SaveGifSampleText(); RefreshGifSampling();
        }

        private sealed class GifSampleWidgets {
            internal readonly GComponent Group;
            internal readonly GTextInput Input;
            internal readonly GButton Min, Minus, Plus, Max;
            internal GifSampleWidgets(GComponent group, GTextInput input, GButton min, GButton minus, GButton plus, GButton max) {
                Group = group; Input = input; Min = min; Minus = minus; Plus = plus; Max = max;
            }
        }

        // PurchaseWindow 的购买事件由其 AddEvent_Goods 绑定；这里只实例化美术组件，
        // 不创建 PurchaseWindow，也不调用任何购买、背包或商城逻辑。
        private static GifSampleWidgets? TryCreatePurchaseGifControls() {
            UIPurchaseWindow? source = null;
            var group = new GComponent { name = "StarCompanion_NativeGifNumberGroup" };
            try {
                source = UIPurchaseWindow.CreateInstance();
                if (source == null || source.btn_Min == null || source.btn_Max == null ||
                    source.btn_addNum == null || source.btn_delNum == null || source.txt_itemSelectNum == null)
                    throw new InvalidOperationException("购买数量组件不完整");
                source.WinType.selectedIndex = 0;
                source.multiState.selectedIndex = 0;
                GTextField number = source.txt_itemSelectNum;
                // 生成类中数量字段声明为 GTextField；实际资源也可能是 GTextInput。
                // 紧邻数量字段的第 12 个子项只有在确认是覆盖数量区域的图形时才作为底图复用。
                GObject? background = source.numChildren > 13 ? source.GetChildAt(12) : null;
                if (background == null || !(background is GImage || background is GGraph || background is GLoader) ||
                    background.width < number.width * .8f || background.width > number.width * 2.5f ||
                    background.height < number.height * .8f || background.height > number.height * 2.5f ||
                    background.xMin > number.xMin + number.width * .5f ||
                    background.xMin + background.width < number.xMin + number.width * .5f ||
                    background.yMin > number.yMin + number.height * .5f ||
                    background.yMin + background.height < number.yMin + number.height * .5f)
                    background = null;

                GButton min = source.btn_Min, minus = source.btn_delNum, plus = source.btn_addNum, max = source.btn_Max;
                foreach (GButton button in new[] { min, minus, plus, max }) {
                    button.relatedController = null;
                    button.mode = ButtonMode.Common;
                    MovePurchaseGifChild(button, group, source.multiState);
                }
                var slot = new GComponent { name = "StarCompanion_GifNumberInput" };
                group.AddChild(slot);
                float numberWidth = Math.Max(68f, number.width), numberHeight = Math.Max(32f, number.height);
                GTextInput input;
                if (number is GTextInput nativeInput) {
                    input = nativeInput;
                    MovePurchaseGifChild(input, slot, source.multiState);
                } else {
                    input = new GTextInput();
                    slot.AddChild(input);
                    var format = new TextFormat();
                    format.CopyFrom(number.textFormat);
                    input.textFormat = format;
                    input.stroke = number.stroke;
                    input.strokeColor = number.strokeColor;
                }
                float slotWidth = Math.Max(numberWidth + 8f, background?.width ?? 0f);
                float slotHeight = Math.Max(numberHeight + 4f, background?.height ?? 0f);
                slot.SetSize(slotWidth, slotHeight);
                if (background != null) {
                    MovePurchaseGifChild(background, slot, source.multiState);
                    background.touchable = false;
                    background.SetSize(slotWidth, slotHeight);
                    background.xMin = 0f; background.yMin = 0f;
                    slot.SetChildIndex(background, 0);
                } else {
                    // 没有可确认的原版数量底图时，仅为数字输入提供对比度足够的备用底图。
                    Color color = input.textFormat.color;
                    bool lightText = color.r + color.g + color.b > 1.5f;
                    var plate = new GGraph { touchable = false };
                    plate.DrawRect(slotWidth, slotHeight, 1, new Color(.68f,.56f,.66f),
                        lightText ? new Color(.28f,.28f,.30f,1f) : new Color(.94f,.92f,.94f,1f));
                    slot.AddChildAt(plate, 0);
                }
                ConfigureGifSampleInput(input, slotWidth, slotHeight);
                LayoutGifNumberGroup(group, min, minus, slot, plus, max);
                return new GifSampleWidgets(group, input, min, minus, plus, max);
            } catch (Exception ex) {
                try { if (!group.isDisposed) group.Dispose(); } catch (Exception) { }
                SdkLog.Warn("StarCompanion", "购买数量控件不可用，GIF 帧数使用备用样式：" + ex.Message);
                return null;
            } finally { try { source?.Dispose(); } catch (Exception) { } }
        }

        private static void MovePurchaseGifChild(GObject child, GComponent parent, Controller oldController) {
            // 去掉对购买窗口外部布局/控制器的引用，保留控件自身的图形、字体及内部按钮状态。
            child.relations.ClearAll();
            child.group = null;
            for (int i = 0; i < 10; i++) {
                GearBase gear = child.GetGear(i);
                if (gear.controller != null) { gear.Dispose(); gear.controller = null; }
            }
            child.HandleControllerChanged(oldController);
            parent.AddChild(child);
            child.sortingOrder = 0;
            child.visible = true;
            child.SetScale(1f, 1f);
            // 保留原版按钮的轴心（按压缩放动画依赖该轴心）。
            child.rotation = 0f;
            child.alpha = 1f;
        }

        private static void ConfigureGifSampleInput(GTextInput input, float width, float height) {
            input.autoSize = AutoSizeType.None;
            input.singleLine = true;
            input.editable = true;
            input.touchable = true;
            input.restrict = "[0-9]"; // FairyGUI Unity 使用正则表达式，不是字符范围字符串
            input.displayAsPassword = false;
            input.maxLength = 3;
            input.align = AlignType.Center;
            input.verticalAlign = VertAlignType.Middle;
            input.SetSize(Math.Max(1f, width - 8f), Math.Max(1f, height - 4f));
            input.xMin = 4f; input.yMin = 2f;
        }

        private static void LayoutGifNumberGroup(GComponent group, params GObject[] controls) {
            float width = 0f, height = 0f;
            const float gap = 8f;
            foreach (GObject control in controls) {
                if (!(control.width > 0f) || !(control.height > 0f))
                    throw new InvalidOperationException("数量组件尺寸无效");
                width += control.width;
                height = Math.Max(height, control.height);
            }
            group.SetSize(width + gap * (controls.Length - 1), height);
            float x = 0f;
            foreach (GObject control in controls) {
                control.xMin = x; control.yMin = (height - control.height) * .5f;
                x += control.width + gap;
            }
        }

        private static GifSampleWidgets CreateFallbackGifControls() {
            var group = new GComponent { name = "StarCompanion_FallbackGifNumberGroup" };
            var min = (GButton)AddButton(group, "最小", 0f, 0f, 60f, 42f, 17);
            var minus = (GButton)AddButton(group, "−", 0f, 0f, 42f, 42f, 20);
            var plus = (GButton)AddButton(group, "+", 0f, 0f, 42f, 42f, 20);
            var max = (GButton)AddButton(group, "最大", 0f, 0f, 60f, 42f, 17);
            var slot = new GComponent(); slot.SetSize(76f, 42f); group.AddChild(slot);
            var background = new GGraph { touchable = false };
            background.DrawRect(76f, 42f, 1, new Color(.68f,.56f,.66f), new Color(.28f,.28f,.30f,1f));
            slot.AddChild(background);
            var input = new GTextInput { textFormat = new TextFormat { font = UIConfig.defaultFont, size = 20, color = Color.white } };
            slot.AddChild(input); ConfigureGifSampleInput(input, slot.width, slot.height);
            LayoutGifNumberGroup(group, min, minus, slot, plus, max);
            return new GifSampleWidgets(group, input, min, minus, plus, max);
        }

        private bool InstallGifSampleWidgets(GifSampleWidgets widgets) {
            if (_gifSamplingHost == null || _gifSamplingHost.isDisposed) { widgets.Group.Dispose(); return false; }
            SaveGifSampleText();
            GComponent? old = _gifNumberGroup;
            try {
                // 先完成新控件挂载和事件绑定；失败时旧控件及输入仍可用。
                float scale = Math.Min(1.16f, Math.Min(_gifSamplingHost.width / widgets.Group.width,
                    _gifSamplingHost.height / widgets.Group.height));
                widgets.Group.SetScale(scale, scale);
                widgets.Group.SetXY(0f, Math.Max(0f, (_gifSamplingHost.height - widgets.Group.height * scale) * .5f));
                widgets.Input.text = _gifUseFrameCount ? _gifCountText : _gifFpsText;
                widgets.Input.onChanged.Add(() => { SaveGifSampleText(); RefreshGifSampling(); });
                widgets.Min.onClick.Add(() => SetGifSampleValue(1));
                widgets.Minus.onClick.Add(() => AdjustGifSample(-1));
                widgets.Plus.onClick.Add(() => AdjustGifSample(1));
                widgets.Max.onClick.Add(() => SetGifSampleValue(GifSampleMaximum()));
                _gifSamplingHost.AddChild(widgets.Group);
            } catch (Exception ex) {
                try { if (!widgets.Group.isDisposed) widgets.Group.Dispose(); } catch (Exception) { }
                SdkLog.Warn("StarCompanion", "GIF 数量控件挂载失败：" + ex.Message);
                return false;
            }
            _gifNumberGroup = widgets.Group;
            _gifSampleInput = widgets.Input;
            _gifSampleMin = widgets.Min; _gifSampleMinus = widgets.Minus;
            _gifSamplePlus = widgets.Plus; _gifSampleMax = widgets.Max;
            if (old != null && !old.isDisposed) old.Dispose();
            RefreshGifSampling();
            return true;
        }

        private static async UniTaskVoid LoadGifPurchaseUiAsync() {
            _gifPurchaseUiLoading = true; _gifPurchaseUiFailed = false;
            try {
                // 与 BaseWindow.Load 一致，等待 atlas 加载完毕后才尝试构建控件。
                if (UIPackage.GetByName("Purchase") == null)
                    await UIPackage.AddPackageAsync("Purchase", string.Empty);
                if (UIPackage.GetByName("Purchase") == null)
                    throw new InvalidOperationException("Purchase 资源包未就绪");
            } catch (Exception ex) {
                _gifPurchaseUiFailed = true;
                SdkLog.Warn("StarCompanion", "GIF 数量控件资源加载失败：" + ex.Message);
            } finally { _gifPurchaseUiLoading = false; }
        }

        private void TickGifPurchaseUi() {
            if (!_gifSamplingAwaitingNative || _gifPurchaseUiLoading || !GifMenuAlive() || _gifExporting ||
                _gifSamplingHost == null || _gifSamplingHost.isDisposed || _gifSampleInput?.focused == true) return;
            _gifSamplingAwaitingNative = false;
            if (_gifPurchaseUiFailed || UIPackage.GetByName("Purchase") == null) return;
            // 只替换数字控件，不关闭窗口、重置预览或覆盖已输入的数值。
            GifSampleWidgets? widgets = TryCreatePurchaseGifControls();
            if (widgets != null) InstallGifSampleWidgets(widgets);
        }
        private void SaveGifSampleText() {
            if (_gifSampleInput == null || _gifSampleInput.isDisposed) return;
            if (_gifUseFrameCount) _gifCountText = _gifSampleInput.text;
            else _gifFpsText = _gifSampleInput.text;
        }
        private void AdjustGifSample(int direction) {
            if (_gifExporting || _gifSampleInput == null || _gifSampleInput.isDisposed) return;
            int value = int.TryParse(_gifSampleInput.text, out int parsed) ? parsed : (_gifUseFrameCount ? 60 : 20);
            SetGifSampleValue(value + direction);
        }
        private bool TryGifPlan(out GifExportPlan? plan, out string reason) {
            plan = null; reason = "请先选择动作";
            if (_gifSelectedMotion == null) return false;
            if (_gifSampleInput == null || !int.TryParse(_gifSampleInput.text, out int value)) {
                reason = "请输入有效的整数"; return false;
            }
            try {
                plan = GifExportPlan.Create(_gifPreviewLength, value, _gifUseFrameCount);
                reason = ""; return true;
            } catch (ArgumentException ex) { reason = ex.Message; return false; }
        }
        private void RefreshGifSampling() {
            bool valid = TryGifPlan(out GifExportPlan? plan, out string reason);
            if (_gifSampleInfo != null && !_gifSampleInfo.isDisposed)
                _gifSampleInfo.text = (_gifExporting ? "下次导出：" : "") + (valid && plan != null ? plan.Frames + " 帧 / " + plan.Duration.ToString("0.##") + " 秒" + _gifPreviewNote : reason);
            if (_gifSampleMode != null && !_gifSampleMode.isDisposed) {
                if (_gifSampleModeLabel != null && !_gifSampleModeLabel.isDisposed)
                    _gifSampleModeLabel.text = _gifUseFrameCount ? "总帧数" : "帧率 FPS";
                _gifSampleMode.touchable = true; _gifSampleMode.grayed = false;
            }
            if (_gifFacingButton != null && !_gifFacingButton.isDisposed) {
                SetMenuButtonText(_gifFacingButton, _faceLeft ? "朝向：左  ↔" : "朝向：右  ↔");
                _gifFacingButton.touchable = !_gifExporting; _gifFacingButton.grayed = _gifExporting;
            }
            int max = GifSampleMaximum();
            int value = 0;
            bool numeric = _gifSampleInput != null && int.TryParse(_gifSampleInput.text, out value);
            bool inRange = numeric && value >= 1 && value <= max;
            EnableGifSampleButton(_gifSampleMin, !inRange || value > 1);
            EnableGifSampleButton(_gifSampleMinus, !inRange || value > 1);
            EnableGifSampleButton(_gifSamplePlus, !inRange || value < max);
            EnableGifSampleButton(_gifSampleMax, !inRange || value < max);
            if (_gifSampleInput != null && !_gifSampleInput.isDisposed) {
                _gifSampleInput.editable = !_gifExporting; _gifSampleInput.touchable = !_gifExporting;
            }
            if (_gifExportButton != null && !_gifExportButton.isDisposed) {
                bool enabled = _gifExporting ? !_gifCancelRequested : valid && !_gifConfirming;
                _gifExportButton.touchable = enabled; _gifExportButton.grayed = !enabled;
                _gifExportButton.SetCaption(_gifExporting ? (_gifCancelRequested ? "取消中…" : "取消导出") : "导出"); _gifExportButton.SetActive(false);
            }
        }
        private void EnableGifSampleButton(GButton? button, bool enabled) {
            if (button == null || button.isDisposed) return;
            button.touchable = !_gifExporting && enabled;
            button.grayed = !button.touchable;
            if (button is CompanionMenuButton fallback) fallback.SetActive(false);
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
            if(_gifCancelRequested||!GifMenuAlive()||_gifFill==null||_gifFill.isDisposed||_gifProgress==null||_gifProgress.isDisposed)return;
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
            if(!GifMenuAlive()||_gifExporting||_gifConfirming||_animationLoading||_previewAnimator?.animator==null)return;
            InvalidateGifSelection(true);
            StopOwnVoice();ClearCheerVoice();ClearMappedActionSound();ResetActionProgress();
            _resumeIdleAt=0;_desiredClip="Idle";_animationDirty=false;
            if(_walkActive||_walkPreviewLoading) {
                ReleaseWalkPreview();
                if (_animation != null && !_animation.isDisposed) _animation.visible = true;
            }
            RestoreControllerPose();
            Animator animator = _previewAnimator.animator;
            if(CompanionIdlePortraitRenderer.SetGifAnimationEvents(animator,false,out _gifPreviousEvents))_gifEventsAnimator=animator;
            ArmUnmatchedAnimationSfxMute(3f);
            AnimationClip? clip = FindGifClip(action.Clip);
            // 保留已可用的独立片段预览路径；没有独立片段或求值失败时，走原版控制器。
            if (clip != null && StartGifClipPreview(clip,action,button)) return;
            _gifProbeStartState=CompanionUnityCalls.CurrentState(animator);
            bool started = action.Clip == "Idle";
            if (!started) {
                try { started = TryPlayControllerAction(action.Clip); }
                catch (Exception ex) { SdkLog.Warn("StarCompanion","尝试原版动作状态失败："+ex.Message); }
            }
            if (_battleClipPlaying && clip != null && StartGifClipPreview(clip,action,button)) return;
            // 若无法直接启动，则仍尝试从当前真实控制器状态取得可预览的画面。
            // 不要求动作具有同名独立 Clip，也不要求所有人物部件都存在。
            _gifPendingAction=action;_gifPendingButton=button;_gifProbeDeadline=Realtime()+(started?2f:.15f);
            RefreshGifControls();
        }
        private void CompleteGifSelection(GifMotionSource motion, CompanionAction action, CompanionMenuButton button) {
            _gifPendingAction=null;_gifPendingButton=null;
            _gifSelectedMotion=motion;_gifSelectedButton=button;_gifActionName=action.Clip;
            _gifPreviewLength=motion.Duration;_gifPreviewStart=Realtime();_resumeIdleAt=0;_animationDirty=false;
            CompanionUnityCalls.SetFacing(_previewObject,_faceLeft);
            RefreshGifControls();
        }
        private bool StartGifClipPreview(AnimationClip clip, CompanionAction action, CompanionMenuButton button) {
            if (_previewAnimator?.animator == null) return false;
            GifMotionSource motion = GifMotionSource.FromClip(clip,action.Duration);
            _gifPreviewNote="";
            RestoreControllerPose();
            Animator animator = _previewAnimator.animator;
            ArmUnmatchedAnimationSfxMute(3f);
            if (PlayCharacterClip(clip,action.Clip) && CompanionUnityCalls.HoldGraph(_battleGraph,0)) {
                _gifPreviewSampleClip=false;
                CompleteGifSelection(motion,action,button); return true;
            }
            StopBattleClip();
            // 某些片段不支持 PlayableGraph 定时求值，尝试原生 SampleAnimation；仍使用相同片段导出。
            if (FreezeGifPreview(animator)) {
                if (CompanionIdlePortraitRenderer.TryGifSampleClip(animator,clip,0)) {
                    _gifPreviewSampleClip=true;
                    motion.PreferDirectSample=true;
                    CompleteGifSelection(motion,action,button); return true;
                }
                UnfreezeGifPreview();
            }
            return false;
        }
        private bool FreezeGifPreview(Animator animator) {
            if (_gifFrozenAnimator != null) UnfreezeGifPreview();
            if (!CompanionUnityCalls.TryFreezeAnimator(animator,out _gifSavedAnimatorSpeed)) return false;
            _gifFrozenAnimator = animator;
            return true;
        }
        private void UnfreezeGifPreview() {
            if (_gifFrozenAnimator != null) CompanionUnityCalls.RestoreAnimatorSpeed(_gifFrozenAnimator,_gifSavedAnimatorSpeed);
            _gifFrozenAnimator=null;
        }
        private bool StartGifControllerPreview(CompanionUnityCalls.MotionState state, CompanionAction action,
            CompanionMenuButton button, bool fallback = false) {
            if (_previewAnimator?.animator == null) return false;
            Animator animator = _previewAnimator.animator;
            GifMotionSource? motion = GifMotionSource.FromController(animator,state,action.Duration);
            if (motion == null) return false;
            StopBattleClip();
            if (!FreezeGifPreview(animator)) return false;
            if (!motion.PrepareController(animator,false)) { UnfreezeGifPreview(); return false; }
            // 关闭菜单时复用正常恢复待机路径。
            _directState=true;_gifPreviewSampleClip=false;
            _gifPreviewNote=fallback ? " · 当前画面（未取得同名动作）" : " · 原版动画状态";
            CompleteGifSelection(motion,action,button);
            return true;
        }
        private bool TickGifPreview(float now) {
            try { TickGifPurchaseUi(); }
            catch (Exception ex) {
                _gifSamplingAwaitingNative = false;
                SdkLog.Warn("StarCompanion", "GIF 数量控件切换失败：" + ex.Message);
            }
            try { return TickGifPreviewCore(now); }
            catch (Exception ex) {
                InvalidateGifSelection(true);
                GifTip("循环预览已停止：" + ex.Message);
                return false;
            }
        }

        private bool TickGifPreviewCore(float now){
            if(_gifPendingAction==null&&_gifSelectedMotion==null)return false;
            if(!GifMenuAlive()||_previewAnimator?.animator==null){InvalidateGifSelection(true);return false;}
            Animator animator = _previewAnimator.animator;
            // 动画事件与状态行为是不同入口；沿用桌宠已有的动画音效过滤，避免循环预览重复播放语音。
            ArmUnmatchedAnimationSfxMute(.5f);
            if(_gifPendingAction!=null){
                CompanionAction action=_gifPendingAction;
                CompanionMenuButton? button=_gifPendingButton;
                if(button!=null && CompanionUnityCalls.TryMotionStates(animator,_runningClip,out var current,out var next)){
                    bool Matches(CompanionUnityCalls.MotionState state)=>state.Hash!=0&&
                        (action.Clip=="Idle" ? state.Hash==_baseStateHash || state.Matches :
                         state.Hash!=_baseStateHash&&(state.Matches||state.Hash!=_gifProbeStartState));
                    bool useNext=Matches(next), useCurrent=Matches(current);
                    if(useNext||useCurrent){
                        var state=useNext?next:current;
                        if(StartGifControllerPreview(state,action,button))return true;
                        AnimationClip? clip=CompanionUnityCalls.MotionClip(animator,useNext)??FindGifClip(action.Clip);
                        if(clip!=null&&StartGifClipPreview(clip,action,button))return true;
                    }
                    if(now>=_gifProbeDeadline){
                        // 无法取得同名动作时，允许导出确实存在的当前状态；先提示用户预览结果，
                        // 不把未出现的动作硬说成完整动作。导出和预览会使用同一个状态来源。
                        AnimationClip? clip=FindGifClip(action.Clip);
                        if(clip!=null&&StartGifClipPreview(clip,action,button))return true;
                        if(StartGifControllerPreview(current,action,button,true)){
                            GifTip("未取得独立动作，已使用当前实际动画状态；请确认预览后导出。");return true;
                        }
                    }
                }
                if(now>=_gifProbeDeadline){InvalidateGifSelection(true);GifTip("当前动作无法求值，没有可采集的动画状态。");}
                return true;
            }
            GifMotionSource motion=_gifSelectedMotion!;
            double time=Math.Max(0,now-_gifPreviewStart)%_gifPreviewLength;
            bool sampled=motion.IsController?motion.SampleController(animator,time):
                _gifPreviewSampleClip && motion.Clip!=null?CompanionIdlePortraitRenderer.TryGifSampleClip(animator,motion.Clip,time):
                _battleClipPlaying&&CompanionUnityCalls.SeekGraph(_battleGraph,time);
            if(!sampled){InvalidateGifSelection(true);GifTip("循环预览已停止：动画求值失败。");return false;}
            CompanionUnityCalls.SetFacing(_previewObject,_faceLeft);
            return true;
        }
        private void InvalidateGifSelection(bool restore){
            bool had=_gifSelectedMotion!=null||_gifPendingAction!=null||_gifEventsAnimator!=null||_gifFrozenAnimator!=null;
            _gifGeneration++;
            _gifConfirming=false;
            if (_gifExporting) _gifCancelRequested=true;
            _gifSelectedMotion=null;_gifSelectedButton=null;_gifPendingAction=null;_gifPendingButton=null;_gifActionName="";
            _gifPreviewSampleClip=false;_gifPreviewNote="";
            UnfreezeGifPreview();
            if(_gifEventsAnimator!=null){CompanionIdlePortraitRenderer.SetGifAnimationEvents(_gifEventsAnimator,_gifPreviousEvents,out _);_gifEventsAnimator=null;}
            if(had&&restore){_resumeIdleAt=0;_desiredClip="Idle";_animationDirty=false;RestoreControllerPose();}
            if(had)ClearUnmatchedAnimationSfxMute();
            RefreshGifControls();
        }
        private void CloseGifMenu(){
            SaveGifSampleText();
            if(_gifInput!=null&&!_gifInput.isDisposed)_gifPath=_gifInput.text;
            InvalidateGifSelection(true);
            _gifButtons.Clear();_gifExportButton=null;_gifInput=null;_gifTrack=null;_gifFill=null;_gifProgress=null;
            _gifSampleInput=null;_gifSampleMode=null;_gifSampleModeLabel=null;_gifSamplingHost=null;_gifNumberGroup=null;
            _gifSampleMin=null;_gifSampleMinus=null;_gifSamplePlus=null;_gifSampleMax=null;_gifSampleInfo=null;_gifFacingButton=null;
            _gifSamplingAwaitingNative=false;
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
        private void CancelGifExport() {
            if (!_gifExporting || _gifCancelRequested) return;
            _gifCancelRequested = true;
            if (_gifProgress != null && !_gifProgress.isDisposed) _gifProgress.text = "正在取消并释放资源…";
            RefreshGifControls();
        }
        private bool GifResourcesBusy() {
            CompanionService root = _rootCompanion ?? this;
            return _gifCaptureInProgress || root._portraitPreloadBusy || root._portraitPreloadStarted ||
                root._monsterPortraitBusy || root._otherCompanions.Exists(pet => pet._monsterPortraitBusy);
        }
        private static string? FindGifDuplicate(string directory,string identity,string suffix) {
            string? newest=null, newestStamp=null;
            foreach(string file in Directory.GetFiles(directory,"*"+identity+"*"+suffix)) {
                string name=Path.GetFileName(file);
                if(!name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))continue;
                int end=name.Length-suffix.Length, stampStart=end-15, identityStart=stampStart-identity.Length;
                if(identityStart<0||string.Compare(name,identityStart,identity,0,identity.Length,StringComparison.OrdinalIgnoreCase)!=0)continue;
                string stamp=name.Substring(stampStart,15);
                bool valid=stamp[8]=='_';
                for(int i=0;i<stamp.Length&&valid;i++)if(i!=8&&(stamp[i]<'0'||stamp[i]>'9'))valid=false;
                if(!valid)continue;
                if(newestStamp==null||string.CompareOrdinal(stamp,newestStamp)>0){newest=file;newestStamp=stamp;}
            }
            return newest;
        }
        private void BeginGifExport(){
            if(!GifMenuAlive()||_gifExporting||_gifConfirming||_gifSelectedMotion==null||_skin==null||_gifInput==null)return;
            if (!TryGifPlan(out GifExportPlan? plan, out string samplingError) || plan == null) {
                GifTip(samplingError); return;
            }
            SaveGifSampleText();
            string directory;
            try{directory=GifDirectory(_gifInput.text);}catch(Exception ex){GifTip("路径无效："+ex.Message);return;}
            try {
                _gifPath=_gifInput.text;
                // 保留导出时间，按角色/皮肤/动作/朝向/帧数/FPS 查重，忽略时间和显示语言。
                // 总帧数模式以实际平均 FPS 命名，附加帧数避免 FPS 取整后发生冲突。
                string subject = _monster != null ? "Monster" + _monster.Id : "Character" + (_hero?.HeroId ?? 0);
                string fps = (_gifUseFrameCount ? plan.Frames / plan.Duration : int.Parse(_gifSampleInput!.text))
                    .ToString("0.######", CultureInfo.InvariantCulture);
                string identity = "_" + subject + "_Skin" + _skin.ItemID + "_" + GifFilePart(_gifActionName) + "_" +
                    (_faceLeft ? "左" : "右") + "_";
                string suffix = "_" + plan.Frames + "帧_" + fps + "FPS.gif";
                string? existing = FindGifDuplicate(directory,identity,suffix);
                string output = existing ?? Path.Combine(directory,GifFilePart(CurrentSubjectName()) + identity +
                    DateTime.Now.ToString("yyyyMMdd_HHmmss",CultureInfo.InvariantCulture) + suffix);
                int generation = _gifGeneration;
                SkinStandingPaintingConfigureItem skin = _skin;
                GifMotionSource motion = _gifSelectedMotion;
                bool left = _faceLeft;
                if (File.Exists(output)) {
                    _gifConfirming = true;
                    RefreshGifSampling();
                    ConfirmGifOverwriteAsync(generation, skin, motion, left, output, plan).Forget();
                } else StartGifExport(generation, skin, motion, left, output, plan, false);
            } catch (Exception ex) {
                _gifConfirming=false;
                RefreshGifControls(); GifTip("无法开始 GIF 导出："+ex.Message);
            }
        }
        private async UniTaskVoid ConfirmGifOverwriteAsync(int generation, SkinStandingPaintingConfigureItem skin,
            GifMotionSource motion, bool left, string output, GifExportPlan plan) {
            void Cancel() {
                if (generation != _gifGeneration) return;
                _gifConfirming = false;
                RefreshGifControls();
            }
            try {
                await UIManager.inst.messageBox.ShowOKCancelWithTitle(
                    "已存在相同导出参数的 GIF：\n" + Path.GetFileName(output) + "\n是否重新导出并覆盖？取消将保留已有文件。",
                    "重复导出", "重新导出", "取消", false,
                    () => {
                        if (generation != _gifGeneration || !GifMenuAlive() || !_gifConfirming) return;
                        _gifConfirming = false;
                        StartGifExport(generation, skin, motion, left, output, plan, true);
                    }, Cancel);
            } catch (Exception ex) { Cancel(); GifTip("无法显示重复导出确认：" + ex.Message); }
        }
        private void StartGifExport(int expectedGeneration, SkinStandingPaintingConfigureItem skin,
            GifMotionSource motion, bool left, string output, GifExportPlan plan, bool overwrite) {
            if (expectedGeneration != _gifGeneration || !GifMenuAlive() || _gifExporting) return;
            if (GifResourcesBusy()) {
                GifTip("其它资源正在加载，请稍后导出。"); RefreshGifControls(); return;
            }
            try {
                if (!overwrite && File.Exists(output)) { GifTip("文件已存在，请重新点击导出以确认。"); RefreshGifControls(); return; }
                _gifCancelRequested = false;
                _gifExporting=true;_gifCaptureInProgress=true;
                int generation=++_gifGeneration;
                RefreshGifControls();ReportGifProgress(0,"准备导出资源…");
                ExportGifAsync(generation,skin,motion,left,output,plan,overwrite).Forget();
            } catch (Exception ex) {
                _gifExporting=false;_gifCaptureInProgress=false;_gifCancelRequested=false;
                RefreshGifControls();GifTip("无法开始 GIF 导出："+ex.Message);
            }
        }
        private async UniTaskVoid ExportGifAsync(int generation,SkinStandingPaintingConfigureItem skin,GifMotionSource motion,bool left,string output,GifExportPlan plan,bool overwrite){
            AsyncOperationHandle<UnityEngine.Object> prefab=default;AsyncOperationHandle<object> role=default;
            bool hasPrefab=false,hasRole=false;GameObject? instance=null;
            CompanionIdlePortraitRenderer.FrozenPose? pose=null;
            string temp=output+"."+Guid.NewGuid().ToString("N")+".part";bool createdTemp=false;
            DateTime deadline=DateTime.UtcNow.AddMinutes(10);
            bool Active() {
                try { return DateTime.UtcNow<deadline && generation==_gifGeneration&&GifMenuAlive()&&_gifExporting&&!_gifCancelRequested&&_home!=null&&UIManager.hasInstance&&ReferenceEquals(UIManager.inst.currentPanel,_home); }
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
                // 无论是否覆盖，都先将完整 GIF 写入独立临时文件；取消不会破坏原 GIF。
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    createdTemp=true;
                    await CompanionIdlePortraitRenderer.CaptureGifAsync(pose,motion,left,stream,plan,Active,ReportGifProgress);
                    if(!Active())throw new OperationCanceledException();
                    ReportGifProgress(1,"正在保存 GIF…");await UniTask.NextFrame();
                    if(!Active())throw new OperationCanceledException();stream.Flush();
                }
                if(!Active())throw new OperationCanceledException();
                // 仅确认覆盖后使用原子替换；若平台不支持 File.Replace，保留旧文件并报告失败。
                if (overwrite && File.Exists(output)) File.Replace(temp,output,null);
                else File.Move(temp,output);
                createdTemp=false;
                GifTip("GIF 导出完成："+Path.GetFileName(output));
                SdkLog.Info("StarCompanion","GIF 已保存："+output);
            }catch(OperationCanceledException){
                // 关闭窗口、换角或离开首页：取消且不保留半成品。
                if (generation==_gifGeneration && GifMenuAlive()) GifTip(_gifCancelRequested ? "已取消 GIF 导出。" : "GIF 导出超时，请重新尝试。");
            }
            catch(Exception ex){if(Active())GifTip("GIF 导出失败："+ex.Message);else SdkLog.Warn("StarCompanion","GIF 导出中止："+ex.Message);}
            finally{
                if(pose!=null){try{pose.Dispose();}catch(Exception){}}
                if(instance!=null)CompanionUnityCalls.Destroy(instance);
                if(hasRole){try{Addressables.Release(role);}catch(Exception){}}
                if(hasPrefab){try{Addressables.Release(prefab);}catch(Exception){}}
                if(createdTemp){try{File.Delete(temp);}catch(Exception ex){SdkLog.Warn("StarCompanion","临时 GIF 清理失败："+ex.Message);}}
                _gifExporting=false;_gifCaptureInProgress=false;_gifCancelRequested=false;
                try { RefreshGifControls(); } catch (Exception) { /* 页面可能已销毁。 */ }
            }
        }
    }
}
