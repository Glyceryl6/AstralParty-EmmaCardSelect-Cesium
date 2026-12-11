#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Gameplay;
using CesiumLoader.SDK.Logging;
using Core.Net;
using Core.Scene;
using GameLogic;
using party.protocol;
using UI;
using GameSceneManager = Core.Scene.SceneManager;

namespace EmmaCardSelect.Features {
    /// <summary>观察已收到的动作，并在本人的艾玛选人时提供可选确认；不改变预测动作或操作序号。</summary>
    internal sealed partial class EmmaCardSelectService : IDisposable {
        private const string Tag = "EmmaCardSelect";
        private const int HeroId = 308;
        private const int ActiveSkillId = 30802;
        private const int SelectCardActionId = 5403;
        private const int PrepareGiftMarkId = 40020;
        private const int QueueLimit = 256;
        private const int MaxDiagnosticBytes = 16384;
        private static readonly TimeSpan WindowLifetime = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan ReplayDisplayHold = TimeSpan.FromSeconds(1.25);
        private static readonly TimeSpan ReceiptLifetime = TimeSpan.FromSeconds(60);

        private readonly object _gate = new object();
        private readonly Queue<Observation> _queue = new Queue<Observation>();
        private readonly HashSet<long> _seenSelections = new HashSet<long>();
        private readonly HashSet<long> _seenActions = new HashSet<long>();
        private readonly Queue<long> _seenActionOrder = new Queue<long>();
        private readonly Dictionary<long, DateTime> _skillPending = new Dictionary<long, DateTime>();
        private readonly Dictionary<long, DateTime> _recentSelection = new Dictionary<long, DateTime>();
        // 选牌窗口可能在 5404 到达前关闭；发牌关联独立保存，不随窗口销毁。
        private readonly Dictionary<long, PendingSelection> _pendingSelections = new Dictionary<long, PendingSelection>();
        private readonly Queue<GiftNotice> _giftNotices = new Queue<GiftNotice>();
        private readonly RemoteSelectionView _view = new RemoteSelectionView();
        private readonly EmmaSkillConfirmation _skillConfirmation = new EmmaSkillConfirmation();
        private readonly EmmaSkillDiagnostics _skillDiagnostics = new EmmaSkillDiagnostics();
        private volatile bool _disposed;
        private int _generation;
        private int _dropped;
        private bool _rawFallback;
        private bool _announcePrepareGift;
        private bool _announceCandidates;
        private bool _markRemoteCandidates;
        private bool _firstBatch;
        private bool _firstRaw;
        private DateTime _nextHookCheck;
        private DateTime _nextSdkCheck;
        private RoomInfo? _room;
        private long _roomStart;
        private long _actor;
        private long _sn;
        private long _targetId;
        private int[]? _cards;
        private DateTime _expires;
        private DateTime _readyUntil;
        private bool _presented;
        private bool _readyWaitLogged;

        private PredictActionS2CRPC? _predictRpc;
        private SelectCardS2CRPC? _resultRpc;
        private ActionStartNotifyS2CRPC? _startRpc;
        private readonly RpcObserverGuard _predictObserver = new RpcObserverGuard();
        private readonly RpcObserverGuard _resultObserver = new RpcObserverGuard();
        private readonly RpcObserverGuard _startObserver = new RpcObserverGuard();

        private enum Kind { Batch, Raw, Skill, Result, Start }

        private sealed class ActionSnapshot {
            internal int Id;
            internal long Sn;
            internal long PlayerId;
            internal bool NotBro;
            internal int DataLength;
            internal byte[]? Data;
        }

        private sealed class Observation {
            internal Kind Type;
            internal int Generation;
            internal long PlayerId;
            internal int Id;
            internal long Sn;
            internal int DataLength;
            internal int CardId;
            internal List<ActionSnapshot>? Actions;
            internal byte[]? RawData;
        }

        private sealed class PendingSelection {
            internal long Sn;
            internal long TargetId;
            internal int[] Cards = Array.Empty<int>();
            internal DateTime Expires;
            internal bool Ambiguous;
        }

        private sealed class GiftNotice {
            internal long Actor;
            internal long Sn;
            internal long TargetId;
            internal int CardId;
            internal DateTime Expires;
        }

        internal EmmaCardSelectService() {
            SdkLog.Info(Tag, "1.4.2 已初始化；等待进入对局并安装动作观察。" );
            GameEvents.SkillUsed += OnSkillUsed;
            try { GameEvents.StartAutoHook(); }
            catch (Exception ex) { SdkLog.Warn(Tag, "SDK 事件维护启动失败：" + ex.Message); }
        }

        internal void Configure(bool announcePrepareGift, bool announceCandidates, bool markRemoteCandidates, bool confirmSkill, bool skillDiagnostics, bool retargetTest) {
            _announcePrepareGift = announcePrepareGift;
            _announceCandidates = announceCandidates;
            _markRemoteCandidates = markRemoteCandidates;
            _skillConfirmation.Configure(confirmSkill, skillDiagnostics);
            _skillDiagnostics.Configure(skillDiagnostics, retargetTest);
            if (!markRemoteCandidates) _view.SetMarkMode(false);
        }

        internal void Reset() {
            lock (_gate) {
                _generation++;
                _queue.Clear();
                _dropped = 0;
            }
            _skillConfirmation.Reset();
            _skillDiagnostics.Reset();
            // 先停止观察，再清理界面；即使其他 Mod 仍持有旧包装，也不会向新对局写入记录。
            Unhook();
            SetRawFallback(false);
            ClearCandidateMarkOverlays();
            CloseRemote("场景或房间切换");
            _room = null;
            _roomStart = 0;
            _seenSelections.Clear();
            _seenActions.Clear();
            _seenActionOrder.Clear();
            _skillPending.Clear();
            _recentSelection.Clear();
            _pendingSelections.Clear();
            _giftNotices.Clear();
            _firstBatch = _firstRaw = false;
            _nextHookCheck = _nextSdkCheck = DateTime.MinValue;
        }

        public void Dispose() {
            _disposed = true;
            GameEvents.SkillUsed -= OnSkillUsed;
            Reset();
            _predictObserver.Forget();
            _resultObserver.Forget();
            _startObserver.Forget();
            _predictRpc = null; _resultRpc = null; _startRpc = null;
            _view.Dispose();
            SdkLog.Info(Tag, "已卸载。" );
        }

        internal void Tick() {
            if (_disposed) return;
            try {
                if (!TryGetBattle(out var game, out var room)) {
                    if (_room != null) Reset();
                    ClearCandidateMarkOverlays();
                    _view.SetMarkMode(false);
                    return;
                }
                if (!ReferenceEquals(_room, room) || _roomStart != room.StartTime) {
                    Reset();
                    _room = room;
                    _roomStart = room.StartTime;
                    SdkLog.Info(Tag, "已进入对局，开始观察 1002、5404 和 1026。" );
                }
                DateTime now = DateTime.UtcNow;
                _skillDiagnostics.Tick(game, now);
                _skillConfirmation.Tick(game, room);
                if (now >= _nextHookCheck) {
                    _nextHookCheck = now.AddMilliseconds(250);
                    EnsureObservers(game);
                }
                // SDK 自身每秒也会维护；手动补一次以便恢复战斗回调重建。
                if (now >= _nextSdkCheck) {
                    _nextSdkCheck = now.AddSeconds(1);
                    GameEvents.EnsureHooked();
                }
                Drain(game, room);
                CheckSkillDiagnostics(now);
                UpdateWindow(game, room, now);
                ExpirePendingSelections(now);
                ShowGiftNotices(game, now);
                SyncCandidateMarkOverlays(game);
                _view.SetMarkMode(_markRemoteCandidates && !IsReplay(game) &&
                    game.watch?.PlayerIsWatcher() != true && IsMarkModeActive());
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "更新失败：" + ex.GetType().Name + "：" + ex.Message);
                _skillConfirmation.Reset();
                CloseRemote("更新异常");
                ClearCandidateMarkOverlays();
                _view.SetMarkMode(false);
                _nextHookCheck = DateTime.UtcNow.AddSeconds(1);
            }
        }

        private static bool TryGetBattle(out GameLogicManager game, out RoomInfo room) {
            game = null!;
            room = null!;
            if (!GameLogicManager.hasInstance || !GameSceneManager.hasInstance) return false;
            game = GameLogicManager.inst;
            bool replay = IsReplay(game);
            // 回放可能由不同场景入口托管；只要 ReplaySession 正在播放且战斗数据已重建，就允许观察录像动作。
            if (GameSceneManager.inst.currentType.Value != SceneType.Battle && !replay) return false;
            var current = game.room?.curRoomInfo;
            if (current == null || current.State != party.model.Room.Types.State.Running ||
                game.battle == null || game.battle.PlayerDatas == null ||
                game.battle.PlayerDatas.Count == 0) return false;
            room = current;
            return true;
        }

        private static bool IsReplay(GameLogicManager game) =>
            game?.replay?.Session?.IsReplay == true;

        // RPC 回调可能在网络线程执行；只复制有限的观察信息，不读 Unity 对象。
        // 仅在主线程 Tick 中处理。generation 防止切场景后旧回调重新打开窗口。
        private int Generation() { lock (_gate) return _generation; }
        private void Enqueue(Observation observation) {
            lock (_gate) {
                if (_disposed || observation.Generation != _generation) return;
                if (_queue.Count >= QueueLimit) { _queue.Dequeue(); _dropped++; }
                _queue.Enqueue(observation);
            }
        }

        private void ObservePredict(PredictActionS2C model, int generation) {
            if (model?.Actions == null) return;
            var actions = new List<ActionSnapshot>();
            foreach (var action in model.Actions) {
                if (action == null) continue;
                int length = action.Data?.Length ?? 0;
                var snapshot = new ActionSnapshot {
                    Id = action.Id, Sn = action.Sn, PlayerId = action.PlayerId,
                    NotBro = action.NotBro, DataLength = length
                };
                // 保留 5403 原始载荷供本地回放使用；实时对局是否允许显示由主线程根据 NotBro 过滤。
                if (action.Id == SelectCardActionId && length > 0 && length <= MaxDiagnosticBytes)
                    snapshot.Data = action.Data.ToByteArray();
                actions.Add(snapshot);
            }
            Enqueue(new Observation { Type = Kind.Batch, Generation = generation, Actions = actions });
        }

        private void OnRawAction(RawActionEvent evt) {
            if (evt == null) return;
            // RawAction 没有 NotBro；仅复制有限大小的 5403 数据，主线程校验并展示。
            int length = evt.Data?.Length ?? 0;
            byte[]? data = null;
            if (evt.Id == SelectCardActionId && length > 0 && length <= MaxDiagnosticBytes) {
                if ((object?)evt.Data is byte[] bytes) data = (byte[])bytes.Clone();
                else if ((object?)evt.Data is Google.Protobuf.ByteString protobuf) data = protobuf.ToByteArray();
            }
            Enqueue(new Observation {
                Type = Kind.Raw, Generation = Generation(), Id = evt.Id, Sn = evt.Sn,
                PlayerId = evt.PlayerId, DataLength = length, RawData = data
            });
        }

        private void OnSkillUsed(long playerId, int skillId) {
            if (skillId != ActiveSkillId) return;
            Enqueue(new Observation { Type = Kind.Skill, Generation = Generation(), PlayerId = playerId, Id = skillId });
        }

        private void SetRawFallback(bool enabled) {
            if (_rawFallback == enabled) return;
            if (enabled) GameEvents.RawAction += OnRawAction;
            else GameEvents.RawAction -= OnRawAction;
            _rawFallback = enabled;
        }

        private void EnsureObservers(GameLogicManager game) {
            // RawAction 独立于直接观察入口；即使 1002 被其他 Mod 接管，也保留 SDK 补充观察。
            SetRawFallback(true);
            if (!NetManager.hasInstance) { Unhook(); return; }
            var rpc = NetManager.inst.RPC;
            if (rpc == null) { Unhook(); return; }
            EnsurePredict(rpc.PredictActionS2C, game.battle);
            EnsureResult(rpc.SelectCardS2C, game.card);
            EnsureStart(rpc.ActionStartNotifyS2C, game.battle);
        }

        private void EnsurePredict(PredictActionS2CRPC? rpc, BattleLogic owner) {
            if (rpc == null) { DetachPredict(); return; }
            if (!ReferenceEquals(_predictRpc, rpc)) {
                DetachPredict();
                _predictObserver.Forget();
                _predictRpc = rpc;
            }
            var original = rpc.OnPredictActionS2CServerCallBackAsync;
            var lease = _predictObserver.TryPrepare(original, owner, "OnPredictActionS2CServerCallBack", Generation(), "1002");
            if (lease == null || original == null) return;
            PredictActionS2CRPC.OnPredictActionS2CServerDelegate wrapper = (model, err, dispatch) => {
                int generation = lease.Generation;
                if (!_disposed && generation >= 0 && err == 0) {
                    try { ObservePredict(model, generation); } catch (Exception) { }
                }
                return original(model, err, dispatch);
            };
            if (!RpcObserverGuard.Same(rpc.OnPredictActionS2CServerCallBackAsync, original)) return;
            _predictObserver.RecordInstall(original, wrapper, lease);
            rpc.OnPredictActionS2CServerCallBackAsync = wrapper;
            SdkLog.Info(Tag, "1002 动作观察已安装；保留原有处理并启用 RawAction 补充观察。");
        }

        private void EnsureResult(SelectCardS2CRPC? rpc, CardLogic owner) {
            if (rpc == null) { DetachResult(); return; }
            if (!ReferenceEquals(_resultRpc, rpc)) {
                DetachResult();
                _resultObserver.Forget();
                _resultRpc = rpc;
            }
            var original = rpc.OnSelectCardS2CServerCallBackAsync;
            var lease = _resultObserver.TryPrepare(original, owner, "OnSelectCardS2CServerCallBack", Generation(), "5404");
            if (lease == null || original == null) return;
            SelectCardS2CRPC.OnSelectCardS2CServerDelegate wrapper = (model, err, dispatch) => {
                int generation = lease.Generation;
                if (!_disposed && generation >= 0 && err == 0 && model != null) {
                    try { Enqueue(new Observation { Type = Kind.Result, Generation = generation, PlayerId = model.PlayerId, CardId = model.CardId }); }
                    catch (Exception) { }
                }
                return original(model, err, dispatch);
            };
            if (!RpcObserverGuard.Same(rpc.OnSelectCardS2CServerCallBackAsync, original)) return;
            _resultObserver.RecordInstall(original, wrapper, lease);
            rpc.OnSelectCardS2CServerCallBackAsync = wrapper;
            SdkLog.Info(Tag, "5404 选牌完成观察已安装。");
        }

        private void EnsureStart(ActionStartNotifyS2CRPC? rpc, BattleLogic owner) {
            if (rpc == null) { DetachStart(); return; }
            if (!ReferenceEquals(_startRpc, rpc)) {
                DetachStart();
                _startObserver.Forget();
                _startRpc = rpc;
            }
            var original = rpc.OnActionStartNotifyS2CServerCallBackAsync;
            var lease = _startObserver.TryPrepare(original, owner, "OnActionStartNotifyS2CServerCallBack", Generation(), "1026");
            if (lease == null || original == null) return;
            ActionStartNotifyS2CRPC.OnActionStartNotifyS2CServerDelegate wrapper = (model, err, dispatch) => {
                int generation = lease.Generation;
                if (!_disposed && generation >= 0 && err == 0 && model != null) {
                    try { Enqueue(new Observation { Type = Kind.Start, Generation = generation, PlayerId = model.PlayerId }); }
                    catch (Exception) { }
                }
                return original(model, err, dispatch);
            };
            if (!RpcObserverGuard.Same(rpc.OnActionStartNotifyS2CServerCallBackAsync, original)) return;
            _startObserver.RecordInstall(original, wrapper, lease);
            rpc.OnActionStartNotifyS2CServerCallBackAsync = wrapper;
            SdkLog.Info(Tag, "1026 玩家行动开始观察已安装。");
        }

        private void Unhook() { DetachPredict(); DetachResult(); DetachStart(); }
        private void DetachPredict() {
            var rpc = _predictRpc;
            if (_predictObserver.TryDetach(rpc?.OnPredictActionS2CServerCallBackAsync, out var original) && rpc != null)
                rpc.OnPredictActionS2CServerCallBackAsync = (PredictActionS2CRPC.OnPredictActionS2CServerDelegate)original!;
        }
        private void DetachResult() {
            var rpc = _resultRpc;
            if (_resultObserver.TryDetach(rpc?.OnSelectCardS2CServerCallBackAsync, out var original) && rpc != null)
                rpc.OnSelectCardS2CServerCallBackAsync = (SelectCardS2CRPC.OnSelectCardS2CServerDelegate)original!;
        }
        private void DetachStart() {
            var rpc = _startRpc;
            if (_startObserver.TryDetach(rpc?.OnActionStartNotifyS2CServerCallBackAsync, out var original) && rpc != null)
                rpc.OnActionStartNotifyS2CServerCallBackAsync = (ActionStartNotifyS2CRPC.OnActionStartNotifyS2CServerDelegate)original!;
        }

        private void Drain(GameLogicManager game, RoomInfo room) {
            List<Observation> work;
            int dropped;
            lock (_gate) {
                if (_queue.Count == 0) return;
                work = new List<Observation>(_queue);
                _queue.Clear();
                dropped = _dropped;
                _dropped = 0;
            }
            if (dropped > 0) {
                SdkLog.Warn(Tag, "观察队列溢出，已丢弃 " + dropped + " 条旧记录；关闭旧窗口。" );
                CloseRemote("观察记录不完整");
                _pendingSelections.Clear();
                _giftNotices.Clear();
            }
            foreach (var item in work) {
                if (item.Generation != Generation()) continue;
                switch (item.Type) {
                    case Kind.Batch:
                        if (!_firstBatch) {
                            _firstBatch = true;
                            SdkLog.Info(Tag, "已收到第一批 1002 动作，数量=" + (item.Actions?.Count ?? 0));
                        }
                        if (item.Actions != null) HandleBatch(game, room, item.Actions);
                        break;
                    case Kind.Raw:
                        if (!_firstRaw) {
                            _firstRaw = true;
                            SdkLog.Info(Tag, "SDK RawAction 已收到首条动作（远端选牌展示模式）。" );
                        }
                        if (item.Id == SelectCardActionId) {
                            SdkLog.Info(Tag, "RawAction 收到 5403：sn=" + item.Sn + "，player=" + item.PlayerId + "，bytes=" + item.DataLength + "；NotBro 未提供。" );
                            _recentSelection[item.PlayerId] = DateTime.UtcNow;
                            _skillPending.Remove(item.PlayerId);
                            HandleRawSelection(game, room, item);
                        }
                        break;
                    case Kind.Skill:
                        if (!IsRemoteEmma(game, item.PlayerId)) break;
                        SdkLog.Info(Tag, "已收到其他玩家的 30802 技能广播：player=" + item.PlayerId);
                        if (!_recentSelection.TryGetValue(item.PlayerId, out var seen) ||
                            DateTime.UtcNow - seen > TimeSpan.FromSeconds(3))
                            _skillPending[item.PlayerId] = DateTime.UtcNow.AddSeconds(2);
                        break;
                    case Kind.Result:
                        if (IsReplay(game)) {
                            _pendingSelections.Remove(item.PlayerId);
                            if (item.PlayerId == _actor) {
                                _expires = DateTime.UtcNow + ReplayDisplayHold;
                                SdkLog.Info(Tag, "回放中的选牌已完成，保留窗口短暂显示后自动关闭。" );
                            }
                            break;
                        }
                        if (game.account?.IsSelf(item.PlayerId) == true)
                            _skillDiagnostics.NoteResult(item.PlayerId, item.CardId);
                        if (IsRemoteEmma(game, item.PlayerId)) {
                            if (item.PlayerId == _actor) CloseRemote("选牌完成");
                            HandleGiftResult(game, item);
                        }
                        break;
                    case Kind.Start:
                        _pendingSelections.Remove(item.PlayerId);
                        if (item.PlayerId == _actor) {
                            if (IsReplay(game)) _expires = DateTime.UtcNow + ReplayDisplayHold;
                            else CloseRemote("该玩家开始行动（1026）");
                        }
                        break;
                }
            }
        }

        private void HandleRawSelection(GameLogicManager game, RoomInfo room, Observation item) {
            // RawAction 来自 1002 原始动作流，SDK 不提供 NotBro 字段。
            // 已通过双客户端测试确认该 5403 载荷包含对方选牌窗口的真实候选牌，
            // 因此仅对远端 308 号角色解析出的完整候选列表创建只读展示。
            if (item.Sn <= 0) {
                SdkLog.Warn(Tag, "5403 操作序号无效，无法关联选牌窗口：sn=" + item.Sn);
                return;
            }
            if (_seenSelections.Contains(item.Sn)) {
                SdkLog.Info(Tag, "5403 已处理过，忽略重复 RawAction：sn=" + item.Sn);
                return;
            }
            if (!IsReplay(game) && game.account?.IsSelf(item.PlayerId) == true) {
                HandleOwnSelection(game, room, item.PlayerId, item.Sn, item.RawData);
                CloseRemote("本人开始选牌");
                SdkLog.Info(Tag, "5403 属于本人，继续使用原版选牌窗口。sn=" + item.Sn);
                return;
            }
            if (!IsRemoteEmma(game, item.PlayerId)) {
                var remotePlayer = game.battle?.GetPlayerDataById(item.PlayerId)?.player;
                if (remotePlayer?.Hero == null)
                    SdkLog.Info(Tag, "5403 的玩家角色信息尚未就绪，暂不显示。player=" + item.PlayerId + "，sn=" + item.Sn);
                else
                    SdkLog.Info(Tag, "5403 不属于 308 号角色，忽略。player=" + item.PlayerId + "，sn=" + item.Sn);
                return;
            }
            InvalidateConflictingSelection(item.PlayerId, item.Sn);
            if (room._finishSn.Contains(item.Sn) && !IsReplay(game)) {
                SdkLog.Info(Tag, "5403 已完成，不再显示：sn=" + item.Sn);
                _seenSelections.Add(item.Sn);
                return;
            }
            if (item.DataLength == 0) {
                SdkLog.Info(Tag, "5403 SDK 数据为空：没有候选载荷。sn=" + item.Sn);
                return;
            }
            if (item.RawData == null) {
                SdkLog.Warn(Tag, "5403 SDK 数据未复制（类型不支持或超过诊断大小上限）：sn=" + item.Sn + "，bytes=" + item.DataLength);
                return;
            }
            try {
                var payload = ByteBuf.ReadObject<SelectCardC2S>(item.RawData);
                if (payload == null) {
                    SdkLog.Warn(Tag, "5403 SDK 数据解析未返回对象：sn=" + item.Sn);
                    return;
                }
                int count = payload.CardIds.Count;
                int positive = 0;
                int recognized = 0;
                foreach (int id in payload.CardIds) {
                    if (id <= 0) continue;
                    positive++;
                    try { if (id.GetCardConfigure() != null) recognized++; }
                    catch (Exception) { }
                }
                SdkLog.Info(Tag, "5403 SDK 解析成功：sn=" + item.Sn + "，候选数量=" + count +
                    "，正数牌号数量=" + positive + "，已识别牌号数量=" + recognized + "，非正数条目=" + (count - positive));
                if (count == 0) {
                    SdkLog.Info(Tag, "5403 候选列表为空，不创建窗口。sn=" + item.Sn);
                    _seenSelections.Add(item.Sn);
                    return;
                }
                if (payload.SkillId != 0 && payload.SkillId != ActiveSkillId) {
                    SdkLog.Info(Tag, "5403 不属于樱羽艾玛主动技能：skill=" + payload.SkillId + "，sn=" + item.Sn);
                    _seenSelections.Add(item.Sn);
                    return;
                }
                LogCandidateNames(payload, item.Sn, "已确认的远端");
                var ids = new int[count];
                for (int i = 0; i < count; i++) {
                    ids[i] = payload.CardIds[i];
                    if (ids[i] <= 0 || ids[i].GetCardConfigure() == null) {
                        SdkLog.Warn(Tag, "5403 候选列表包含无法显示的牌号，保留原版行为：sn=" + item.Sn + "，index=" + i + "，id=" + ids[i]);
                        return;
                    }
                }

                _seenSelections.Add(item.Sn);
                CloseRemote("新选牌动作");
                _actor = item.PlayerId;
                _sn = item.Sn;
                _targetId = payload.TargetPlayerId;
                _cards = ids;
                RememberSelection(item.PlayerId, item.Sn, payload.TargetPlayerId, ids);
                _readyUntil = DateTime.UtcNow + ReadyTimeout;
                _expires = DateTime.UtcNow + WindowLifetime;
                _presented = false;
                SdkLog.Info(Tag, "5403 远端候选数据已确认，准备显示只读窗口：sn=" + item.Sn +
                    "，player=" + item.PlayerId + "，skill=" + payload.SkillId + "，cards=" + ids.Length);
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "5403 SDK 解析失败：sn=" + item.Sn + "，" + ex.GetType().Name + "：" + ex.Message);
            }
        }

        // 本人选牌的 5403 已携带服务器确认的收牌对象，不必在选择目标之前猜测。
        // 两种观察入口共用 Sn 去重；准备发牌和候选牌快捷短语分别受配置控制。
        private void HandleOwnSelection(GameLogicManager game, RoomInfo room, long playerId, long sn, byte[]? data) {
            if (sn <= 0 || _seenSelections.Contains(sn) || game.account?.IsSelf(playerId) != true) return;
            if (room._finishSn.Contains(sn)) { _seenSelections.Add(sn); return; }
            var self = game.battle?.GetPlayerDataById(playerId);
            if (self?.player?.Hero?.HeroId != HeroId || self.characterType != CharacterType.Hero) {
                _seenSelections.Add(sn);
                return;
            }
            if (data == null || data.Length == 0) return; // 后续可能带来完整载荷
            try {
                var payload = ByteBuf.ReadObject<SelectCardC2S>(data);
                if (payload == null) return;
                _skillDiagnostics.NoteCandidate(sn, payload);
                LogCandidateNames(payload, sn, "本人测试");
                if (payload.SkillId != 0 && payload.SkillId != ActiveSkillId) {
                    _seenSelections.Add(sn);
                    return;
                }
                if (payload.TargetPlayerId == 0 || payload.CardIds.Count == 0) return;
                // 消费动作后才调用聊天；冷却阻止或发生异常时也不自动重发。
                _seenSelections.Add(sn);
                if (!_announcePrepareGift && !_announceCandidates) return;
                if (game.battle == null || !game.battle.clientFinishReady || game.communicate == null ||
                    game.replay?.Session?.IsReplay == true || game.watch?.PlayerIsWatcher() == true ||
                    !NetManager.hasInstance) return;
                if (!IsTeammateRecipient(game, payload.TargetPlayerId)) return;

                // 优先发送候选牌信息；使用原版 BattleCardMessage/ChatMapMarkers 标记通道。
                if (_announceCandidates) TryAnnounceCandidateCards(game, self, payload, sn);
                if (_announcePrepareGift) TrySendPrepareGift(game, self, payload, sn);
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "本人选牌或发牌提示处理失败：" + ex.GetType().Name + "：" + ex.Message);
            }
        }

        private void TryAnnounceCandidateCards(GameLogicManager game, BattlePlayerData self,
            SelectCardC2S payload, long sn) {
            if (game.communicate == null || !NetManager.hasInstance ||
                NetManager.inst.RPC?.ChatMapMarkersC2S == null) {
                SdkLog.Warn(Tag, "原版候选牌标记聊天不可用，已跳过：sn=" + sn);
                return;
            }

            // 只统计本次 5403 的候选牌，绝不叠加自己手牌容器中的数量。
            var order = new List<int>();
            var counts = new Dictionary<int, int>();
            foreach (int cardId in payload.CardIds) {
                if (cardId <= 0) continue;
                if (!counts.ContainsKey(cardId)) {
                    counts[cardId] = 0;
                    order.Add(cardId);
                }
                counts[cardId]++;
            }
            if (order.Count == 0) return;

            int sent = 0;
            foreach (int cardId in order) {
                int cardCount = counts[cardId];
                try {
                    var message = new BattleCardMessage(self, cardId, cardCount);
                    if (string.IsNullOrEmpty(message.shortInfo) || string.IsNullOrEmpty(message.SendMsg)) continue;
                    // 原版按数量选择 40018（单张）/40019（有多张相同）快捷短语。
                    int markId = BattleCardMessage.GetMarkIdByCardCount(cardCount);
                    if (!StaticConfigure.Chat.MarkDict.ContainsKey(markId)) {
                        SdkLog.Warn(Tag, "原版候选牌短语 " + markId + " 不可用，已跳过该组：card=" + cardId);
                        continue;
                    }
                    // 候选牌可能有 3 个不同牌名；绕过客户端聊天 CD，保证整组一次送达。
                    game.communicate.RequestSendMessageC2S(message, markId, CD_CHECK: false);
                    sent++;
                } catch (Exception ex) {
                    SdkLog.Warn(Tag, "候选牌快捷短语构建失败：card=" + cardId + "，count=" + cardCount +
                        "：" + ex.Message);
                }
            }
            SdkLog.Info(Tag, "候选牌快捷短语已发送 " + sent + "/" + order.Count + " 组：sn=" + sn +
                "，候选 " + payload.CardIds.Count + " 张，目标=" + payload.TargetPlayerId +
                "（仅统计候选牌，不叠加自己手牌）。" );
        }

        private void TrySendPrepareGift(GameLogicManager game, BattlePlayerData self,
            SelectCardC2S payload, long sn) {
            if (game.communicate == null || !NetManager.hasInstance ||
                NetManager.inst.RPC?.PlayerChatC2S == null) return;
            if (!StaticConfigure.Chat.MarkDict.ContainsKey(PrepareGiftMarkId)) {
                SdkLog.Warn(Tag, "原版准备发牌短语 40020 不可用，已跳过。");
                return;
            }
            var receivers = new List<long>();
            foreach (var teammate in game.battle.PlayerDatas) {
                if (teammate?.player == null || teammate.characterType != CharacterType.Hero ||
                    teammate.player.Id == self.player.Id || teammate.player.TeamId != self.player.TeamId ||
                    teammate.player.OffLine || teammate.player.IsBot) continue;
                if (!receivers.Contains(teammate.player.Id)) receivers.Add(teammate.player.Id);
            }
            if (receivers.Count == 0) return;
            var message = new BattlePlayerMarkMessage(self, payload.TargetPlayerId, PrepareGiftMarkId);
            if (string.IsNullOrEmpty(message.shortInfo) || string.IsNullOrEmpty(message.SendMsg)) return;
            // 原版定向聊天入口：仅指定同队真人玩家；保留默认 CD_CHECK，不绕过聊天限制。
            game.communicate.RequestPlayerChatC2S(message, receivers);
            SdkLog.Info(Tag, "准备发牌短语 40020 已交给原版队伍聊天接口：sn=" + sn +
                "，target=" + payload.TargetPlayerId + "，接收人数=" + receivers.Count + "（是否发送由原版冷却决定）。");
        }

        private static void LogCandidateNames(SelectCardC2S payload, long sn, string source) {
            // 保持原版候选顺序和重复项。禁止猜测未知牌号，名字加载失败时保留已知 ID。
            SdkLog.Info(Tag, "5403 " + source + "候选列表：sn=" + sn + "，skill=" + payload.SkillId +
                "，共 " + payload.CardIds.Count + " 张。" );
            for (int i = 0; i < payload.CardIds.Count; i++) {
                int id = payload.CardIds[i];
                if (id <= 0) {
                    SdkLog.Info(Tag, "  [" + (i + 1) + "] 未公开或无效牌号");
                    continue;
                }
                string name = "名称未就绪";
                try { name = id.GetCardConfigure()?.NameID.GetLocal(UIStringType.Card) ?? name; }
                catch (Exception) { }
                SdkLog.Info(Tag, "  [" + (i + 1) + "] id=" + id + "，" + name);
            }
        }

        private void HandleBatch(GameLogicManager game, RoomInfo room, List<ActionSnapshot> actions) {
            bool replay = IsReplay(game);
            long previousActor = _actor;
            bool closePrevious = false;
            foreach (var action in actions) {
                if ((action.NotBro && !replay) || action.Sn <= 0 || !_seenActions.Add(action.Sn)) continue;
                _seenActionOrder.Enqueue(action.Sn);
                if (_seenActionOrder.Count > 512) _seenActions.Remove(_seenActionOrder.Dequeue());
                if (previousActor != 0 && action.PlayerId == previousActor && action.Id != SelectCardActionId)
                    closePrevious = true;
            }
            if (closePrevious) {
                if (replay) _expires = DateTime.UtcNow + ReplayDisplayHold;
                else CloseRemote("该玩家收到下一条动作");
            }

            foreach (var action in actions) {
                if (action.Id != SelectCardActionId || _seenSelections.Contains(action.Sn)) continue;
                SdkLog.Info(Tag, "收到 5403：sn=" + action.Sn + "，player=" + action.PlayerId +
                    "，NotBro=" + action.NotBro + "，bytes=" + action.DataLength + (replay ? "（回放）" : ""));
                _recentSelection[action.PlayerId] = DateTime.UtcNow;
                _skillPending.Remove(action.PlayerId);
                if (action.Sn <= 0) continue;

                if (!IsRemoteEmma(game, action.PlayerId)) {
                    if (!replay && game.account?.IsSelf(action.PlayerId) == true) {
                        HandleOwnSelection(game, room, action.PlayerId, action.Sn, action.Data);
                        CloseRemote("本人开始选牌");
                        continue;
                    }
                    if (game.battle?.GetPlayerDataById(action.PlayerId)?.player?.Hero == null) {
                        SdkLog.Info(Tag, "5403 的玩家信息未就绪；等待后续动作。" );
                        continue;
                    }
                    _seenSelections.Add(action.Sn);
                    continue;
                }

                InvalidateConflictingSelection(action.PlayerId, action.Sn);
                if (action.NotBro && !replay) {
                    // 不消费 Sn，让同一动作由不提供 NotBro 字段的 RawAction 补充路径处理。
                    SdkLog.Info(Tag, "5403 标记为 NotBro；等待 RawAction 的远端候选数据。" );
                    continue;
                }
                if (room._finishSn.Contains(action.Sn) && !replay) {
                    SdkLog.Info(Tag, "5403 已完成，不重新打开。" );
                    _seenSelections.Add(action.Sn);
                    continue;
                }
                if (action.Data == null || action.Data.Length == 0) {
                    SdkLog.Info(Tag, "5403 未附带候选数据；保留原版。" );
                    continue;
                }
                try {
                    var payload = ByteBuf.ReadObject<SelectCardC2S>(action.Data);
                    if (payload == null || payload.CardIds.Count == 0) {
                        SdkLog.Info(Tag, "5403 候选列表为空；保留原版。" );
                        continue;
                    }
                    if (payload.SkillId != 0 && payload.SkillId != ActiveSkillId) {
                        SdkLog.Info(Tag, "5403 属于其他技能：" + payload.SkillId);
                        _seenSelections.Add(action.Sn);
                        continue;
                    }
                    LogCandidateNames(payload, action.Sn, replay ? "回放中的" : "已确认广播");
                    var ids = new int[payload.CardIds.Count];
                    bool complete = true;
                    for (int i = 0; i < ids.Length; i++) {
                        ids[i] = payload.CardIds[i];
                        if (ids[i] <= 0 || ids[i].GetCardConfigure() == null) complete = false;
                    }
                    if (!complete) {
                        SdkLog.Info(Tag, "5403 含未知或掩码牌号；不推测候选牌。" );
                        continue;
                    }
                    _seenSelections.Add(action.Sn);
                    CloseRemote("新选牌动作");
                    _actor = action.PlayerId;
                    _sn = action.Sn;
                    _targetId = payload.TargetPlayerId;
                    _cards = ids;
                    RememberSelection(action.PlayerId, action.Sn, payload.TargetPlayerId, ids);
                    _readyUntil = DateTime.UtcNow + ReadyTimeout;
                    _expires = DateTime.UtcNow + WindowLifetime;
                    _presented = false;
                    SdkLog.Info(Tag, (replay ? "回放" : "远端") + " 5403 候选数据有效，共 " + ids.Length + " 张，准备显示只读界面。" );
                } catch (Exception ex) {
                    SdkLog.Warn(Tag, "5403 解析失败：" + ex.GetType().Name + "：" + ex.Message);
                }
            }
        }

        private void InvalidateConflictingSelection(long actor, long sn) {
            if (_pendingSelections.TryGetValue(actor, out var old) && old.Sn != sn)
                old.Ambiguous = true;
        }

        private void RememberSelection(long actor, long sn, long targetId, int[] cards) {
            var now = DateTime.UtcNow;
            bool ambiguous = _pendingSelections.TryGetValue(actor, out var old) && old.Expires > now && old.Sn != sn;
            _pendingSelections[actor] = new PendingSelection {
                Sn = sn, TargetId = targetId, Cards = (int[])cards.Clone(),
                Expires = now + ReceiptLifetime, Ambiguous = ambiguous
            };
            SdkLog.Info(Tag, "5403 选牌目标：sn=" + sn + "，player=" + actor + "，target=" + targetId +
                (ambiguous ? "；存在未完成的旧选牌，发牌提示将跳过。" : targetId == 0 ? "；目标未提供。" : "。"));
        }

        private void HandleGiftResult(GameLogicManager game, Observation item) {
            SdkLog.Info(Tag, "收到 5404 选牌完成：player=" + item.PlayerId + "，cardId=" + item.CardId);
            if (!_pendingSelections.TryGetValue(item.PlayerId, out var selection)) {
                SdkLog.Info(Tag, "5404 无可关联的 5403，跳过发牌提示。");
                return;
            }
            // 5404 没有 Sn/TargetPlayerId，只能使用同一玩家最近一次未完成的选牌记录。
            // 消费记录，重复的成功回执不会重复显示；有歧义或牌号不匹配时不猜测。
            _pendingSelections.Remove(item.PlayerId);
            if (selection.Ambiguous || DateTime.UtcNow >= selection.Expires || selection.TargetId == 0 ||
                item.CardId <= 0 || Array.IndexOf(selection.Cards, item.CardId) < 0) {
                SdkLog.Info(Tag, "5404 无法确认收牌目标或所选牌（超时、关联冲突或牌号不匹配），不显示提示：sn=" + selection.Sn);
                return;
            }
            var card = item.CardId.GetCardConfigure();
            if (card == null) return;
            SdkLog.Info(Tag, "5404 已确认选牌：sn=" + selection.Sn + "，target=" + selection.TargetId +
                "，cardId=" + item.CardId + "，" + card.NameID.GetLocal(UIStringType.Card));
            if (game.account?.IsSelf(selection.TargetId) == true) {
                SdkLog.Info(Tag, "收牌者为本人，不显示本地发牌提示。");
                return;
            }
            if (!IsTeammateRecipient(game, selection.TargetId)) {
                SdkLog.Info(Tag, "收牌者并非本机队友或玩家信息未就绪，不显示本地发牌提示。");
                return;
            }
            _giftNotices.Enqueue(new GiftNotice {
                Actor = item.PlayerId, Sn = selection.Sn, TargetId = selection.TargetId, CardId = item.CardId,
                Expires = DateTime.UtcNow.AddSeconds(5)
            });
        }

        private static bool IsTeammateRecipient(GameLogicManager game, long targetId) {
            if (game.account == null || targetId == 0 || game.account.IsSelf(targetId)) return false;
            var self = game.battle?.GetPlayerDataById(game.account.GetPlayerID());
            var target = game.battle?.GetPlayerDataById(targetId);
            return self?.player != null && target?.player != null && target.characterType == CharacterType.Hero &&
                self.player.TeamId == target.player.TeamId;
        }

        private void ExpirePendingSelections(DateTime now) {
            if (_pendingSelections.Count == 0) return;
            var expired = new List<long>();
            foreach (var pair in _pendingSelections)
                if (now >= pair.Value.Expires) expired.Add(pair.Key);
            foreach (long actor in expired) _pendingSelections.Remove(actor);
        }

        private void ShowGiftNotices(GameLogicManager game, DateTime now) {
            if (IsReplay(game)) { _giftNotices.Clear(); return; }
            while (_giftNotices.Count > 0) {
                var notice = _giftNotices.Peek();
                if (now >= notice.Expires) {
                    _giftNotices.Dequeue();
                    SdkLog.Info(Tag, "右侧快捷短语界面未就绪，跳过超时发牌提示：sn=" + notice.Sn);
                    continue;
                }
                if (!UIManager.hasInstance || !game.battle.clientFinishReady || game.communicate == null ||
                    !UIManager.inst.ExpressionList.isShowing ||
                    !(UIManager.inst.ExpressionList.contentPane is UIExpressionListWindow)) return;
                _giftNotices.Dequeue();
                if (!IsTeammateRecipient(game, notice.TargetId)) continue;
                var sender = game.battle.GetPlayerDataById(notice.Actor);
                var target = game.battle.GetPlayerDataById(notice.TargetId);
                string? targetName = EmmaSelectionText.CharacterName(target);
                var card = notice.CardId.GetCardConfigure();
                string? cardName = card?.NameID.GetLocal(UIStringType.Card);
                if (sender == null || target == null || card == null || !IsRemoteEmma(game, notice.Actor) || string.IsNullOrWhiteSpace(targetName) ||
                    string.IsNullOrWhiteSpace(cardName)) {
                    SdkLog.Info(Tag, "发牌提示缺少角色或卡牌名称，不显示：sn=" + notice.Sn);
                    continue;
                }
                try {
                    // 普通 SHORTINFO 使用白色背景；仅派发本地信号。
                    // 不调用 RequestPlayerChatC2S/RequestSendMessageC2S，不消耗聊天冷却，也不向服务器发包。
                    game.communicate.Signal.battleMessage.Dispatch(new EmmaGiftMessage(sender,
                        EmmaSelectionText.Gift(sender, target, cardName!, card.CardType)));
                    SdkLog.Info(Tag, "已显示本地发牌提示：sn=" + notice.Sn + "，target=" + notice.TargetId +
                        "，cardId=" + notice.CardId);
                } catch (Exception ex) {
                    SdkLog.Warn(Tag, "本地发牌提示显示失败：" + ex.Message);
                }
            }
        }

        private static bool IsRemoteEmma(GameLogicManager game, long playerId) {
            if (playerId == 0) return false;
            if (!IsReplay(game) && (game.account == null || game.account.IsSelf(playerId))) return false;
            var player = game.battle?.GetPlayerDataById(playerId)?.player;
            return player?.Hero?.HeroId == HeroId;
        }

        private static bool IsMarkModeActive() {
            try { return BattleSceneController.inst?.MarkManager?.IsActive == true; }
            catch (Exception) { return false; }
        }

        private void CheckSkillDiagnostics(DateTime now) {
            if (_skillPending.Count == 0) return;
            var done = new List<long>();
            foreach (var pair in _skillPending) {
                if (now < pair.Value) continue;
                SdkLog.Warn(Tag, "收到 30802 技能广播后 2 秒内未观察到该玩家的 5403：player=" + pair.Key +
                    "。可能未向本机发送，或 1002 观察未生效；不会构造虚假候选牌。" );
                done.Add(pair.Key);
            }
            foreach (long player in done) _skillPending.Remove(player);
        }

        private void UpdateWindow(GameLogicManager game, RoomInfo room, DateTime now) {
            if (_actor == 0 || _cards == null) return;
            if (now >= _expires) { CloseRemote("30 秒保护超时"); return; }
            if (room._finishSn.Contains(_sn)) { CloseRemote("动作已完成"); return; }
            if (!IsRemoteEmma(game, _actor)) { CloseRemote("角色或玩家状态变化"); return; }
            if (UIManager.hasInstance) {
                // 不读取 loseCard 属性（它会懒创建共享窗口），也不修改本人的原版窗口。
                foreach (var window in UIManager.inst.propUpWindows) {
                    if (window is LoseCardWindow && window.isShowing) {
                        CloseRemote("本人原版选牌或弃牌窗口已打开"); return;
                    }
                }
            }
            if (!_presented) {
                // 只读展示不依赖本机手牌/玩家数据；只等待 UI 根节点与战斗客户端初始化完成。
                if (!UIManager.hasInstance || !game.battle.clientFinishReady) {
                    if (!_readyWaitLogged) {
                        _readyWaitLogged = true;
                        SdkLog.Info(Tag, "候选牌已收到，等待界面就绪：UIManager=" + UIManager.hasInstance +
                            "，clientFinishReady=" + game.battle.clientFinishReady + "，sn=" + _sn);
                    }
                    if (now >= _readyUntil) CloseRemote("界面未就绪（8 秒超时）");
                    return;
                }
                SdkLog.Info(Tag, "准备创建只读窗口：sn=" + _sn + "，候选数量=" + _cards.Length);
                var actor = game.battle.GetPlayerDataById(_actor);
                var target = _targetId == 0 ? null : game.battle.GetPlayerDataById(_targetId);
                if (!_view.Show(_cards, EmmaSelectionText.Title(actor, target))) {
                    if (!_readyWaitLogged) {
                        _readyWaitLogged = true;
                        SdkLog.Warn(Tag, "只读窗口创建失败，将继续重试：sn=" + _sn);
                    }
                    if (now >= _readyUntil) CloseRemote("只读窗口创建失败");
                    return;
                }
                _readyWaitLogged = false;
                _presented = true;
                SdkLog.Info(Tag, "已显示独立只读选牌窗口：sn=" + _sn + "，player=" + _actor);
            }
        }

        private void CloseRemote(string reason) {
            long sn = _sn;
            _actor = _sn = _targetId = 0;
            _cards = null;
            _presented = false;
            _readyWaitLogged = false;
            _view.Close();
            if (sn != 0) SdkLog.Info(Tag, "已关闭只读选牌：sn=" + sn + "，原因=" + reason);
        }
    }
}
