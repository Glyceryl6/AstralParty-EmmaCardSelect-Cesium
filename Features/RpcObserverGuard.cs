using System;
using CesiumLoader.SDK.Logging;

namespace EmmaCardSelect.Features {
    /// <summary>每个 RPC 槽位独立维护，未知回调链只观察、不反复追加。</summary>
    internal sealed class RpcObserverGuard {
        private const int MaxInstallsPerGeneration = 4;
        private Delegate? _original;
        private Delegate? _wrapper;
        private Lease? _lease;
        private bool _restored;
        private int _generation = -1;
        private int _installs;
        private bool _conflictLogged;
        private bool _limitLogged;

        // 安装与解除只在主线程；回调可能在网络线程，读取一次代数后再入队。
        internal sealed class Lease {
            private volatile int _generation;
            internal Lease(int generation) { _generation = generation; }
            internal int Generation => _generation;
            internal void Activate(int generation) { _generation = generation; }
            internal void Deactivate() { _generation = -1; }
        }

        internal static bool Same(Delegate? left, Delegate? right) {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;
            try { return left.Equals(right); }
            catch (Exception) { return false; }
        }

        // 游戏 Connect() 会重新绑定单个原版实例方法。只对可确认的原版回调恢复观察；
        // 不拆解第三方闭包，不把“当前不是自己的包装”当作“自己的包装不存在”。
        private static bool IsGameCallback(Delegate current, object? owner, string methodName) {
            if (owner == null) return false;
            try {
                return ReferenceEquals(current.Target, owner) && current.GetInvocationList().Length == 1 &&
                    string.Equals(current.Method.Name, methodName, StringComparison.Ordinal);
            } catch (Exception) {
                // HybridCLR 中若无法读取委托元数据，保守跳过，避免猜测回调归属。
                return false;
            }
        }

        internal Lease? TryPrepare(Delegate? current, object? owner, string nativeMethod, int generation, string protocol) {
            if (_generation != generation) {
                _generation = generation;
                _installs = 0;
                _conflictLogged = _limitLogged = false;
            }
            if (current == null) return null;
            if (_wrapper != null && Same(current, _wrapper)) {
                // 其他观察方撤下外层后，已有包装重新出现；直接复用，不再嵌套。
                _lease?.Activate(generation);
                return null;
            }
            if (_wrapper != null && !(_restored && Same(current, _original)) &&
                !IsGameCallback(current, owner, nativeMethod)) {
                _restored = false;
                if (_conflictLogged) return null;
                _conflictLogged = true;
                SdkLog.Warn("EmmaCardSelect", protocol + " 回调已由其他观察方接管或无法确认归属；保留现有处理，不再重复安装。");
                // 若外层仍转发到我们的包装，本局已有观察继续有效；否则等待原版回调恢复。
                return null;
            }

            if (_installs < MaxInstallsPerGeneration) return new Lease(generation);
            if (_limitLogged) return null;
            _limitLogged = true;
            SdkLog.Warn("EmmaCardSelect", protocol + " 本次对局的观察安装次数已达上限，暂停重新安装。");
            return null;
        }

        internal void RecordInstall(Delegate original, Delegate wrapper, Lease lease) {
            _lease?.Deactivate();
            _original = original;
            _wrapper = wrapper;
            _lease = lease;
            _restored = false;
            _installs++;
        }

        internal bool TryDetach(Delegate? current, out Delegate? original) {
            _lease?.Deactivate();
            original = null;
            if (_wrapper != null && _original != null && Same(current, _wrapper)) {
                original = _original;
                _restored = true;
                return true;
            }
            if (!_restored || !Same(current, _original)) _restored = false;
            // 不能确认自己处于最外层时不写回，且保留记录跨场景，避免再次套住旧包装。
            return false;
        }

        // 只有 RPC 对象真正更换或服务卸载才忘记旧记录；旧包装即使仍被调用也只转发。
        internal void Forget() {
            _lease?.Deactivate();
            _lease = null;
            _original = _wrapper = null;
            _restored = false;
            _generation = -1;
            _installs = 0;
            _conflictLogged = _limitLogged = false;
        }
    }
}
