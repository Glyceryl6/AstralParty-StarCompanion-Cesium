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
        private Window? _portraitPreloadView;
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

        private bool PreloadRequestActive(int generation) => _portraitPreloadStarted && _portraitPreloadPanel != null &&
            generation == _portraitPreloadGeneration && PreloadEnabled && UIManager.hasInstance &&
            ReferenceEquals(UIManager.inst.currentPanel, _portraitPreloadPanel);

        // SDK 4.1.4 可能直到首页才初始化。绝不在游戏启动器/官方更新阶段创建资源或 UI。
        private bool TickPortraitPreload() {
            if (_slotIndex != 0) return false;
            try {
                if (!PreloadEnabled || !UIManager.hasInstance || !Core.Scene.SceneManager.hasInstance) {
                    CancelPortraitPreload(); return false;
                }
                IBasePanel panel = UIManager.inst.currentPanel;
                SceneType scene = Core.Scene.SceneManager.inst.currentType.Value;
                bool atLogin = scene == SceneType.Login && panel is LoginPanel login &&
                    login.ILoginComponent is UILogin_Com_Interaction_CN cn && cn.btn_StartGame != null && !cn.btn_StartGame.isDisposed;
                bool atHome = scene == SceneType.Home && panel is HomePanel;
                if (!atLogin && !atHome) { CancelPortraitPreload(); return false; }
                if (_portraitPreloadPanel != null && !ReferenceEquals(_portraitPreloadPanel, panel)) CancelPortraitPreload();
                if (StaticConfigure.Monster?.InfoDict == null || StaticConfigure.Skin?.StandingPaintingDict == null ||
                    string.IsNullOrEmpty(GameSettings.APP_VERSION) || string.IsNullOrEmpty(GameSettings.RES_VERSION)) return false;
                string version = GameSettings.APP_VERSION + "|" + GameSettings.RES_VERSION + "|" + GameSettings.HarmonyType + "|" + AddressableLabel.GetPlatformLabel();
                if (_portraitPreloadPanel != null && version != _portraitPreloadVersion) CancelPortraitPreload();
                if (_portraitPreloadPanel == null) {
                    if (_portraitPreloadChecked == version || _monsterPortraitBusy || _portraitPreloadBusy) return false;
                    // 官方公告/SDK 登录弹窗优先。LoginSceneController 已完成 StaticConfigure.InitAsync、UI 异步初始化和 ShowInteraction。
                    if (GRoot.inst.hasModalWindow || GRoot.inst.modalWaiting || !GRoot.inst.touchable) return false;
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
                    if (items.Count == 0) return false; // 配表未准备好时不要记为已完成。
                    _portraitPreloadItems.Clear();
                    foreach (PortraitPreloadItem item in items)
                        if (!MonsterPortraitCache.HasFile(item.Request.CacheKey, MonsterPortraitRosterPath)) _portraitPreloadItems.Add(item);
                    if (_portraitPreloadItems.Count == 0) { _portraitPreloadChecked = version; return false; }
                    _portraitPreloadPanel = panel;
                    _portraitPreloadVersion = version;
                    _portraitPreloadGeneration++;
                    _portraitPreloadStarted = false; _portraitPreloadButtonLocked = false;
                    _portraitPreloadFocusHeld = false; _portraitPreloadNext = 0f;
                    _portraitPreloadIndex = _portraitPreloadWritten = _portraitPreloadFailed = 0;
                    if (atLogin && panel is LoginPanel lp && lp.ILoginComponent is UILogin_Com_Interaction_CN interaction) {
                        _portraitPreloadLoginButton = interaction.btn_StartGame;
                    } else {
                        SdkLog.Info("StarCompanion", "SDK 已在登录后初始化，改在首次首页询问是否加载怪物资源。");
                    }
                    CreatePortraitPreloadView();
                    SdkLog.Info("StarCompanion", "星伴桌宠需要加载资源：" + _portraitPreloadItems.Count + " 个文件");
                }
                if (_portraitPreloadView == null || _portraitPreloadView.isDisposed || !_portraitPreloadView.isShowing || !_portraitPreloadView.visible) {
                    // 窗口被游戏移除时视为本次延后加载，不反复弹出。
                    DeferPortraitPreload(); return false;
                }
                UpdatePortraitPreloadView();
                var root = GRoot.inst;
                bool ownWindowOnTop = ReferenceEquals(root.GetTopWindow(), _portraitPreloadView) &&
                    !root.modalWaiting && root.touchable;
                if (!ownWindowOnTop) {
                    // 原版公告/更新窗口优先；不把自己的弹窗算作需要等待的官方模态窗口。
                    if (_portraitPreloadStarted && DateTime.UtcNow >= _portraitPreloadDeadline) {
                        FinishPortraitPreload("资源加载超时，已保存成功项；剩余项在游戏内或下次启动补做"); return false;
                    }
                    return true;
                }
                // 选择期间只屏蔽快捷键穿透，开始按钮在用户选择“现在加载”前不改状态。
                if (_portraitPreloadPanel is LoginPanel) {
                    _portraitPreloadPanel.LoseFocus();
                    _portraitPreloadFocusHeld = true;
                }
                if (!_portraitPreloadStarted) return true;
                if (_portraitPreloadButtonLocked && _portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                    _portraitPreloadLoginButton.touchable = false;
                    _portraitPreloadLoginButton.grayed = true;
                }
                float now = Realtime();
                if (DateTime.UtcNow >= _portraitPreloadDeadline) { FinishPortraitPreload("资源加载超时，已保存成功项；剩余项在游戏内或下次启动补做"); return false; }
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
                LoadMonsterIdlePortraitAsync(_portraitPreloadGeneration, req).Forget();
                return true;
            } catch (Exception ex) {
                if (!_portraitPreloadWarned) { _portraitPreloadWarned = true; SdkLog.Warn("StarCompanion", "怪物资源预加载暂不可用：" + ex.Message); }
                if (_portraitPreloadPanel != null) _portraitPreloadChecked = _portraitPreloadVersion;
                CancelPortraitPreload(); return false;
            }
        }

        // 弹窗复用原版 Common 的消息框底板和按钮，不依赖仅在首页初始化的 Hero 包。
        private void CreatePortraitPreloadView() {
            const float width = 680f, height = 340f;
            var view = new Window { name = "StarCompanion_ResourceLoading", modal = true,
                bringToFontOnClick = false };
            _portraitPreloadView = view;
            var shell = CreateOriginalPopupShell("星伴桌宠 · 资源加载", width, height, allowNativeAtLogin: true);
            view.contentPane = shell;
            GComponent body = PopupBody(shell);
            _portraitPreloadViewWidth = _portraitPreloadViewHeight = -1f;
            _portraitPreloadViewWritten = _portraitPreloadViewFailed = -1;
            _portraitPreloadMessage = MakeLabel("星伴桌宠 Mod 需要加载一些资源（" + _portraitPreloadItems.Count +
                " 个文件）。\n现在加载需要一些时间，完成后即可开始游戏。\n也可以在游戏内打开怪物列表时加载，但可能增加内存占用并造成卡顿。",
                20f, 8f, body.width - 40f, 140f, 23);
            _portraitPreloadMessage.singleLine = false;
            _portraitPreloadMessage.align = AlignType.Center;
            _portraitPreloadMessage.verticalAlign = VertAlignType.Middle;
            _portraitPreloadMessage.touchable = false;
            body.AddChild(_portraitPreloadMessage);
            float buttonWidth = (body.width - 56f) * .5f;
            float y = 174f;
            UICom_PopUpWindow_Bottom? native = shell.GetChild("StarCompanion_NativeFrame") as UICom_PopUpWindow_Bottom;
            if (native != null) {
                native.btnsState.selectedIndex = 1;
                native.closeButton.visible = false;
                native.btn_Sure_Only.visible = false;
            }
            _portraitPreloadLoadNow = AddPortraitPreloadChoice(body, native?.btn_Sure, "现在加载", 20f, y, buttonWidth, 58f, BeginPortraitPreload);
            _portraitPreloadLoadLater = AddPortraitPreloadChoice(body, native?.btn_Cancel, "在游戏内加载", 36f + buttonWidth, y, buttonWidth, 58f, DeferPortraitPreload);

            // 只读 GButton：不可点击、不可拖动，也不使用 grayed（避免粉色填充被灰化）。
            float barWidth = body.width - 64f;
            var progress = new GButton { name = "StarCompanion_ReadOnlyProgress", touchable = false, visible = false };
            progress.SetSize(barWidth, 54f);
            progress.SetXY(32f, y + 2f);
            _portraitPreloadProgress = progress;
            _portraitPreloadTrack = new GGraph { touchable = false };
            _portraitPreloadTrack.DrawRect(barWidth, 54f, 2, new Color(.87f,.81f,.86f,1f), new Color(.31f,.32f,.35f,1f));
            _portraitPreloadFill = new GGraph { touchable = false, visible = false };
            _portraitPreloadFill.SetXY(2f, 2f);
            _portraitPreloadText = MakeLabel("0 / " + _portraitPreloadItems.Count + " 个文件", 5f, 0f, barWidth - 10f, 54f, 23);
            _portraitPreloadText.align = AlignType.Center;
            _portraitPreloadText.verticalAlign = VertAlignType.Middle;
            _portraitPreloadText.stroke = 1.5f;
            _portraitPreloadText.strokeColor = new Color(.2f,.12f,.2f,1f);
            _portraitPreloadText.touchable = false;
            progress.AddChild(_portraitPreloadTrack); progress.AddChild(_portraitPreloadFill); progress.AddChild(_portraitPreloadText);
            body.AddChild(progress);
            // Window.Show 会通过 GRoot 正确管理原版模态层，不能用 sortingOrder 强行盖住官方公告。
            view.Show();
            UpdatePortraitPreloadView();
        }

        private static GComponent AddPortraitPreloadChoice(GComponent body, GButton? native, string title,
            float x, float y, float width, float height, Action action) {
            GComponent button;
            if (native != null && native.width > 0f && native.height > 0f) {
                native.RemoveFromParent();
                native.SetPivot(.5f, .5f, true);
                float scale = Math.Min(width / native.width, height / native.height);
                native.SetScale(scale, scale);
                native.SetXY(x + width * .5f, y + height * .5f);
                native.title = title;
                native.visible = true;
                native.touchable = true;
                native.grayed = false;
                body.AddChild(native);
                button = native;
            } else button = AddButton(body, title, x, y, width, height, 20);
            button.onClick.Add(() => action());
            return button;
        }

        private void BeginPortraitPreload() {
            if (_portraitPreloadPanel == null || _portraitPreloadStarted || !PreloadEnabled ||
                !UIManager.hasInstance || !ReferenceEquals(UIManager.inst.currentPanel, _portraitPreloadPanel)) return;
            if (_portraitPreloadView == null || !ReferenceEquals(GRoot.inst.GetTopWindow(), _portraitPreloadView) ||
                GRoot.inst.modalWaiting || !GRoot.inst.touchable) return;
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
            _portraitPreloadLoadNow!.visible = false;
            _portraitPreloadLoadLater!.visible = false;
            _portraitPreloadMessage!.text = "正在加载星伴桌宠 Mod 所需资源。\n请稍候，完成后弹窗将自动关闭。";
            _portraitPreloadProgress!.visible = true;
            UpdatePortraitPreloadView();
        }

        private void DeferPortraitPreload() {
            if (_portraitPreloadPanel == null) return;
            // 本次资源版本不再询问；怪物列表原有的生成/缓存流程不受影响。
            _portraitPreloadChecked = _portraitPreloadVersion;
            CancelPortraitPreload();
            SdkLog.Info("StarCompanion", "已选择在游戏内加载怪物资源。");
        }

        private void UpdatePortraitPreloadView() {
            if (_portraitPreloadView == null || _portraitPreloadView.isDisposed) return;
            var root = GRoot.inst;
            if (root.width != _portraitPreloadViewWidth || root.height != _portraitPreloadViewHeight) {
                _portraitPreloadViewWidth = root.width; _portraitPreloadViewHeight = root.height;
                float scale = Math.Min(1f, Math.Min(Math.Max(1f, root.width - 24f) / _portraitPreloadView.width,
                    Math.Max(1f, root.height - 24f) / _portraitPreloadView.height));
                _portraitPreloadView.SetScale(scale, scale);
                _portraitPreloadView.SetXY((root.width - _portraitPreloadView.width * scale) * .5f,
                    (root.height - _portraitPreloadView.height * scale) * .5f);
            }
            if (!_portraitPreloadStarted || (_portraitPreloadViewWritten == _portraitPreloadWritten &&
                _portraitPreloadViewFailed == _portraitPreloadFailed)) return;
            _portraitPreloadViewWritten = _portraitPreloadWritten; _portraitPreloadViewFailed = _portraitPreloadFailed;
            _portraitPreloadText!.text = _portraitPreloadWritten + " / " + _portraitPreloadItems.Count + " 个文件" +
                (_portraitPreloadFailed > 0 ? "（失败 " + _portraitPreloadFailed + "）" : "");
            float fraction = _portraitPreloadItems.Count == 0 ? 0f : Math.Min(1f, (float)_portraitPreloadWritten / _portraitPreloadItems.Count);
            _portraitPreloadFill!.visible = fraction > 0f;
            if (fraction > 0f) _portraitPreloadFill.DrawRect(Math.Max(1f, (_portraitPreloadProgress!.width - 4f) * fraction),
                50f, 0, Color.clear, new Color(.96f,.20f,.56f,1f));
        }

        private void FinishPortraitPreload(string? warning) {
            string summary = "星伴桌宠资源加载：已写入 " + _portraitPreloadWritten + "/" + _portraitPreloadItems.Count + " 个文件，失败 " + _portraitPreloadFailed;
            if (warning != null || _portraitPreloadFailed > 0) SdkLog.Warn("StarCompanion", summary + "；" + (warning ?? "失败项下次启动重试"));
            else SdkLog.Info("StarCompanion", summary);
            _portraitPreloadChecked = _portraitPreloadVersion;
            CancelPortraitPreload();
        }

        internal void CancelPortraitPreload() {
            if (_portraitPreloadPanel == null) return;
            IBasePanel panel = _portraitPreloadPanel;
            _portraitPreloadPanel = null; _portraitPreloadGeneration++;
            _portraitPreloadStarted = false;
            // 先移除自己的模态窗口，再恢复焦点；不能在模态层仍存在时判断恢复条件。
            var view = _portraitPreloadView;
            _portraitPreloadView = null;
            try { if (view != null && !view.isDisposed && view.isShowing) view.HideImmediately(); } catch (Exception) { }
            try { if (view != null && !view.isDisposed) view.Dispose(); } catch (Exception) { }
            try {
                if (_portraitPreloadButtonLocked && _portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                    _portraitPreloadLoginButton.touchable = _portraitPreloadButtonTouchable;
                    _portraitPreloadLoginButton.grayed = _portraitPreloadButtonGrayed;
                }
                if (_portraitPreloadFocusHeld && panel is LoginPanel && UIManager.hasInstance &&
                    ReferenceEquals(UIManager.inst.currentPanel, panel) && !GRoot.inst.hasModalWindow && !GRoot.inst.modalWaiting)
                    panel.ResumeFocus();
            } catch (Exception) { }
            _portraitPreloadFocusHeld = _portraitPreloadButtonLocked = false;
            _portraitPreloadMessage = _portraitPreloadText = null;
            _portraitPreloadLoadNow = _portraitPreloadLoadLater = null;
            _portraitPreloadProgress = null;
            _portraitPreloadTrack = _portraitPreloadFill = null;
            _portraitPreloadLoginButton = null; _portraitPreloadItems.Clear();
        }
    }
}
