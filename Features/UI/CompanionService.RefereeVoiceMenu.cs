#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private const string RefereeVoiceMenuKind = "referee_voice";
        private const float RefereeVoiceRowHeight = 46f;
        private const float RefereeVoiceViewTop = 14f;
        private const float RefereeVoiceBottomGap = 20f;
        private const float RefereeVoiceFixedHeight = PopupHeaderHeight + PopupBottomInset + RefereeVoiceViewTop + RefereeVoiceBottomGap;
        private readonly HashSet<int> _refereeMenuConfigIds = new HashSet<int>();
        private sealed class RefereeVoiceRow {
            internal readonly CompanionMenuButton Button;
            internal readonly RefereeMediaCatalog.Line Line;

            internal RefereeVoiceRow(CompanionMenuButton button, RefereeMediaCatalog.Line line) {
                Button = button;
                Line = line;
            }
        }

        private readonly List<RefereeVoiceRow> _refereeVoiceRows = new List<RefereeVoiceRow>();
        private CompanionMenuButton? _activeRefereeVoiceButton;
        private int _refereeMenuRevision = -1;
        private float _refereeVoiceRowWidth;
        private float _refereeVoiceViewportWidth = -1f;
        private float _refereeVoiceViewportHeight = -1f;

        private bool RefereeVoiceMenuAlive() => _submenuKind == RefereeVoiceMenuKind &&
            _submenu != null && !_submenu.isDisposed && _submenu.parent != null;

        private void ShowRefereeVoiceMenu(GObject anchor) {
            if (!IsReferee || _home?.UIObject == null || RefereeVoiceMenuAlive()) return;
            CloseSubMenu();
            SyncRefereeMediaCollection();
            _refereeMenuConfigIds.Clear();
            try {
                // 裁判专属解说配置不依赖模型是否加载完成，直接提取明确关联的语音事件。
                foreach (var pair in StaticConfigure.Perform.TriggerDict) {
                    var trigger = pair.Value;
                    if (trigger == null || trigger.PerformTriggerActionType != PerformTriggerActionType.RefereeCall ||
                        trigger.PerformTriggerActionParams == null || trigger.PerformTriggerActionParams.Count <= 1) continue;
                    if (trigger.Audio != null) {
                        foreach (var entry in trigger.Audio) {
                            if (TryRefereeEvent(entry.Key, out var audio, includeBlocked: true) &&
                                !RefereeEffectName(audio.EventName)) _refereeMenuConfigIds.Add(entry.Key);
                        }
                    }
                    if (StaticConfigure.Perform.InfoDict.TryGetValue(trigger.PerformTriggerActionParams[0], out var perform)) {
                        CollectRefereeMenuPerformVoices(perform);
                    }
                }
                foreach (int skillId in RefereeSkillIds) {
                    if (StaticConfigure.Skill.InfoDict.TryGetValue(skillId, out var skill) && skill != null &&
                        StaticConfigure.Perform.InfoDict.TryGetValue(skill.PerformSelf, out var perform)) {
                        CollectRefereeMenuPerformVoices(perform);
                    }
                }
                // 基础动作即使模型还在加载也可以查询；其他动作复用原版动作菜单发现结果。
                var clips = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                    "CommentaryNormal", "CommentaryHappy", "CommentaryAngry", "CommentarySad",
                    "ShowYellow", "ShowRed", "Die"
                };
                foreach (var action in AvailableActions()) clips.Add(action.Clip);
                foreach (string clip in clips) {
                    RefereeAudioPlan plan = CollectRefereeAudioPlan(clip);
                    foreach (var cue in plan.Discovered) {
                        if (cue.Voice) _refereeMenuConfigIds.Add(cue.ConfigId);
                    }
                }
                // 明确配置的专属角色语音也纳入，不能将商店等通用音效混入。
                if (_skin != null && _skin.Voice > 0) {
                    var voice = _skin.Voice.GetVoiceConfigure();
                    if (voice != null) {
                        foreach (string clip in clips) {
                            int id = ResolveVoiceEvent(voice, clip);
                            if (id > 0) _refereeMenuConfigIds.Add(id);
                        }
                    }
                }
            } catch (Exception ex) {
                WarnRefereeAudio("读取裁判语音菜单候选失败：" + ex.Message);
            }
            // 已内嵌的名单不依赖上面自动发现过程是否成功。
            foreach (int id in RefereeVoiceLists.ConfigIds()) _refereeMenuConfigIds.Add(id);
            Rect usable = GetMenuViewport(_home.UIObject);
            float width = RefereeVoicePopupWidth(usable, RefereeVoiceGroups());
            float viewHeight = RefereeVoiceViewHeight(usable);
            var panel = MakePopup("播放语音", width, RefereeVoiceFixedHeight + viewHeight);
            GComponent body = PopupBody(panel);
            float viewWidth = Math.Max(1f, body.width - 12f);
            GList? list = CreateNativeChoiceList(false);
            if (list != null) {
                list.name = "StarCompanion_RefereeVoiceList";
                list.layout = ListLayoutType.SingleColumn;
                list.selectionMode = ListSelectionMode.None;
                list.autoResizeItem = false;
                list.lineGap = 6;
                list.SetXY(6f, RefereeVoiceViewTop);
                list.SetSize(viewWidth, viewHeight);
                body.AddChild(list);
                _actionContent = list;
                _actionViewport = list;
                list.scrollPane.scrollStep = RefereeVoiceRowHeight;
                list.scrollPane.onScroll.Add(() => _actionScroll = list.scrollPane.posY);
            } else {
                var viewport = new GComponent { name = "StarCompanion_RefereeVoiceFallback", opaque = true };
                viewport.SetXY(6f, RefereeVoiceViewTop);
                viewport.SetSize(viewWidth, viewHeight);
                viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, viewHeight);
                body.AddChild(viewport);
                var content = new GComponent { name = "StarCompanion_RefereeVoiceItems" };
                content.SetSize(viewWidth, viewHeight);
                viewport.AddChild(content);
                _actionContent = content;
                _actionViewport = viewport;
                viewport.displayObject.onMouseWheel.Add(context => {
                    if (context.inputEvent == null) return;
                    ScrollActions(Math.Sign(context.inputEvent.mouseWheelDelta) * RefereeVoiceRowHeight);
                    context.StopPropagation();
                });
            }
            _actionScroll = 0f;
            _refereeMenuRevision = -1;
            OpenSubMenu(anchor, panel, RefereeVoiceMenuKind);
            if (RefereeVoiceMenuAlive()) RefreshRefereeVoiceMenu();
            else CloseRefereeVoiceMenu();
        }

        private void CollectRefereeMenuPerformVoices(PerformInfoConfigure? perform) {
            if (perform?.Audio == null) return;
            foreach (var entry in perform.Audio) {
                if (TryRefereeEvent(entry.Key, out var audio, includeBlocked: true) &&
                    RefereeVoiceName(audio.EventName)) _refereeMenuConfigIds.Add(entry.Key);
            }
        }

        private List<AudioEventConfigure> RefereeVoiceGroups() {
            var ids = new HashSet<int>(_refereeMenuConfigIds);
            foreach (int id in RefereeMediaCatalog.ConfigIds()) ids.Add(id);
            var groups = new List<AudioEventConfigure>();
            foreach (int id in ids) {
                if (TryRefereeEvent(id, out var audio, includeBlocked: true) && !RefereeEffectName(audio.EventName)) {
                    groups.Add(audio);
                }
            }
            groups.Sort((a, b) => {
                int result = StringComparer.OrdinalIgnoreCase.Compare(a.EventName, b.EventName);
                return result != 0 ? result : a.Id.CompareTo(b.Id);
            });
            return groups;
        }

        private static string RefereeVoiceTitle(AudioEventConfigure group) =>
            group.EventName + "（" + group.Id.ToString(CultureInfo.InvariantCulture) + "）";

        private static string RefereeVoiceCaption(AudioEventConfigure group, RefereeMediaCatalog.Line line) {
            string text = ActionLocalization.ResolveRefereeVoice(line.TranslationKey(group.EventName), line.LegacyTranslationKey);
            return line.MediaId.ToString(CultureInfo.InvariantCulture) + " - " + text;
        }

        // 使用实际字体测量，而不是以中文或英文字符数量猜测像素宽度。
        // 当屏幕宽度无法容纳完整的一行时，测量折行后的高度以保留正常字号。
        private static Vector2 MeasureRefereeVoiceText(string text, int fontSize, bool bold, float width = 0f) {
            GTextField? measure = null;
            try {
                measure = new GTextField {
                    singleLine = width <= 0f, touchable = false,
                    textFormat = new TextFormat { font = UIConfig.defaultFont, size = fontSize, bold = bold }
                };
                if (width > 0f) measure.SetSize(width, fontSize * 2f);
                measure.autoSize = width > 0f ? AutoSizeType.Height : AutoSizeType.Both;
                measure.text = text;
                float w = measure.textWidth;
                float h = measure.textHeight;
                if (w > 0f && h > 0f && !float.IsInfinity(w) && !float.IsInfinity(h)) return new Vector2(w, h);
            } catch (Exception) {
                // 字体尚未就绪时保留可读的保守尺寸。
            } finally {
                if (measure != null && !measure.isDisposed) measure.Dispose();
            }
            float estimated = Math.Max(fontSize, text.Length * (float)fontSize);
            float lines = width > 0f ? Math.Max(1f, (float)Math.Ceiling(estimated / width)) : 1f;
            return new Vector2(width > 0f ? Math.Min(width, estimated) : estimated, lines * (fontSize + 6f));
        }

        private float RefereeVoicePopupWidth(Rect usable, List<AudioEventConfigure> groups) {
            float longest = 0f;
            foreach (AudioEventConfigure group in groups) {
                longest = Math.Max(longest, MeasureRefereeVoiceText(RefereeVoiceTitle(group), 19, false).x);
                foreach (var line in RefereeMediaCatalog.GetLines(group.Id, group.EventID, group.EventName)) {
                    longest = Math.Max(longest, MeasureRefereeVoiceText(RefereeVoiceCaption(group, line), 18, true).x);
                }
            }
            // 保留主菜单空间以及边距、滚动条和按钮内边距；只在必要时增加宽度。
            float rootWidth = _menu == null ? RootWidth : _menu.width * _menu.scaleX;
            float available = Math.Max(240f, usable.width - rootWidth - 32f);
            return Math.Min(available, Math.Max(680f, (float)Math.Ceiling(longest + 104f)));
        }

        private static float RefereeVoiceViewHeight(Rect usable) =>
            Math.Max(120f, Math.Min(654f, usable.height - RefereeVoiceFixedHeight - 20f));

        private void ResizeRefereeVoicePopup(GComponent panel, Rect usable, List<AudioEventConfigure> groups) {
            float width = RefereeVoicePopupWidth(usable, groups);
            float viewHeight = RefereeVoiceViewHeight(usable);
            float height = RefereeVoiceFixedHeight + viewHeight;
            // 原版背景、标题、关闭按钮、正文和滚动区域必须一起改变尺寸。
            panel.SetSize(width, height);
            GObject? frame = panel.GetChild("StarCompanion_NativeFrame");
            if (frame != null) {
                frame.SetSize(width, height);
            } else if (panel.GetChild("StarCompanion_FallbackFrame") is GGraph fallback) {
                fallback.DrawRect(width, height, 1, new Color(.35f, .48f, .65f), new Color(.10f, .17f, .26f, .97f));
            }
            panel.GetChild("StarCompanion_WindowTitle")?.SetSize(Math.Max(30f, width - 48f), PopupHeaderHeight - 12f);
            panel.GetChild("StarCompanion_DragHeader")?.SetSize(Math.Max(72f, width - 8f), PopupHeaderHeight - 6f);
            GObject? close = panel.GetChild("StarCompanion_PopupClose");
            if (close != null) {
                float visualWidth = close.width * close.scaleX;
                float visualHeight = close.height * close.scaleY;
                if (frame != null) {
                    close.SetXY(Math.Max(visualWidth * .5f + 2f, width - 27f - visualWidth * .5f + PopupCloseOffset),
                        17f + visualHeight * .5f - PopupCloseOffset);
                } else {
                    close.SetXY(Math.Max(26f, width - 51f + PopupCloseOffset), 41f - PopupCloseOffset);
                }
            }
            GComponent body = PopupBody(panel);
            body.SetSize(Math.Max(1f, width - PopupSideInset * 2f), height - PopupHeaderHeight - PopupBottomInset);
            body.rootContainer.clipRect = new Rect(0f, 0f, body.width, body.height);
            float viewWidth = Math.Max(1f, body.width - 12f);
            GComponent viewport = _actionViewport!;
            viewport.SetSize(viewWidth, viewHeight);
            if (viewport is GList list) {
                float actualView = Math.Min(viewWidth, list.scrollPane.viewWidth);
                float reserved = Math.Max(0f, (list.scrollPane.vtScrollBar?.width ?? 0f) -
                    (viewWidth - actualView)) + 10f;
                _refereeVoiceRowWidth = Math.Max(1f, actualView - reserved);
            } else {
                viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, viewHeight);
                _refereeVoiceRowWidth = Math.Max(1f, viewWidth - 10f);
            }
            ScalePopupToPage(_home!.UIObject, panel);
            PositionSubMenu();
            _refereeVoiceViewportWidth = usable.width;
            _refereeVoiceViewportHeight = usable.height;
        }

        private void RefreshRefereeVoiceMenu() {
            if (!RefereeVoiceMenuAlive() || _home?.UIObject == null || _actionContent == null || _actionContent.isDisposed ||
                _actionViewport == null || _actionViewport.isDisposed) return;
            SyncRefereeMediaCollection();
            int revision = RefereeMediaCatalog.Revision;
            Rect usable = GetMenuViewport(_home.UIObject);
            if (revision == _refereeMenuRevision && Math.Abs(usable.width - _refereeVoiceViewportWidth) < 1f &&
                Math.Abs(usable.height - _refereeVoiceViewportHeight) < 1f) return;
            // 新回调只在无按压时刷新列表，避免销毁正在点击或拖动的按钮。
            if (_refereeMenuRevision >= 0 && Stage.inst.touchCount > 0) return;
            GComponent content = _actionContent;
            GList? native = content as GList;
            float lastScroll = native?.scrollPane.posY ?? _actionScroll;
            List<AudioEventConfigure> groups = RefereeVoiceGroups();
            ResizeRefereeVoicePopup(_submenu!, usable, groups);
            _refereeVoiceRows.Clear();
            _activeRefereeVoiceButton = null;
            content.RemoveChildren(0, -1, true);
            float y = 0f;
            float rowWidth = _refereeVoiceRowWidth;
            void Header(string title, float height, int fontSize) {
                height = Math.Max(height, MeasureRefereeVoiceText(title, fontSize, false, Math.Max(1f, rowWidth - 12f)).y + 10f);
                var row = new GComponent { touchable = false };
                row.SetXY(0f, y);
                row.SetSize(rowWidth, height);
                // 原版窗口背景为浅色，标题改为黑色；深色备用窗口加浅色底以保证对比度。
                if (_submenu!.GetChild("StarCompanion_FallbackFrame") != null) {
                    var background = new GGraph { touchable = false };
                    background.DrawRect(rowWidth, height, 0, Color.clear, new Color(.96f, .95f, .96f, 1f));
                    row.AddChild(background);
                }
                var label = MakeLabel(title, 6f, 0f, Math.Max(1f, rowWidth - 12f), height, fontSize);
                label.color = Color.black;
                label.align = AlignType.Center;
                label.verticalAlign = VertAlignType.Middle;
                label.singleLine = false;
                label.autoSize = AutoSizeType.None;
                label.touchable = false;
                row.AddChild(label);
                content.AddChild(row);
                y += height + 6f;
            }
            void Row(string title, RefereeMediaCatalog.Line line, string tooltip) {
                float height = Math.Max(RefereeVoiceRowHeight,
                    MeasureRefereeVoiceText(title, 18, true, Math.Max(1f, rowWidth - 14f)).y + 14f);
                GComponent button = AddButton(content, title, 0f, y, rowWidth, height, 18);
                if (button is CompanionMenuButton menuButton) {
                    menuButton.WrapCaption();
                    _refereeVoiceRows.Add(new RefereeVoiceRow(menuButton, line));
                }
                button.tooltips = tooltip;
                button.onClick.Add(() => {
                    if (!_menuDragPressed) RequestRefereeAudition(line);
                });
                y += height + 6f;
            }
            if (groups.Count == 0) Header("暂无语音事件，请在模型加载后重新打开。", 50f, 17);
            foreach (AudioEventConfigure group in groups) {
                Header(RefereeVoiceTitle(group), 36f, 19);
                List<RefereeMediaCatalog.Line> lines = RefereeMediaCatalog.GetLines(group.Id, group.EventID, group.EventName);
                foreach (var line in lines) {
                    string key = line.TranslationKey(group.EventName);
                    string label = RefereeVoiceCaption(group, line);
                    Row(label, line, label + "\nAudioNodeID=" + line.AudioNodeId + "\n" + key);
                }
                if (lines.Count == 0) Header("尚未收集到素材编号", 28f, 16);
                Row("随机试听", new RefereeMediaCatalog.Line(group.Id, group.EventID, 0u, 0u, group.EventName),
                    "此按钮提交原版事件，由 Wwise 随机选择素材，不指定 MediaID。开启收集配置后自动保存新编号。");
            }
            _actionMaxScroll = Math.Max(0f, y - _actionViewport.height);
            _actionScroll = Mathf.Clamp(lastScroll, 0f, _actionMaxScroll);
            if (native != null) {
                native.EnsureBoundsCorrect();
                native.scrollPane.SetPosY(_actionScroll, false);
            } else {
                content.SetSize(_actionViewport.width, Math.Max(_actionViewport.height, y));
                content.SetXY(0f, -_actionScroll);
            }
            _refereeMenuRevision = revision;
            SyncRefereeVoiceButtons();
        }

        // 按实际播放实例高亮；不将等待加载或试听失败视为正在播放。
        // 素材列表在随机试听时可能重建，按事件及素材重新查找，不持有已销毁的按钮。
        private void SyncRefereeVoiceButtons() {
            CompanionMenuButton? active = null;
            if (_refereeAuditionPlayback != null && _refereeAuditionPlayback.PlayingId != 0u &&
                !_refereeAuditionPlayback.Ended && _currentRefereeAudition.HasValue) {
                var current = _currentRefereeAudition.Value;
                foreach (var row in _refereeVoiceRows) {
                    if (!row.Button.isDisposed && row.Line.ConfigId == current.ConfigId &&
                        row.Line.EventId == current.EventId && row.Line.MediaId == current.MediaId) {
                        active = row.Button;
                        break;
                    }
                }
            }
            if (ReferenceEquals(active, _activeRefereeVoiceButton)) return;
            if (_activeRefereeVoiceButton != null && !_activeRefereeVoiceButton.isDisposed) {
                _activeRefereeVoiceButton.SetActive(false);
            }
            _activeRefereeVoiceButton = active;
            active?.SetActive(true);
        }

        private void CloseRefereeVoiceMenu() {
            StopRefereeAudition();
            _refereeVoiceRows.Clear();
            _activeRefereeVoiceButton = null;
            _refereeMenuConfigIds.Clear();
            _refereeMenuRevision = -1;
            _refereeVoiceViewportWidth = -1f;
            _refereeVoiceViewportHeight = -1f;
        }
    }
}
