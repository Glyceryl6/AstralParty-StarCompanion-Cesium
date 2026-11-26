#nullable enable
using System;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // UIManager 只在首次打开角色面板时加载 Hero 包。首页桌宠需自己提前加载，
        // 且必须 await Atlas 完成，不能只检查包名是否存在。
        private static string? _nativeActionButtonUrl;
        private static string? _nativePopupButtonUrl;
        private static bool _nativeUiLoading;
        private static bool _nativeUiReady;
        private static bool _nativeUiFailed;
        private static float _nativeUiRetryAt;
        private bool _nativeUiApplied;

        private void EnsureNativeUi() {
            // 游戏可能在关闭原生窗口时卸载包；不依赖永远有效的静态 ready 标志。
            if (_nativeUiReady && (UIPackage.GetByName("Common") == null ||
                UIPackage.GetByName("Hero") == null)) {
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
                if (UIPackage.GetByName("Common") == null || UIPackage.GetByName("Hero") == null)
                    throw new InvalidOperationException("Common 或 Hero 资源包未就绪");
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
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_Gift.URL,
                    typeof(UIHero_Com_Gift));
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_Progress.URL,
                    typeof(UIHero_Com_Progress));
                UIObjectFactory.SetPackageItemExtension(UICom_LitItem.URL,
                    typeof(UICom_LitItem));
                UIObjectFactory.SetPackageItemExtension(UIHero_Button_GiftItem.URL,
                    typeof(UIHero_Button_GiftItem));
                UIObjectFactory.SetPackageItemExtension(UICom_PopUpWindow_Bottom.URL,
                    typeof(UICom_PopUpWindow_Bottom));
                // 使用完整原版窗口的确认按钮图形，必要时等比缩放为菜单按钮。
                // 不直接复制整块原版弹窗，因此没有标题、背景和按钮坐标冲突。
                UICom_PopUpWindow_Bottom? popupTemplate = null;
                try {
                    popupTemplate = UICom_PopUpWindow_Bottom.CreateInstance();
                    _nativePopupButtonUrl = popupTemplate.btn_Sure_Only?.resourceURL;
                } catch (Exception) {
                    // 弹窗按钮不是必需资源；不影响其余原生包的初始化。
                    _nativePopupButtonUrl = null;
                } finally { try { popupTemplate?.Dispose(); } catch (Exception) { } }
                // HeroPanel.CreateInstance() 会绑定角色选择列表、皮肤列表的原版扩展。
                // btn_Preview 内置了无法通过 GButton.title 更改的“点击预览”文字，
                // 不能用作通用动作/菜单按钮。改为复用自动领奖的 Mail.btn_All 样式。
                UIHeroPanel? heroTemplate = null;
                try { heroTemplate = UIHeroPanel.CreateInstance(); }
                finally { try { heroTemplate?.Dispose(); } catch (Exception) { } }
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_Selector.URL,
                    typeof(UIHero_Com_Selector));
                UIObjectFactory.SetPackageItemExtension(UIHero_Com_SkinSelector.URL,
                    typeof(UIHero_Com_SkinSelector));
                try {
                    if (UIPackage.GetByName("Mail") == null)
                        await UIPackage.AddPackageAsync("Mail", string.Empty);
                    if (UIPackage.GetByName("Mail") != null) {
                        UIMailPanel? mailTemplate = null;
                        try {
                            mailTemplate = UIMailPanel.CreateInstance();
                            _nativeActionButtonUrl = mailTemplate?.btn_All?.resourceURL;
                        } finally { try { mailTemplate?.Dispose(); } catch (Exception) { } }
                    }
                } catch (Exception) {
                    // Mail 包不可用时使用角色升级操作按钮，绝不退回“点击预览”。
                    _nativeActionButtonUrl = null;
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

    }
}
