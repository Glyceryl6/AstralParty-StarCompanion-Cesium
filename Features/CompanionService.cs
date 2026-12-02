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

namespace StarCompanion.Features {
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
        // 首页首次进入以登录会话为单位，而不是以挂载次数、场景或桌宠实例为单位。
        private bool _loginHomeSeen;
        private HomePanel? _loginEntranceHome;
        private readonly HashSet<string> _loginEntranceProfiles = new HashSet<string>(StringComparer.Ordinal);
        private HomePanel? _addedEntranceHome;
        private readonly HashSet<string> _addedEntranceProfiles = new HashSet<string>(StringComparer.Ordinal);

        private void ObserveLoginEntrance() {
            if (_slotIndex != 0 || !UIManager.hasInstance) return;
            var panel = UIManager.inst.currentPanel;
            if (_addedEntranceHome != null && (!_shown || !ReferenceEquals(_addedEntranceHome, panel))) {
                _addedEntranceHome = null;
                _addedEntranceProfiles.Clear();
            }
            if (panel is LoginPanel) {
                _loginHomeSeen = false;
                _loginEntranceHome = null;
                _loginEntranceProfiles.Clear();
                _homeLinkageEvaluated = false;
                return;
            }
            if (_loginEntranceHome != null && !ReferenceEquals(_loginEntranceHome, panel)) {
                _loginEntranceHome = null;
                _loginEntranceProfiles.Clear();
            }
            // SDK 有时在登录成功后才初始化：此时首次看到首页也算首次进入。
            if (_loginHomeSeen || !(panel is HomePanel home) || home.UIObject == null ||
                home.UIObject.isDisposed || _rosterStore == null) return;
            _loginHomeSeen = true;
            _homeLinkageEvaluated = !_shown;
            _loginEntranceHome = _shown ? home : null;
            if (_shown) foreach (var profile in _rosterStore.Profiles) _loginEntranceProfiles.Add(profile.Id);
        }

        internal void CancelAddedEntrances() {
            _addedEntranceHome = null;
            _addedEntranceProfiles.Clear();
        }

        private void TryPlayLoginEntrance() {
            CompanionService root = _rootCompanion ?? this;
            if (_skin == null || _profile == null || _home == null || !UIManager.hasInstance ||
                !ReferenceEquals(UIManager.inst.currentPanel, _home)) return;
            if (ReferenceEquals(root._addedEntranceHome, _home) && root._addedEntranceProfiles.Remove(_profile.Id)) {
                // 新增与登录恢复分开；新增允许播放自己的入场语音。
                RequestAnimation("Show", 1.6f);
                return;
            }
            if (ReferenceEquals(root._loginEntranceHome, _home) && root._loginEntranceProfiles.Remove(_profile.Id))
                RequestAnimation("Show", 1.6f, automaticEntrance: true);
        }


        internal CompanionService(ModBase owner) { _owner = owner; }

        internal void Tick() {
            if (_slotIndex == 0) {
                _portraitTextureWorkUsed = false;
                InitConfig();
                // 缓存询问独立于桌宠生命周期。SDK 延迟到首页时也不能因此阻断桌宠挂载。
                try { TickPortraitPreload(); }
                catch (Exception ex) {
                    CancelPortraitPreload();
                    if (!_portraitPreloadWarned) {
                        _portraitPreloadWarned = true;
                        SdkLog.Warn("StarCompanion", "资源加载入口异常，继续正常初始化桌宠：" + ex.Message);
                    }
                }
            }
            TickSingle();
            if (_slotIndex == 0) {
                RebuildAdditionalCompanionsIfNeeded();
                TickAdditionalCompanions();
                TickMonsterPortraitWarmup();
                TryExportHeroLinkage();
                TryExportHeroVoiceData();
            }
        }

        private void TickSingle() {
            float now = Realtime();
            // 动画末帧与控制器退出过渡可能短于 150ms，不能跟菜单刷新共用节流。
            if (_home != null && _host != null && !_host.isDisposed) {
                try {
                    TickRefereeAudition(now);
                    if (!TickGifPreview(now)) {
                        UpdateActionCompletion(now);
                        UpdateWalkPreview(now);
                    }
                } catch (Exception ex) { WarnActionProgress("动作进度检查失败：" + ex.Message); }
            }
            try {
                if (_config != null) ObserveLoginEntrance();
                if (now < _nextTick) {
                    // 怪物预览仍然串行创建，但无需每张额外等待 150ms 的界面刷新间隔。
                    PumpMonsterPortraitQueue();
                    return;
                }
                _nextTick = now + 0.15f;
                InitConfig();
                ObserveLoginEntrance();
                if (!UIManager.hasInstance || !(_shown && UIManager.inst.currentPanel is HomePanel home) ||
                    home.UIObject == null || home.UIObject.isDisposed) {
                    if (_home != null || _host != null) Detach();
                    return;
                }
                if (_home != home || _host == null || _host.isDisposed || _host.parent == null) Mount(home);
                if (_host != null && !_host.isDisposed) Position(home.UIObject);
                EnsureNativeUi();
                UpdateAnimation(now);
                KeepFacingAfterMotion();
                SyncPortraitScale();
                UpdateBattleVisualScale();
                TryRevealAnimation(now);
                RememberIdleVisualSize();
                RefreshPetHitArea();
                CleanupDismissedMenu();
                RefreshRefereeVoiceMenu();
                RefreshGiftInventoryIfNeeded();
                RefreshHeroGridAfterSort();
                RefreshSubjectMenuAfterSelection();
                if (_pendingRefereeVoiceExport != null) {
                    try { ExportPendingRefereeVoiceCandidates(); }
                    catch (Exception ex) {
                        _pendingRefereeVoiceExport = null;
                        SdkLog.Warn("StarCompanion", "裁判语音候选导出失败，动作窗口不受影响：\n" + ex);
                    }
                }
                PumpMonsterPortraitQueue();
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
                // 必须先迁移旧值，再让 SDK 保存新版全局配置；
                // 某些 SDK 版本在保存时会整理未注册的旧配置项。
                if (_slotIndex == 0 && _rosterStore == null)
                    _rosterStore = CompanionRosterStore.Open(config);
                config.SetDefault("companion.visible", true, ConfigDoc.All("是否在首页显示星伴桌宠"));
                // 角色、皮肤、位置和独立设置迁移到 companions.xml；
                // 不再在 SDK 中为每个桌宠注册固定编号的配置项。
                config.SetDefault("companion.voiceEnabled", true, ConfigDoc.All("桌宠播放动作时是否播放角色原生语音"));
                config.SetDefault("companion.logActionVoiceIds", true, ConfigDoc.All("测试用：记录裁判动作的声音候选、实际语音事件和角色战斗语音 ID"));
                config.SetDefault("companion.collectRefereeVoiceMedia", false, ConfigDoc.All("开发用：将裁判实际播放的语音素材去重写入临时 JSON，可直接替换内嵌素材名单"));
                config.SetDefault("companion.exportRefereeVoiceLists", false, ConfigDoc.All("开发用：打开裁判动作菜单时导出原始动作名及语音事件候选"));
                config.SetDefault("companion.linkageVoiceEnabled", true, ConfigDoc.All("是否允许联动角色语音"));
                config.SetDefault("companion.exportHeroLinkage", false, ConfigDoc.All("开发用：导出游戏真实角色联动名单及各皮肤对应语音，供替换内嵌 JSON"));
                config.SetDefault("companion.exportHeroVoiceData", false, ConfigDoc.All("临时开发用：进入首页时导出角色、皮肤、语音配置、音频事件、Bank 和语音文本 ID 对照 JSON"));
                config.SetDefault("companion.playLinkageOnHomeEnter", false, ConfigDoc.All("多桌宠登录后首次进入首页是否播放联动语音，默认关闭以保持安静"));
                config.SetDefault("companion.exportMissingActionTranslations", false, ConfigDoc.All("开发用：打开动作列表时导出尚未本地化的实际动作键名（不作为运行时语言文件）"));
                config.SetDefault("companion.heroSort", 0, ConfigDoc.All("角色列表排序：0默认，1友情等级，2PVE等级"));
                config.SetDefault("companion.heroSortAscending", false, ConfigDoc.All("角色列表是否升序（默认降序）"));
                config.SetDefault("companion.preloadMonsterPortraits", true, ConfigDoc.All("静态缩略图模式：登录前询问是否加载缺失的怪物资源；选择游戏内加载或关闭本项可按需缓存；SDK 延迟初始化时在首页询问"));
                config.SetDefault("companion.monsterPortraitMode", 0, ConfigDoc.All("怪物列表显示模式：0 高清截图及磁盘缓存（0.1.31）；1 冻结待机首帧、按需加载（0.1.32）。关闭并重新打开怪物列表生效"));
                config.SaveIfDirty();
                _shown = config.GetBool("companion.visible", true);
                if (_slotIndex == 0) {
                    _profile = _rosterStore!.Profiles[0];
                    _companionCount = _rosterStore.Profiles.Count;
                } else if (_profile == null && _rootCompanion?._rosterStore != null &&
                    _slotIndex < _rootCompanion._rosterStore.Profiles.Count) {
                    _profile = _rootCompanion._rosterStore.Profiles[_slotIndex];
                }
                if (_profile != null) {
                    _savedKind = _profile.Kind;
                    _savedMonsterId = _profile.MonsterId;
                    _savedHeroId = _profile.HeroId;
                    _savedSkinId = _profile.SkinId;
                    _savedPosX = _profile.PositionX;
                    _savedPosY = _profile.PositionY;
                    _savedVisualX = _profile.VisualX;
                    _savedVisualY = _profile.VisualY;
                    _scalePercent = ClampScalePercent(_profile.ScalePercent);
                    _faceLeft = _profile.FaceLeft;
                    _individualVoiceEnabled = _profile.VoiceEnabled;
                }
                _heroSortMode = Math.Max(0, Math.Min(2, config.GetInt("companion.heroSort", 0)));
                _heroSortAscending = config.GetBool("companion.heroSortAscending", false);
                _voiceEnabled = config.GetBool("companion.voiceEnabled", true);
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
                if (!_shown) CancelAddedEntrances();
                ApplyAppearanceConfig();
                if (_slotIndex == 0) {
                    // 热重载只同步全局开关。桌宠列表以独立的动态记录为准，
                    // 不能再让旧的 companion.count 覆盖新列表。
                    SyncRefereeMediaCollection();
                    _companionCount = _rosterStore?.Profiles.Count ?? _companionCount;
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
            PersistProfile(profile => {
                profile.Kind = _savedKind;
                profile.MonsterId = _savedMonsterId;
                profile.HeroId = _savedHeroId;
                profile.SkinId = _savedSkinId;
            });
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
            // 多桌宠按可用宽度自动换行，而不是第 5 位以后继续向屏幕外平移。
            // 界面空间有限时允许重叠，但绝不以此限制创建数量。
            int perRow = Math.Max(1, (int)(Math.Max(170f, page.width - 380f) / 170f));
            int column = _slotIndex % perRow;
            int row = _slotIndex / perRow;
            float x = page.width - _host.width - 310f - column * 170f;
            float y = page.height - _host.height - 110f - row * 86f;
            // 由首页真正的“装扮/玩家资料”按钮定位，而非用整个页面的右边界推算。
            if (page is UIHomePanel ui && ui.btn_PlayerGuide != null &&
                !ui.btn_PlayerGuide.isDisposed) {
                GObject guide = ui.btn_PlayerGuide;
                x = guide.x - _host.width - 16f - column * 170f;
                y = guide.y + guide.height * 0.5f - _host.height * 0.5f - row * 86f;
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
            _pendingNativeMenuOpen = false;
            if (_slotIndex == 0) {
                CancelHomeLinkageVoice();
            }
            DetachAdditionalCompanions();
            CancelSubjectPreview(false);
            InvalidateAnimation();
            CloseMenu();
            // 怪物缩略图已从旧菜单迁移到根服务缓存；切换首页不应清空。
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
            _monster = null;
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
            if (_slotIndex == 0) CancelPortraitPreload();
            Detach();
            if (_slotIndex == 0) {
                foreach (CompanionService pet in _otherCompanions) pet.Dispose();
                _otherCompanions.Clear();
                ClearMonsterPortraitSession();
            }
        }

        private static GTextField MakeLabel(string text, float x, float y, float width, float height, int size) {
            var label = new GTextField { text = text, singleLine = true };
            label.SetPivot(0f, 0f, false);
            label.autoSize = AutoSizeType.None;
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
