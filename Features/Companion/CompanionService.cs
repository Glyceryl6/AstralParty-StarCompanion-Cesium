#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.Mods;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    /// <summary>按当前首页面板生命周期装卸 FairyGUI 控件，离开首页即释放。</summary>
    internal sealed partial class CompanionService : IDisposable {
        private readonly ModBase _owner;
        private ModConfig? _config;
        private HomePanel? _home;
        private GComponent? _host;
        private GGraph? _animation;
        private GComponent? _hitTarget;
        private GLoader? _fallbackImage;
        private GComponent? _menu;
        private HeroCardData? _hero;
        private SkinStandingPaintingConfigureItem? _skin;
        private float _nextTick;
        private bool _warned;
        private int _savedHeroId;
        private int _savedSkinId;
        private bool _shown = true;

        internal CompanionService(ModBase owner) { _owner = owner; }

        internal void Tick() {
            TickSingle();
            if (_slotIndex == 0) {
                RebuildAdditionalCompanionsIfNeeded();
                TickAdditionalCompanions();
            }
        }

        private void TickSingle() {
            float now = Realtime();
            if (now < _nextTick) return;
            _nextTick = now + 0.15f;
            try {
                InitConfig();
                if (!UIManager.hasInstance || !(_shown && UIManager.inst.currentPanel is HomePanel home) ||
                    home.UIObject == null || home.UIObject.isDisposed) {
                    Detach();
                    return;
                }
                if (_home != home || _host == null || _host.isDisposed || _host.parent == null) Mount(home);
                if (_host != null && !_host.isDisposed) Position(home.UIObject);
                EnsureNativeUi();
                UpdateAnimation(now);
                SyncPortraitScale();
                TryRevealAnimation(now);
                RefreshPetHitArea();
                CleanupDismissedMenu();
                RefreshHeroGridAfterSort();
            } catch (Exception ex) {
                if (!_warned) {
                    _warned = true;
                    SdkLog.Warn("StarCompanion", "桌宠显示暂不可用：" + ex.Message);
                }
            }
        }

        private void InitConfig() {
            if (_config != null) return;
            try {
                ModConfig? config = _owner.Config;
                if (config == null && _owner.Context != null) config = ModConfig.ForMod(_owner.Context);
                if (config == null) return;
                config.SetDefault("companion.visible", true, ConfigDoc.All("是否在首页显示星伴桌宠"));
                config.SetDefault("companion.heroId", 0, ConfigDoc.All("记住上次选择的角色 ID"));
                config.SetDefault("companion.skinId", 0, ConfigDoc.All("记住上次选择的皮肤 ID"));
                config.SetDefault("companion.positionX", -1, ConfigDoc.All("桌宠横向位置，-1 表示自动放在装扮按钮左侧"));
                config.SetDefault("companion.positionY", -1, ConfigDoc.All("旧版桌宠纵向位置，-1 表示自动定位"));
                config.SetDefault("companion.positionVisualX", -1, ConfigDoc.All("桌宠可见立绘横向位置比例，-1 表示使用原有位置"));
                config.SetDefault("companion.positionVisualY", -1, ConfigDoc.All("桌宠可见立绘纵向位置比例，-1 表示使用原有位置"));
                config.SetDefault("companion.voiceEnabled", true, ConfigDoc.All("桌宠播放动作时是否播放角色原生语音"));
                config.SetDefault("companion.linkageVoiceEnabled", true, ConfigDoc.All("是否允许联动角色语音"));
                config.SetDefault("companion.playLinkageOnHomeEnter", false, ConfigDoc.All("多桌宠返回首页是否播放联动语音，默认关闭以保持安静"));
                config.SetDefault(IndividualVoiceKey(), true, ConfigDoc.All("当前编号桌宠的独立语音开关，受全局总开关约束"));
                config.SetDefault("companion.count", 1, ConfigDoc.All("首页同时显示桌宠数量，1-4"));
                config.SetDefault("companion.heroSort", 0, ConfigDoc.All("角色列表排序：0默认，1友情等级，2PVE等级"));
                config.SetDefault("companion.heroSortAscending", false, ConfigDoc.All("角色列表是否升序（默认降序）"));
                config.SetDefault("companion.scalePercent", 100, ConfigDoc.All("第一位桌宠大小，100 表示原比例"));
                config.SetDefault("companion.faceLeft", false, ConfigDoc.All("第一位桌宠是否朝左"));
                if (_slotIndex > 0) {
                    config.SetDefault(SlotKey("heroId"), 0, ConfigDoc.All("额外桌宠的角色 ID"));
                    config.SetDefault(SlotKey("skinId"), 0, ConfigDoc.All("额外桌宠的皮肤 ID"));
                    config.SetDefault(SlotKey("positionX"), -1, ConfigDoc.All("额外桌宠横向位置"));
                    config.SetDefault(SlotKey("positionY"), -1, ConfigDoc.All("额外桌宠纵向位置"));
                    config.SetDefault(SlotKey("positionVisualX"), -1, ConfigDoc.All("额外桌宠可见区域横向位置"));
                    config.SetDefault(SlotKey("positionVisualY"), -1, ConfigDoc.All("额外桌宠可见区域纵向位置"));
                    config.SetDefault(SlotKey("scalePercent"), 100, ConfigDoc.All("额外桌宠大小，100 表示原比例"));
                    config.SetDefault(SlotKey("faceLeft"), false, ConfigDoc.All("额外桌宠是否朝左"));
                }
                config.SaveIfDirty();
                _shown = config.GetBool("companion.visible", true);
                _savedHeroId = config.GetInt(SlotKey("heroId"), 0);
                _savedSkinId = config.GetInt(SlotKey("skinId"), 0);
                _savedPosX = config.GetInt(SlotKey("positionX"), -1);
                _savedPosY = config.GetInt(SlotKey("positionY"), -1);
                _savedVisualX = config.GetInt(SlotKey("positionVisualX"), -1);
                _savedVisualY = config.GetInt(SlotKey("positionVisualY"), -1);
                _heroSortMode = Math.Max(0, Math.Min(2, config.GetInt("companion.heroSort", 0)));
                _heroSortAscending = config.GetBool("companion.heroSortAscending", false);
                _scalePercent = ClampScalePercent(config.GetInt(SlotKey("scalePercent"), 100));
                _faceLeft = config.GetBool(SlotKey("faceLeft"), false);
                if (_slotIndex == 0)
                    _companionCount = Math.Max(1, Math.Min(MaxCompanionCount,
                        config.GetInt("companion.count", 1)));
                _voiceEnabled = config.GetBool("companion.voiceEnabled", true);
                _individualVoiceEnabled = config.GetBool(IndividualVoiceKey(), true);
                _linkageVoiceEnabled = config.GetBool("companion.linkageVoiceEnabled", true);
                _playLinkageOnHomeEnter = config.GetBool("companion.playLinkageOnHomeEnter", false);
                _config = config;
            } catch (Exception ex) { SdkLog.Warn("StarCompanion", "读取配置失败：" + ex.Message); }
        }

        // SDK 会在 config.json 成功热重载后调用 OnConfigChanged，旧版本只读了一次。
        internal void ApplyConfigChanges() {
            ModConfig? config = _config ?? _owner.Config;
            if (config == null) return;
            try {
                bool enabled = config.GetBool("companion.voiceEnabled", true);
                ApplyVoiceToAllCompanions(enabled);
                bool linkageEnabled = config.GetBool("companion.linkageVoiceEnabled", true);
                bool playOnHome = config.GetBool("companion.playLinkageOnHomeEnter", false);
                if (_slotIndex == 0 && (!linkageEnabled || !playOnHome)) CancelHomeLinkageVoice();
                _linkageVoiceEnabled = linkageEnabled;
                _playLinkageOnHomeEnter = playOnHome;
                ApplyIndividualVoiceFromConfig();
                _shown = config.GetBool("companion.visible", true);
                ApplyAppearanceConfig();
                if (_slotIndex == 0) {
                    int nextCount = Math.Max(1, Math.Min(MaxCompanionCount,
                        config.GetInt("companion.count", 1)));
                    if (nextCount != _companionCount) OnHomeRosterChanged();
                    _companionCount = nextCount;
                    foreach (CompanionService pet in _otherCompanions) {
                        pet._shown = _shown;
                        pet.ApplyVoiceLocally(enabled);
                        pet.ApplyIndividualVoiceFromConfig();
                        pet.ApplyAppearanceConfig();
                    }
                }
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "应用热重载配置失败：" + ex.Message);
            }
        }

        private void SaveSelection() {
            if (_config == null) return;
            try {
                _config.Set(SlotKey("heroId"), _savedHeroId);
                _config.Set(SlotKey("skinId"), _savedSkinId);
                _config.SaveIfDirty();
            } catch (Exception ex) { SdkLog.Warn("StarCompanion", "保存角色选择失败：" + ex.Message); }
        }

        private void Mount(HomePanel home) {
            Detach();
            _home = home;
            var host = new GComponent { name = "StarCompanion_Pet", opaque = false };
            host.SetSize(220f, 252f);
            // 桌宠属于首页页面，离开 HomePanel 后即随页面销毁。
            home.UIObject.AddChild(host);
            _host = host;

            var animation = new GGraph { name = "StarCompanion_Animation", touchable = false };
            animation.SetSize(220f, 252f);
            animation.SetXY(0f, 0f);
            host.AddChild(animation);
            _animation = animation;

            var walkGraph = new GGraph { name = "StarCompanion_Walk", touchable = false, visible = false };
            walkGraph.SetSize(220f, 252f);
            walkGraph.SetXY(0f, 0f);
            host.AddChild(walkGraph);
            _walkGraph = walkGraph;

            var fallback = new TextureLoader { name = "StarCompanion_Still", touchable = false };
            fallback.SetSize(194f, 238f);
            fallback.SetXY(13f, 8f);
            fallback.fill = FillType.Scale;
            // 仅当动态资源确实加载失败时显示兜底图，不在角色切换时闪出静态立绘。
            fallback.visible = false;
            host.AddChild(fallback);
            _fallbackImage = fallback;

            // 恢复 v0.1.1 已能响应右键的结构：交互层与角色同一个父组件。
            // FairyGUI GComponent 默认没有裁剪；允许交互层超出宿主 220×252 的尺寸。
            var hit = new GComponent {
                name = "StarCompanion_Hit", opaque = true, touchable = true
            };
            hit.SetSize(host.width, host.height);
            host.AddChild(hit);
            hit.onTouchBegin.Add(OnPetTouchBegin);
            hit.onTouchMove.Add(OnPetTouchMove);
            hit.onTouchEnd.Add(OnPetTouchEnd);
            // 鼠标释放时的原生右键事件兜底；TouchBegin 已打开的菜单不会重复创建。
            hit.onRightClick.Add(OnPetRightClick);
            _hitTarget = hit;

            Position(home.UIObject);
            RefreshPetHitArea();
            PopulateInitialHero();
        }

        private void Position(GComponent page) {
            if (_host == null || _host.isDisposed || _dragPressed) return;
            bool sameViewport = Math.Abs(page.width - _positionPageWidth) < 0.5f &&
                Math.Abs(page.height - _positionPageHeight) < 0.5f;
            if (!sameViewport) _visualPositionRestored = false;
            // 恢复新位置必须等动态精灵有实际边界；异步加载完成前保留旧坐标作临时位置。
            if (_savedVisualX >= 0 && _savedVisualY >= 0 &&
                !_visualPositionRestored && TryGetVisibleSpriteRect(page, out Rect sprite)) {
                Rect viewport = GetPetMovementViewport(page);
                float targetX = viewport.xMin + Math.Max(0f, viewport.width - sprite.width) *
                    Math.Min(10000, _savedVisualX) / 10000f;
                float targetY = viewport.yMin + Math.Max(0f, viewport.height - sprite.height) *
                    Math.Min(10000, _savedVisualY) / 10000f;
                _host.SetXY(_host.x + targetX - sprite.xMin, _host.y + targetY - sprite.yMin);
                _visualPositionRestored = true;
                _positionInitialized = true;
                _positionPageWidth = page.width;
                _positionPageHeight = page.height;
                return;
            }
            if (_positionInitialized && sameViewport) return;
            if (_savedPosX >= 0 && _savedPosY >= 0) {
                float rangeX = Math.Max(0f, page.width - _host.width - 16f);
                float rangeY = Math.Max(0f, page.height - _host.height - 16f);
                _host.SetXY(8f + rangeX * Math.Min(10000, _savedPosX) / 10000f,
                    8f + rangeY * Math.Min(10000, _savedPosY) / 10000f);
                _positionInitialized = true;
                _positionPageWidth = page.width;
                _positionPageHeight = page.height;
                return;
            }
            float x = page.width - _host.width - 310f - _slotIndex * 170f;
            float y = page.height - _host.height - 110f;
            // 由首页真正的“装扮/玩家资料”按钮定位，而非用整个页面的右边界推算。
            if (page is UIHomePanel ui && ui.btn_PlayerGuide != null &&
                !ui.btn_PlayerGuide.isDisposed) {
                GObject guide = ui.btn_PlayerGuide;
                x = guide.x - _host.width - 16f - _slotIndex * 170f;
                y = guide.y + guide.height * 0.5f - _host.height * 0.5f;
            }
            float maxY = Math.Max(8f, page.height - _host.height - 8f);
            try {
                if (UIManager.inst.bottomMenuPanel is BottomMenuPanel bottom &&
                    bottom.UIObject != null && bottom.UIObject.visible &&
                    !bottom.UIObject.isDisposed) {
                    // 使用屏幕全局坐标转换，避免将独立 BottomMenuPanel 的 y 误当成首页坐标。
                    float top = page.GlobalToLocal(
                        bottom.UIObject.LocalToGlobal(Vector2.zero)).y;
                    if (top > _host.height + 8f && top < page.height)
                        maxY = Math.Min(maxY, top - _host.height - 8f);
                }
            } catch (Exception) { /* 底栏暂未就绪时仍可使用首页坐标。 */ }
            x = Math.Max(8f, Math.Min(x, Math.Max(8f, page.width - _host.width - 8f)));
            y = Math.Max(8f, Math.Min(y, maxY));
            if (Math.Abs(_host.x - x) > 0.1f || Math.Abs(_host.y - y) > 0.1f)
                _host.SetXY(x, y);
            _positionInitialized = true;
            _positionPageWidth = page.width;
            _positionPageHeight = page.height;
        }

        internal void Detach() {
            if (_slotIndex == 0) {
                CancelHomeLinkageVoice();
                _homeLinkageEvaluated = false;
            }
            DetachAdditionalCompanions();
            InvalidateAnimation();
            CloseMenu();
            GGraph? graph = _animation;
            _animation = null;
            if (graph != null && !graph.isDisposed) {
                try { Core.ExternalAssetManager.inst.StopAnimationInUI(graph); }
                catch (Exception) { /* 场景资源已被系统销毁。 */ }
            }
            _fallbackImage = null;
            _walkGraph = null;
            GComponent? hit = _hitTarget;
            _hitTarget = null;
            if (hit != null && !hit.isDisposed) {
                try { hit.Dispose(); }
                catch (Exception) { /* 关闭首页时事件层可能已被销毁。 */ }
            }
            GComponent? host = _host;
            _host = null;
            _home = null;
            _hero = null;
            _skin = null;
            _dragPressed = false;
            _dragMoved = false;
            _positionInitialized = false;
            _visualPositionRestored = false;
            ResetVoiceForSelection();
            if (host != null && !host.isDisposed) {
                try { host.Dispose(); }
                catch (Exception) { /* 不保留旧 UI 引用。 */ }
            }
        }

        public void Dispose() {
            Detach();
            if (_slotIndex == 0) _otherCompanions.Clear();
        }

        private static GTextField MakeLabel(string text, float x, float y, float width, float height, int size) {
            var label = new GTextField { text = text, singleLine = true };
            label.SetSize(width, height);
            label.SetXY(x, y);
            label.textFormat = new TextFormat { font = UIConfig.defaultFont, size = size,
                color = new Color(0.98f, 0.96f, 0.92f, 1f) };
            return label;
        }

        private static void Tip(string message) {
            SdkLog.Info("StarCompanion", message);
            try { if (UIManager.hasInstance) UIManager.inst.systemTips.ShowTips(message, 3f); }
            catch (Exception) { /* 日志始终可用。 */ }
        }
    }
}
