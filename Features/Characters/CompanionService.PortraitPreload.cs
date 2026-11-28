#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using Core;
using Core.Scene;
using FairyGUI;
using Tools;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private sealed class PortraitPreloadItem {
            internal MonsterPortraitRequest Request = null!;
            internal readonly List<int> LegacyIds = new List<int>();
        }
        private IBasePanel? _portraitPreloadPanel;
        // 与桌宠菜单一样，挂在当前原版页面内部，而非 GRoot 下默认层级的 Window。
        private GComponent? _portraitPreloadPage, _portraitPreloadView, _portraitPreloadShell;
        private GTweener? _portraitPreloadFade;
        private bool _portraitPreloadClosing, _portraitPreloadOpening;
        private DateTime _portraitPreloadCloseBy, _portraitPreloadOpenBy;
        // 与原版 BaseWindow.GeneralFadeIn/Out 的时长一致。
        private const float PortraitFadeSeconds = .3f;
        private const float PortraitPopupWidth = 1060f, PortraitPopupHeight = 470f;
        private const float PortraitProgressHeight = 68f;
        private const int PortraitMessageFontSize = 32;
        private const int PortraitButtonFontSize = 30; // 仅用于缺失原版组件时的备用按钮。
        private UICom_PopUpWindow_Bottom? _portraitPreloadFrame;
        private float _portraitPreloadProgressHeight = PortraitProgressHeight;
        private bool _portraitMessageBoxRequested, _portraitMessageBoxLoading;
        private DateTime _portraitMessageBoxWaitUntil;
        private const int PortraitProgressFontSize = 32;
        private IBasePanel? _portraitPreloadProbePanel;
        private DateTime _portraitPreloadProbeAt;
        private bool _portraitPreloadWaitingForOfficialUi;
        private readonly HashSet<string> _portraitPreloadGateLogs = new HashSet<string>(StringComparer.Ordinal);
        private const int PortraitChoiceTimeoutSeconds = 90;
        private GTextField? _portraitPreloadMessage;
        private GComponent? _portraitPreloadLoadNow, _portraitPreloadLoadLater;
        private GButton? _portraitPreloadProgress;
        private bool _portraitPreloadStarted, _portraitPreloadButtonLocked, _portraitPreloadFocusHeld;
        private GTextField? _portraitPreloadText;
        private GGraph? _portraitPreloadTrack, _portraitPreloadFill;
        private GButton? _portraitPreloadLoginButton;
        private bool _portraitPreloadButtonTouchable, _portraitPreloadButtonGrayed;
        private readonly List<PortraitPreloadItem> _portraitPreloadItems = new List<PortraitPreloadItem>();
        private int _portraitPreloadGeneration, _portraitPreloadIndex, _portraitPreloadWritten, _portraitPreloadFailed;
        private DateTime _portraitPreloadDeadline;
        private float _portraitPreloadNext;
        private string _portraitPreloadChecked = "";
        private string _portraitPreloadVersion = "";
        private bool _portraitPreloadWarned, _portraitPreloadBusy;
        private float _portraitPreloadViewWidth = -1f, _portraitPreloadViewHeight = -1f;
        private int _portraitPreloadViewWritten = -1, _portraitPreloadViewFailed = -1;
        private bool PreloadEnabled => _config != null && _config.GetBool("companion.preloadMonsterPortraits", true) &&
            _config.GetInt("companion.monsterPortraitMode", 0) != 1;

        private static GComponent? PortraitPreloadPage(IBasePanel? panel) =>
            panel is LoginPanel login ? login.UIObject : panel is HomePanel home ? home.UIObject : null;

        private static bool PortraitPageReady(IBasePanel? panel, GComponent? page) =>
            panel != null && panel.IsOpen() && page != null && !page.isDisposed && page.visible &&
            page.parent is GRoot && page.onStage && page.width > 100f && page.height > 100f;

        // 不通过 GRoot.inst 创建/恢复 UI；只检查已经实际显示的页面根节点。
        private static bool PortraitOfficialUiBusy(GComponent page) {
            if (!(page.parent is GRoot root) || root.isDisposed || !root.touchable ||
                root.hasModalWindow || root.modalWaiting || !page.touchableAll) return true;
            // 游戏多数 BaseWindow 不设置 FairyGUI 的 modal 标志，必须同时检查原版窗口。
            // SystemTipsWindow 常驻、GameInfoWindow 是网络信息 HUD；都不应阻止资源询问。
            for (int i = 0; i < root.numChildren; i++) {
                if (root.GetChildAt(i) is Window win && !(win is SystemTipsWindow) && !(win is GameInfoWindow) &&
                    !win.isDisposed && win.visible && win.onStage && win.isShowing) return true;
            }
            return false;
        }

        private bool PortraitPreloadViewAlive() =>
            PortraitPageReady(_portraitPreloadPanel, _portraitPreloadPage) &&
            _portraitPreloadView != null && !_portraitPreloadView.isDisposed &&
            ReferenceEquals(_portraitPreloadView.parent, _portraitPreloadPage) && _portraitPreloadView.onStage &&
            _portraitPreloadShell != null && !_portraitPreloadShell.isDisposed &&
            ReferenceEquals(_portraitPreloadShell.parent, _portraitPreloadView) && _portraitPreloadShell.onStage;

        private bool PreloadRequestActive(int generation) {
            try {
                return _portraitPreloadStarted && !_portraitPreloadClosing && generation == _portraitPreloadGeneration && PreloadEnabled &&
                    UIManager.hasInstance && ReferenceEquals(UIManager.inst.currentPanel, _portraitPreloadPanel) &&
                    PortraitPreloadViewAlive() && _portraitPreloadView!.visible &&
                    !PortraitOfficialUiBusy(_portraitPreloadPage!);
            } catch (Exception) { return false; }
        }

        private void ReportPortraitPreloadGate(string reason) {
            if (_portraitPreloadGateLogs.Add(reason)) SdkLog.Info("StarCompanion", reason);
        }

        // SDK 4.1.4 可能直到首页才初始化。只在当前页面真实上屏后才询问。
        private bool TickPortraitPreload() {
            if (_slotIndex != 0 || _gifCaptureInProgress) return false;
            try {
                if (!PreloadEnabled || !UIManager.hasInstance || !Core.Scene.SceneManager.hasInstance) {
                    if (_config != null && !PreloadEnabled)
                        ReportPortraitPreloadGate("资源加载询问已关闭（配置禁用或冻结动画模式），使用游戏内加载。");
                    CancelPortraitPreload(); return false;
                }
                IBasePanel panel = UIManager.inst.currentPanel;
                var sceneManager = Core.Scene.SceneManager.inst;
                SceneType scene = sceneManager.currentType.Value;
                bool atLogin = scene == SceneType.Login && panel is LoginPanel login &&
                    login.ILoginComponent is UILogin_Com_Interaction_CN cn && cn.btn_StartGame != null &&
                    !cn.btn_StartGame.isDisposed && cn.btn_StartGame.visible && cn.btn_StartGame.onStage;
                bool atHome = scene == SceneType.Home && panel is HomePanel;
                GComponent? page = PortraitPreloadPage(panel);
                if ((!atLogin && !atHome) || !PortraitPageReady(panel, page) ||
                    sceneManager.loadingScene.Value.stateType == SceneStateType.Begin) {
                    CancelPortraitPreload();
                    _portraitPreloadProbePanel = null;
                    return false;
                }
                if (_portraitPreloadPanel != null && (!ReferenceEquals(_portraitPreloadPanel, panel) ||
                    !ReferenceEquals(_portraitPreloadPage, page))) CancelPortraitPreload();
                if (StaticConfigure.Monster?.InfoDict == null || StaticConfigure.Skin?.StandingPaintingDict == null ||
                    string.IsNullOrEmpty(GameSettings.APP_VERSION) || string.IsNullOrEmpty(GameSettings.RES_VERSION)) {
                    ReportPortraitPreloadGate("等待怪物资源配表与资源版本就绪。");
                    return false;
                }
                string version = GameSettings.APP_VERSION + "|" + GameSettings.RES_VERSION + "|" + GameSettings.HarmonyType + "|" + AddressableLabel.GetPlatformLabel();
                if (_portraitPreloadPanel != null && version != _portraitPreloadVersion) CancelPortraitPreload();
                if (_portraitPreloadPanel == null) {
                    if (_portraitPreloadChecked == version || _monsterPortraitBusy || _portraitPreloadBusy) return false;
                    // 给原版页面创建、启动 SDK 登录及公告显示留出稳定时间；不在切场景中创建。
                    if (PortraitOfficialUiBusy(page!)) {
                        ReportPortraitPreloadGate("等待原版窗口关闭后检查怪物资源。");
                        _portraitPreloadProbePanel = null;
                        return false;
                    }
                    if (!ReferenceEquals(_portraitPreloadProbePanel, panel)) {
                        _portraitPreloadProbePanel = panel;
                        _portraitPreloadProbeAt = DateTime.UtcNow.AddSeconds(1);
                        return false;
                    }
                    if (DateTime.UtcNow < _portraitPreloadProbeAt) return false;
                    _portraitPreloadProbeAt = DateTime.UtcNow.AddSeconds(2); // 配表未就绪时避免逐帧扫描。
                    if (atHome && (_menu != null || _submenu != null ||
                        _otherCompanions.Exists(pet => pet._menu != null || pet._submenu != null || pet._monsterPortraitBusy))) return false;
                    var unique = new Dictionary<string, PortraitPreloadItem>(StringComparer.Ordinal);
                    var items = new List<PortraitPreloadItem>();
                    foreach (MonsterInfoConfigure monster in AvailableMonsters()) {
                        var skin = MonsterSkin(monster);
                        if (skin == null) continue;
                        string key;
                        try { key = MonsterPortraitCache.Key(skin); } catch (Exception) { continue; }
                        if (!unique.TryGetValue(key, out PortraitPreloadItem item)) {
                            item = new PortraitPreloadItem { Request = new MonsterPortraitRequest {
                                Preload = true, MonsterId = monster.Id, Skin = skin, CacheKey = key, DiskEligible = true
                            }};
                            unique.Add(key, item); items.Add(item);
                        }
                        item.LegacyIds.Add(monster.Id);
                    }
                    if (items.Count == 0) {
                        ReportPortraitPreloadGate("暂未取得可加载的怪物资源目录，将稍后重试。");
                        return false;
                    }
                    _portraitPreloadItems.Clear();
                    foreach (PortraitPreloadItem item in items)
                        if (!MonsterPortraitCache.HasFile(item.Request.CacheKey, MonsterPortraitRosterPath)) _portraitPreloadItems.Add(item);
                    if (_portraitPreloadItems.Count == 0) {
                        _portraitPreloadChecked = version;
                        _portraitPreloadProbePanel = null;
                        SdkLog.Info("StarCompanion", "怪物资源缓存完整：" + items.Count + " 个文件，跳过加载询问。");
                        return false;
                    }
                    // 仅发现缺失图片后才准备原版 MessageBox 包；不创建官方 Window 或加入其消息队列。
                    if (!PreparePortraitMessageBox()) return false;
                    _portraitPreloadPanel = panel;
                    _portraitPreloadPage = page;
                    _portraitPreloadVersion = version;
                    _portraitPreloadGeneration++;
                    _portraitPreloadStarted = false; _portraitPreloadButtonLocked = false;
                    _portraitPreloadFocusHeld = false; _portraitPreloadNext = 0f;
                    _portraitPreloadWaitingForOfficialUi = false;
                    _portraitPreloadIndex = _portraitPreloadWritten = _portraitPreloadFailed = 0;
                    _portraitPreloadDeadline = DateTime.UtcNow.AddSeconds(PortraitChoiceTimeoutSeconds);
                    if (atLogin && panel is LoginPanel lp && lp.ILoginComponent is UILogin_Com_Interaction_CN interaction)
                        _portraitPreloadLoginButton = interaction.btn_StartGame;
                    // BasePanel.Close 在从 GRoot 移除页面前派发此信号，及时清理页面内弹窗。
                    panel.onClose.AddListener(OnPortraitPreloadPanelClosed);
                    CreatePortraitPreloadView();
                    if (!PortraitPreloadViewAlive()) {
                        DeferPortraitPreload("资源加载窗口未能上屏，已改为游戏内加载");
                        return false;
                    }
                    SdkLog.Info("StarCompanion", "怪物资源加载窗口已挂载：" + (atLogin ? "LoginPanel" : "HomePanel") +
                        "；页面层级=" + page!.sortingOrder + "；弹窗层级=" + _portraitPreloadView!.sortingOrder +
                        "；缺失=" + _portraitPreloadItems.Count + " 个文件；样式=" +
                        (_portraitPreloadShell is UIMessageBoxWindow ? "UIMessageBoxWindow" : _portraitPreloadFrame != null ? "Common" : "Fallback"));
                }
                if (!PortraitPreloadViewAlive()) {
                    DeferPortraitPreload("资源加载窗口失效，已恢复游戏内加载"); return false;
                }
                bool officialBusy = PortraitOfficialUiBusy(page!);
                if (_portraitPreloadClosing) {
                    // 官方窗口优先；异常时也不让未完成的淡出阻塞登录。
                    if (officialBusy || DateTime.UtcNow >= _portraitPreloadCloseBy) CancelPortraitPreload();
                    return false;
                }
                if (officialBusy) {
                    // 不覆盖原版确认窗口，不继续调度截图。已经开始的异步请求将在有效性检查后释放。
                    _portraitPreloadView!.visible = false;
                    if (!_portraitPreloadWaitingForOfficialUi) {
                        _portraitPreloadWaitingForOfficialUi = true;
                        SdkLog.Info("StarCompanion", "资源加载窗口暂时让位于原版窗口。");
                    }
                    if (DateTime.UtcNow >= _portraitPreloadDeadline) {
                        if (_portraitPreloadStarted) FinishPortraitPreload("等待原版窗口超时，剩余项在游戏内补做");
                        else DeferPortraitPreload("等待原版窗口超时，已改为游戏内加载");
                        return false;
                    }
                    return true;
                }
                _portraitPreloadWaitingForOfficialUi = false;
                _portraitPreloadView!.visible = true;
                // 与淡出相同的保险：若舞台没有推进 GTween，则立即恢复正常显示及交互。
                if (_portraitPreloadOpening && DateTime.UtcNow >= _portraitPreloadOpenBy) {
                    try { _portraitPreloadFade?.Kill(false); } catch (Exception) { }
                    _portraitPreloadFade = null;
                    _portraitPreloadOpening = false;
                    _portraitPreloadView.alpha = 1f;
                    _portraitPreloadView.touchableChildes = true;
                }
                KeepPortraitPreloadOnPageTop(page!, _portraitPreloadView);
                UpdatePortraitPreloadView();
                // 选择前不更改开始按钮；仅抑制登录键盘快捷键穿透遮罩。
                if (_portraitPreloadPanel is LoginPanel) {
                    _portraitPreloadPanel.LoseFocus();
                    _portraitPreloadFocusHeld = true;
                }
                if (DateTime.UtcNow >= _portraitPreloadDeadline) {
                    if (_portraitPreloadStarted) FinishPortraitPreload("资源加载超时，已保存成功项；剩余项在游戏内或下次启动补做");
                    else DeferPortraitPreload("资源加载询问超时，已恢复游戏内加载");
                    return false;
                }
                if (!_portraitPreloadStarted) return true;
                if (_portraitPreloadButtonLocked && _portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                    _portraitPreloadLoginButton.touchable = false;
                    _portraitPreloadLoginButton.grayed = true;
                }
                float now = Realtime();
                if (_portraitPreloadBusy || _monsterPortraitBusy || now < _portraitPreloadNext) return true;
                if (_portraitPreloadIndex >= _portraitPreloadItems.Count) { FinishPortraitPreload(null); return false; }
                PortraitPreloadItem next = _portraitPreloadItems[_portraitPreloadIndex];
                MonsterPortraitRequest req = next.Request;
                if (req.Persisted) {
                    _portraitPreloadWritten++; _portraitPreloadIndex++; _portraitPreloadNext = now > 0f ? now + .05f : 0f; return true;
                }
                if (req.Attempts >= MonsterPortraitMaxAttempts) {
                    _portraitPreloadFailed++; _portraitPreloadIndex++;
                    if (_portraitPreloadFailed <= 3) SdkLog.Warn("StarCompanion", "预加载怪物 " + req.MonsterId + " 失败：" + req.LastError);
                    return true;
                }
                if (now < req.RetryAt) return true;
                if (!req.CacheChecked) {
                    req.CacheChecked = true;
                    foreach (int id in next.LegacyIds) {
                        var old = MonsterPortraitCache.Read(MonsterPortraitCache.LegacyKey(id, req.Skin), MonsterPortraitRosterPath, out _);
                        if (old == null) continue;
                        req.Persisted = MonsterPortraitCache.Write(req.CacheKey, MonsterPortraitRosterPath, old, out _);
                        if (req.Persisted) return true;
                    }
                }
                _portraitPreloadBusy = true;
                try { LoadMonsterIdlePortraitAsync(_portraitPreloadGeneration, req).Forget(); }
                catch (Exception) { _portraitPreloadBusy = false; throw; }
                return true;
            } catch (Exception ex) {
                if (!_portraitPreloadWarned) { _portraitPreloadWarned = true; SdkLog.Warn("StarCompanion", "怪物资源预加载暂不可用：" + ex.Message); }
                if (_portraitPreloadPanel != null) _portraitPreloadChecked = _portraitPreloadVersion;
                CancelPortraitPreload(); return false;
            }
        }

        private bool PreparePortraitMessageBox() {
            if (_portraitMessageBoxLoading) return DateTime.UtcNow >= _portraitMessageBoxWaitUntil;
            if (UIPackage.GetByName("MessageBox") != null || _portraitMessageBoxRequested) return true;
            _portraitMessageBoxRequested = _portraitMessageBoxLoading = true;
            _portraitMessageBoxWaitUntil = DateTime.UtcNow.AddSeconds(5);
            try { LoadPortraitMessageBoxAsync().Forget(); }
            catch (Exception) { _portraitMessageBoxLoading = false; }
            return !_portraitMessageBoxLoading;
        }

        private async UniTask LoadPortraitMessageBoxAsync() {
            try { await UIPackage.AddPackageAsync("MessageBox", string.Empty); }
            catch (Exception ex) { SdkLog.Warn("StarCompanion", "原版消息框资源暂不可用，将使用备用窗口：" + ex.Message); }
            finally { _portraitMessageBoxLoading = false; }
            // 包由原版 UIPackage 共享管理；不主动 RemovePackage，以免影响官方消息框。
        }

        private string PortraitPreloadPrompt() => "星伴桌宠 Mod 需要加载一些资源（" + _portraitPreloadItems.Count +
            " 个文件）。\n现在加载需要一些时间。\n也可在游戏内加载，但可能增加内存占用并造成卡顿。";

        // 保留整个原版 UIMessageBoxWindow 的尺寸、文字格式、按钮和它们的布局关系。
        // 只实例化显示组件，不调用 MessageBoxWindow.Show/Hide，避免影响官方消息队列。
        private bool TryCreateNativePortraitMessage(GComponent view, out GComponent shell, out Rect buttonArea) {
            shell = null!; buttonArea = default;
            UIMessageBoxWindow? native = null;
            try {
                if (_portraitMessageBoxLoading || UIPackage.GetByName("MessageBox") == null) return false;
                native = UIMessageBoxWindow.CreateInstance();
                if (native == null || !(native.bottom is UICom_PopUpWindow_Bottom frame) ||
                    native.width <= 0f || native.height <= 0f || native.content == null) return false;
                native.mohu.visible = false; // 不再绘制全屏不透明/模糊背景。
                native.mohu.touchable = false;
                native.showCancelDouble.selectedIndex = 0;
                native.btn_DoubleStatus.visible = false;
                native.btn_DoubleStatus.touchable = false;
                frame.btnsState.selectedIndex = 1;
                frame.title = "星伴桌宠 · 资源加载";
                frame.closeButton.visible = false;
                frame.closeButton.touchable = false;
                frame.btn_Sure_Only.visible = false;
                frame.btn_Sure.text = "现在加载";
                frame.btn_Cancel.text = "在游戏内加载";
                WidenPortraitMessage(native, frame);
                native.content.text = PortraitPreloadPrompt();
                native.content.touchable = false;
                view.AddChild(native);
                // 进度条使用原版双按钮占用的区域，保留其大小与位置。
                Rect a = frame.btn_Sure.TransformRect(new Rect(0f, 0f, frame.btn_Sure.width, frame.btn_Sure.height), native);
                Rect b = frame.btn_Cancel.TransformRect(new Rect(0f, 0f, frame.btn_Cancel.width, frame.btn_Cancel.height), native);
                buttonArea = Rect.MinMaxRect(Math.Min(a.xMin,b.xMin), Math.Min(a.yMin,b.yMin),
                    Math.Max(a.xMax,b.xMax), Math.Max(a.yMax,b.yMax));
                if (buttonArea.width <= 20f || buttonArea.height <= 10f) return false;
                _portraitPreloadFrame = frame;
                _portraitPreloadMessage = native.content;
                _portraitPreloadLoadNow = frame.btn_Sure;
                _portraitPreloadLoadLater = frame.btn_Cancel;
                shell = native;
                return true;
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "原版消息框布局暂不可用：" + ex.Message);
                return false;
            } finally {
                if (shell == null && native != null && !native.isDisposed) { native.RemoveFromParent(); native.Dispose(); }
            }
        }

        // 原版消息框为全屏模板，实际窗口是 bottom。只扩宽 bottom 和正文，
        // 不放大整张全屏模板，也不改变原生按钮、标题的字号与高度。
        private static void WidenPortraitMessage(UIMessageBoxWindow native, UICom_PopUpWindow_Bottom frame) {
            float oldWidth = frame.width;
            float oldShellWidth = native.width;
            float newWidth = Math.Min(Math.Max(oldWidth + 160f, oldShellWidth - 48f),
                Math.Max(PortraitPopupWidth, oldWidth + 160f));
            float delta = newWidth - oldWidth;
            if (delta < 1f) return;
            float frameLeft = frame.xMin, frameTop = frame.yMin, frameHeight = frame.height;
            float textLeft = native.content.xMin, textTop = native.content.yMin;
            float textWidth = native.content.width, textHeight = native.content.height;
            GTextField? titleField = frame.GetTextField();
            float titleLeft = titleField?.xMin ?? 0f, titleWidth = titleField?.width ?? 0f;
            GButton sure = frame.btn_Sure, cancel = frame.btn_Cancel;
            float sureLeft = sure.xMin, sureTop = sure.yMin, sureWidth = sure.width, sureHeight = sure.height;
            float cancelLeft = cancel.xMin, cancelTop = cancel.yMin, cancelWidth = cancel.width, cancelHeight = cancel.height;
            // 少数版本的 native 本身不是全屏模板；必要时扩大它的逻辑画布，再由已有屏幕适配处理。
            float newShellWidth = Math.Max(oldShellWidth, newWidth + 48f);
            float shellDelta = newShellWidth - oldShellWidth;
            if (shellDelta > 0f) {
                if (native.maxWidth > 0 && native.maxWidth < newShellWidth) native.maxWidth = (int)Math.Ceiling(newShellWidth);
                native.SetSize(newShellWidth, native.height);
            }
            if (frame.maxWidth > 0 && frame.maxWidth < newWidth) frame.maxWidth = (int)Math.Ceiling(newWidth);
            frame.SetSize(newWidth, frameHeight);
            frame.xMin = frameLeft + (shellDelta - delta) * .5f; frame.yMin = frameTop;
            if (native.content.maxWidth > 0 && native.content.maxWidth < textWidth + delta)
                native.content.maxWidth = (int)Math.Ceiling(textWidth + delta);
            native.content.autoSize = AutoSizeType.None;
            native.content.SetSize(textWidth + delta, textHeight);
            native.content.xMin = textLeft + (shellDelta - delta) * .5f; native.content.yMin = textTop;
            if (titleField != null && ReferenceEquals(titleField.parent, frame)) {
                // 宽标题框扩展，窄标题只居中移动；保留原始字号、颜色和高度。
                if (titleWidth >= oldWidth * .6f) {
                    titleField.SetSize(titleWidth + delta, titleField.height);
                    titleField.xMin = titleLeft;
                } else titleField.xMin = titleLeft + delta * .5f;
            }
            // SetSize 可能触发原版关系布局；恢复按钮原尺寸、中心对称位置。
            sure.SetSize(sureWidth, sureHeight); cancel.SetSize(cancelWidth, cancelHeight);
            sure.xMin = sureLeft + delta * .5f; sure.yMin = sureTop;
            cancel.xMin = cancelLeft + delta * .5f; cancel.yMin = cancelTop;
        }

        private void CreatePortraitPreloadView() {
            GComponent page = _portraitPreloadPage ?? throw new InvalidOperationException("资源加载页面不存在");
            var view = new GComponent { name = "StarCompanion_ResourceLoading", opaque = true, touchable = true };
            KeepPortraitPreloadOnPageTop(page, view);
            _portraitPreloadView = view;
            GComponent shell, progressParent;
            Rect buttonArea;
            if (TryCreateNativePortraitMessage(view, out shell, out buttonArea)) {
                progressParent = shell;
            } else {
                // 兼容登录阶段 MessageBox 包不可用的情况，Common 原版标题不再强制字号。
                shell = CreateOriginalPopupShell("星伴桌宠 · 资源加载", PortraitPopupWidth, PortraitPopupHeight, allowNativeAtLogin: true);
                view.AddChild(shell);
                GComponent body = PopupBody(shell);
                progressParent = body;
                _portraitPreloadMessage = MakeLabel(PortraitPreloadPrompt(), 28f, 8f, body.width - 56f, 204f, PortraitMessageFontSize);
                _portraitPreloadMessage.singleLine = false;
                _portraitPreloadMessage.align = AlignType.Center;
                _portraitPreloadMessage.verticalAlign = VertAlignType.Middle;
                _portraitPreloadMessage.touchable = false;
                _portraitPreloadMessage.color = new Color(.24f,.21f,.27f,1f);
                _portraitPreloadMessage.stroke = 0f;
                body.AddChild(_portraitPreloadMessage);
                const float inset = 28f, gap = 28f, buttonHeight = 112f, y = 218f;
                float buttonWidth = (body.width - inset * 2f - gap) * .5f;
                float rightX = inset + buttonWidth + gap;
                buttonArea = new Rect(inset, y, body.width - inset * 2f, buttonHeight);
                if (shell.GetChild("StarCompanion_NativeFrame") is UICom_PopUpWindow_Bottom frame) {
                    _portraitPreloadFrame = frame;
                    frame.btnsState.selectedIndex = 1;
                    frame.btn_Sure_Only.visible = false;
                    _portraitPreloadLoadNow = frame.btn_Sure;
                    _portraitPreloadLoadLater = frame.btn_Cancel;
                    LayoutPortraitNativeButton(frame.btn_Sure, "现在加载", body.x + inset, body.y + y, buttonWidth, buttonHeight);
                    LayoutPortraitNativeButton(frame.btn_Cancel, "在游戏内加载", body.x + rightX, body.y + y, buttonWidth, buttonHeight);
                    body.touchable = false;
                } else {
                    _portraitPreloadLoadNow = AddButton(body, "现在加载", inset, y, buttonWidth, buttonHeight, PortraitButtonFontSize);
                    _portraitPreloadLoadLater = AddButton(body, "在游戏内加载", rightX, y, buttonWidth, buttonHeight, PortraitButtonFontSize);
                }
            }
            _portraitPreloadShell = shell;
            _portraitPreloadViewWidth = _portraitPreloadViewHeight = -1f;
            _portraitPreloadViewWritten = _portraitPreloadViewFailed = -1;
            _portraitPreloadLoadNow!.onClick.Add(() => {
                try { BeginPortraitPreload(); }
                catch (Exception ex) { DeferPortraitPreload("无法开始资源加载，已改为游戏内加载：" + ex.Message); }
            });
            _portraitPreloadLoadLater!.onClick.Add(() => DeferPortraitPreload());

            float barWidth = Math.Max(1f, buttonArea.width);
            float barHeight = Math.Max(12f, Math.Min(buttonArea.height, PortraitProgressHeight));
            _portraitPreloadProgressHeight = barHeight;
            var progress = new GButton { name = "StarCompanion_ReadOnlyProgress", touchable = false, visible = false };
            progress.SetSize(barWidth, barHeight);
            progress.SetXY(buttonArea.x, buttonArea.y + (buttonArea.height - barHeight) * .5f);
            _portraitPreloadProgress = progress;
            _portraitPreloadTrack = new GGraph { touchable = false };
            _portraitPreloadTrack.DrawRect(barWidth, barHeight, 2, new Color(.87f,.81f,.86f,1f), new Color(.31f,.32f,.35f,1f));
            _portraitPreloadFill = new GGraph { touchable = false, visible = false };
            _portraitPreloadFill.SetXY(2f, 2f);
            _portraitPreloadText = MakeLabel("0 / " + _portraitPreloadItems.Count + " 个文件", 5f, 0f, barWidth - 10f, barHeight, PortraitProgressFontSize);
            if (_portraitPreloadLoadNow is GButton nativeButton && nativeButton.GetTextField() is GTextField nativeText) {
                // 与按钮保持同一字体和字号，仅进度文字颜色保留白色。
                TextFormat format = _portraitPreloadText.textFormat;
                format.font = nativeText.textFormat.font;
                format.size = nativeText.textFormat.size;
                _portraitPreloadText.textFormat = format;
            }
            _portraitPreloadText.align = AlignType.Center;
            _portraitPreloadText.verticalAlign = VertAlignType.Middle;
            _portraitPreloadText.stroke = 1.5f;
            _portraitPreloadText.strokeColor = new Color(.2f,.12f,.2f,1f);
            _portraitPreloadText.touchable = false;
            progress.AddChild(_portraitPreloadTrack); progress.AddChild(_portraitPreloadFill); progress.AddChild(_portraitPreloadText);
            progressParent.AddChild(progress);
            UpdatePortraitPreloadView();
            page.AddChild(view);
            PlayPortraitPreloadFadeIn(view);
        }

        private static void LayoutPortraitNativeButton(GButton button, string title, float x, float y,
            float width, float height) {
            button.text = title;
            button.visible = true;
            button.touchable = true;
            button.grayed = false;
            // 备用布局优先保留原版尺寸与字号，只在可用空间不足时整体等比缩小。
            float scale = Math.Min(1f, Math.Min(width / Math.Max(1f, button.width), height / Math.Max(1f, button.height)));
            button.SetPivot(.5f,.5f,true);
            button.SetScale(scale,scale);
            button.SetXY(x + width * .5f, y + height * .5f);
        }

        private void PlayPortraitPreloadFadeIn(GComponent view) {
            view.alpha = 0f;
            view.touchableChildes = false;
            _portraitPreloadOpening = true;
            _portraitPreloadOpenBy = DateTime.UtcNow.AddSeconds(.6);
            try {
                _portraitPreloadFade = view.TweenFade(1f, PortraitFadeSeconds).OnComplete(() => {
                    if (!ReferenceEquals(_portraitPreloadView, view) || view.isDisposed || _portraitPreloadClosing) return;
                    view.alpha = 1f;
                    view.touchableChildes = true;
                    _portraitPreloadOpening = false;
                    _portraitPreloadFade = null;
                });
            } catch (Exception) {
                _portraitPreloadOpening = false;
                view.alpha = 1f;
                view.touchableChildes = true;
            }
        }

        private void ClosePortraitPreloadAnimated() {
            var view = _portraitPreloadView;
            if (_portraitPreloadClosing) return;
            if (view == null || view.isDisposed || !view.visible || !PortraitPreloadViewAlive()) {
                CancelPortraitPreload(); return;
            }
            _portraitPreloadClosing = true;
            _portraitPreloadOpening = false;
            _portraitPreloadCloseBy = DateTime.UtcNow.AddSeconds(.6);
            try {
                _portraitPreloadFade?.Kill(false);
                view.touchableChildes = false;
                _portraitPreloadFade = view.TweenFade(0f, PortraitFadeSeconds).OnComplete(() => {
                    if (!ReferenceEquals(_portraitPreloadView, view)) return;
                    _portraitPreloadFade = null;
                    CancelPortraitPreload();
                });
            } catch (Exception) { CancelPortraitPreload(); }
        }

        private static void KeepPortraitPreloadOnPageTop(GComponent page, GComponent view) {
            if (view.parent == page && page.GetChildAt(page.numChildren - 1) == view) return;
            int highest = 0;
            for (int i = 0; i < page.numChildren; i++) {
                GObject child = page.GetChildAt(i);
                if (!ReferenceEquals(child, view)) highest = Math.Max(highest, child.sortingOrder);
            }
            int target = highest == int.MaxValue ? highest : highest + 1;
            if (view.sortingOrder != target) view.sortingOrder = target;
        }

        private void OnPortraitPreloadPanelClosed() {
            // 页面切换并不代表用户选择延后；允许在首次首页重新询问。
            CancelPortraitPreload();
            _portraitPreloadProbePanel = null;
        }

        private void BeginPortraitPreload() {
            if (_portraitPreloadPanel == null || _portraitPreloadStarted || _portraitPreloadClosing || !PreloadEnabled ||
                !UIManager.hasInstance || !ReferenceEquals(UIManager.inst.currentPanel, _portraitPreloadPanel)) return;
            if (!PortraitPreloadViewAlive() || !_portraitPreloadView!.visible ||
                PortraitOfficialUiBusy(_portraitPreloadPage!)) return;
            _portraitPreloadDeadline = DateTime.UtcNow.AddMinutes(5);
            _portraitPreloadStarted = true;
            // 仅在用户明确选择预加载后记录并禁用原版开始按钮。
            if (_portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                _portraitPreloadButtonTouchable = _portraitPreloadLoginButton.touchable;
                _portraitPreloadButtonGrayed = _portraitPreloadLoginButton.grayed;
                _portraitPreloadButtonLocked = true;
                _portraitPreloadLoginButton.touchable = false;
                _portraitPreloadLoginButton.grayed = true;
            }
            if (_portraitPreloadFrame != null && !_portraitPreloadFrame.isDisposed)
                _portraitPreloadFrame.btnsState.selectedIndex = 0;
            _portraitPreloadLoadNow!.visible = false;
            _portraitPreloadLoadLater!.visible = false;
            _portraitPreloadMessage!.text = "正在加载星伴桌宠 Mod 所需资源。\n请稍候，完成后弹窗将自动关闭。";
            _portraitPreloadProgress!.visible = true;
            UpdatePortraitPreloadView();
            SdkLog.Info("StarCompanion", "已选择现在加载怪物资源。");
        }

        private void DeferPortraitPreload(string? reason = null) {
            if (_portraitPreloadPanel == null) return;
            // 本次资源版本不再询问；怪物列表原有的生成/缓存流程不受影响。
            _portraitPreloadChecked = _portraitPreloadVersion;
            if (reason == null) ClosePortraitPreloadAnimated();
            else CancelPortraitPreload();
            if (reason == null) SdkLog.Info("StarCompanion", "已选择在游戏内加载怪物资源。");
            else SdkLog.Warn("StarCompanion", reason);
        }

        private void UpdatePortraitPreloadView() {
            var view = _portraitPreloadView;
            var page = _portraitPreloadPage;
            var shell = _portraitPreloadShell;
            if (view == null || view.isDisposed || page == null || page.isDisposed || shell == null || shell.isDisposed) return;
            if (page.width != _portraitPreloadViewWidth || page.height != _portraitPreloadViewHeight) {
                _portraitPreloadViewWidth = page.width; _portraitPreloadViewHeight = page.height;
                view.SetXY(0f, 0f);
                view.SetSize(page.width, page.height);
                float scale = Math.Min(1f, Math.Min(Math.Max(1f, page.width - (shell is UIMessageBoxWindow ? 0f : 24f)) / shell.width,
                    Math.Max(1f, page.height - (shell is UIMessageBoxWindow ? 0f : 24f)) / shell.height));
                shell.SetScale(scale, scale);
                shell.SetXY((page.width - shell.width * scale) * .5f,
                    (page.height - shell.height * scale) * .5f);
            }
            if (!_portraitPreloadStarted || (_portraitPreloadViewWritten == _portraitPreloadWritten &&
                _portraitPreloadViewFailed == _portraitPreloadFailed)) return;
            _portraitPreloadViewWritten = _portraitPreloadWritten; _portraitPreloadViewFailed = _portraitPreloadFailed;
            _portraitPreloadText!.text = _portraitPreloadWritten + " / " + _portraitPreloadItems.Count + " 个文件" +
                (_portraitPreloadFailed > 0 ? "（失败 " + _portraitPreloadFailed + "）" : "");
            float fraction = _portraitPreloadItems.Count == 0 ? 0f : Math.Min(1f, (float)_portraitPreloadWritten / _portraitPreloadItems.Count);
            _portraitPreloadFill!.visible = fraction > 0f;
            if (fraction > 0f) _portraitPreloadFill.DrawRect(Math.Max(1f, (_portraitPreloadProgress!.width - 4f) * fraction),
                _portraitPreloadProgressHeight - 4f, 0, Color.clear, new Color(.96f,.20f,.56f,1f));
        }

        private void FinishPortraitPreload(string? warning) {
            string summary = "星伴桌宠资源加载：已写入 " + _portraitPreloadWritten + "/" + _portraitPreloadItems.Count + " 个文件，失败 " + _portraitPreloadFailed;
            if (warning != null || _portraitPreloadFailed > 0) SdkLog.Warn("StarCompanion", summary + "；" + (warning ?? "失败项下次启动重试"));
            else SdkLog.Info("StarCompanion", summary);
            _portraitPreloadChecked = _portraitPreloadVersion;
            ClosePortraitPreloadAnimated();
        }

        internal void CancelPortraitPreload() {
            _portraitPreloadProbePanel = null;
            if (_portraitPreloadPanel == null) return;
            IBasePanel panel = _portraitPreloadPanel;
            GComponent? page = _portraitPreloadPage;
            _portraitPreloadPanel = null; _portraitPreloadPage = null; _portraitPreloadGeneration++;
            _portraitPreloadStarted = false;
            try { panel.onClose.RemoveListener(OnPortraitPreloadPanelClosed); } catch (Exception) { }
            // 先使旧异步请求失效，再移除整个页面内遮罩。关闭过程中不创建新的 GRoot。
            var view = _portraitPreloadView;
            _portraitPreloadView = null; _portraitPreloadShell = null;
            _portraitPreloadClosing = _portraitPreloadOpening = false;
            try { _portraitPreloadFade?.Kill(false); } catch (Exception) { }
            _portraitPreloadFade = null;
            try { if (view != null && !view.isDisposed) view.RemoveFromParent(); } catch (Exception) { }
            try { if (view != null && !view.isDisposed) view.Dispose(); } catch (Exception) { }
            try {
                if (_portraitPreloadButtonLocked && _portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                    _portraitPreloadLoginButton.touchable = _portraitPreloadButtonTouchable;
                    _portraitPreloadLoginButton.grayed = _portraitPreloadButtonGrayed;
                }
            } catch (Exception) { }
            try {
                if (_portraitPreloadFocusHeld && panel is LoginPanel && UIManager.hasInstance &&
                    ReferenceEquals(UIManager.inst.currentPanel, panel) && PortraitPageReady(panel, page) &&
                    !PortraitOfficialUiBusy(page!)) panel.ResumeFocus();
            } catch (Exception) { }
            _portraitPreloadFocusHeld = _portraitPreloadButtonLocked = false;
            _portraitPreloadWaitingForOfficialUi = false;
            _portraitPreloadMessage = _portraitPreloadText = null;
            _portraitPreloadLoadNow = _portraitPreloadLoadLater = null;
            _portraitPreloadProgress = null; _portraitPreloadFrame = null;
            _portraitPreloadTrack = _portraitPreloadFill = null;
            _portraitPreloadLoginButton = null; _portraitPreloadItems.Clear();
            // _portraitPreloadBusy 由异步 finally 清理，不允许下一队列抢占尚未释放的资源。
        }
    }
}
