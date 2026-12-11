#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using CesiumLoader.SDK.Logging;
using Core.Net;
using GameLogic;
using party.protocol;
using UI;

namespace EmmaCardSelect.Features {
    /// <summary>测试开关：观察实际请求对应的 RPCAsyncResult，不增加 S2C 回调包装。</summary>
    internal sealed class EmmaSkillDiagnostics {
        private const string Tag = "EmmaCardSelect";
        private const int MaxPending = 16;
        private static readonly TimeSpan ObserveLimit = TimeSpan.FromSeconds(60);
        private RPCMsgManager? _rpc;
        private SkillRpc? _skill;
        private CardRpc? _card;
        private bool _enabled;
        private bool _warned;
        private int _generation;
        private FieldInfo? _commandField;
        private bool _commandFieldChecked;
        private readonly List<Pending> _pending = new List<Pending>();
        private readonly HashSet<long> _candidateSn = new HashSet<long>();
        private readonly Queue<long> _candidateOrder = new Queue<long>();

        private sealed class Pending {
            internal RPCAsyncResult Result = null!;
            internal int Request;
            internal long Sn;
            internal DateTime Deadline;
        }

        // 使用游戏生成式虚方法的同型子类，只包裹确认属于原版的实例；转发一次，不拦截、不改包。
        private sealed class SkillRpc : UseEffectCardC2SRPC {
            internal readonly UseEffectCardC2SRPC Original;
            private readonly EmmaSkillDiagnostics _owner;
            private readonly int _generation;
            internal SkillRpc(UseEffectCardC2SRPC original, EmmaSkillDiagnostics owner, int generation) {
                Original = original; _owner = owner; _generation = generation;
            }
            public override RPCAsyncResult UseEffectCardC2SCall(UseEffectCardC2S req) {
                var result = Original.UseEffectCardC2SCall(req);
                try {
                    if (req != null && req.UseSkill && req.SkillId == 30802)
                        _owner.Track(_generation, result, 5055, req.Info?.Sn ?? 0,
                            "skill=30802，目标数=" + req.TargetIds.Count);
                } catch (Exception ex) { _owner.WarnOnce(ex.Message); }
                return result;
            }
        }

        private sealed class CardRpc : SelectCardC2SRPC {
            internal readonly SelectCardC2SRPC Original;
            private readonly EmmaSkillDiagnostics _owner;
            private readonly int _generation;
            internal CardRpc(SelectCardC2SRPC original, EmmaSkillDiagnostics owner, int generation) {
                Original = original; _owner = owner; _generation = generation;
            }
            public override RPCAsyncResult SelectCardC2SCall(SelectCardC2S req) {
                var result = Original.SelectCardC2SCall(req);
                try {
                    if (req != null && (req.SkillId == 0 || req.SkillId == 30802)) {
                        long sn = req.Info?.Sn ?? 0;
                        string source = _owner._candidateSn.Contains(sn) || req.SkillId == 30802 ? "艾玛候选" : "本人选牌，来源未确认";
                        _owner.Track(_generation, result, 5403, sn, source + "，skill=" + req.SkillId +
                            "，目标字段=" + (req.TargetPlayerId == 0 ? "未指定" : "已指定") + "，候选数=" + req.CardIds.Count + "，idx=" + req.Idx);
                    }
                } catch (Exception ex) { _owner.WarnOnce(ex.Message); }
                return result;
            }
        }

        internal void Configure(bool enabled) {
            _enabled = enabled;
            if (!enabled) Reset();
        }

        internal void Tick(GameLogicManager game, DateTime now) {
            try {
                if (!_enabled || !EmmaSkillConfirmation.IsLocalEmma(game) || !NetManager.hasInstance) {
                    Reset(); return;
                }
                var rpc = NetManager.inst.RPC;
                if (!ReferenceEquals(rpc, _rpc)) {
                    Reset();
                    _rpc = rpc;
                    if (rpc != null) Install(rpc);
                }
                for (int i = _pending.Count - 1; i >= 0; --i) {
                    var pending = _pending[i];
                    int error = pending.Result.errId;
                    int command = ReadCommand(pending.Result);
                    int expected = pending.Request + 1;
                    // 收到帧后 UpdataData 即填充 errId 和 CMDID，即使原版异步处理尚未完成也能记录。
                    if (error != 0) {
                        SdkLog.Warn(Tag, "[技能测试] " + pending.Request + " 返回 errId=" + error + "，sn=" + pending.Sn +
                            "，响应命令=" + (command < 0 ? "未知" : command.ToString()) + "，" + ErrorText(error));
                    } else if (command == expected) {
                        SdkLog.Info(Tag, "[技能测试] " + pending.Request + " → " + expected + "：errId=0，sn=" + pending.Sn + "（已收到响应帧）");
                    } else if (!pending.Result.keepWaiting) {
                        SdkLog.Warn(Tag, "[技能测试] " + pending.Request + " 已结束但未确认响应帧，sn=" + pending.Sn + "；不判定成功或服务端拒绝。");
                    } else if (now >= pending.Deadline) {
                        SdkLog.Warn(Tag, "[技能测试] " + pending.Request + " 60 秒内未确认响应，sn=" + pending.Sn + "；仅停止观察，不重发。");
                    } else continue;
                    _pending.RemoveAt(i);
                }
            } catch (Exception ex) { WarnOnce(ex.Message); }
        }

        private void Install(RPCMsgManager rpc) {
            if (rpc.UseEffectCardC2S != null && rpc.UseEffectCardC2S.GetType() == typeof(UseEffectCardC2SRPC)) {
                _skill = new SkillRpc(rpc.UseEffectCardC2S, this, _generation);
                rpc.UseEffectCardC2S = _skill;
            } else SdkLog.Warn(Tag, "[技能测试] 5055 已被其他模组接管或不可用，跳过，不覆盖。");
            if (rpc.SelectCardC2S != null && rpc.SelectCardC2S.GetType() == typeof(SelectCardC2SRPC)) {
                _card = new CardRpc(rpc.SelectCardC2S, this, _generation);
                rpc.SelectCardC2S = _card;
            } else SdkLog.Warn(Tag, "[技能测试] 5403 已被其他模组接管或不可用，跳过，不覆盖。");
            SdkLog.Info(Tag, "[技能测试] 请求观察：5055=" + (_skill != null) + "，5403=" + (_card != null) + "；仅在明确确认测试后才发送无目标请求。");
        }

        internal bool CanObserveSkillRequest() {
            return _enabled && _rpc != null && _skill != null && NetManager.hasInstance &&
                ReferenceEquals(NetManager.inst.RPC, _rpc) && ReferenceEquals(_rpc.UseEffectCardC2S, _skill);
        }

        internal void NoteExplicitTest(long sn, RPCAsyncResult? result) {
            if (result == null) {
                SdkLog.Warn(Tag, "[技能测试] 无目标请求没有返回观察对象，不能确认服务端结果。");
                return;
            }
            // 生成式 RPC 入口一般已观察；不重复加入队列。若同步路径未进入包装，直接观察返回值。
            foreach (var item in _pending) if (ReferenceEquals(item.Result, result)) return;
            Track(_generation, result, 5055, sn, "显式无目标测试，skill=30802，目标数=0");
        }

        private void Track(int generation, RPCAsyncResult? result, int request, long sn, string details) {
            if (!_enabled || generation != _generation || !GameLogicManager.hasInstance ||
                !EmmaSkillConfirmation.IsLocalEmma(GameLogicManager.inst)) return;
            SdkLog.Info(Tag, "[技能测试] 原版发送入口 " + request + "，sn=" + sn + "，" + details);
            if (result == null) { SdkLog.Warn(Tag, "[技能测试] 未获得 RPCAsyncResult，不能确认服务端响应。"); return; }
            if (_pending.Count >= MaxPending) {
                SdkLog.Warn(Tag, "[技能测试] 待观察请求达到上限，停止观察最早一条，不影响网络发送。");
                _pending.RemoveAt(0);
            }
            _pending.Add(new Pending { Result = result, Request = request, Sn = sn, Deadline = DateTime.UtcNow + ObserveLimit });
        }

        internal void NoteCandidate(long sn, SelectCardC2S payload) {
            if (!_enabled || (payload.SkillId != 0 && payload.SkillId != 30802) || !_candidateSn.Add(sn)) return;
            _candidateOrder.Enqueue(sn);
            if (_candidateOrder.Count > 32) _candidateSn.Remove(_candidateOrder.Dequeue());
            SdkLog.Info(Tag, "[技能测试] 收到 5403 候选：sn=" + sn + "，skill=" + payload.SkillId +
                "，目标字段=" + (payload.TargetPlayerId == 0 ? "未指定" : "已指定") + "，候选数=" + payload.CardIds.Count);
        }

        private int ReadCommand(RPCAsyncResult result) {
            if (!_commandFieldChecked) {
                _commandFieldChecked = true;
                try { _commandField = typeof(RPCAsyncResult).GetField("CMDID", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); }
                catch (Exception) { }
            }
            try { return _commandField?.GetValue(result) is int command ? command : -1; }
            catch (Exception) { return -1; }
        }

        private static string ErrorText(int code) {
            try {
                var server = StaticConfigure.Server;
                if (server != null && server.ErrorDict.TryGetValue(code, out var cfg))
                    return "本地错误表：" + cfg.DescId.GetLocal(UIStringType.Server) + "（DescId=" + cfg.DescId + "）";
            } catch (Exception) { }
            return "本地错误表无可用说明，保留原始错误码。";
        }

        private void WarnOnce(string message) {
            if (_warned) return;
            _warned = true;
            SdkLog.Warn(Tag, "[技能测试] 观察异常：" + message);
        }

        internal void Reset() {
            // 只还原仍由自己持有的字段；不拆除其他 Mod 的实例。
            if (_rpc != null) {
                try { if (_skill != null && ReferenceEquals(_rpc.UseEffectCardC2S, _skill)) _rpc.UseEffectCardC2S = _skill.Original; }
                catch (Exception) { }
                try { if (_card != null && ReferenceEquals(_rpc.SelectCardC2S, _card)) _rpc.SelectCardC2S = _card.Original; }
                catch (Exception) { }
            }
            if (_rpc != null || _pending.Count != 0) _generation++;
            _rpc = null; _skill = null; _card = null;
            _pending.Clear(); _candidateSn.Clear(); _candidateOrder.Clear();
        }
    }
}
