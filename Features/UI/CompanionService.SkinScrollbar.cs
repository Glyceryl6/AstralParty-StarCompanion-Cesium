#nullable enable
using System;
using FairyGUI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // ScrollPane 自带的 GScrollBar 由 FairyGUI 管理；当选择器未配置横向条时，
        // 从游戏当前设置的横向滚动条资源创建同类型组件，绑定同一个 ScrollPane。
        private GScrollBar? _skinExtraScrollbar;
        private float _skinBarContentWidth;
        private float _skinBarViewWidth;

        private void ConfigureSkinScrollbar(GComponent body, GList? list,
            float contentWidth, float viewWidth, float y) {
            _skinExtraScrollbar = null;
            if (list?.scrollPane == null || contentWidth <= viewWidth) return;
            if (list.scrollPane.hzScrollBar != null) {
                // 已经是原版 GScrollBar，由 ScrollPane 自动更新滑块及拖动行为。
                list.scrollPane.hzScrollBar.visible = true;
                return;
            }
            string url = UIConfig.horizontalScrollBar;
            if (string.IsNullOrEmpty(url)) return;
            GScrollBar? bar = null;
            try {
                bar = UIPackage.CreateObjectFromURL(url) as GScrollBar;
                if (bar == null) return;
                bar.name = "StarCompanion_SkinHorizontalBar";
                bar.SetSize(Math.Max(100f, viewWidth - 12f), Math.Max(14f, bar.height));
                bar.SetXY(49f, y);
                body.AddChild(bar);
                bar.SetScrollPane(list.scrollPane, false);
                _skinBarViewWidth = viewWidth;
                _skinBarContentWidth = contentWidth;
                _skinExtraScrollbar = bar;
                UpdateSkinScrollbar();
            } catch (Exception) {
                if (bar != null && bar.parent == null && !bar.isDisposed) bar.Dispose();
                _skinExtraScrollbar = null;
            }
        }

        private void UpdateSkinScrollbar() {
            GScrollBar? bar = _skinExtraScrollbar;
            if (bar == null || bar.isDisposed) return;
            float total = Math.Max(1f, _skinBarContentWidth);
            bar.SetDisplayPerc(Math.Min(1f, _skinBarViewWidth / total));
            bar.setScrollPerc(_cardMaxScroll > 0f ?
                Math.Max(0f, Math.Min(1f, _cardScroll / _cardMaxScroll)) : 0f);
        }

        private void ResetSkinScrollbar() {
            // 控件随所属子窗口释放，不提前销毁 ScrollPane 的原生滚动条。
            _skinExtraScrollbar = null;
            _skinBarViewWidth = 0f;
            _skinBarContentWidth = 0f;
        }
    }
}
