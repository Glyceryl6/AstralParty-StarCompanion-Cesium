#nullable enable
using System;
using FairyGUI;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        /// <summary>
        /// 原版 Hero_Com_SkinSelector 是一个 GComponent（包含列表及外框），
        /// 皮肤页须把整个组件加入弹窗，再使用其 list_StandingPainting。
        /// </summary>
        private static UIHero_Com_SkinSelector? CreateOriginalSkinSelector(
            GComponent parent, float x, float y, float width, float height) {
            if (!_nativeUiReady) return null;
            UIHero_Com_SkinSelector? selector = null;
            try {
                selector = UIHero_Com_SkinSelector.CreateInstance();
                GList list = selector.list_StandingPainting;
                if (list == null || list.scrollPane == null)
                    throw new InvalidOperationException("皮肤列表资源未就绪");
                selector.SetXY(x, y);
                selector.SetSize(width, height);
                list.SetXY(0f, 0f);
                list.SetSize(width, height);
                list.RemoveChildren(0, -1, true);
                list.autoResizeItem = false;
                list.layout = ListLayoutType.SingleRow;
                list.columnGap = 8;
                list.lineGap = 7;
                list.touchable = true;
                list.scrollPane.touchEffect = true;
                parent.AddChild(selector);
                return selector;
            } catch (Exception) {
                if (selector != null && selector.parent == null && !selector.isDisposed)
                    selector.Dispose();
                return null;
            }
        }

        /// <summary>
        /// 使用原版 Hero 选择器资源中的 GList/ScrollPane/GScrollBar，
        /// 而不是绘制一根与列表滚动状态无关的假滑条。
        /// 从原版容器拆出 GList 后，保留它自己的 ScrollPane 与滚动条。
        /// </summary>
        private static GList? CreateNativeChoiceList(bool horizontal) {
            if (!_nativeUiReady) return null;
            GComponent? template = null;
            GList? list = null;
            try {
                if (horizontal) {
                    var skin = UIHero_Com_SkinSelector.CreateInstance();
                    template = skin;
                    list = skin.list_StandingPainting;
                } else {
                    var hero = UIHero_Com_Selector.CreateInstance();
                    template = hero;
                    list = hero.list_Hero;
                }
                if (list == null || list.scrollPane == null) return null;
                list.RemoveFromParent();
                template.Dispose();
                template = null;
                list.RemoveChildren(0, -1, true);
                list.autoResizeItem = false;
                list.layout = horizontal ? ListLayoutType.SingleRow : ListLayoutType.FlowHorizontal;
                list.lineGap = 7;
                list.columnGap = 7;
                list.touchable = true;
                list.scrollPane.touchEffect = true;
                return list;
            } catch (Exception) {
                if (list != null && list.parent == null && !list.isDisposed) list.Dispose();
                return null;
            } finally {
                if (template != null && !template.isDisposed) template.Dispose();
            }
        }
    }
}
