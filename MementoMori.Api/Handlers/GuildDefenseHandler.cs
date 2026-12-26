using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Ortega.Common.Enums;
using MementoMori.Ortega.Network.MagicOnion.Client;
using MementoMori.Ortega.Network.MagicOnion.Interface;
using MementoMori.Ortega.Share;
using MementoMori.Ortega.Share.Data.ApiInterface.Guild;
using MementoMori.Ortega.Share.Data.Gvg;
using MementoMori.Ortega.Share.Enums;
using MementoMori.Ortega.Share.MagicOnionShare.Response;

namespace MementoMori.Api.Handlers;

/// <summary>
/// 自动部署公会战/大公会战防守队伍处理器
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class GuildDefenseHandler : IGameActionHandler
{
    private static readonly TimeSpan OnionTimeout = TimeSpan.FromSeconds(20);

    private readonly ILogger<GuildDefenseHandler> _logger;
    private readonly JobLogger _jobLogger;
    private readonly PlayerSettingService _settingService;

    public string ActionName => Text.T("Deploy defense");

    public async Task ExecuteAsync(AccountContext context)
    {
        var userId = context.AccountInfo.UserId;
        var nm = context.NetworkManager;

        var guildIdResp = await nm.SendRequest<GetGuildIdRequest, GetGuildIdResponse>(new GetGuildIdRequest());
        if (guildIdResp.GuildId <= 0)
        {
            await _jobLogger.LogAsync(userId, Masters.TextResourceTable.Get("[RankingNotGuild]"));
            return;
        }

        var guildBaseInfo = await nm.SendRequest<GetGuildBaseInfoRequest, GetGuildBaseInfoResponse>(
            new GetGuildBaseInfoRequest { BelongGuildId = guildIdResp.GuildId });

        var autoJob = await _settingService.GetAutoJobSettingsAsync(userId);
        var partySize = autoJob?.GuildDefensePartySize ?? 0;

        await DeployModeAsync(context, guildIdResp.GuildId, guildBaseInfo, BattleType.GuildBattle, partySize);
        await DeployModeAsync(context, guildIdResp.GuildId, guildBaseInfo, BattleType.GrandBattle, partySize);
    }

    private async Task DeployModeAsync(
        AccountContext context,
        long guildId,
        GetGuildBaseInfoResponse guildBaseInfo,
        BattleType battleType,
        int partySize)
    {
        var userId = context.AccountInfo.UserId;
        var nm = context.NetworkManager;
        var modeLabel = Masters.TextResourceTable.Get(
            battleType == BattleType.GuildBattle ? "[CommonHeaderGvgLabel]" : "[CommonHeaderGlobalGvgLabel]");

        try
        {
            var gvgInfo = battleType == BattleType.GuildBattle
                ? guildBaseInfo.LocalGuildGvgInfo
                : guildBaseInfo.GlobalGuildGvgInfo;

            if (gvgInfo is not { IsOpen: true })
            {
                await _jobLogger.LogAsync(userId,
                    $"[{modeLabel}] {Masters.TextResourceTable.GetErrorCodeMessage(ErrorCode.MagicOnionNotOpenGuildBattle)}");
                return;
            }

            if (nm.GrpcChannel == null || string.IsNullOrEmpty(nm.AuthTokenOfMagicOnion))
            {
                await _jobLogger.LogAsync(userId, $"[{modeLabel}] {Text.T("LocalRaidOnionNotReady")}");
                return;
            }

            var receiver = new GvgReceiver(errorCode =>
            {
                var errorMsg = Masters.TextResourceTable.GetErrorCodeMessage(errorCode);
                _logger.LogWarning("GVG [{Mode}] user {UserId} MagicOnion OnError ({ErrorCode}): {Message}",
                    battleType, userId, errorCode, errorMsg);
                _ = _jobLogger.LogAsync(userId, $"[{modeLabel}] OnError ({errorCode}): {errorMsg}", "Warning");
            });
            var client = new OrtegaMagicOnionClient(nm.GrpcChannel, nm.PlayerId, nm.AuthTokenOfMagicOnion, null!);
            client.SetupGvg(receiver, receiver, battleType);

            await client.Connect();
            if (!await WaitUntilAsync(() => client.GetState() == HubClientState.Ready, OnionTimeout))
            {
                await _jobLogger.LogAsync(userId, $"[{modeLabel}] {Text.T("LocalRaidOnionConnectFailed")}");
                client.ClearGvgReceiver();
                await client.DisposeAsync();
                return;
            }

            using var keepaliveCts = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                while (!keepaliveCts.IsCancellationRequested)
                {
                    client.SendKeepAliveAsync();
                    try
                    {
                        await Task.Delay(5000, keepaliveCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            });

            try
            {
                var syncMatchingNumber = guildBaseInfo.GuildSyncData?.MatchingNumber ?? 0;
                var defaultMatchingNumber = guildBaseInfo.DefaultGlobalGvgMatchingNumber;
                var matchingNumber = battleType == BattleType.GrandBattle
                    ? (syncMatchingNumber > 0 ? syncMatchingNumber : defaultMatchingNumber)
                    : 0;

                if (battleType == BattleType.GrandBattle)
                {
                    _logger.LogInformation(
                        "GVG [{Mode}] user {UserId} opening map with matchingNumber={MatchingNumber} (guildSyncMatchingNumber={GuildSyncMatchingNumber}, defaultGlobalGvgMatchingNumber={DefaultGlobalGvgMatchingNumber})",
                        battleType, userId, matchingNumber, syncMatchingNumber, defaultMatchingNumber);
                }

                receiver.IsCastleInfoUpdated = false;
                client.SendGvgOpenMap(battleType, matchingNumber);
                if (!await WaitUntilAsync(() => receiver.IsCastleInfoUpdated, OnionTimeout))
                {
                    await _jobLogger.LogAsync(userId, $"[{modeLabel}] Timed out waiting for castle info.");
                    return;
                }

                var castleInfos = receiver.CastleInfos
                    .Where(d => d.GvgCastleState is GvgCastleState.None or GvgCastleState.InBattle or GvgCastleState.CounterSuccess
                        && d.GuildId == guildId)
                    .OrderByDescending(d => GetCastleType(battleType, d.CastleId))
                    .ToList();

                var fallenAttackingCastles = receiver.CastleInfos
                    .Where(d => d.GvgCastleState == GvgCastleState.Fallen && d.AttackerGuildId == guildId)
                    .ToList();
                if (fallenAttackingCastles.Count > 0)
                {
                    var fallenSummary = string.Join("; ", fallenAttackingCastles.Select(d =>
                        $"{d.CastleId}({GetCastleName(battleType, d.CastleId)}, GuildId={d.GuildId}, AttackerGuildId={d.AttackerGuildId})"));
                    _logger.LogInformation(
                        "GVG [{Mode}] user {UserId} has {Count} Fallen castles with AttackerGuildId={GuildId}: [{Castles}]",
                        battleType, userId, fallenAttackingCastles.Count, guildId, fallenSummary);
                }

                if (castleInfos.Count == 0)
                {
                    var relatedCastles = receiver.CastleInfos
                        .Where(d => d.GuildId == guildId || d.AttackerGuildId == guildId)
                        .Select(d =>
                            $"{d.CastleId}({GetCastleName(battleType, d.CastleId)}, State={d.GvgCastleState}, GuildId={d.GuildId}, AttackerGuildId={d.AttackerGuildId})")
                        .ToList();
                    var summary = relatedCastles.Count > 0 ? string.Join("; ", relatedCastles) : "none";

                    _logger.LogInformation(
                        "GVG [{Mode}] user {UserId} no deployable castles: matchingNumber={MatchingNumber}, guildSyncMatchingNumber={GuildSyncMatchingNumber}, defaultGlobalGvgMatchingNumber={DefaultGlobalGvgMatchingNumber}, totalCastles={TotalCastles}, guildId={GuildId}, relatedCastles=[{RelatedCastles}]",
                        battleType, userId, matchingNumber, syncMatchingNumber, defaultMatchingNumber, receiver.CastleInfos.Count, guildId, summary);
                    await _jobLogger.LogAsync(userId,
                        $"[{modeLabel}] {Text.T("No deployable castles available")} (matching={matchingNumber}, syncMatching={syncMatchingNumber}, defaultMatching={defaultMatchingNumber}, total={receiver.CastleInfos.Count}, related=[{summary}])");
                    return;
                }

                var noMoreDeploy = false;
                var queue = new Queue<int>(new[] { 5, 3, 3, 3 });
                while (!noMoreDeploy)
                {
                    foreach (var castleInfo in castleInfos)
                    {
                        receiver.IsDeployCharacterUpdated = false;
                        client.SendGvgOpenPartyDeployDialog(battleType, castleInfo.CastleId);
                        if (!await WaitUntilAsync(() => receiver.IsDeployCharacterUpdated, OnionTimeout))
                        {
                            await _jobLogger.LogAsync(userId, $"[{modeLabel}] Timed out waiting for deploy dialog.");
                            return;
                        }

                        var characterCount = partySize is >= 2 and <= 5
                            ? partySize
                            : (queue.TryDequeue(out var count) ? count : 1);
                        var characterInfos = receiver.OnUpdateDeployCharacterResponse?.PartyCharacterInfos?
                            .Where(d => !d.IsDeployed)
                            .OrderByDescending(d => d.UserGvgCharacterInfo.BattlePower)
                            .Take(characterCount)
                            .ToList();

                        if (characterInfos == null || characterInfos.Count == 0)
                        {
                            noMoreDeploy = true;
                            break;
                        }

                        var characterIds = characterInfos
                            .Select(d => d.UserGvgCharacterInfo.UserCharacterInfo.CharacterId)
                            .ToList();

                        receiver.IsDeployCharacterUpdated = false;
                        client.SendGvgAddCastleParty(battleType, castleInfo.CastleId, characterIds, characterInfos.Count);
                        if (!await WaitUntilAsync(() => receiver.IsDeployCharacterUpdated, OnionTimeout))
                        {
                            await _jobLogger.LogAsync(userId, $"[{modeLabel}] Timed out waiting for deploy confirmation.");
                            return;
                        }

                        var castleName = GetCastleName(battleType, castleInfo.CastleId);
                        var characters = string.Join(", ", characterIds.Select(id =>
                            Masters.CharacterTable.GetById(id)?.GetCombinedName() ?? id.ToString()));

                        await _jobLogger.LogAsync(userId, $"[{modeLabel}] {Text.T("Successfully deployed", castleName, characters)}");
                        client.SendGvgCloseCastleDialog(battleType, GvgDialogType.Deploy);
                        await Task.Delay(1000);
                    }
                }

                await _jobLogger.LogAsync(userId, $"[{modeLabel}] {Text.T("Deploy defense")} {Text.T("Finished")}");
            }
            finally
            {
                keepaliveCts.Cancel();
                client.ClearGvgReceiver();
                await client.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deploy {BattleType} defense for user {UserId}", battleType, userId);
            await _jobLogger.LogAsync(userId, $"[{modeLabel}] {ex.Message}", "Error");
        }
    }

    private static CastleType GetCastleType(BattleType battleType, long castleId) =>
        battleType == BattleType.GuildBattle
            ? Masters.LocalGvgCastleTable.GetById(castleId)?.CastleType ?? default
            : Masters.GlobalGvgCastleTable.GetById(castleId)?.CastleType ?? default;

    private static string GetCastleName(BattleType battleType, long castleId)
    {
        var nameKey = battleType == BattleType.GuildBattle
            ? Masters.LocalGvgCastleTable.GetById(castleId)?.NameKey
            : Masters.GlobalGvgCastleTable.GetById(castleId)?.NameKey;

        return string.IsNullOrEmpty(nameKey) ? castleId.ToString() : Masters.TextResourceTable.Get(nameKey);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!condition())
        {
            if (cts.IsCancellationRequested) return false;
            try
            {
                await Task.Delay(250, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return condition();
            }
        }
        return true;
    }

    private sealed class GvgReceiver : IMagicOnionGvgReceiver, IMagicOnionErrorReceiver
    {
        private readonly Action<ErrorCode> _onError;

        public GvgReceiver(Action<ErrorCode> onError)
        {
            _onError = onError;
        }

        public List<CastleInfo> CastleInfos { get; private set; } = new();
        public bool IsCastleInfoUpdated { get; set; }
        public OnUpdateDeployCharacterResponse? OnUpdateDeployCharacterResponse { get; private set; }
        public bool IsDeployCharacterUpdated { get; set; }

        public void OnError(ErrorCode errorCode)
        {
            _onError(errorCode);
        }

        public void OnAuthenticateSuccess()
        {
        }

        public void OnEndCastleBattle(OnEndCastleBattleResponse response)
        {
        }

        public void OnOpenBattleDialog(OnOpenBattleDialogResponse response)
        {
        }

        public void OnUpdateCastleParty(OnUpdateCastlePartyResponse response)
        {
        }

        public void OnUpdateMap(OnUpdateMapResponse response)
        {
            CastleInfos = response.CastleInfos ?? new List<CastleInfo>();
            IsCastleInfoUpdated = true;
        }

        public void OnUpdateDeployCharacter(OnUpdateDeployCharacterResponse response)
        {
            OnUpdateDeployCharacterResponse = response;
            IsDeployCharacterUpdated = true;
        }

        public void OnAddOnlyReceiverParty(OnAddOnlyReceiverPartyResponse response)
        {
        }

        public void OnUpdateCastleMemo(OnUpdateCastleMemoResponse response)
        {
        }
    }
}
