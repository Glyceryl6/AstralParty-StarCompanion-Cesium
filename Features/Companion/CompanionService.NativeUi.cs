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
                    !_home.UIObject.isDisposed && _hero != null) {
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
                if (_home?.UIObject != null && !_home.UIObject.isDisposed && _hero != null) {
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
                UIObjectFactory.SetPackageItemExtension(UICom_PopUpWindow_Bottom.URL,
                    typeof(UICom_PopUpWindow_Bottom));
                UIObjectFactory.SetPackageItemExtension(UIMessageBoxWindow.URL,
                    typeof(UIMessageBoxWindow));
                UIObjectFactory.SetPackageItemExtension(UIMessageBox_Button_DoubleStatus.URL,
                    typeof(UIMessageBox_Button_DoubleStatus));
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
                // Common 包内的原生窗口背景，保持纵横比；外层裁剪由面板负责。
                var bg = UIPackage.CreateObject("Common", "Com_Backgroup");
                if (bg == null || bg.width <= 0 || bg.height <= 0) return bg;
                float factor = Math.Min(width / bg.width, height / bg.height);
                bg.SetScale(factor, factor);
                bg.SetXY((width - bg.width * factor) * 0.5f,
                    (height - bg.height * factor) * 0.5f);
                bg.touchable = false;
                return bg;
            } catch (Exception) { return null; }
        }

        private static GButton? CreateNativeButtonSkin(float width, float height) {
            if (!_nativeUiReady) return null;
            try {
                var button = UIPackage.CreateObject("Hero", "Hero_Button_UpgradeOperate") as GButton;
                if (button == null) return null;
                if (button.width <= 0 || button.height <= 0) { button.Dispose(); return null; }
                float factor = Math.Min(width / button.width, height / button.height);
                button.SetScale(factor, factor);
                button.SetXY((width - button.width * factor) * 0.5f,
                    (height - button.height * factor) * 0.5f);
                button.title = "";
                button.alpha = 0.85f;
                button.touchable = false;
                return button;
            } catch (Exception) { return null; }
        }
    }
}
