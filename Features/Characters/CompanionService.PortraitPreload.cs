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
        private GComponent? _portraitPreloadView;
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

        private bool PreloadRequestActive(int generation) => _portraitPreloadPanel != null &&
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
                    if (GRoot.inst.hasModalWindow || !GRoot.inst.touchable) return false;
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
                    _portraitPreloadDeadline = DateTime.UtcNow.AddMinutes(5); _portraitPreloadNext = 0f;
                    _portraitPreloadIndex = _portraitPreloadWritten = _portraitPreloadFailed = 0;
                    if (atLogin && panel is LoginPanel lp && lp.ILoginComponent is UILogin_Com_Interaction_CN interaction) {
                        _portraitPreloadLoginButton = interaction.btn_StartGame;
                        _portraitPreloadButtonTouchable = _portraitPreloadLoginButton.touchable;
                        _portraitPreloadButtonGrayed = _portraitPreloadLoginButton.grayed;
                    } else {
                        SdkLog.Info("StarCompanion", "SDK 已在登录后初始化，改在首次首页预加载怪物资源。");
                    }
                    CreatePortraitPreloadView();
                    SdkLog.Info("StarCompanion", "星伴桌宠需要加载资源：" + _portraitPreloadItems.Count + " 个文件");
                }
                // 不接管 GRoot 或全局输入。仅阻止原版开始游戏按钮以及 LoginPanel.OnKeyDown 的快捷登录。
                if (_portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                    _portraitPreloadLoginButton.touchable = false;
                    _portraitPreloadLoginButton.grayed = true;
                    _portraitPreloadPanel.LoseFocus();
                }
                UpdatePortraitPreloadView();
                float now = Realtime();
                // 网络/资源异常不能无限锁死游戏登录，保留已写入文件，失败项下次启动再补。
                if (DateTime.UtcNow >= _portraitPreloadDeadline) { FinishPortraitPreload("资源加载超时，已保存成功项；剩余项将在下次启动补做"); return false; }
                if (_portraitPreloadBusy || _monsterPortraitBusy || now < _portraitPreloadNext || GRoot.inst.hasModalWindow || !GRoot.inst.touchable) return true;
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

        private void CreatePortraitPreloadView() {
            var view = new GComponent { name = "StarCompanion_ResourceLoading", opaque = false, touchable = false, sortingOrder = 320 };
            _portraitPreloadView = view;
            _portraitPreloadViewWidth = _portraitPreloadViewHeight = -1f;
            _portraitPreloadViewWritten = _portraitPreloadViewFailed = -1;
            _portraitPreloadText = MakeLabel("星伴桌宠 Mod 需要加载资源", 0, 0, 100, 28, 20);
            _portraitPreloadText.align = AlignType.Center;
            _portraitPreloadText.touchable = false;
            _portraitPreloadTrack = new GGraph { touchable = false };
            _portraitPreloadFill = new GGraph { touchable = false };
            view.AddChild(_portraitPreloadText); view.AddChild(_portraitPreloadTrack); view.AddChild(_portraitPreloadFill);
            GRoot.inst.AddChild(view);
        }

        private void UpdatePortraitPreloadView() {
            if (_portraitPreloadView == null || _portraitPreloadView.isDisposed) return;
            var root = GRoot.inst;
            // 游戏启动器的原始下载条资源不在 Runtime 源码中；使用 FairyGUI 底部同类布局，不复用官方更新状态。
            float width = Math.Max(160f, root.width - 96f);
            if (width == _portraitPreloadViewWidth && root.height == _portraitPreloadViewHeight &&
                _portraitPreloadViewWritten == _portraitPreloadWritten && _portraitPreloadViewFailed == _portraitPreloadFailed) return;
            _portraitPreloadViewWidth = width; _portraitPreloadViewHeight = root.height;
            _portraitPreloadViewWritten = _portraitPreloadWritten; _portraitPreloadViewFailed = _portraitPreloadFailed;
            _portraitPreloadView.SetSize(width, 50f);
            _portraitPreloadView.SetXY((root.width - width) * .5f, Math.Max(0f, root.height - 68f));
            _portraitPreloadText!.SetSize(width, 30f);
            _portraitPreloadText.text = "星伴桌宠 Mod 需要加载资源    " + _portraitPreloadWritten + " / " + _portraitPreloadItems.Count + " 个文件" +
                (_portraitPreloadFailed > 0 ? "（失败 " + _portraitPreloadFailed + "）" : "");
            _portraitPreloadTrack!.SetXY(0f, 34f);
            _portraitPreloadTrack.DrawRect(width, 12f, 1, new Color(.92f,.85f,.64f), new Color(.10f,.13f,.18f,.90f));
            _portraitPreloadFill!.SetXY(1f, 35f);
            float fraction = _portraitPreloadItems.Count == 0 ? 0f : (float)_portraitPreloadWritten / _portraitPreloadItems.Count;
            _portraitPreloadFill.visible = fraction > 0f;
            if (fraction > 0f) _portraitPreloadFill.DrawRect(Math.Max(1f, (width - 2f) * fraction), 10f, 0, Color.clear, new Color(.92f,.75f,.36f));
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
            try {
                if (_portraitPreloadLoginButton != null && !_portraitPreloadLoginButton.isDisposed) {
                    _portraitPreloadLoginButton.touchable = _portraitPreloadButtonTouchable;
                    _portraitPreloadLoginButton.grayed = _portraitPreloadButtonGrayed;
                }
                if (panel is LoginPanel && UIManager.hasInstance && ReferenceEquals(UIManager.inst.currentPanel, panel) && !GRoot.inst.hasModalWindow)
                    panel.ResumeFocus();
            } catch (Exception) { }
            try { if (_portraitPreloadView != null && !_portraitPreloadView.isDisposed) _portraitPreloadView.Dispose(); } catch (Exception) { }
            _portraitPreloadView = null; _portraitPreloadText = null; _portraitPreloadTrack = _portraitPreloadFill = null;
            _portraitPreloadLoginButton = null; _portraitPreloadItems.Clear();
        }
    }
}
