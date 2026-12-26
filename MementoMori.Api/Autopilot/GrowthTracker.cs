using MementoMori.Api.Extensions;
using MementoMori.Api.Infrastructure;
using MementoMori.Api.Infrastructure.Database;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share.Data;
using MementoMori.Ortega.Share.Data.Item;
using Newtonsoft.Json;

namespace MementoMori.Api.Autopilot;

/// <summary>
/// 成长记录 + 进度快照, 存在 SQLite
/// </summary>
[RegisterSingleton]
[AutoConstructor]
public partial class GrowthTracker
{
    private const int KeepEvents = 1000;
    private const int KeepSnapshots = 24 * 60; // 约60天的小时快照

    private readonly IFreeSql _db;
    private readonly JobLogger _jobLogger;
    private readonly AccountManager _accountManager;

    private async Task<long> ResolveWorldIdAsync(long userId)
    {
        var worldId = _accountManager.GetCurrentWorldId(userId);
        if (worldId.HasValue && worldId.Value > 0)
        {
            return worldId.Value;
        }

        var dbWorldId = await _db.Select<AccountEntity>()
            .Where(a => a.UserId == userId)
            .FirstAsync(a => a.CurrentWorldId);
        return dbWorldId ?? 0;
    }

    public async Task TrackAsync(long userId, GrowthKind kind, string text)
    {
        var worldId = await ResolveWorldIdAsync(userId);
        await _db.Insert(new GrowthEventEntity {UserId = userId, WorldId = worldId, Time = DateTime.Now, Kind = kind, Text = text}).ExecuteAffrowsAsync();
        await _jobLogger.LogAsync(userId, $"[{kind}] {text}");
        await TrimAsync<GrowthEventEntity>(userId, worldId, KeepEvents);
    }

    public async Task SnapshotAsync(long userId, UserSyncData data)
    {
        if (data?.UserStatusDtoInfo == null) return;
        var worldId = await ResolveWorldIdAsync(userId);
        var questId = data.UserBattleBossDtoInfo?.BossClearMaxQuestId ?? 0;
        await _db.Insert(new ProgressSnapshotEntity
        {
            UserId = userId,
            WorldId = worldId,
            Time = DateTime.Now,
            QuestId = questId,
            QuestName = QuestTable.GetById(questId)?.Memo ?? "-",
            LinkLevel = data.UserLevelLinkDtoInfo?.PartyLevel ?? 0,
            PlayerRank = data.UserStatusDtoInfo.Rank,
            Gold = data.GetUserItemCount(ItemType.Gold),
            Diamonds = data.GetUserItemCount(ItemType.CurrencyFree, isAnyCurrency: true),
            Power = TeamPower(data),
            TowersJson = JsonConvert.SerializeObject((data.UserTowerBattleDtoInfos ?? new()).ToDictionary(t => t.TowerType.ToString(), t => t.MaxTowerBattleId))
        }).ExecuteAffrowsAsync();
        await TrimAsync<ProgressSnapshotEntity>(userId, worldId, KeepSnapshots);
    }

    /// <summary>主线 (Boss) 队伍战力, 没有就取最高的队伍</summary>
    public static long TeamPower(UserSyncData data) =>
        data.UserDeckDtoInfos?.FirstOrDefault(d => d.DeckUseContentType == DeckUseContentType.Boss)?.DeckBattlePower
        ?? data.UserDeckDtoInfos?.Max(d => (long?) d.DeckBattlePower) ?? 0;

    public async Task<List<GrowthEventEntity>> GetEventsAsync(long userId, int limit)
    {
        var worldId = await ResolveWorldIdAsync(userId);
        var query = _db.Select<GrowthEventEntity>().Where(e => e.UserId == userId);
        if (worldId > 0)
        {
            query = query.Where(e => e.WorldId == worldId);
        }
        return await query.OrderByDescending(e => e.Time).Take(limit).ToListAsync();
    }

    public async Task<List<ProgressSnapshotEntity>> GetSnapshotsAsync(long userId, DateTime since)
    {
        var worldId = await ResolveWorldIdAsync(userId);
        var query = _db.Select<ProgressSnapshotEntity>().Where(s => s.UserId == userId && s.Time >= since);
        if (worldId > 0)
        {
            query = query.Where(s => s.WorldId == worldId);
        }
        return await query.OrderBy(s => s.Time).ToListAsync();
    }

    private async Task TrimAsync<T>(long userId, long worldId, int keep) where T : class
    {
        // ponytail: 每次写入都数一遍, 量很小无所谓
        var where = worldId > 0 ? $"UserId = {userId} AND WorldId = {worldId}" : $"UserId = {userId}";
        var select = _db.Select<T>().Where(where);
        var count = await select.CountAsync();
        if (count <= keep) return;
        var oldIds = await _db.Select<T>().Where(where).OrderBy("Time").Take((int) (count - keep)).ToListAsync<long>("Id");
        await _db.Delete<T>().Where($"Id in ({string.Join(",", oldIds)})").ExecuteAffrowsAsync();
    }
}
