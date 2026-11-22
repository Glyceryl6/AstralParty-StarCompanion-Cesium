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
        private GGraph? _hitTarget;
        private GLoader? _fallbackImage;
        private GTextField? _caption;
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
                if (_host != null && !_host.isDisposed) Position(host: home.UIObject);
                UpdateAnimation(now);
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
                config.SaveIfDirty();
                _shown = config.GetBool("companion.visible", true);
                _savedHeroId = config.GetInt("companion.heroId", 0);
                _savedSkinId = config.GetInt("companion.skinId", 0);
                _config = config;
            } catch (Exception ex) { SdkLog.Warn("StarCompanion", "读取配置失败：" + ex.Message); }
        }

        private void SaveSelection() {
            if (_config == null) return;
            try {
                _config.Set("companion.heroId", _savedHeroId);
                _config.Set("companion.skinId", _savedSkinId);
                _config.SaveIfDirty();
            } catch (Exception ex) { SdkLog.Warn("StarCompanion", "保存角色选择失败：" + ex.Message); }
        }

        private void Mount(HomePanel home) {
            Detach();
            _home = home;
            var host = new GComponent { name = "StarCompanion_Pet" };
            host.SetSize(240f, 295f);
            host.opaque = false;
            // 放在首页自己的 FairyGUI 层内，返回或换场景时不残留覆盖层。
            home.UIObject.AddChild(host);
            _host = host;

            var animation = new GGraph { name = "StarCompanion_Animation" };
            animation.SetSize(210f, 247f);
            animation.SetXY(15f, 0f);
            animation.touchable = false;
            host.AddChild(animation);
            _animation = animation;

            var fallback = new GLoader { name = "StarCompanion_Still" };
            fallback.SetSize(185f, 228f);
            fallback.SetXY(24f, 12f);
            fallback.fill = FillType.Scale;
            fallback.touchable = false;
            host.AddChild(fallback);
            _fallbackImage = fallback;

            // GGraph 的动画承载层可能没有 FairyGUI 的点击区域，另设透明命中层。
            var hit = new GGraph { name = "StarCompanion_Hit", touchable = true };
            hit.DrawRect(210f, 232f, 0, Color.clear, new Color(1f, 1f, 1f, 0.002f));
            hit.SetXY(15f, 0f);
            hit.onRightClick.Add(OnPetRightClick);
            hit.onClick.Add(OnPetClick);
            host.AddChild(hit);
            _hitTarget = hit;

            var caption = MakeLabel("右键角色 · 星伴桌宠", 15, 238, 213, 35, 16);
            caption.align = AlignType.Center;
            caption.touchable = true;
            caption.onRightClick.Add(OnPetRightClick);
            caption.onClick.Add(OnPetClick);
            host.AddChild(caption);
            _caption = caption;
            Position(home.UIObject);
            PopulateInitialHero();
        }

        private void Position(GComponent host) {
            if (_host == null) return;
            // 底栏的实际 UI 是独立面板，尝试读取其相对位置；失败时使用安全边距。
            float x = Math.Max(8f, host.width - 265f);
            float y = Math.Max(8f, host.height - 395f);
            try {
                if (UIManager.inst.bottomMenuPanel is BottomMenuPanel bottom &&
                    bottom.UIObject != null && bottom.UIObject.visible && !bottom.UIObject.isDisposed) {
                    GComponent bar = bottom.UIObject;
                    // 不同分辨率底栏会自适应，保留与其顶部足够的间距。
                    float barTop = bar.y;
                    if (barTop > 0f && barTop < host.height)
                        y = Math.Max(8f, Math.Min(y, barTop - _host.height - 12f));
                }
            } catch (Exception) { /* 异 UI 容器坐标系时回退到页面相对定位。 */ }
            if (Math.Abs(_host.x - x) > 0.1f || Math.Abs(_host.y - y) > 0.1f) _host.SetXY(x, y);
        }

        internal void Detach() {
            InvalidateAnimation();
            CloseMenu();
            GGraph? graph = _animation;
            _animation = null;
            if (graph != null && !graph.isDisposed) {
                try { Core.ExternalAssetManager.inst.StopAnimationInUI(graph); }
                catch (Exception) { /* 场景资源已被系统销毁。 */ }
            }
            _fallbackImage = null;
            _hitTarget = null;
            _caption = null;
            GComponent? host = _host;
            _host = null;
            _home = null;
            _hero = null;
            _skin = null;
            if (host != null && !host.isDisposed) {
                try { host.Dispose(); }
                catch (Exception) { /* 不保留旧 UI 引用。 */ }
            }
        }

        public void Dispose() => Detach();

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
