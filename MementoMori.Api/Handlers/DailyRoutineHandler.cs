using MementoMori.Api.Infrastructure;
using MementoMori.Api.Models;
using MementoMori.Api.Services;
using MementoMori.Api.Utils;
using MementoMori.Ortega.Share.Data.ApiInterface.BountyQuest;
using MementoMori.Ortega.Share.Data.BountyQuest;
using MementoMori.Ortega.Share.Enums;
using MementoMori.Ortega.Share.Extensions;

namespace MementoMori.Api.Handlers;

/// <summary>
/// Dedicated daily routine running tasks in order:
/// 1. Monthly / daily login bonus
/// 2. VIP daily reward
/// 3. Guild check-in
/// 4. Auto-battle rewards (1x)
/// 5. Friend points (send/claim all)
/// 6. Presents (claim all)
/// 7. High-speed battle (Monthly Boost + free)
/// 8. Boss quick battle (up to 3 remaining free times)
/// 9. Tower of Infinity (up to 3 remaining free times)
/// 10. Fountain of Prayer (prioritize Diamond & Witch Shards, refresh once if undispatched remain, dispatch all)
/// 11. Battle League (all 5 free attempts)
/// 12. Smelt all gears (D/C/B/A/S)
/// 13. Claim all mission & activity rewards
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class DailyRoutineHandler : IGameActionHandler
{
    private readonly ILogger<DailyRoutineHandler> _logger;
    private readonly JobLogger _jobLogger;
    private readonly IServiceProvider _serviceProvider;
    private readonly ActionExecutor _executor;
    private readonly PlayerSettingService _settingService;

    public string ActionName => Text.T("ActionDailyRoutine");

    public async Task ExecuteAsync(AccountContext context)
    {
        var userId = context.AccountInfo.UserId;
        await _jobLogger.LogAsync(userId, "Starting Daily Routine...");

        var autoJobConfig = await _settingService.GetAutoJobSettingsAsync(userId);
        var disabledActions = new HashSet<string>(autoJobConfig.DisabledDailyActions ?? new List<string>());

        var allHandlers = new List<IGameActionHandler>
        {
            _serviceProvider.GetRequiredService<DailyLoginBonusHandler>(),
            _serviceProvider.GetRequiredService<VipDailyGiftHandler>(),
            _serviceProvider.GetRequiredService<MonthlyBoostHandler>(),
            _serviceProvider.GetRequiredService<GuildCheckinHandler>(),
            _serviceProvider.GetRequiredService<AutoBattleRewardHandler>(),
            _serviceProvider.GetRequiredService<FriendPointTransferHandler>(),
            _serviceProvider.GetRequiredService<PresentReceiveHandler>(),
            _serviceProvider.GetRequiredService<EquipmentReinforcementHandler>(),
            _serviceProvider.GetRequiredService<BossHighSpeedBattleHandler>(),
            _serviceProvider.GetRequiredService<BossQuickBattleHandler>(),
            _serviceProvider.GetRequiredService<InfiniteTowerHandler>(),
            _serviceProvider.GetRequiredService<BountyQuestRewardHandler>(),
            new FountainOfPrayerRoutineStep(_logger, _jobLogger, _settingService),
            _serviceProvider.GetRequiredService<ArenaPvpHandler>(),
            _serviceProvider.GetRequiredService<GvgRewardHandler>(),
            _serviceProvider.GetRequiredService<GuildRaidBattleHandler>(),
            _serviceProvider.GetRequiredService<GuildTowerHandler>(),
            _serviceProvider.GetRequiredService<FriendManageHandler>(),
            _serviceProvider.GetRequiredService<AchievementRewardHandler>(),
            _serviceProvider.GetRequiredService<DungeonBattleHandler>(),
            _serviceProvider.GetRequiredService<FreeGachaHandler>(),
            _serviceProvider.GetRequiredService<CharacterRankUpHandler>(),
            _serviceProvider.GetRequiredService<EquipmentCastAllHandler>(),
            _serviceProvider.GetRequiredService<Freebies.CharacterStoryRewardHandler>(),
            _serviceProvider.GetRequiredService<Freebies.FriendMissionRewardHandler>(),
            _serviceProvider.GetRequiredService<Freebies.PanelBingoRewardHandler>(),
            _serviceProvider.GetRequiredService<Freebies.PopularityVoteRewardHandler>(),
            _serviceProvider.GetRequiredService<Freebies.RentalRaidShareRewardHandler>(),
            _serviceProvider.GetRequiredService<Freebies.EquipmentSynchroMissionHandler>(),
            _serviceProvider.GetRequiredService<MissionRewardHandler>(),
            _serviceProvider.GetRequiredService<AutoUseItemsHandler>()
        };

        var handlers = allHandlers
            .Where(h =>
            {
                var actionKey = h is FountainOfPrayerRoutineStep
                    ? "BountyQuestDispatch"
                    : GameActionRegistry.GetActionKey(h.GetType());
                return !disabledActions.Contains(actionKey);
            })
            .ToList();

        await _executor.ExecuteActionsAsync(context, handlers);
        await _jobLogger.LogAsync(userId, "Daily Routine finished.");
    }

    private sealed class FountainOfPrayerRoutineStep : IGameActionHandler
    {
        private readonly ILogger _logger;
        private readonly JobLogger _jobLogger;
        private readonly PlayerSettingService _settingService;

        public FountainOfPrayerRoutineStep(ILogger logger, JobLogger jobLogger, PlayerSettingService settingService)
        {
            _logger = logger;
            _jobLogger = jobLogger;
            _settingService = settingService;
        }

        public string ActionName => "Fountain of Prayer (Routine)";

        public async Task ExecuteAsync(AccountContext context)
        {
            var userId = context.AccountInfo.UserId;
            var nm = context.NetworkManager;

            var openContentMb = OpenContentTable.GetByOpenCommandType(OpenCommandType.BountyQuest);
            if (nm.UserSyncData?.UserBattleBossDtoInfo?.BossClearMaxQuestId < openContentMb.OpenContentValue)
            {
                await _jobLogger.LogAsync(userId, Text.T("BountyNotUnlocked"));
                return;
            }

            var listResponse = await GetListAsync(nm);
            if (listResponse == null) return;

            var bountyQuestConfig = await _settingService.GetBountyQuestAutoSettingsAsync(userId)
                ?? new GameConfig.BountyQuestAutoConfig();
            bountyQuestConfig.TargetItems ??= new();

            // 1. Prioritize Diamond and Witch Shard quests first
            var priorityStarts = BountyQuestAutoFormationUtil.CalcAutoFormation(
                listResponse,
                nm.UserSyncData!,
                bountyQuestConfig,
                force: true,
                questFilter: q => q.RewardItems.Exists(r => r.IsCurrency() || r.ItemType == ItemType.CharacterFragment));

            if (priorityStarts.Count > 0)
            {
                await DispatchAsync(nm, priorityStarts, userId);
                listResponse = await GetListAsync(nm);
                if (listResponse == null) return;
            }

            // 1b. Dispatch any remaining quests matching saved target items before refreshing
            if (bountyQuestConfig.TargetItems.Count > 0)
            {
                var targetStarts = BountyQuestAutoFormationUtil.CalcAutoFormation(
                    listResponse,
                    nm.UserSyncData!,
                    bountyQuestConfig);

                if (targetStarts.Count > 0)
                {
                    await DispatchAsync(nm, targetStarts, userId);
                    listResponse = await GetListAsync(nm);
                    if (listResponse == null) return;
                }
            }

            // 2. If any undispatched quests remain, refresh once and dispatch all
            var hasUndispatched = listResponse.UserBountyQuestDtoInfos
                .Any(d => d.BountyQuestEndTime == 0);

            if (!hasUndispatched)
            {
                await _jobLogger.LogAsync(userId, "Fountain of Prayer: all quests already dispatched, skipping refresh.");
                return;
            }

            await _jobLogger.LogAsync(userId, "Fountain of Prayer: refreshing quests once...");
            await nm.SendRequest<RemakeRequest, RemakeResponse>(new RemakeRequest());

            listResponse = await GetListAsync(nm);
            if (listResponse == null) return;

            var remainingStarts = BountyQuestAutoFormationUtil.CalcAutoFormation(
                listResponse,
                nm.UserSyncData!,
                bountyQuestConfig,
                force: true);

            if (remainingStarts.Count > 0)
            {
                await DispatchAsync(nm, remainingStarts, userId);
            }
        }

        private async Task<GetListResponse?> GetListAsync(NetworkManager nm)
        {
            try
            {
                return await nm.SendRequest<GetListRequest, GetListResponse>(new GetListRequest());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get bounty quest list");
                return null;
            }
        }

        private async Task DispatchAsync(NetworkManager nm, List<BountyQuestStartInfo> starts, long userId)
        {
            foreach (var info in starts)
            {
                try
                {
                    await nm.SendRequest<StartRequest, StartResponse>(
                        new StartRequest { BountyQuestStartInfos = new List<BountyQuestStartInfo> { info } });
                    await _jobLogger.LogAsync(userId, Text.T("BountyDispatched", info.BountyQuestId));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to dispatch bounty quest {BountyQuestId}", info.BountyQuestId);
                }
            }
        }
    }
}
