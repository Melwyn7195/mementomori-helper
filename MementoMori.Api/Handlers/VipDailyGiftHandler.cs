using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share.Data.ApiInterface.User;
using MementoMori.Ortega.Share.Data.ApiInterface.Vip;

namespace MementoMori.Api.Handlers;

/// <summary>
/// VIP每日礼包领取处理器
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class VipDailyGiftHandler : IGameActionHandler
{
    private readonly ILogger<VipDailyGiftHandler> _logger;
    private readonly JobLogger _jobLogger;

    public string ActionName => Text.T("ActionVipDailyGift");

    public async Task ExecuteAsync(AccountContext context)
    {
        var userId = context.AccountInfo.UserId;
        var worldId = context.AccountInfo.CurrentWorldId;
        var nm = context.NetworkManager;

        await _jobLogger.LogAsync(userId, Text.T("VipChecking"));

        if (nm.UserSyncData.ExistVipDailyGift != true)
        {
            try
            {
                await nm.SendRequest<GetUserDataRequest, GetUserDataResponse>(new GetUserDataRequest());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to refresh user data before VIP daily gift check for user {UserId}", userId);
            }
        }

        if (nm.UserSyncData.ExistVipDailyGift == true)
        {
            try
            {
                var bonus = await nm.SendRequest<GetDailyGiftRequest, GetDailyGiftResponse>(new GetDailyGiftRequest());
                var vipLevel = nm.UserSyncData.UserStatusDtoInfo?.Vip ?? 0;
                _logger.LogInformation(
                    "Claimed VIP{Vip} daily gift for user {UserId} (world {WorldId}, items={ItemCount})",
                    vipLevel, userId, worldId, bonus.ItemList?.Count ?? 0);
                await _jobLogger.LogAsync(userId, Text.T("VipGiftClaimed", vipLevel));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "领取VIP礼包失败 for user {UserId}", userId);
                await _jobLogger.LogAsync(userId, $"{ActionName}: {ex.Message}", "Warning");
            }
        }
        else
        {
            _logger.LogInformation(
                "VIP daily gift unavailable for user {UserId} (world {WorldId}, ExistVipDailyGift={ExistVipDailyGift})",
                userId, worldId, nm.UserSyncData.ExistVipDailyGift);
            await _jobLogger.LogAsync(userId, Text.T("VipGiftUnavailable"));
        }
    }
}
