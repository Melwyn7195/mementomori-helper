using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share.Data.ApiInterface.GlobalGvg;
using MementoMori.Ortega.Share.Data.ApiInterface.Guild;
using MementoMori.Ortega.Share.Data.ApiInterface.LocalGvg;
using MementoMori.Ortega.Share.Data.Guild;

namespace MementoMori.Api.Handlers;

/// <summary>
/// GVG奖励领取处理器
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class GvgRewardHandler : IGameActionHandler
{
    private readonly ILogger<GvgRewardHandler> _logger;
    private readonly JobLogger _jobLogger;
    private readonly IServiceProvider _serviceProvider;

    public string ActionName => Text.T("ActionGvgReward");

    public Task ExecuteAsync(AccountContext context) => ExecuteAsync(context, CancellationToken.None);

    public async Task ExecuteAsync(AccountContext context, CancellationToken cancellationToken = default)
    {
        var userId = context.AccountInfo.UserId;
        var worldId = context.AccountInfo.CurrentWorldId;
        var nm = context.NetworkManager;

        await _jobLogger.LogAsync(userId, Text.T("GvgChecking"));

        GetGuildBaseInfoResponse guildBaseInfoResponse;
        long guildId;
        try
        {
            var guildIdResponse = await nm.SendRequest<GetGuildIdRequest, GetGuildIdResponse>(new GetGuildIdRequest());
            guildId = guildIdResponse.GuildId;
            if (guildId <= 0)
            {
                _logger.LogInformation(
                    "Skipping GvG reward check for user {UserId} (world {WorldId}, guildId={GuildId}): not in a guild",
                    userId, worldId, guildId);
                await _jobLogger.LogAsync(userId, Text.T("GvgNotJoined"));
                return;
            }

            guildBaseInfoResponse = await nm.SendRequest<GetGuildBaseInfoRequest, GetGuildBaseInfoResponse>(
                new GetGuildBaseInfoRequest { BelongGuildId = guildId });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "获取公会GVG信息失败 for user {UserId} (world {WorldId})", userId, worldId);
            await _jobLogger.LogAsync(userId, $"{ActionName}: {ex.Message}", "Warning");
            return;
        }

        _logger.LogInformation(
            "GvG info for user {UserId} (world {WorldId}, guildId={GuildId}): Local=[{LocalInfo}], Global=[{GlobalInfo}]",
            userId, worldId, guildId,
            FormatGvgInfo(guildBaseInfoResponse.LocalGuildGvgInfo),
            FormatGvgInfo(guildBaseInfoResponse.GlobalGuildGvgInfo));

        if (LooksLikeStaleGvgInfo(guildBaseInfoResponse.LocalGuildGvgInfo)
            || LooksLikeStaleGvgInfo(guildBaseInfoResponse.GlobalGuildGvgInfo))
        {
            int? currentServerDay = context.TimeManager.IsInitialized
                ? context.TimeManager.GetServerGameDay()
                : null;
            var isPreResetSession = currentServerDay.HasValue && context.LastLoginServerDay != currentServerDay.Value;
            var lastLoginOlderThan2Min = !context.AccountInfo.LastLoginTime.HasValue
                || (DateTime.Now - context.AccountInfo.LastLoginTime.Value) >= TimeSpan.FromMinutes(2);
            var canDailyForcedRetry = currentServerDay.HasValue
                && context.LastGvgReloginAttemptServerDay != currentServerDay.Value
                && lastLoginOlderThan2Min;

            if (isPreResetSession || canDailyForcedRetry)
            {
                context.LastGvgReloginAttemptServerDay = currentServerDay;
                using var scope = _serviceProvider.CreateScope();
                var accountService = scope.ServiceProvider.GetRequiredService<AccountService>();
                var resp = await accountService.EnsureFreshSessionForCurrentDayAsync(
                    userId,
                    forceRelogin: true,
                    cancellationToken: cancellationToken);

                if (resp is { Success: true })
                {
                    try
                    {
                        guildBaseInfoResponse = await nm.SendRequest<GetGuildBaseInfoRequest, GetGuildBaseInfoResponse>(
                            new GetGuildBaseInfoRequest { BelongGuildId = guildId });
                        _logger.LogInformation(
                            "GvG info after session refresh for user {UserId} (world {WorldId}, guildId={GuildId}): Local=[{LocalInfo}], Global=[{GlobalInfo}]",
                            userId, worldId, guildId,
                            FormatGvgInfo(guildBaseInfoResponse.LocalGuildGvgInfo),
                            FormatGvgInfo(guildBaseInfoResponse.GlobalGuildGvgInfo));
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to re-fetch guild GvG info after session refresh for user {UserId} (world {WorldId}, guildId={GuildId})", userId, worldId, guildId);
                    }
                }
            }
        }

        // 领取本地GVG奖励
        if (guildBaseInfoResponse.LocalGuildGvgInfo?.CanGetCastleRewardInfoList?.Count > 0)
        {
            var castleIds = guildBaseInfoResponse.LocalGuildGvgInfo.CanGetCastleRewardInfoList
                .Select(d => d.CastleId)
                .ToList();
            try
            {
                var localGvgRewardResponse = await nm.SendRequest<ReceiveLocalGvgRewardRequest, ReceiveLocalGvgRewardResponse>(
                    new ReceiveLocalGvgRewardRequest { CastleIdList = castleIds });
                _logger.LogInformation(
                    "Claimed Local GvG reward for user {UserId} (world {WorldId}, guildId={GuildId}, castles=[{Castles}], items={ItemCount})",
                    userId, worldId, guildId, string.Join(",", castleIds), localGvgRewardResponse.RewardItems?.Count ?? 0);
                await _jobLogger.LogAsync(userId, Text.T("GvgLocalClaimed"));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "领取本地GVG奖励失败 for user {UserId} (world {WorldId}, guildId={GuildId})", userId, worldId, guildId);
                await _jobLogger.LogAsync(userId, $"{ActionName} (Local): {ex.Message}", "Warning");
            }
        }

        // 领取全球GVG奖励
        if (guildBaseInfoResponse.GlobalGuildGvgInfo?.CanGetCastleRewardInfoList?.Count > 0)
        {
            var castleIds = guildBaseInfoResponse.GlobalGuildGvgInfo.CanGetCastleRewardInfoList
                .Select(d => d.CastleId)
                .ToList();
            try
            {
                var receiveGlobalGvgRewardResponse = await nm.SendRequest<ReceiveGlobalGvgRewardRequest, ReceiveGlobalGvgRewardResponse>(
                    new ReceiveGlobalGvgRewardRequest { CastleIdList = castleIds });
                _logger.LogInformation(
                    "Claimed Global GvG reward for user {UserId} (world {WorldId}, guildId={GuildId}, castles=[{Castles}], items={ItemCount})",
                    userId, worldId, guildId, string.Join(",", castleIds), receiveGlobalGvgRewardResponse.RewardItems?.Count ?? 0);
                await _jobLogger.LogAsync(userId, Text.T("GvgGlobalClaimed"));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "领取全球GVG奖励失败 for user {UserId} (world {WorldId}, guildId={GuildId})", userId, worldId, guildId);
                await _jobLogger.LogAsync(userId, $"{ActionName} (Global): {ex.Message}", "Warning");
            }
        }

        await _jobLogger.LogAsync(userId, Text.T("GvgDone"));
    }

    private static bool LooksLikeStaleGvgInfo(GuildGvgInfo? info) =>
        info is { IsOpen: true }
        && (info.CanGetCastleRewardInfoList == null || info.CanGetCastleRewardInfoList.Count == 0)
        && (info.GotCastleRewardInfoList == null || info.GotCastleRewardInfoList.Count == 0)
        && info.CastleCountLarge == 0
        && info.CastleCountMedium == 0
        && info.CastleCountSmall == 0;

    private static string FormatGvgInfo(GuildGvgInfo? info)
    {
        if (info == null) return "null";
        var canGet = info.CanGetCastleRewardInfoList;
        var got = info.GotCastleRewardInfoList;
        return $"IsOpen={info.IsOpen}, CanGet={canGet?.Count ?? 0}[{string.Join(",", canGet?.Select(c => c.CastleId) ?? [])}], Got={got?.Count ?? 0}[{string.Join(",", got?.Select(c => c.CastleId) ?? [])}], RewardLimitTime={info.RewardLimitTime}, Castles={info.CastleCountLarge}/{info.CastleCountMedium}/{info.CastleCountSmall}";
    }
}
