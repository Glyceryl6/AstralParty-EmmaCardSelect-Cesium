using System;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.Mods;
using EmmaCardSelect.Features;
using UnityEngine.SceneManagement;

namespace EmmaCardSelect {
    public sealed class EmmaCardSelectMod : ModBase {
        private const string AnnounceKey = "chat.announce_prepare_gift";
        private const string AnnounceCandidatesKey = "chat.announce_candidates";
        private const string MarkRemoteCandidatesKey = "chat.mark_remote_candidates";
        private const string ConfirmSkillKey = "skill.confirm_before_release";
        private const string SkillDiagnosticsKey = "debug.skill_rpc_diagnostics";
        private EmmaCardSelectService? _service;
        private ModConfig? _config;

        public override string Name => "EmmaCardSelect";
        public override string Version => "1.4.1";
        public override string Author => "Glyceryl6";
        public override string Description =>
            "显示樱羽艾玛的选牌对象和候选牌，支持自己/队友候选牌标记、发牌提示与候选牌快捷短语，支持技能发动确认。";

        public override void OnInitialize() {
            _service = new EmmaCardSelectService();
            try {
                _config = Config ?? ModConfig.ForModId(Name);
                _config.SetDefault(AnnounceKey, false, ConfigDoc.Of(
                    "自己使用樱羽艾玛主动技能选定队友后，自动向队伍发送‘准备给某角色发牌’（默认关闭）",
                    "自己使用櫻羽艾瑪主動技能選定隊友後，自動向隊伍傳送「準備給某角色發牌」（預設關閉）",
                    "Automatically tell teammates who you plan to give a card to when playing Emma (off by default)"));
                _config.SetDefault(AnnounceCandidatesKey, false, ConfigDoc.Of(
                    "自己使用樱羽艾玛主动技能选定队友后，用原版标记短语向队友发送本次候选牌及数量；只统计候选牌，不叠加已有手牌（默认关闭）",
                    "自己使用櫻羽艾瑪主動技能選定隊友後，用原版標記短語向隊友傳送本次候選牌及數量；只統計候選牌，不疊加已有手牌（預設關閉）",
                    "When playing Emma and targeting a teammate, announce the current candidate cards and counts via the original mark phrases; candidate-only counts, never added to your existing hand (off by default)"));
                _config.SetDefault(MarkRemoteCandidatesKey, false, ConfigDoc.Of(
                    "测试：允许在队友的只读选牌界面上，用原版标记模式指向候选牌并发送快捷短语；发送者仍是本机玩家，由服务器决定是否接受（默认关闭）",
                    "測試：允許在隊友的唯讀選牌介面上，用原版標記模式指向候選牌並傳送快捷短語；傳送者仍是本機玩家，由伺服器決定是否接受（預設關閉）",
                    "Test: allow marking candidate cards on a teammate's read-only selection screen to send mark phrases as the local player; server decides whether to accept (off by default)"));
                _config.SetDefault(ConfirmSkillKey, true, ConfigDoc.Of(
                    "自己使用艾玛的可能性技能时，选择收牌角色后弹出确认（默认开启）",
                    "自己使用艾瑪的可能性技能時，選擇收牌角色後彈出確認（預設開啟）",
                    "Confirm before releasing Emma's skill after choosing the recipient (on by default)"));
                _config.SetDefault(SkillDiagnosticsKey, false, ConfigDoc.Of(
                    "测试：点击艾玛技能后显示测试入口，记录技能和选牌请求及错误码；无目标测试仅限单人/机器人房间，需再次确认（默认关闭）",
                    "測試：點擊艾瑪技能後顯示測試入口，記錄技能和選牌請求及錯誤碼；無目標測試僅限單人/機器人房間，需再次確認（預設關閉）",
                    "Test: show a test menu when using Emma, log responses; targetless test requires explicit confirmation and a solo/bot room (off by default)"));
                _config.SaveIfDirty();
                ReloadConfiguration();
            } catch (Exception ex) {
                SdkLog.Warn(Name, "配置初始化失败，自动发送准备发牌/候选牌短语保持关闭：" + ex.Message);
            }
        }

        private void ReloadConfiguration() => _service?.Configure(
            _config?.GetBool(AnnounceKey, false) ?? false,
            _config?.GetBool(AnnounceCandidatesKey, false) ?? false,
            _config?.GetBool(MarkRemoteCandidatesKey, false) ?? false,
            _config?.GetBool(ConfirmSkillKey, true) ?? true,
            _config?.GetBool(SkillDiagnosticsKey, false) ?? false);

        public override void OnConfigChanged() => ReloadConfiguration();

        public override void OnUpdate() => _service?.Tick();

        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => _service?.Reset();

        public override void OnSceneUnloaded(Scene scene) => _service?.Reset();

        public override void OnUnload() {
            _service?.Dispose();
            _service = null;
            _config = null;
        }
    }
}
