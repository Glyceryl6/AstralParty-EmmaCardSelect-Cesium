#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Gameplay;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.Runtime;
using Core.Scene;
using Cysharp.Threading.Tasks;
using GameLogic;
using Google.Protobuf;
using UI;
using GameSceneManager = Core.Scene.SceneManager;

namespace EmmaCardSelect.Features {
    /// <summary>
    /// 原版 ActionListener 只在 action.PlayerId 是自己时调用
    /// LoseCardWindow.ShowSelectCard（动作 5403，樱羽艾玛的主动技能）。
    /// 这里监听原始动作流，在非本人施放时以只读方式补上窗口。
    /// </summary>
    internal sealed class EmmaCardSelectService : IDisposable {
        private const int SelectCardActionId = 5403;
        private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan WindowLifetime = TimeSpan.FromSeconds(30);

        private readonly HashSet<long> _seen = new HashSet<long>();
        private bool _subscribed;
        private bool _remoteOpen;
        private long _remoteSn;
        private long _remoteActorId;
        private DateTime _remoteExpire;
        private DateTime _remoteGraceUntil;
        private int _generation;

        internal EmmaCardSelectService() {
            Subscribe();
        }

        private void Subscribe() {
            if (_subscribed) return;
            GameEvents.RawAction += OnRawAction;
            _subscribed = true;
            try {
                GameEvents.StartAutoHook();
            } catch (Exception ex) {
                SdkLog.Warn("EmmaCardSelect", "订阅动作事件失败：" + ex.Message);
            }
        }

        internal void Reset() {
            _generation++;
            _seen.Clear();
            CloseRemote();
        }

        public void Dispose() {
            _generation++;
            if (_subscribed) {
                GameEvents.RawAction -= OnRawAction;
                _subscribed = false;
            }
            CloseRemote();
            _seen.Clear();
        }

        internal void Tick() {
            if (!_remoteOpen) return;
            if (DateTime.UtcNow >= _remoteExpire) {
                CloseRemote();
                return;
            }
            try {
                if (GameLogicManager.hasInstance) {
                    RoomInfo? room = GameLogicManager.inst.room?.curRoomInfo;
                    if (room?._finishSn != null && room._finishSn.Contains(_remoteSn)) {
                        // 施放者已提交选择，动作被游戏标记为完成。
                        CloseRemote();
                        return;
                    }
                }
            } catch (Exception) { /* 房间切换中。 */ }
            if (!UIManager.hasInstance || !UIManager.inst.loseCard.isShowing) {
                CloseRemote();
            }
        }

        // RawAction 在网络线程触发；窗口操作必须回到主线程。
        private void OnRawAction(RawActionEvent evt) {
            if (evt == null) return;
            int id = evt.Id;
            long sn = evt.Sn;
            long playerId = evt.PlayerId;
            byte[]? data = evt.Data;
            try {
                MainThread.Run(() => HandleAction(id, sn, playerId, data));
            } catch (Exception) { /* SDK 回调不能影响游戏。 */ }
        }

        private void HandleAction(int id, long sn, long playerId, byte[]? data) {
            try {
                if (!GameLogicManager.hasInstance || !UIManager.hasInstance) return;
                if (GameSceneManager.hasInstance &&
                    GameSceneManager.inst.currentType.Value != SceneType.Battle) return;
                GameLogicManager game = GameLogicManager.inst;
                if (game.room?.curRoomInfo == null ||
                    game.room.curRoomInfo.State != party.model.Room.Types.State.Running) return;
                if (id == SelectCardActionId) {
                    if (sn <= 0 || !_seen.Add(sn)) return;
                    if (IsSelf(playerId)) {
                        // 本人的原生窗口即将打开；先恢复我们可能改过的控件状态。
                        CloseRemote();
                        return;
                    }
                    if (data == null || data.Length == 0) return;
                    ShowRemoteWindowAsync(sn, playerId, data, _generation);
                    return;
                }
                // 她开始执行别的动作时收起只读窗口，避免一直挡在界面上。
                // 留出极短宽限期，避免同一批动作中紧随 5403 的后续动作让窗口刚显示就被收回。
                if (_remoteOpen && playerId == _remoteActorId &&
                    DateTime.UtcNow >= _remoteGraceUntil) CloseRemote();
            } catch (Exception ex) {
                SdkLog.Warn("EmmaCardSelect", "处理选牌动作失败：" + ex.Message);
            }
        }

        private static bool IsSelf(long playerId) {
            try {
                GameLogicManager game = GameLogicManager.inst;
                BattlePlayerData? self = game.battle?.GetSelfPlayerData();
                if (self != null && self.player.Id == playerId) return true;
                return game.account.IsSelf(playerId);
            } catch (Exception) {
                return false;
            }
        }

        private async void ShowRemoteWindowAsync(long sn, long playerId, byte[] data, int generation) {
            try {
                DateTime deadline = DateTime.UtcNow + ReadyTimeout;
                while (generation == _generation && DateTime.UtcNow < deadline) {
                    if (!GameLogicManager.hasInstance || !UIManager.hasInstance) return;
                    BattleLogic? battle = GameLogicManager.inst.battle;
                    if (battle == null) return;
                    if (battle.clientFinishReady) break;
                    await UniTask.Yield();
                }
                if (generation != _generation) return;
                if (!GameLogicManager.hasInstance || !UIManager.hasInstance) return;
                GameLogicManager game = GameLogicManager.inst;
                if (IsSelf(playerId)) return;

                CloseRemote();
                var action = new party.model.Action {
                    Id = SelectCardActionId,
                    Sn = sn,
                    PlayerId = playerId,
                    Data = ByteString.CopyFrom(data, 0, data.Length),
                };
                LoseCardWindow window = UIManager.inst.loseCard;
                await window.ShowSelectCard(action);
                if (generation != _generation || !window.isShowing) {
                    try { window.HideSelectCard(); } catch (Exception) { }
                    return;
                }

                _remoteOpen = true;
                _remoteSn = sn;
                _remoteActorId = playerId;
                _remoteExpire = DateTime.UtcNow + WindowLifetime;
                _remoteGraceUntil = DateTime.UtcNow.AddSeconds(1);
                // ShowSelectCard 会注册超时自动提交；非本人客户端只查看，必须取消。
                try { OperationTimer.CancelOperatTimer(sn); }
                catch (Exception) { /* 计时器可能已被游戏清理。 */ }
                if (window.contentPane is UILoseCardWindow view) {
                    if (view.list_Card != null) view.list_Card.touchable = false;
                    if (view.btn_Select != null) {
                        view.btn_Select.touchable = false;
                        view.btn_Select.grayed = true;
                    }
                }
                SdkLog.Info("EmmaCardSelect", "已只读显示选牌窗口：sn=" + sn + "，player=" + playerId);
            } catch (Exception ex) {
                try { OperationTimer.CancelOperatTimer(sn); } catch (Exception) { }
                try {
                    if (UIManager.hasInstance) UIManager.inst.loseCard.HideSelectCard();
                } catch (Exception) { }
                SdkLog.Warn("EmmaCardSelect", "显示选牌窗口失败：" + ex.Message);
            }
        }

        private void CloseRemote() {
            bool open = _remoteOpen;
            _remoteOpen = false;
            _remoteSn = 0;
            _remoteActorId = 0;
            _remoteGraceUntil = DateTime.MinValue;
            if (!open || !UIManager.hasInstance) return;
            LoseCardWindow window = UIManager.inst.loseCard;
            try { window.HideSelectCard(); }
            catch (Exception) { /* 场景切换时窗口可能已被销毁。 */ }
            try {
                if (window.contentPane is UILoseCardWindow view) {
                    if (view.list_Card != null) view.list_Card.touchable = true;
                    if (view.btn_Select != null) {
                        view.btn_Select.touchable = true;
                        view.btn_Select.grayed = false;
                    }
                }
            } catch (Exception) { /* 控件已销毁。 */ }
        }
    }
}
