using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share.Data.ApiInterface.Equipment;
using MementoMori.Ortega.Share.Enums;

namespace MementoMori.Api.Handlers;

/// <summary>
/// Smelts all unequipped gears (D, C, B, A, S).
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class EquipmentCastAllHandler : IGameActionHandler
{
    private readonly ILogger<EquipmentCastAllHandler> _logger;
    private readonly JobLogger _jobLogger;

    public string ActionName => Text.T("ActionEquipmentCastAll");

    public async Task ExecuteAsync(AccountContext context)
    {
        var userId = context.AccountInfo.UserId;
        var nm = context.NetworkManager;

        try
        {
            var response = await nm.SendRequest<CastManyRequest, CastManyResponse>(new CastManyRequest
            {
                RarityFlags = EquipmentRarityFlags.D |
                              EquipmentRarityFlags.C |
                              EquipmentRarityFlags.B |
                              EquipmentRarityFlags.A |
                              EquipmentRarityFlags.S
            });

            var itemSummary = response.ResultItemList?.Count > 0
                ? string.Join(", ", response.ResultItemList.Select(i => $"{i.ItemType}:{i.ItemId} x{i.ItemCount}"))
                : "none";
            var equipCount = response.ResultEquipmentList?.Count ?? 0;
            await _jobLogger.LogAsync(userId, $"Smelted gears (equipment: {equipCount}, items: {itemSummary}).");
        }
        catch (NetworkManager.ApiErrorException ex) when (ex.Message.Contains("EquipmentMissingEquipment"))
        {
            await _jobLogger.LogAsync(userId, Text.T("NothingToSmelt"));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Smelt gears failed for user {UserId}", userId);
            await _jobLogger.LogAsync(userId, $"{ActionName}: {ex.Message}", "Error");
            throw;
        }
    }
}
