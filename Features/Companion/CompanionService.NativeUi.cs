#nullable enable
using System;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        // UIManager 只在首次打开角色面板时加载 Hero 包。首页桌宠需自己提前加载，
        // 且必须 await Atlas 完成，不能只检查包名是否存在。
        private static string? _nativePreviewButtonUrl;
        private static bool _nativeUiLoading;
        private static bool _nativeUiReady;
        private static bool _nativeUiFailed;
        private static float _nativeUiRetryAt;
        private bool _nativeUiApplied;

        private void EnsureNativeUi() {
            // 游戏可能在关闭原生窗口时卸载包；不依赖永远有效的静态 ready 标志。
            if (_nativeUiReady && (UIPackage.GetByName("Common") == null ||
                UIPackage.GetByName("Hero") == null ||
                UIPackage.GetByName("MessageBox") == null)) {
                _nativeUiReady = false;
                _nativeUiApplied = false;
            }
            if (_nativeUiReady) {
                if (_pendingNativeMenuOpen && _home?.UIObject != null &&
                    !_home.UIObject.isDisposed && (_hero != null || _monster != null)) {
                    _pendingNativeMenuOpen = false;
                    ShowRootMenu();
                }
                if (!_nativeUiApplied) {
                    _nativeUiApplied = true;
                    if (_submenuKind == "hero") _heroGridRefreshPending = true;
                }
                return;
            }
            if (_nativeUiFailed && _pendingNativeMenuOpen) {
                if (_home?.UIObject != null && !_home.UIObject.isDisposed && (_hero != null || _monster != null)) {
                    _pendingNativeMenuOpen = false;
                    ShowRootMenu();
                } // 素材不可用时退回可操作的简化弹窗。
            }
            if (_nativeUiLoading || _home == null) return;
            if (_nativeUiFailed && Realtime() < _nativeUiRetryAt) return;
            _nativeUiFailed = false;
            _nativeUiLoading = true;
            LoadNativeUiAsync().Forget();
        }

        private static async UniTaskVoid LoadNativeUiAsync() {
            try {
                if (UIPackage.GetByName("Common") == null)
                    await UIPackage.AddPackageAsync("Common", string.Empty);
                if (UIPackage.GetByName("Hero") == null)
                    await UIPackage.AddPackageAsync("Hero", string.Empty);
                if (UIPackage.GetByName("MessageBox") == null)
                    await UIPackage.AddPackageAsync("MessageBox", string.Empty);
                if (UIPackage.GetByName("Common") == null || UIPackage.GetByName("Hero") == null ||
                    UIPackage.GetByName("MessageBox") == null)
                    throw new InvalidOperationException("Common、Hero 或 MessageBox 资源包未就绪");
                // 不实例化整个 HeroPanel，直接登记实际需要的自定义控件。
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_ComboBox.URL,
                    typeof(UIHero_Com_ComboBox));
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_ComboBox_popup.URL,
                    typeof(UIHero_Com_ComboBox_popup));
                UIObjectFactory.SetPackageItemExtension(UIHero_Btn_Sort.URL,
                    typeof(UIHero_Btn_Sort));
                UIObjectFactory.SetPackageItemExtension(UIHero_Button_UpgradeOperate.URL,
                    typeof(UIHero_Button_UpgradeOperate));
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_HeroItem.URL,
                    typeof(UIHero_Com_HeroItem));
                UIObjectFactory.SetPackageItemExtension(UIHero_com_show.URL,
                    typeof(UIHero_com_show));
                UIObjectFactory.SetPackageItemExtension(UIHero_Button_Hero.URL,
                    typeof(UIHero_Button_Hero));
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_SkinImage.URL,
                    typeof(UIHero_Com_SkinImage));
                UIObjectFactory.SetPackageItemExtension(UIHero_Button_SkinItem.URL,
                    typeof(UIHero_Button_SkinItem));
                UIObjectFactory.SetPackageItemExtension(UIHero_Button_GiftItem.URL,
                    typeof(UIHero_Button_GiftItem));
                UIObjectFactory.SetPackageItemExtension(UICom_PopUpWindow_Bottom.URL,
                    typeof(UICom_PopUpWindow_Bottom));
                UIObjectFactory.SetPackageItemExtension(UIMessageBoxWindow.URL,
                    typeof(UIMessageBoxWindow));
                UIObjectFactory.SetPackageItemExtension(UIMessageBox_Button_DoubleStatus.URL,
                    typeof(UIMessageBox_Button_DoubleStatus));
                // 在游戏角色面板打开前提取真实的 btn_Preview 样式 URL。
                // 原生 GButton 可由此 URL 独立创建，不需要保留 HeroPanel 实例。
                UIHeroPanel? previewTemplate = null;
                try {
                    previewTemplate = UIHeroPanel.CreateInstance();
                    _nativePreviewButtonUrl = previewTemplate?.btn_Preview?.resourceURL;
                } catch (Exception) {
                    // 少数版本的预览控件不存在时使用 Hero_Button_UpgradeOperate。
                    _nativePreviewButtonUrl = null;
                } finally {
                    try { previewTemplate?.Dispose(); } catch (Exception) { }
                }
                _nativeUiReady = true;
            } catch (Exception ex) {
                _nativeUiFailed = true;
                _nativeUiRetryAt = UnityEngine.Time.realtimeSinceStartup + 5f;
                SdkLog.Warn("StarCompanion", "加载原版角色界面资源失败，改用备用样式：" + ex.Message);
            } finally {
                _nativeUiLoading = false;
            }
        }

        private static GObject? CreateNativeChrome(float width, float height) {
            if (!_nativeUiReady) return null;
            try {
                // Common 包内的原生弹窗背景，仅用于窗口背景，不拉伸按钮或文字。
                var bg = UIPackage.CreateObject("Common", "Com_Backgroup");
                if (bg == null || bg.width <= 0 || bg.height <= 0) return bg;
                bg.SetScale(width / bg.width, height / bg.height);
                bg.SetXY(0f, 0f);
                bg.touchable = false;
                return bg;
            } catch (Exception) { return null; }
        }


    }
}
