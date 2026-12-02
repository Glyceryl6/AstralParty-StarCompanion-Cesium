#nullable enable
using System;
using FairyGUI;
using GameLogic;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private sealed class SubjectPreview {
            internal HeroCardData? Hero;
            internal MonsterInfoConfigure? Monster;
            internal SkinStandingPaintingConfigureItem? Skin;
            internal string Kind = "hero";
            internal int HeroId, MonsterId, SkinId;
        }
        private SubjectPreview? _subjectPreview;
        private GTextField? _subjectPreviewHint;

        private void BeginSubjectPreview() {
            if (_subjectPreview != null) return;
            _subjectPreview = new SubjectPreview {
                Hero = _hero, Monster = _monster, Skin = _skin, Kind = _savedKind,
                HeroId = _savedHeroId, MonsterId = _savedMonsterId, SkinId = _savedSkinId
            };
            // 仅首次预览中止首页联动；连续切换不反复影响其它桌宠语音。
            OnHomeRosterChanged();
        }

        private void PreviewHeroChoice(HeroCardData hero) {
            if (_subjectMenuRefreshPending || _submenuKind != "hero") return;
            if (!IsMonster && _hero?.HeroId == hero.HeroId) return;
            if (SubjectInUse("hero", hero.HeroId)) { Tip("该角色已在场。"); return; }
            BeginSubjectPreview();
            // 来回预览时优先使用原选择的皮肤，而不是上一张临时角色的皮肤 ID。
            _savedSkinId = _subjectPreview!.SkinId;
            SelectHero(hero, fromUser: true, preview: true);
            UpdateCardSelection(hero.HeroId);
            RefreshSubjectPreviewHint();
        }

        private void PreviewMonsterChoice(MonsterInfoConfigure monster) {
            if (_subjectMenuRefreshPending || _submenuKind != "monster") return;
            if (_monster?.Id == monster.Id || MonsterSkin(monster) == null) return;
            if (SubjectInUse("monster", monster.Id)) { Tip("该怪物已在场。"); return; }
            BeginSubjectPreview();
            SelectMonster(monster, fromUser: true, preview: true);
            UpdateCardSelection(monster.Id);
            RefreshSubjectPreviewHint();
        }

        private void AddSubjectPreviewFooter(GComponent body) {
            float y = body.height - 51f;
            const float buttonWidth = 100f;
            float confirmX = body.width - buttonWidth - 8f;
            float cancelX = confirmX - buttonWidth - 8f;
            _subjectPreviewHint = MakeLabel("", 8f, y, Math.Max(1f, cancelX - 16f), 43f, 16);
            _subjectPreviewHint.autoSize = AutoSizeType.None;
            _subjectPreviewHint.singleLine = false;
            _subjectPreviewHint.verticalAlign = VertAlignType.Middle;
            _subjectPreviewHint.touchable = false;
            body.AddChild(_subjectPreviewHint);
            var cancel = AddButton(body, "取消", cancelX, y, buttonWidth, 43f, 18);
            var confirm = AddButton(body, "确认选择", confirmX, y, buttonWidth, 43f, 18);
            cancel.onClick.Add(CloseSubMenu);
            confirm.onClick.Add(ConfirmSubjectPreview);
            RefreshSubjectPreviewHint();
        }

        private void RefreshSubjectPreviewHint() {
            if (_subjectPreviewHint == null || _subjectPreviewHint.isDisposed) return;
            _subjectPreviewHint.text = _subjectPreview == null ? "点击卡片预览" : "正在预览，尚未保存";
        }

        private void ConfirmSubjectPreview() {
            if (_subjectMenuRefreshPending || (_submenuKind != "hero" && _submenuKind != "monster")) return;
            if (_subjectPreview == null) { CloseSubMenu(); return; }
            if (_hero != null && SubjectInUse("hero", _hero.HeroId) ||
                _monster != null && SubjectInUse("monster", _monster.Id)) {
                Tip("该桌宠已在场，请选择其他角色或怪物。");
                return;
            }
            // 仅此处提交临时选择。根菜单的角色/怪物分类在点击事件结束后刷新。
            SaveSelection();
            _subjectPreview = null;
            RequestSubjectMenuRefresh();
        }

        private void CancelSubjectPreview(bool restoreVisual = true) {
            SubjectPreview? original = _subjectPreview;
            _subjectPreview = null;
            if (original == null) return;
            _hero = original.Hero;
            _monster = original.Monster;
            _skin = original.Skin;
            _savedKind = original.Kind;
            _savedHeroId = original.HeroId;
            _savedMonsterId = original.MonsterId;
            _savedSkinId = original.SkinId;
            // 不写配置。离开首页时只恢复选择字段，Detach 会统一释放临时动画。
            if (!restoreVisual || _host == null || _host.isDisposed) return;
            // 恢复选择字段后，即使旧菜单/资源已被回收，也不能阻断菜单清理。
            try { ResetVoiceForSelection(); } catch (Exception) { }
            try { RefreshRootMenuTitle(); } catch (Exception) { }
            try { RenderSelectedHero(); }
            catch (Exception) { InvalidateAnimation(); }
        }
    }
}
