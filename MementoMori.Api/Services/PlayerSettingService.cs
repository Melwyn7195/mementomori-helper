using System.Text.Json;
using MementoMori.Api.Infrastructure.Database;
using MementoMori.Api.Models;
using MementoMori.Ortega.Share.Data.Item;
using MementoMori.Ortega.Share.Enums;
using Newtonsoft.Json;

namespace MementoMori.Api.Services;

/// <summary>
/// 玩家设置服务 - 处理按子类型分开存储的持久化设置
/// </summary>
[RegisterSingleton]
[AutoConstructor]
public partial class PlayerSettingService
{
    private readonly IFreeSql _fsql;
    private readonly AccountManager _accountManager;
    private readonly ILogger<PlayerSettingService> _logger;

    private async Task<long> ResolveWorldIdAsync(long userId, long? worldId)
    {
        if (worldId.HasValue)
        {
            return worldId.Value;
        }

        var activeWorldId = _accountManager.GetCurrentWorldId(userId);
        if (activeWorldId.HasValue)
        {
            return activeWorldId.Value;
        }

        var dbWorldId = await _fsql.Select<AccountEntity>()
            .Where(a => a.UserId == userId)
            .ToOneAsync(a => a.CurrentWorldId);

        return dbWorldId ?? 0;
    }

    /// <summary>
    /// 获取指定的设置项
    /// </summary>
    /// <typeparam name="T">设置项的类型</typeparam>
    /// <param name="userId">玩家ID</param>
    /// <param name="key">设置项键名 (如 'AutoJob')</param>
    /// <param name="worldId">可选世界ID，默认解析当前世界</param>
    /// <returns>设置项实例或默认值</returns>
    public async Task<T?> GetSettingAsync<T>(long userId, string key, long? worldId = null) where T : class, new()
    {
        return await GetSettingWithFallbackAsync<T>(userId, worldId, key) ?? new T();
    }

    /// <summary>
    /// 按顺序读取第一个存在的设置项, 都不存在时返回 null.
    /// 用于兼容旧键名 (如 ShopConfig / GachaConfig / PlayerOption), 新代码应优先使用 SettingKeys 中的键.
    /// </summary>
    public Task<T?> GetSettingWithFallbackAsync<T>(long userId, params string[] keys) where T : class, new()
    {
        return GetSettingWithFallbackAsync<T>(userId, null, keys);
    }

    /// <summary>
    /// 按顺序读取第一个存在的设置项, 都不存在时返回 null (支持指定世界ID).
    /// </summary>
    public async Task<T?> GetSettingWithFallbackAsync<T>(long userId, long? worldId, params string[] keys) where T : class, new()
    {
        if (keys == null || keys.Length == 0)
        {
            return null;
        }

        var effectiveWorldId = await ResolveWorldIdAsync(userId, worldId);
        foreach (var key in keys)
        {
            var value = await ReadSettingAsync<T>(userId, effectiveWorldId, key);
            if (value != null)
            {
                return value;
            }
        }

        return null;
    }

    private async Task<T?> ReadSettingAsync<T>(long userId, long effectiveWorldId, string key) where T : class, new()
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        var entity = await _fsql.Select<PlayerSettingEntity>()
            .Where(s => s.UserId == userId && s.WorldId == effectiveWorldId && s.SettingKey == key)
            .FirstAsync();

        if (entity == null && effectiveWorldId != 0)
        {
            entity = await _fsql.Select<PlayerSettingEntity>()
                .Where(s => s.UserId == userId && s.WorldId == 0 && s.SettingKey == key)
                .FirstAsync();
        }

        if (entity == null || string.IsNullOrEmpty(entity.JsonValue))
        {
            return null;
        }

        try
        {
            if (typeof(T) == typeof(object))
            {
                // 未知键直接返回 JsonElement, 避免 Newtonsoft JObject 再被 System.Text.Json 序列化成错误结构
                return (T) (object) System.Text.Json.JsonSerializer.Deserialize<JsonElement>(entity.JsonValue, JsonSerializerOptions.Web);
            }

            return JsonConvert.DeserializeObject<T>(entity.JsonValue);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deserialize setting {Key} for user {UserId}", key, userId);
            return null;
        }
    }

    /// <summary>
    /// 保存指定的设置项
    /// </summary>
    /// <typeparam name="T">设置项的类型</typeparam>
    /// <param name="userId">玩家ID</param>
    /// <param name="key">设置项键名</param>
    /// <param name="value">设置项实例</param>
    /// <param name="worldId">可选世界ID，默认解析当前世界</param>
    public async Task SaveSettingAsync<T>(long userId, string key, T value, long? worldId = null) where T : class
    {
        var effectiveWorldId = await ResolveWorldIdAsync(userId, worldId);

        // JsonElement 是 SettingsController 未指定类型时的中间产物;
        // 直接取原始 JSON, 否则 Newtonsoft 会把它序列化成 { "ValueKind": ... }
        var jsonValue = value is JsonElement jsonElement
            ? jsonElement.GetRawText()
            : JsonConvert.SerializeObject(value);

        var entity = new PlayerSettingEntity
        {
            UserId = userId,
            WorldId = effectiveWorldId,
            SettingKey = key,
            JsonValue = jsonValue,
            UpdatedAt = DateTime.Now
        };

        await _fsql.InsertOrUpdate<PlayerSettingEntity>()
            .SetSource(entity)
            .ExecuteAffrowsAsync();
    }

    /// <summary>
    /// 批量获取玩家的所有设置项（返回 Key-Value 字典，合并 WorldId == 0 基础配置与当前世界覆盖配置）
    /// </summary>
    public async Task<Dictionary<string, object?>> GetAllSettingsAsync(long userId, long? worldId = null)
    {
        var effectiveWorldId = await ResolveWorldIdAsync(userId, worldId);
        var entities = await _fsql.Select<PlayerSettingEntity>()
            .Where(s => s.UserId == userId && (s.WorldId == effectiveWorldId || s.WorldId == 0))
            .ToListAsync();

        var result = new Dictionary<string, object?>();
        foreach (var entity in entities.Where(e => e.WorldId == 0))
        {
            result[entity.SettingKey] = entity.JsonValue; // 返回原始 JSON，由控制器或调用者决定如何解析
        }

        if (effectiveWorldId != 0)
        {
            foreach (var entity in entities.Where(e => e.WorldId == effectiveWorldId))
            {
                result[entity.SettingKey] = entity.JsonValue;
            }
        }

        return result;
    }

    /// <summary>
    /// 初始化玩家默认配置
    /// </summary>
    public async Task InitializeDefaultSettingsAsync(long userId, long? worldId = null)
    {
        _logger.LogInformation("Initializing default settings for user {UserId}", userId);

        // 1. Local Raid
        var localRaid = new GameConfig.LocalRaidConfig
        {
            RewardItems = new List<GameConfig.WeightedItem>
            {
                new() { ItemType = ItemType.ExchangePlaceItem, ItemId = 4, Weight = 4.0 },
                new() { ItemType = ItemType.CharacterTrainingMaterial, ItemId = 2, Weight = 3.0 },
                new() { ItemType = ItemType.EquipmentReinforcementItem, ItemId = 2, Weight = 2.5 },
                new() { ItemType = ItemType.CharacterTrainingMaterial, ItemId = 1, Weight = 2.0 },
                new() { ItemType = ItemType.EquipmentReinforcementItem, ItemId = 1, Weight = 1.0 }
            },
            SelfCreateRoom = false,
            WaitSeconds = 3,
            JoinWaitMinutes = 10,
            HostWhenNoRoom = false,
            MaxSoloLosses = 3,
            RoomWaitMinutes = 3,
            QuestLevel = 0,
            DropToLowerQuest = false,
            LowerQuestAfterMinutes = 3,
            MaxTaskMinutes = 20
        };
        await SaveSettingAsync(userId, SettingKeys.LocalRaid, localRaid, worldId);

        // 2. Bounty Quest Auto
        var bountyQuestAuto = new GameConfig.BountyQuestAutoConfig
        {
            TargetItems = new List<UserItem>
            {
                new() { ItemType = ItemType.Gold, ItemId = 1 },
                new() { ItemType = ItemType.CurrencyFree, ItemId = 1 },
                new() { ItemType = ItemType.CharacterTrainingMaterial, ItemId = 2 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 4 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 5 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 6 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 7 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 8 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 9 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 10 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 27 },
                new() { ItemType = ItemType.TreasureChest, ItemId = 28 }
            }
        };
        await SaveSettingAsync(userId, SettingKeys.BountyQuestAuto, bountyQuestAuto, worldId);

        // 3. AutoJob (部分开关默认开启)
        var autoJob = new GameConfig.AutoJobModel
        {
            AutoLocalRaid = true,
            AutoPvp = true,
            AutoLegendLeague = true,
            AutoDungeonBattle = true,
            AutoUseItems = true,
            AutoFreeGacha = true,
            AutoBuyShopItem = true,
            AutoReceiveAutoBattleReward = true,
            AutoBossQuickBattle = true,
            AutoBossHighSpeedBattle = true,
            AutoBountyQuestDispatch = true,
            AutoBountyQuestReward = true
        };
        await SaveSettingAsync(userId, SettingKeys.AutoJob, autoJob, worldId);
    }

    #region 便捷方法

    /// <summary>
    /// 获取好友管理设置
    /// </summary>
    public async Task<FriendManageOption> GetFriendManageSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingAsync<FriendManageOption>(userId, SettingKeys.FriendManage, worldId) ?? new FriendManageOption();
    }

    /// <summary>
    /// 获取公会塔设置
    /// </summary>
    public async Task<GuildTowerOption> GetGuildTowerSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingAsync<GuildTowerOption>(userId, SettingKeys.GuildTower, worldId) ?? new GuildTowerOption();
    }

    /// <summary>
    /// 获取地下城战斗设置
    /// </summary>
    public async Task<GameConfig.DungeonBattleConfig> GetDungeonBattleSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingAsync<GameConfig.DungeonBattleConfig>(userId, SettingKeys.DungeonBattle, worldId) ?? new GameConfig.DungeonBattleConfig();
    }

    /// <summary>
    /// 获取自动任务设置
    /// </summary>
    public async Task<GameConfig.AutoJobModel> GetAutoJobSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingAsync<GameConfig.AutoJobModel>(userId, SettingKeys.AutoJob, worldId) ?? new GameConfig.AutoJobModel();
    }

    /// <summary>
    /// 获取道具设置
    /// </summary>
    public async Task<GameConfig.ItemsConfig> GetItemSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingAsync<GameConfig.ItemsConfig>(userId, SettingKeys.Items, worldId) ?? new GameConfig.ItemsConfig();
    }

    /// <summary>
    /// 获取扭蛋设置 (兼容旧的 gacha / GachaConfig 键, 以及聚合在 PlayerOption 里的配置)
    /// </summary>
    public async Task<GameConfig.GachaConfigModel> GetGachaSettingsAsync(long userId, long? worldId = null)
    {
        var own = await GetSettingWithFallbackAsync<GameConfig.GachaConfigModel>(userId, worldId, SettingKeys.Gacha, "gacha", "GachaConfig");
        if (own != null)
        {
            return own;
        }

        var legacy = await GetLegacyPlayerOptionAsync(userId, worldId);
        return legacy?.GachaConfig ?? new GameConfig.GachaConfigModel();
    }

    /// <summary>
    /// 获取商店自动购买设置 (兼容旧的 ShopConfig 键)
    /// </summary>
    public async Task<GameConfig.ShopConfig> GetShopSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingWithFallbackAsync<GameConfig.ShopConfig>(userId, worldId, SettingKeys.Shop, "ShopConfig")
               ?? new GameConfig.ShopConfig();
    }

    /// <summary>
    /// 获取赏金任务自动配置
    /// </summary>
    public async Task<GameConfig.BountyQuestAutoConfig> GetBountyQuestAutoSettingsAsync(long userId, long? worldId = null)
    {
        return await GetSettingAsync<GameConfig.BountyQuestAutoConfig>(userId, SettingKeys.BountyQuestAuto, worldId)
               ?? new GameConfig.BountyQuestAutoConfig();
    }

    /// <summary>
    /// 获取竞技场设置 (兼容旧版聚合在 PlayerOption 里的配置)
    /// </summary>
    public async Task<PvpOption> GetBattleLeagueSettingsAsync(long userId, long? worldId = null)
    {
        return await GetPvpSettingsAsync(userId, SettingKeys.BattleLeague, option => option.BattleLeague, worldId);
    }

    /// <summary>
    /// 获取传奇竞技场设置 (兼容旧版聚合在 PlayerOption 里的配置)
    /// </summary>
    public async Task<PvpOption> GetLegendLeagueSettingsAsync(long userId, long? worldId = null)
    {
        return await GetPvpSettingsAsync(userId, SettingKeys.LegendLeague, option => option.LegendLeague, worldId);
    }

    /// <summary>
    /// 获取悬赏任务设置 (兼容旧版聚合在 PlayerOption 里的配置)
    /// </summary>
    public async Task<BountyQuestOption> GetBountyQuestSettingsAsync(long userId, long? worldId = null)
    {
        var effectiveWorldId = await ResolveWorldIdAsync(userId, worldId);
        var hasWorldSpecific = effectiveWorldId > 0 && await _fsql.Select<PlayerSettingEntity>()
            .Where(s => s.UserId == userId && s.WorldId == effectiveWorldId && s.SettingKey == SettingKeys.BountyQuest)
            .AnyAsync();

        var own = await GetSettingWithFallbackAsync<BountyQuestOption>(userId, worldId, SettingKeys.BountyQuest);
        if (own != null)
        {
            if (effectiveWorldId > 0 && !hasWorldSpecific)
            {
                own.TodayRefreshCount?.Clear();
            }
            return own;
        }

        var legacy = await GetLegacyPlayerOptionAsync(userId, worldId);
        var result = legacy?.BountyQuest ?? new BountyQuestOption();
        if (effectiveWorldId > 0 && !hasWorldSpecific)
        {
            result.TodayRefreshCount?.Clear();
        }
        return result;
    }

    /// <summary>
    /// 获取时空洞窟设置 (兼容旧版聚合在 PlayerOption 里的配置)
    /// </summary>
    public async Task<GameConfig.LocalRaidConfig> GetLocalRaidSettingsAsync(long userId, long? worldId = null)
    {
        var own = await GetSettingWithFallbackAsync<GameConfig.LocalRaidConfig>(userId, worldId, SettingKeys.LocalRaid);
        if (own != null)
        {
            return own;
        }

        var legacy = await GetLegacyPlayerOptionAsync(userId, worldId);
        return legacy?.LocalRaid ?? new GameConfig.LocalRaidConfig();
    }

    private async Task<PvpOption> GetPvpSettingsAsync(long userId, string key, Func<PlayerOption, PvpOption?> legacySelector, long? worldId = null)
    {
        var own = await GetSettingWithFallbackAsync<PvpOption>(userId, worldId, key);
        if (own != null)
        {
            return own;
        }

        var legacy = await GetLegacyPlayerOptionAsync(userId, worldId);
        return (legacy == null ? null : legacySelector(legacy)) ?? new PvpOption();
    }

    private async Task<PlayerOption?> GetLegacyPlayerOptionAsync(long userId, long? worldId = null)
    {
        return await GetSettingWithFallbackAsync<PlayerOption>(userId, worldId, SettingKeys.LegacyPlayerOption,
            SettingKeys.LegacyPlayerOption.ToLowerInvariant());
    }

    #endregion
}
