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

    public string ActionName => Text.T("ActionGvgReward");

    public async Task ExecuteAsync(AccountContext context)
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

    private static string FormatGvgInfo(GuildGvgInfo? info)
    {
        if (info == null) return "null";
        var canGet = info.CanGetCastleRewardInfoList;
        var got = info.GotCastleRewardInfoList;
        return $"IsOpen={info.IsOpen}, CanGet={canGet?.Count ?? 0}[{string.Join(",", canGet?.Select(c => c.CastleId) ?? [])}], Got={got?.Count ?? 0}[{string.Join(",", got?.Select(c => c.CastleId) ?? [])}], RewardLimitTime={info.RewardLimitTime}, Castles={info.CastleCountLarge}/{info.CastleCountMedium}/{info.CastleCountSmall}";
    }
}
