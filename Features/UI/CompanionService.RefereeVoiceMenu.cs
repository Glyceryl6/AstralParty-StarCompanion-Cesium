#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private const string RefereeVoiceMenuKind = "referee_voice";
        private const float RefereeVoiceRowHeight = 46f;
        private readonly HashSet<int> _refereeMenuConfigIds = new HashSet<int>();
        private GTextField? _refereeVoiceStatus;
        private int _refereeMenuRevision = -1;
        private float _refereeVoiceRowWidth;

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
            float width = Math.Min(680f, Math.Max(420f, usable.width - 32f));
            const float viewTop = 14f;
            const float footerHeight = 100f;
            float fixedHeight = PopupHeaderHeight + PopupBottomInset + viewTop + footerHeight;
            float viewHeight = Math.Max(120f, Math.Min(510f, usable.height - fixedHeight - 20f));
            var panel = MakePopup("播放语音", width, fixedHeight + viewHeight);
            GComponent body = PopupBody(panel);
            float viewWidth = Math.Max(160f, body.width - 12f);
            GList? list = CreateNativeChoiceList(false);
            if (list != null) {
                list.name = "StarCompanion_RefereeVoiceList";
                list.layout = ListLayoutType.SingleColumn;
                list.selectionMode = ListSelectionMode.None;
                list.autoResizeItem = false;
                list.lineGap = 6;
                list.SetXY(6f, viewTop);
                list.SetSize(viewWidth, viewHeight);
                body.AddChild(list);
                float actualView = Math.Min(viewWidth, list.scrollPane.viewWidth);
                float reserved = Math.Max(0f, (list.scrollPane.vtScrollBar?.width ?? 0f) -
                    (viewWidth - actualView)) + 10f;
                _refereeVoiceRowWidth = Math.Max(1f, actualView - reserved);
                _actionContent = list;
                _actionViewport = list;
                list.scrollPane.scrollStep = RefereeVoiceRowHeight;
                list.scrollPane.onScroll.Add(() => _actionScroll = list.scrollPane.posY);
            } else {
                var viewport = new GComponent { name = "StarCompanion_RefereeVoiceFallback", opaque = true };
                viewport.SetXY(6f, viewTop);
                viewport.SetSize(viewWidth, viewHeight);
                viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, viewHeight);
                body.AddChild(viewport);
                var content = new GComponent { name = "StarCompanion_RefereeVoiceItems" };
                content.SetSize(viewWidth, viewHeight);
                viewport.AddChild(content);
                _refereeVoiceRowWidth = Math.Max(1f, viewWidth - 10f);
                _actionContent = content;
                _actionViewport = viewport;
                viewport.displayObject.onMouseWheel.Add(context => {
                    if (context.inputEvent == null) return;
                    ScrollActions(Math.Sign(context.inputEvent.mouseWheelDelta) * RefereeVoiceRowHeight);
                    context.StopPropagation();
                });
            }
            float footerY = viewTop + viewHeight + 8f;
            var stop = AddButton(body, "停止播放", 6f, footerY, body.width - 12f, 42f, 19);
            stop.onClick.Add(() => {
                StopRefereeAudition();
                SetRefereeVoiceStatus("已停止播放。");
            });
            _refereeVoiceStatus = MakeLabel("随机试听可收集新的语音编号。", 6f, footerY + 46f,
                body.width - 12f, 38f, 16);
            _refereeVoiceStatus.align = AlignType.Center;
            _refereeVoiceStatus.verticalAlign = VertAlignType.Middle;
            _refereeVoiceStatus.autoSize = AutoSizeType.Shrink;
            _refereeVoiceStatus.touchable = false;
            body.AddChild(_refereeVoiceStatus);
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

        private void RefreshRefereeVoiceMenu() {
            if (!RefereeVoiceMenuAlive() || _actionContent == null || _actionContent.isDisposed ||
                _actionViewport == null || _actionViewport.isDisposed) return;
            SyncRefereeMediaCollection();
            int revision = RefereeMediaCatalog.Revision;
            if (revision == _refereeMenuRevision) return;
            // 新回调只在无按压时刷新列表，避免销毁正在点击或拖动的按钮。
            if (_refereeMenuRevision >= 0 && Stage.inst.touchCount > 0) return;
            GComponent content = _actionContent;
            GList? native = content as GList;
            float lastScroll = native?.scrollPane.posY ?? _actionScroll;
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
            content.RemoveChildren(0, -1, true);
            float y = 0f;
            float rowWidth = _refereeVoiceRowWidth;
            void Header(string title, float height, int fontSize) {
                var label = MakeLabel(title, 0f, y, rowWidth, height, fontSize);
                label.align = AlignType.Center;
                label.verticalAlign = VertAlignType.Middle;
                label.autoSize = AutoSizeType.Shrink;
                label.touchable = false;
                content.AddChild(label);
                y += height + 6f;
            }
            void Row(string title, RefereeMediaCatalog.Line line, string tooltip) {
                GComponent button = AddButton(content, title, 0f, y, rowWidth, RefereeVoiceRowHeight, 18);
                if (button is CompanionMenuButton menuButton) menuButton.FitCaption();
                button.tooltips = tooltip;
                button.onClick.Add(() => {
                    if (!_menuDragPressed) RequestRefereeAudition(line);
                });
                y += RefereeVoiceRowHeight + 6f;
            }
            if (groups.Count == 0) Header("暂无语音事件，请在模型加载后重新打开。", 50f, 17);
            foreach (AudioEventConfigure group in groups) {
                Header(group.EventName + "（" + group.Id + "）", 36f, 19);
                List<RefereeMediaCatalog.Line> lines = RefereeMediaCatalog.GetLines(group.Id, group.EventID);
                foreach (var line in lines) {
                    string key = line.TranslationKey(group.EventName);
                    string text = ActionLocalization.ResolveRefereeVoice(key, line.LegacyTranslationKey);
                    string label = line.MediaId + "（" + text + "）";
                    Row(label, line, label + "\nAudioNodeID=" + line.AudioNodeId + "\n" + key);
                }
                if (lines.Count == 0) Header("尚未收集到素材编号", 28f, 16);
                Row("随机试听（收集编号）", new RefereeMediaCatalog.Line(group.Id, group.EventID, 0u, 0u),
                    "此按钮随机播放该事件中的语音，不指定 MediaID。每次点击只提交一次播放。");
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
        }

        private void SetRefereeVoiceStatus(string text, bool warn = false) {
            if (_refereeVoiceStatus != null && !_refereeVoiceStatus.isDisposed) {
                _refereeVoiceStatus.text = text;
                _refereeVoiceStatus.tooltips = text;
            }
            if (warn) WarnRefereeAudio(text);
        }

        private void CloseRefereeVoiceMenu() {
            StopRefereeAudition();
            _refereeVoiceStatus = null;
            _refereeMenuConfigIds.Clear();
            _refereeMenuRevision = -1;
        }
    }
}
