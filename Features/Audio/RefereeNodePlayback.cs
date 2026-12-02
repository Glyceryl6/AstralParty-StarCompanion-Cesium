#nullable enable
using System;
using System.Reflection;
using UnityEngine;

namespace StarCompanion.Features {
    // Wwise Unity 的公开 DynamicSequence API 在不同版本可能不存在。
    // 仅按确认的公开签名探测；绝不把 MediaID 传给 PostEvent，也不尝试私有/native 入口。
    internal sealed class RefereeNodePlayback {
        private readonly MethodInfo _open, _lock, _unlock, _enqueue, _play, _stop, _close;
        private readonly bool _enqueueDelay;
        private static RefereeNodePlayback? _binding;
        private static bool _checked;
        private static string _error = "";

        private RefereeNodePlayback(MethodInfo open, MethodInfo lockPlaylist, MethodInfo unlock,
            MethodInfo enqueue, bool enqueueDelay, MethodInfo play, MethodInfo stop, MethodInfo close) {
            _open = open;
            _lock = lockPlaylist;
            _unlock = unlock;
            _enqueue = enqueue;
            _enqueueDelay = enqueueDelay;
            _play = play;
            _stop = stop;
            _close = close;
        }

        private sealed class CallbackBridge {
            private readonly Action<AkCallbackType, AkCallbackInfo> _receive;

            internal CallbackBridge(Action<AkCallbackType, AkCallbackInfo> receive) {
                _receive = receive;
            }

            public void OnCallback(object cookie, AkCallbackType type, AkCallbackInfo info) {
                _receive(type, info);
            }
        }

        internal static RefereeNodePlayback? Get(out string error) {
            if (!_checked) {
                _checked = true;
                try {
                    Type engine = typeof(AkSoundEngine);
                    MethodInfo? open = null;
                    foreach (MethodInfo method in engine.GetMethods(BindingFlags.Public | BindingFlags.Static)) {
                        if (method.Name != "DynamicSequenceOpen" || method.ReturnType != typeof(uint)) continue;
                        ParameterInfo[] p = method.GetParameters();
                        if (p.Length == 4 && p[0].ParameterType == typeof(GameObject) &&
                            p[1].ParameterType == typeof(uint) && typeof(Delegate).IsAssignableFrom(p[2].ParameterType) &&
                            p[3].ParameterType == typeof(object)) {
                            open = method;
                            break;
                        }
                    }
                    MethodInfo Find(string name) => engine.GetMethod(name, new[] { typeof(uint) }) ??
                        throw new MissingMethodException(engine.FullName, name);
                    if (open == null) throw new MissingMethodException("DynamicSequenceOpen（带回调）");
                    MethodInfo lockPlaylist = Find("DynamicSequenceLockPlaylist");
                    MethodInfo? enqueue = lockPlaylist.ReturnType.GetMethod("Enqueue", new[] { typeof(uint) });
                    bool delay = enqueue == null;
                    if (enqueue == null) enqueue = lockPlaylist.ReturnType.GetMethod("Enqueue", new[] { typeof(uint), typeof(int) });
                    if (enqueue == null) throw new MissingMethodException("Playlist.Enqueue(AudioNodeID)");
                    _binding = new RefereeNodePlayback(open, lockPlaylist, Find("DynamicSequenceUnlockPlaylist"),
                        enqueue, delay, Find("DynamicSequencePlay"), Find("DynamicSequenceStop"), Find("DynamicSequenceClose"));
                } catch (Exception ex) {
                    _error = ex.GetBaseException().Message;
                }
            }
            error = _error;
            return _binding;
        }

        private static void RequireSuccess(object? result, string operation) {
            // 原版 AudioManager 也使用 AK_Success (=1) 判断 Wwise 返回值。
            if (result == null || Convert.ToInt32(result) != 1) {
                throw new InvalidOperationException(operation + "：" + (result?.ToString() ?? "无返回值"));
            }
        }

        internal bool TryStart(GameObject target, uint nodeId, Action<AkCallbackType, AkCallbackInfo> receive,
            out uint playingId, out string error) {
            playingId = 0u;
            error = "";
            uint sequence = 0u;
            try {
                if (nodeId == 0u) throw new ArgumentException("缺少 AudioNodeID");
                var bridge = new CallbackBridge(receive);
                Type callbackType = _open.GetParameters()[2].ParameterType;
                Delegate callback = Delegate.CreateDelegate(callbackType, bridge,
                    typeof(CallbackBridge).GetMethod(nameof(CallbackBridge.OnCallback))!);
                object? opened = _open.Invoke(null, new object?[] { target, 1u | 2u | 8u, callback, null });
                if (!(opened is uint id) || id == 0u) throw new InvalidOperationException("创建播放序列失败");
                sequence = id;
                object? playlist = _lock.Invoke(null, new object[] { sequence });
                if (playlist == null) throw new InvalidOperationException("无法锁定播放列表");
                try {
                    RequireSuccess(_enqueue.Invoke(playlist, _enqueueDelay
                        ? new object[] { nodeId, 0 } : new object[] { nodeId }), "加入音频节点失败");
                } finally {
                    RequireSuccess(_unlock.Invoke(null, new object[] { sequence }), "解锁播放列表失败");
                }
                RequireSuccess(_play.Invoke(null, new object[] { sequence }), "启动播放序列失败");
                playingId = sequence;
                return true;
            } catch (Exception ex) {
                error = ex.GetBaseException().Message;
                Close(sequence, true);
                return false;
            }
        }

        internal void Close(uint playingId, bool stop) {
            if (playingId == 0u) return;
            // 仅关闭由自己创建的序列；无论 Stop 是否失败都尝试 Close。
            if (stop) {
                try { _stop.Invoke(null, new object[] { playingId }); } catch {}
            }
            try { _close.Invoke(null, new object[] { playingId }); } catch {}
        }
    }
}
