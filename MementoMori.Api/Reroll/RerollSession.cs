using System.Globalization;
using System.Security.Cryptography;
using MementoMori.Api.Autopilot;
using MementoMori.Api.Extensions;
using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Api.Utils;
using MementoMori.Ortega.Common;
using MementoMori.Ortega.Common.Utils;
using MementoMori.Ortega.Share.Data;
using MementoMori.Ortega.Share.Data.ApiInterface.Auth;
using MementoMori.Ortega.Share.Data.ApiInterface.Battle;
using MementoMori.Ortega.Share.Data.ApiInterface.Character;
using MementoMori.Ortega.Share.Data.ApiInterface.Equipment;
using MementoMori.Ortega.Share.Data.ApiInterface.Gacha;
using MementoMori.Ortega.Share.Data.ApiInterface.LoginBonus;
using MementoMori.Ortega.Share.Data.ApiInterface.Mission;
using MementoMori.Ortega.Share.Data.ApiInterface.Present;
using MementoMori.Ortega.Share.Data.ApiInterface.Quest;
using MementoMori.Ortega.Share.Data.ApiInterface.Tutorial;
using MementoMori.Ortega.Share.Data.ApiInterface.User;
using MementoMori.Ortega.Share.Data.DtoInfo;
using MementoMori.Ortega.Share.Data.Equipment;
using MementoMori.Ortega.Share.Data.Gacha;
using MementoMori.Ortega.Share.Data.Item;
using MementoMori.Ortega.Share.Data.Mission;
using MementoMori.Ortega.Share.Master.Data;
using MementoMori.Ortega.Share.Utils;
using GachaApi = MementoMori.Ortega.Share.Data.ApiInterface.Gacha;
using PresentApi = MementoMori.Ortega.Share.Data.ApiInterface.Present;

namespace MementoMori.Api.Reroll;

public sealed class RerollSession
{
    private static readonly MissionGroupType[] RerollMissionGroups =
    {
        MissionGroupType.Main,
        MissionGroupType.Beginner,
        MissionGroupType.Daily,
        MissionGroupType.Weekly,
        MissionGroupType.Limited,
        MissionGroupType.NewCharacter,
        MissionGroupType.Panel
    };

    private readonly NetworkManager _nm;
    private readonly VersionService _versionService;
    private readonly ILogger<RerollSession> _logger;
    private readonly IReadOnlyDictionary<string, string> _enTexts;
    private readonly TimeManager _timeManager = new();

    private readonly HashSet<long> _openedContentIds = new();
    private readonly HashSet<long> _clearedTutorialIds = new();
    private readonly HashSet<MissionGroupType> _activeMissionGroups = new();
    private readonly List<GachaResultItem> _allDrawnItems = new();
    private readonly List<UserItem> _allReleasedOrAddedItems = new();

    private int _attemptNumber;
    private string _logPrefix = "[A0]";
    private bool _autoBattleReady;

    public RerollSession(
        NetworkManager networkManager,
        VersionService versionService,
        ILogger<RerollSession> logger,
        IReadOnlyDictionary<string, string> enTexts)
    {
        _nm = networkManager;
        _versionService = versionService;
        _logger = logger;
        _enTexts = enTexts;
    }

    public async Task<RerollAttemptResult> RunAsync(
        int attemptNumber,
        int authToken,
        RerollOptions options,
        TargetRule targetRule,
        TargetRule? nearMissRule,
        bool queryDropRates,
        SharedRequestThrottle? authBaseThrottle,
        CancellationToken cancellationToken)
    {
        _attemptNumber = attemptNumber;
        _logPrefix = $"[A{attemptNumber}]";
        var sw = System.Diagnostics.Stopwatch.StartNew();

        long userId = 0;
        long playerId = 0;
        var clientKey = string.Empty;
        string? linkPassword = null;
        var linked = false;
        var linkVerified = false;
        var tutorialPulls = 0;
        var platinumPulls = 0;
        PlatinumRateSummary? platinumRates = null;
        PullResourceSnapshot? resourcesBeforePlatinum = null;
        PullResourceSnapshot? resourcesAfterPlatinum = null;

        try
        {
            _nm.ConfigureRequestDelay(options.DelayMs, options.JitterMs, authBaseThrottle);
            _nm.SetCultureInfo(CultureInfo.GetCultureInfo("en-US"));

            var timeServerId = options.WorldId / 1000;
            var timeServerMb = TimeServerTable.GetById(timeServerId)
                ?? throw new InvalidOperationException($"TimeServerMB not found for TimeServerId={timeServerId} (WorldId={options.WorldId})");
            _timeManager.SetTimeServerMb(timeServerMb);

            // Step 1: auth/createUser
            var countryCodes = BuildCountryCandidates(timeServerMb);
            CreateUserResponse? createUserResp = null;
            string usedCountryCode = countryCodes[0];
            foreach (var cc in countryCodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    usedCountryCode = cc;
                    createUserResp = await _nm.SendRequest<CreateUserRequest, CreateUserResponse>(new CreateUserRequest
                    {
                        AdverisementId = Guid.NewGuid().ToString("D"),
                        AppVersion = _versionService.AppVersion,
                        CountryCode = cc,
                        DeviceToken = string.Empty,
                        DisplayLanguage = LanguageType.enUS,
                        ModelName = "API",
                        OSVersion = "Windows 10",
                        SteamTicket = string.Empty,
                        AuthToken = authToken
                    });
                    break;
                }
                catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode is ErrorCode.AuthInvalidCountryCode or ErrorCode.AuthInvalidCountryCodeOnApk)
                {
                    Log($"CountryCode '{cc}' rejected ({ex.ErrorCode}), trying next candidate...");
                }
            }

            if (createUserResp == null)
                throw new InvalidOperationException($"auth/createUser failed for all country codes [{string.Join(",", countryCodes)}]");

            userId = createUserResp.UserId;
            clientKey = createUserResp.ClientKey;
            _nm.UserId = userId;
            Log($"Step 1 auth/createUser OK: UserId={userId}, Country={usedCountryCode}, RecommendWorld={createUserResp.RecommendWorldId}, OrtegaUuid={_nm.MoriHttpClientHandler.OrtegaUuid}");

            // Step 2: auth/createWorldPlayer (no tutorial skip)
            var playerName = GeneratePlayerName();
            var createWorldResp = await _nm.SendRequest<CreateWorldPlayerRequest, CreateWorldPlayerResponse>(
                new CreateWorldPlayerRequest
                {
                    WorldId = options.WorldId,
                    Name = playerName,
                    Comment = string.Empty,
                    DeepLinkId = 0,
                    SteamTicket = string.Empty
                });

            playerId = createWorldResp.PlayerId;
            _nm.PlayerId = playerId;
            Log($"Step 2 auth/createWorldPlayer OK: WorldId={options.WorldId}, PlayerId={playerId}, Name={playerName}, CanSkipTutorial={createWorldResp.CanSkipTutorial}, ApiHost={createWorldResp.ApiHost}");

            // Step 3: Set Game API host -> user/loginPlayer -> user/getUserData
            if (!string.IsNullOrWhiteSpace(createWorldResp.ApiHost))
            {
                _nm.SetGameApiHost(createWorldResp.ApiHost);
            }
            else
            {
                await _nm.SetServerHostAsync(options.WorldId);
            }

            var loginPlayerResp = await _nm.SendRequest<LoginPlayerRequest, LoginPlayerResponse>(
                new LoginPlayerRequest
                {
                    PlayerId = playerId,
                    Password = createWorldResp.Password,
                    SteamTicket = string.Empty
                });
            SyncTutorialState(_nm.UserSyncData);

            var userDataResp = await _nm.SendRequest<GetUserDataRequest, GetUserDataResponse>(new GetUserDataRequest());
            SyncTutorialState(_nm.UserSyncData);
            var ownedSummary = string.Join(", ", (_nm.UserSyncData.UserCharacterDtoInfos ?? new())
                .Select(c => $"{c.CharacterId}:{SafeItemName(ItemType.Character, c.CharacterId)}(Lv{c.Level},{c.RarityFlags})"));
            var deckSummary = string.Join(", ", (_nm.UserSyncData.UserDeckDtoInfos ?? new())
                .Select(d => $"{d.DeckUseContentType}(#{d.DeckNo}):[{string.Join(",", d.GetCharacterIds())}]"));
            Log($"Step 3 LoginPlayer + GetUserData OK: BossMaxQuest={_nm.UserSyncData.UserBattleBossDtoInfo?.BossClearMaxQuestId}, Chars=[{ownedSummary}], Decks=[{deckSummary}], Items={_nm.UserSyncData.UserItemDtoInfo?.Count ?? 0}, ClearedTutorials=[{string.Join(",", _clearedTutorialIds.OrderBy(x => x))}], OpenedContents=[{string.Join(",", _openedContentIds.OrderBy(x => x))}]");

            if (attemptNumber == 1)
            {
                LogMasterDiagnostics();
            }

            // Step 4: Walk stages 1-1 through 2-1 faithfully
            var chapter1Quests = (QuestTable.GetArray() ?? Array.Empty<QuestMB>())
                .Where(q => q.IsIgnore != true && q.ChapterId == 1)
                .OrderBy(q => q.Id)
                .ToList();
            var chapter2Quests = (QuestTable.GetArray() ?? Array.Empty<QuestMB>())
                .Where(q => q.IsIgnore != true && q.ChapterId == 2)
                .OrderBy(q => q.Id)
                .ToList();

            if (chapter1Quests.Count < 12 || chapter2Quests.Count < 1)
                throw new InvalidOperationException($"Unexpected QuestTable counts: Ch1={chapter1Quests.Count}, Ch2={chapter2Quests.Count}");

            long QuestIdAt(int oneBasedStage) => oneBasedStage <= 12
                ? chapter1Quests[oneBasedStage - 1].Id
                : chapter2Quests[0].Id;

            await SyncOpenContentsForQuestAsync(0, cancellationToken);

            // 1-1: Include Illya & Monica in deck, clear 1-1
            await SavePartyByNamesAsync(new[] { "Illya", "Monica" });
            await ClearStageAsync(QuestIdAt(1), "1-1", cancellationToken);

            // 1-2: Include Iris in deck, clear 1-2
            await SavePartyByNamesAsync(new[] { "Illya", "Monica", "Iris" });
            await ClearStageAsync(QuestIdAt(2), "1-2", cancellationToken);

            // 1-3: Include Rosalie in deck, clear 1-3
            await SavePartyByNamesAsync(new[] { "Illya", "Monica", "Iris", "Rosalie" });
            await ClearStageAsync(QuestIdAt(3), "1-3", cancellationToken);

            // 1-4: Level Illya to Lv2, equip all available gear, clear 1-4
            var illya = FindOwnedCharacterByName("Illya", ClientConst.Tutorial.MemoryCharacterId);
            if (illya != null)
            {
                await LevelCharacterUpToAsync(illya.Guid, 2, "Illya");
            }
            await TryClearTutorialAsync(OrtegaConst.Tutorial.LevelUpTutorialId, "LevelUp");
            await EquipBestGearForPartyAsync();
            await TryClearTutorialAsync(OrtegaConst.Tutorial.ChangeEquipmentTutorialId, "ChangeEquipment");
            await ClearStageAsync(QuestIdAt(4), "1-4", cancellationToken);

            // 1-5: Change town 1 appearance (quest/mapBuilding), clear 1-5
            var town1BuildingId = ResolveBuildingId(chapter1Quests.Take(4), excludeBuildingId: 0);
            if (town1BuildingId > 0)
            {
                await ChangeMapBuildingAsync(town1BuildingId, "Town 1");
            }
            await TryClearTutorialAsync(ClientConst.TutorialId.Building, "Building");
            await ClearStageAsync(QuestIdAt(5), "1-5", cancellationToken);

            // 1-6..1-8: Level Iris to Lv11, clear 1-6..1-8
            for (var stage = 6; stage <= 8; stage++)
            {
                var iris = FindOwnedCharacterByName("Iris");
                if (iris != null && iris.Level < 11)
                {
                    await LevelCharacterUpToAsync(iris.Guid, 11, "Iris");
                }
                await EquipBestGearForPartyAsync();
                await ClearStageAsync(QuestIdAt(stage), $"1-{stage}", cancellationToken);
            }

            // 1-9: Read Illya's memory story, clear 1-9
            await TryClearTutorialAsync(ClientConst.TutorialId.Memory, "Memory");
            await ReadIllyaMemoryStoryAsync(illya?.CharacterId ?? ClientConst.Tutorial.MemoryCharacterId);
            await ClearStageAsync(QuestIdAt(9), "1-9", cancellationToken);

            // 1-10..1-12: Change town 2 appearance, level Rosalie to Lv11, clear 1-10..1-12
            var town2BuildingId = ResolveBuildingId(chapter1Quests.Skip(4).Take(5), excludeBuildingId: town1BuildingId);
            if (town2BuildingId > 0)
            {
                await ChangeMapBuildingAsync(town2BuildingId, "Town 2");
            }
            for (var stage = 10; stage <= 12; stage++)
            {
                var rosalie = FindOwnedCharacterByName("Rosalie");
                if (rosalie != null && rosalie.Level < 11)
                {
                    await LevelCharacterUpToAsync(rosalie.Guid, 11, "Rosalie");
                }
                await EquipBestGearForPartyAsync();
                await ClearStageAsync(QuestIdAt(stage), $"1-{stage}", cancellationToken);
            }

            // Tutorial 10x gacha
            await SyncOpenContentsForQuestAsync(QuestIdAt(12), cancellationToken);
            await TryClearTutorialAsync(OrtegaConst.Tutorial.NextChapterTutorialId, "NextChapter", cancellationToken);
            await TryClearTutorialAsync(OrtegaConst.Tutorial.GiveGachaTicketTutorialId, "GiveGachaTicket", cancellationToken);
            if (!_clearedTutorialIds.Contains(16))
            {
                // Server throws UncaughtException on FooterGacha (id=16) when called immediately after GiveGachaTicket (id=10)
                await Task.Delay(2000, cancellationToken);
            }
            await TryClearTutorialAsync(16, "FooterGacha", cancellationToken);
            Log($"Pre-TutorialGacha state: BossMax={_nm.UserSyncData.UserBattleBossDtoInfo?.BossClearMaxQuestId}, Cleared=[{string.Join(",", _clearedTutorialIds.OrderBy(x => x))}], Items=[{FormatItems(_nm.UserSyncData.UserItemDtoInfo?.Where(i => i.ItemType is ItemType.GachaTicket or ItemType.CurrencyFree))}]");
            tutorialPulls = await PullTutorialGachaAsync(cancellationToken);

            // Refresh team with best available characters (preserving leveled units) & gear before 2-1
            await BuildStrongestEarlyDeckAsync();
            await EquipBestGearForPartyAsync();

            // Claim missions (mission/getMissionInfo + mission/rewardMission)
            await TryClearTutorialAsync(ClientConst.TutorialId.Mission, "Mission");
            await ClaimAllMissionsAsync("Pre-2-1", cancellationToken);

            // Clear 2-1
            await ClearStageAsync(QuestIdAt(13), "2-1", cancellationToken);
            await TryClearTutorialAsync(OrtegaConst.Tutorial.NextChapterTutorialId, "NextChapter");
            await SyncOpenContentsForQuestAsync(QuestIdAt(13), cancellationToken);

            // Post-2-1: getMypage -> presents -> limited & monthly login bonuses -> follow-up missions
            var mypageResp = await _nm.SendRequest<GetMypageRequest, GetMypageResponse>(
                new GetMypageRequest { LanguageType = LanguageType.enUS });
            Log($"Step 11 user/getMypage OK: ReceivableLimitedLoginBonusId={mypageResp.ReceivableLimitedLoginBonusId}, Icons={mypageResp.MypageInfo?.MypageIconInfos?.Count ?? 0}, FreeDiamonds={_nm.UserSyncData.GetUserItemCount(ItemType.CurrencyFree)}");

            await ClaimPresentsAsync(cancellationToken);
            await ClaimLoginBonusesAsync(mypageResp, cancellationToken);
            await ClaimAllMissionsAsync("Post-2-1", cancellationToken);
            await ClaimPresentsAsync(cancellationToken);

            // Snapshot diamonds & all gacha tickets BEFORE pulling Platinum Gacha
            resourcesBeforePlatinum = CapturePullResourceSnapshot();
            Log($"Resources BEFORE Platinum Gacha: {resourcesBeforePlatinum.Format()}");

            // Pull Platinum Gacha 30x+ (tickets + free diamonds)
            (platinumPulls, platinumRates) = await PullPlatinumGachaAsync(targetRule, queryDropRates, cancellationToken);

            // Snapshot diamonds & all gacha tickets AFTER pulling Platinum Gacha
            resourcesAfterPlatinum = CapturePullResourceSnapshot(resourcesBeforePlatinum);
            Log($"Resources AFTER Platinum Gacha: {resourcesAfterPlatinum.Format()}");

            // Step 5: Count copies of target characters & summarize SRs
            var (counts, targetSummaries, pulledSrs) = ComputeCharacterSummaries(targetRule, nearMissRule);
            Log($"Pull summary: TutorialPulls={tutorialPulls}, PlatinumPulls={platinumPulls}, Targets=[{string.Join(", ", targetSummaries.Select(s => $"{s.Name}:{s.TotalCopies}(roster={s.RosterCopies},drawn={s.DrawnCopies},frags={s.FragmentCount})"))}], SRs=[{string.Join(", ", pulledSrs.Select(s => $"{s.Name} x{s.TotalCopies}"))}]");

            var isTargetHit = targetRule.IsSatisfied(counts);
            var isNearMiss = !isTargetHit && nearMissRule != null && nearMissRule.IsSatisfied(counts);
            var matchType = isTargetHit
                ? RerollMatchType.Target
                : isNearMiss
                    ? RerollMatchType.NearMiss
                    : options.TestLink
                        ? RerollMatchType.TestLink
                        : RerollMatchType.None;

            // Step 6: Link via auth/addSnsAccount (SnsType.OrtegaId) on hit, near-miss, or --test-link
            if (matchType != RerollMatchType.None)
            {
                linkPassword = GenerateLinkPassword(12);
                (linked, linkVerified) = await LinkOrtegaAccountAsync(userId, clientKey, linkPassword);
                Log($"Step 6 Link result ({matchType}): LinkId(UserId)={userId}, LinkPassword={linkPassword}, ClientKey={clientKey}, Linked={linked}, Verified={linkVerified}, PulledSRs=[{string.Join(", ", pulledSrs.Select(s => $"{s.Name} x{s.TotalCopies}"))}]");
            }

            sw.Stop();
            return new RerollAttemptResult
            {
                AttemptNumber = attemptNumber,
                Success = true,
                MatchType = matchType,
                WorldId = options.WorldId,
                UserId = userId,
                PlayerId = playerId,
                ClientKey = clientKey,
                LinkPassword = linkPassword,
                Linked = linked,
                LinkVerified = linkVerified,
                Elapsed = sw.Elapsed,
                HttpRequestCount = _nm.MoriHttpClientHandler.RequestCount,
                TutorialGachaPulls = tutorialPulls,
                PlatinumGachaPulls = platinumPulls,
                CharacterCounts = counts,
                TargetSummaries = targetSummaries,
                PulledSrs = pulledSrs,
                PlatinumRates = platinumRates,
                ResourcesBeforePlatinum = resourcesBeforePlatinum,
                ResourcesAfterPlatinum = resourcesAfterPlatinum
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new RerollAttemptResult
            {
                AttemptNumber = attemptNumber,
                Success = false,
                Error = "Cancelled",
                WorldId = options.WorldId,
                UserId = userId,
                PlayerId = playerId,
                ClientKey = clientKey,
                Elapsed = sw.Elapsed,
                HttpRequestCount = _nm.MoriHttpClientHandler.RequestCount,
                TutorialGachaPulls = tutorialPulls,
                PlatinumGachaPulls = platinumPulls,
                PlatinumRates = platinumRates,
                ResourcesBeforePlatinum = resourcesBeforePlatinum,
                ResourcesAfterPlatinum = resourcesAfterPlatinum
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogError(ex, "{Prefix} Attempt failed at {Elapsed:F1}s: {Message}", _logPrefix, sw.Elapsed.TotalSeconds, ex.Message);
            return new RerollAttemptResult
            {
                AttemptNumber = attemptNumber,
                Success = false,
                Error = ex.Message,
                WorldId = options.WorldId,
                UserId = userId,
                PlayerId = playerId,
                ClientKey = clientKey,
                Elapsed = sw.Elapsed,
                HttpRequestCount = _nm.MoriHttpClientHandler.RequestCount,
                TutorialGachaPulls = tutorialPulls,
                PlatinumGachaPulls = platinumPulls,
                PlatinumRates = platinumRates,
                ResourcesBeforePlatinum = resourcesBeforePlatinum,
                ResourcesAfterPlatinum = resourcesAfterPlatinum
            };
        }
    }

    private void Log(string message) => _logger.LogInformation("{Prefix} {Message}", _logPrefix, message);

    private void LogMasterDiagnostics()
    {
        var openEntries = (OpenContentTable.GetArray() ?? Array.Empty<OpenContentMB>())
            .Where(o => o.IsIgnore != true && o.OpenContentType == OpenContentType.QuestClear && o.OpenContentValue <= 20)
            .OrderBy(o => o.OpenContentValue)
            .ThenBy(o => o.Id)
            .Select(o => $"id={o.Id}:Q<={o.OpenContentValue}:{o.OpenCommandType}:tut={o.TutorialId}");
        Log($"Master OpenContent(QuestClear<=20): [{string.Join(", ", openEntries)}]");

        var quests = (QuestTable.GetArray() ?? Array.Empty<QuestMB>())
            .Where(q => q.IsIgnore != true && q.ChapterId <= 2 && q.Id <= 15)
            .OrderBy(q => q.Id)
            .Select(q => $"id={q.Id}(ch{q.ChapterId},bldg={q.QuestMapBuildingId})");
        Log($"Master Quests(<=15): [{string.Join(", ", quests)}]");

        var buildings = (QuestMapBuildingTable.GetArray() ?? Array.Empty<QuestMapBuildingMB>())
            .Where(b => b.Id <= 5)
            .OrderBy(b => b.Id)
            .Select(b => $"id={b.Id}(def={b.DefaultTypeId},s1={b.SelectTypeId1},s2={b.SelectTypeId2},s3={b.SelectTypeId3})");
        Log($"Master QuestMapBuildings(<=5): [{string.Join(", ", buildings)}]");
    }

    private void SyncTutorialState(UserSyncData? data)
    {
        if (data == null) return;
        if (data.ClearedTutorialIdList != null)
        {
            foreach (var id in data.ClearedTutorialIdList) _clearedTutorialIds.Add(id);
        }
        if (data.UserOpenContentDtoInfos != null)
        {
            foreach (var info in data.UserOpenContentDtoInfos) _openedContentIds.Add(info.OpenContentId);
        }
    }

    private async Task SyncOpenContentsForQuestAsync(long clearedQuestId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pending = (OpenContentTable.GetArray() ?? Array.Empty<OpenContentMB>())
            .Where(o => o.IsIgnore != true
                        && o.OpenContentType == OpenContentType.QuestClear
                        && o.OpenContentValue <= clearedQuestId
                        && !_openedContentIds.Contains(o.Id))
            .OrderBy(o => o.OpenContentValue)
            .ThenBy(o => o.Id)
            .Select(o => o.Id)
            .ToList();

        if (pending.Count == 0) return;

        try
        {
            await _nm.SendRequest<OpenContentRequest, OpenContentResponse>(new OpenContentRequest { OpenContentIdList = pending });
            SyncTutorialState(_nm.UserSyncData);
            foreach (var id in pending) _openedContentIds.Add(id);
            Log($"tutorial/openContent batch OK for quest<={clearedQuestId}: [{string.Join(",", pending)}]");
        }
        catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode is ErrorCode.TutorialOpenContentAlready or ErrorCode.TutorialOpenContentInvalidRequest)
        {
            // Fallback one-by-one so already-opened or conditional entries don't block new ones
            foreach (var id in pending)
            {
                try
                {
                    await _nm.SendRequest<OpenContentRequest, OpenContentResponse>(new OpenContentRequest { OpenContentIdList = new List<long> { id } });
                    SyncTutorialState(_nm.UserSyncData);
                    _openedContentIds.Add(id);
                }
                catch (NetworkManager.ApiErrorException singleEx) when (singleEx.ErrorCode == ErrorCode.TutorialOpenContentAlready)
                {
                    _openedContentIds.Add(id);
                }
                catch (NetworkManager.ApiErrorException singleEx) when (singleEx.ErrorCode == ErrorCode.TutorialOpenContentInvalidRequest)
                {
                    Log($"tutorial/openContent id={id} skipped ({singleEx.ErrorCode})");
                }
            }
        }
    }

    private async Task TryClearTutorialAsync(long tutorialId, string label, CancellationToken ct = default)
    {
        if (tutorialId <= 0 || _clearedTutorialIds.Contains(tutorialId)) return;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await _nm.SendRequest<ClearTutorialRequest, ClearTutorialResponse>(new ClearTutorialRequest { ClearTutorialId = tutorialId });
                SyncTutorialState(_nm.UserSyncData);
                _clearedTutorialIds.Add(tutorialId);
                Log($"tutorial/clearTutorial OK: {label} (id={tutorialId})");
                return;
            }
            catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode == ErrorCode.TutorialClearTutorialAlreadyCleared)
            {
                _clearedTutorialIds.Add(tutorialId);
                Log($"tutorial/clearTutorial already cleared: {label} (id={tutorialId})");
                return;
            }
            catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode == ErrorCode.TutorialClearTutorialInvalidTutorialId)
            {
                Log($"tutorial/clearTutorial skipped ({ex.ErrorCode}): {label} (id={tutorialId})");
                return;
            }
            catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode == ErrorCode.UncaughtException && attempt == 0)
            {
                Log($"tutorial/clearTutorial {label} (id={tutorialId}) returned {ex.ErrorCode}; waiting 2500ms and retrying once...");
                await Task.Delay(2500, ct);
            }
        }
    }

    private UserCharacterDtoInfo? FindOwnedCharacterByName(string englishName, long fallbackCharacterId = 0)
    {
        var owned = _nm.UserSyncData.UserCharacterDtoInfos ?? new List<UserCharacterDtoInfo>();
        var needle = RerollOptions.Normalize(englishName);
        var match = owned
            .Select(c => (Dto: c, Mb: CharacterTable.GetById(c.CharacterId)))
            .Where(x => x.Mb != null && RerollOptions.Normalize(RerollOptions.GetEnglishShortName(x.Mb, _enTexts)) == needle)
            .OrderByDescending(x => x.Mb!.CharacterType == CharacterType.Normal)
            .ThenByDescending(x => x.Dto.Level)
            .ThenByDescending(x => x.Dto.RarityFlags)
            .Select(x => x.Dto)
            .FirstOrDefault();

        if (match != null) return match;
        if (fallbackCharacterId > 0)
            return owned.FirstOrDefault(c => c.CharacterId == fallbackCharacterId);
        return null;
    }

    private async Task SavePartyByNamesAsync(IEnumerable<string> names)
    {
        var chars = new List<UserCharacterDtoInfo>();
        foreach (var name in names)
        {
            var c = FindOwnedCharacterByName(name);
            if (c != null && chars.All(x => x.Guid != c.Guid))
                chars.Add(c);
        }

        if (chars.Count == 0)
            chars = (_nm.UserSyncData.UserCharacterDtoInfos ?? new List<UserCharacterDtoInfo>()).Take(5).ToList();

        await SaveBossAndAutoDecksAsync(chars);
    }

    private async Task BuildStrongestEarlyDeckAsync()
    {
        var owned = _nm.UserSyncData.UserCharacterDtoInfos ?? new List<UserCharacterDtoInfo>();
        var team = owned
            .GroupBy(c => c.CharacterId)
            .Select(g => g.OrderByDescending(x => x.Level).ThenByDescending(x => x.RarityFlags).First())
            .OrderByDescending(x => x.Level)
            .ThenByDescending(x => x.RarityFlags)
            .Take(5)
            .ToList();
        if (team.Count > 0)
            await SaveBossAndAutoDecksAsync(team);
    }

    private async Task SaveBossAndAutoDecksAsync(List<UserCharacterDtoInfo> team)
    {
        var guids = team.Take(5).Select(c => c.Guid).ToList();
        if (guids.Count == 0) return;

        var existing = _nm.UserSyncData.UserDeckDtoInfos?.FirstOrDefault(d => d.DeckUseContentType == DeckUseContentType.Boss);
        if (existing != null && existing.GetUserCharacterGuids().SequenceEqual(guids)) return;

        await _nm.SendRequest<SaveUsedDeckRequest, SaveUsedDeckResponse>(new SaveUsedDeckRequest
        {
            DeckUseContentType = DeckUseContentType.Boss,
            DeckNo = existing?.DeckNo ?? 1,
            UserCharacterGuids = guids
        });
        Log($"SaveUsedDeck(Boss) OK: [{string.Join(", ", team.Take(5).Select(c => SafeItemName(ItemType.Character, c.CharacterId)))}]");
    }

    private async Task ClearStageAsync(long questId, string label, CancellationToken ct)
    {
        for (var retry = 0; retry < 3; retry++)
        {
            ct.ThrowIfCancellationRequested();
            if (_nm.UserSyncData.UserBattleBossDtoInfo?.BossClearMaxQuestId >= questId)
            {
                Log($"Stage {label} (questId={questId}) already cleared");
                await SyncOpenContentsForQuestAsync(questId, ct);
                return;
            }

            await _nm.SendRequest<GetQuestInfoRequest, GetQuestInfoResponse>(new GetQuestInfoRequest { TargetQuestId = questId });
            var bossResp = await _nm.SendRequest<BossRequest, BossResponse>(new BossRequest { QuestId = questId });
            SyncTutorialState(_nm.UserSyncData);
            var win = bossResp.BattleResult?.SimulationResult?.BattleEndInfo?.IsWinAttacker() == true;
            Log($"Stage {label} (questId={questId}) attempt {retry + 1}: {(win ? "WIN" : "LOSE")} (BossClearMaxQuestId={_nm.UserSyncData.UserBattleBossDtoInfo?.BossClearMaxQuestId})");

            if (win)
            {
                if (!_autoBattleReady && questId is 1 or 4 or 8 or 12)
                {
                    await TryInitAutoBattleAsync(label);
                }

                if (_autoBattleReady)
                {
                    try
                    {
                        var nextResp = await _nm.SendRequest<NextQuestRequest, NextQuestResponse>(new NextQuestRequest());
                        SyncTutorialState(_nm.UserSyncData);
                        Log($"battle/nextQuest OK ({label}): CurrentQuestId={nextResp.UserBattleAuto?.CurrentQuestId}, CurrentMaxQuestId={nextResp.UserBattleAuto?.CurrentMaxQuestId}");
                    }
                    catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode is ErrorCode.BattleAutoNextQuestNotFound or ErrorCode.CommonNotFoundDto)
                    {
                        Log($"battle/nextQuest ({label}): {ex.ErrorCode}");
                    }
                }

                await SyncOpenContentsForQuestAsync(questId, ct);
                return;
            }

            // On rare RNG loss, equip dropped gear and top up starter levels before retrying
            await EquipBestGearForPartyAsync();
            foreach (var name in new[] { "Iris", "Rosalie", "Illya" })
            {
                var c = FindOwnedCharacterByName(name);
                if (c != null && c.Level < 15)
                {
                    await LevelCharacterUpToAsync(c.Guid, (int) Math.Min(15, c.Level + 3), name);
                }
            }
        }

        throw new InvalidOperationException($"Failed to clear stage {label} (questId={questId}) after 3 attempts.");
    }

    private async Task<AutoResponse?> TryInitAutoBattleAsync(string stageLabel)
    {
        try
        {
            var resp = await _nm.SendRequest<AutoRequest, AutoResponse>(new AutoRequest());
            _autoBattleReady = true;
            Log($"battle/auto OK ({stageLabel}): CurrentQuestId={resp.UserBattleAuto?.CurrentQuestId}, CurrentMaxQuestId={resp.UserBattleAuto?.CurrentMaxQuestId}");
            return resp;
        }
        catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode is not ErrorCode.UncaughtException and not ErrorCode.CommonNoSession)
        {
            Log($"battle/auto ({stageLabel}) returned {ex.ErrorCode}");
            return null;
        }
    }

    private async Task LevelCharacterUpToAsync(string charGuid, int targetLevel, string label)
    {
        var data = _nm.UserSyncData;
        var c = data.UserCharacterDtoInfos?.FirstOrDefault(x => x.Guid == charGuid);
        if (c == null || c.Level >= targetLevel) return;

        var cap = OrtegaConst.LevelLink.MaxCharacterLevel.GetValueOrDefault(c.RarityFlags, 240);
        var clampedTarget = Math.Min(targetLevel, (int) cap);
        var levelTable = CharacterLevelTable.GetArray() ?? Array.Empty<CharacterLevelMB>();

        var dest = (int) c.Level;
        var spent = new Dictionary<(ItemType, long), long>();
        for (var lv = (int) c.Level + 1; lv <= clampedTarget; lv++)
        {
            var cost = levelTable.FirstOrDefault(d => d.Level == lv);
            if (cost == null) break;
            if (cost.RequiredItemList != null)
            {
                foreach (var item in cost.RequiredItemList)
                {
                    var key = (item.ItemType, item.ItemId);
                    spent[key] = spent.GetValueOrDefault(key) + item.ItemCount;
                }
            }
            if (spent.Any(kv => data.GetUserItemCount(kv.Key.Item1, kv.Key.Item2) < kv.Value))
                break;
            dest = lv;
        }

        if (dest <= c.Level) return;

        await _nm.SendRequest<BulkLevelUpRequest, BulkLevelUpResponse>(new BulkLevelUpRequest
        {
            UserCharacterGuid = c.Guid,
            DestinationLevel = dest
        });
        SyncTutorialState(_nm.UserSyncData);
        Log($"LevelUp {label}: Lv{c.Level} -> Lv{dest}");
    }

    private async Task EquipBestGearForPartyAsync()
    {
        var data = _nm.UserSyncData;
        var team = data.GetMainTeam();
        if (team.Count == 0) return;

        foreach (var c in team)
        {
            data = _nm.UserSyncData;
            var charMb = CharacterTable.GetById(c.CharacterId);
            if (charMb == null) continue;

            var job = charMb.JobFlags;
            var level = data.GetEffectiveLevel(c);
            var changes = new List<EquipmentChangeInfo>();

            foreach (var (slot, current) in GetEquipmentBySlotSafe(data, c.Guid))
            {
                var currentPower = current == null ? -1 : EquipmentTable.GetById(current.EquipmentId)?.PerformancePoint ?? -1;
                bool Fits(EquipmentMB mb) => mb.SlotType == slot && (mb.EquippedJobFlags & job) != 0 && mb.EquipmentLv <= level && mb.PerformancePoint > currentPower;

                var bestItem = (data.UserItemDtoInfo ?? new List<UserItemDtoInfo>())
                    .Where(d => d.ItemType == ItemType.Equipment && d.ItemCount > 0)
                    .Select(d => EquipmentTable.GetById(d.ItemId))
                    .Where(mb => mb != null && Fits(mb))
                    .MaxBy(mb => mb!.PerformancePoint);

                var bestDto = (data.UserEquipmentDtoInfos ?? new List<UserEquipmentDtoInfo>())
                    .Where(d => string.IsNullOrEmpty(d.CharacterGuid))
                    .Select(d => (dto: d, mb: EquipmentTable.GetById(d.EquipmentId)))
                    .Where(x => x.mb != null && Fits(x.mb!))
                    .OrderByDescending(x => x.mb!.PerformancePoint)
                    .FirstOrDefault();

                if (bestItem == null && bestDto.dto == null) continue;

                var useDto = bestDto.dto != null && (bestItem == null || bestDto.mb!.PerformancePoint >= bestItem.PerformancePoint);
                var mb = useDto ? bestDto.mb! : bestItem!;
                changes.Add(new EquipmentChangeInfo
                {
                    EquipmentGuid = useDto ? bestDto.dto!.Guid : null,
                    EquipmentId = mb.Id,
                    EquipmentSlotType = slot,
                    IsInherit = current != null && (!useDto || bestDto.dto!.ReinforcementLv == 0),
                    EquipmentInheritanceTypeList = null
                });
            }

            if (changes.Count == 0) continue;

            try
            {
                await _nm.SendRequest<ChangeEquipmentRequest, ChangeEquipmentResponse>(new ChangeEquipmentRequest
                {
                    UserCharacterGuid = c.Guid,
                    EquipmentChangeInfos = changes
                });
                SyncTutorialState(_nm.UserSyncData);
                Log($"Equipped {changes.Count} gear slot(s) on {RerollOptions.GetEnglishShortName(charMb, _enTexts)}");
            }
            catch (NetworkManager.ApiErrorException ex)
            {
                Log($"Equip gear on {RerollOptions.GetEnglishShortName(charMb, _enTexts)} skipped: {ex.ErrorCode}");
            }
        }
    }

    private static Dictionary<EquipmentSlotType, UserEquipmentDtoInfo?> GetEquipmentBySlotSafe(UserSyncData data, string characterGuid)
    {
        var result = EnumUtil.GetValueList<EquipmentSlotType>().ToDictionary(s => s, _ => (UserEquipmentDtoInfo?) null);
        if (data.UserEquipmentDtoInfos == null) return result;
        foreach (var e in data.UserEquipmentDtoInfos.Where(d => d.CharacterGuid == characterGuid))
        {
            var mb = EquipmentTable.GetById(e.EquipmentId);
            if (mb != null) result[mb.SlotType] = e;
        }
        return result;
    }

    private static long ResolveBuildingId(IEnumerable<QuestMB> quests, long excludeBuildingId)
    {
        return quests
            .Select(q => q.QuestMapBuildingId)
            .FirstOrDefault(id => id > 0 && id != excludeBuildingId);
    }

    private async Task ChangeMapBuildingAsync(long buildingId, string label)
    {
        var mb = QuestMapBuildingTable.GetById(buildingId);
        var indices = mb != null
            ? new[] { 1, 0, 2 }.Where(idx => idx switch
            {
                0 => mb.SelectTypeId1 > 0,
                1 => mb.SelectTypeId2 > 0,
                2 => mb.SelectTypeId3 > 0,
                _ => false
            }).DefaultIfEmpty(1).ToArray()
            : new[] { 1, 0 };

        foreach (var selectedIndex in indices)
        {
            try
            {
                var resp = await _nm.SendRequest<MapBuildingRequest, MapBuildingResponse>(new MapBuildingRequest
                {
                    QuestMapBuildingId = buildingId,
                    SelectedIndex = selectedIndex
                });
                SyncTutorialState(_nm.UserSyncData);
                Log($"quest/mapBuilding {label} (id={buildingId}, idx={selectedIndex}) OK, rewards={resp.RewardItems?.Count ?? 0}");
                return;
            }
            catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode is not ErrorCode.UncaughtException and not ErrorCode.CommonNoSession)
            {
                Log($"quest/mapBuilding {label} (id={buildingId}, idx={selectedIndex}) returned {ex.ErrorCode}");
            }
        }
    }

    private async Task ReadIllyaMemoryStoryAsync(long illyaCharId)
    {
        var book = _nm.UserSyncData.UserCharacterBookDtoInfos?.FirstOrDefault(b => b.CharacterId == illyaCharId);
        Log($"Illya Memory pre-check: BossMax={_nm.UserSyncData.UserBattleBossDtoInfo?.BossClearMaxQuestId}, Book=(Lv={book?.MaxCharacterLevel}, Ep={book?.MaxEpisodeId}, Rarity={book?.MaxCharacterRarityFlags})");
        var stories = CharacterStoryTable.GetListByCharacterId(illyaCharId)
            .Where(s => s.IsIgnore != true)
            .OrderBy(s => s.EpisodeId)
            .ToList();
        var ep1 = stories.FirstOrDefault();
        if (ep1 == null)
        {
            Log($"No CharacterStoryMB found for characterId={illyaCharId}");
            return;
        }

        var rewarded = false;
        try
        {
            var rewardResp = await _nm.SendRequest<GetCharacterStoryRewardRequest, GetCharacterStoryRewardResponse>(new GetCharacterStoryRewardRequest
            {
                CharacterStoryIdList = new List<long> { ep1.Id },
                IsSkip = true
            });
            SyncTutorialState(_nm.UserSyncData);
            rewarded = true;
            Log($"character/getCharacterStoryReward OK: storyId={ep1.Id}, rewards={rewardResp.RewardItemList?.Count ?? 0}");
        }
        catch (NetworkManager.ApiErrorException ex)
        {
            Log($"character/getCharacterStoryReward storyId={ep1.Id}: {ex.ErrorCode}");
        }

        if (!rewarded)
        {
            try
            {
                await _nm.SendRequest<ReadCharacterStoryRequest, ReadCharacterStoryResponse>(new ReadCharacterStoryRequest
                {
                    CharacterStoryId = ep1.Id,
                    IsSkip = true,
                    MemoryLogType = MemoryLogType.FirstReward
                });
                Log($"character/readCharacterStory OK: storyId={ep1.Id}");
            }
            catch (NetworkManager.ApiErrorException ex)
            {
                Log($"character/readCharacterStory storyId={ep1.Id}: {ex.ErrorCode}");
            }
        }
    }

    private async Task<int> PullTutorialGachaAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        GachaApi.GetListResponse listResp;
        try
        {
            listResp = await _nm.SendRequest<GachaApi.GetListRequest, GachaApi.GetListResponse>(new GachaApi.GetListRequest());
        }
        catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode == ErrorCode.GachaNotOpen)
        {
            Log($"gacha/getList returned GachaNotOpen (BossMax={_nm.UserSyncData.UserBattleBossDtoInfo?.BossClearMaxQuestId}, Cleared=[{string.Join(",", _clearedTutorialIds.OrderBy(x => x))}], Opened=[{string.Join(",", _openedContentIds.OrderBy(x => x))}]); initializing battle/auto & retrying...");
            var autoResp = await TryInitAutoBattleAsync("PreGacha");
            if (autoResp?.UserBattleAuto == null || autoResp.UserBattleAuto.CurrentQuestId < 13)
            {
                try
                {
                    var nextResp = await _nm.SendRequest<NextQuestRequest, NextQuestResponse>(new NextQuestRequest());
                    SyncTutorialState(_nm.UserSyncData);
                    Log($"PreGacha battle/nextQuest OK: CurrentQuestId={nextResp.UserBattleAuto?.CurrentQuestId}");
                }
                catch (NetworkManager.ApiErrorException nextEx)
                {
                    Log($"PreGacha battle/nextQuest returned {nextEx.ErrorCode}");
                }
            }
            listResp = await _nm.SendRequest<GachaApi.GetListRequest, GachaApi.GetListResponse>(new GachaApi.GetListRequest());
        }
        LogGachaBanners("Tutorial gacha/getList", listResp.GachaCaseInfoList);

        var cases = listResp.GachaCaseInfoList ?? new List<GachaCaseInfo>();
        var tutorialCase = cases.FirstOrDefault(c => c.GachaCaseId == OrtegaConst.Tutorial.TutorialGachaCaseId)
            ?? cases.FirstOrDefault(c => c.GachaCaseId == 20 && (c.GachaButtonInfoList?.Any(b => CanAffordGachaButton(b, allowDiamonds: false)) ?? false))
            ?? cases.FirstOrDefault(c =>
            {
                var ui = GachaCaseUiTable.GetById(c.GachaCaseUiId);
                var name = ui == null ? string.Empty : RerollOptions.GetText(_enTexts, ui.NameKey);
                return name.Contains("Tutorial", StringComparison.OrdinalIgnoreCase)
                       || (c.GachaButtonInfoList?.Any(b => b.LotteryCount == 10 && (b.ConsumeUserItem == null || b.ConsumeUserItem.ItemCount == 0)) ?? false);
            });

        if (tutorialCase == null)
        {
            Log("No tutorial gacha banner found in gacha/getList; skipping tutorial draw.");
            return 0;
        }

        var btn = (tutorialCase.GachaButtonInfoList ?? new List<GachaButtonInfo>())
            .Where(b => CanAffordGachaButton(b, allowDiamonds: false))
            .OrderByDescending(b => b.LotteryCount)
            .FirstOrDefault()
            ?? (tutorialCase.GachaButtonInfoList ?? new List<GachaButtonInfo>())
                .OrderByDescending(b => b.LotteryCount)
                .FirstOrDefault();

        if (btn == null)
        {
            Log($"Tutorial gacha banner {tutorialCase.GachaCaseId} has no draw buttons.");
            return 0;
        }

        var drawResp = await _nm.SendRequest<DrawRequest, DrawResponse>(new DrawRequest { GachaButtonId = btn.GachaButtonId });
        RecordDrawResponse("Tutorial 10x", drawResp);
        return (int) Math.Max(btn.LotteryCount, drawResp.GachaRewardItemList?.Count ?? 0);
    }

    private async Task ClaimAllMissionsAsync(string phase, CancellationToken ct)
    {
        var groupsToQuery = phase != "Pre-2-1" && _activeMissionGroups.Count > 0
            ? RerollMissionGroups.Where(g => _activeMissionGroups.Contains(g))
            : RerollMissionGroups;

        var missionInfoDict = new Dictionary<MissionGroupType, MissionInfo>();
        foreach (var group in groupsToQuery)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var resp = await _nm.SendRequest<GetMissionInfoRequest, GetMissionInfoResponse>(
                    new GetMissionInfoRequest { TargetMissionGroupList = new List<MissionGroupType> { group } });
                if (resp.MissionInfoDict != null)
                {
                    foreach (var (gt, info) in resp.MissionInfoDict)
                    {
                        missionInfoDict[gt] = info;
                        _activeMissionGroups.Add(gt);
                    }
                }
            }
            catch (NetworkManager.ApiErrorException)
            {
                // Locked or inactive mission group
            }
        }

        var totalClaimed = 0;
        foreach (var (groupType, info) in missionInfoDict)
        {
            ct.ThrowIfCancellationRequested();
            if (info.UserMissionDtoInfoDict == null) continue;
            var ids = info.UserMissionDtoInfoDict.Values
                .SelectMany(list => list)
                .SelectMany(m => m.MissionStatusHistory != null && m.MissionStatusHistory.TryGetValue(MissionStatusType.NotReceived, out var v) ? v : Enumerable.Empty<long>())
                .Distinct()
                .ToList();

            if (ids.Count == 0) continue;

            try
            {
                var rewardResp = await _nm.SendRequest<RewardMissionRequest, RewardMissionResponse>(
                    new RewardMissionRequest { TargetMissionIdList = ids });
                SyncTutorialState(_nm.UserSyncData);
                totalClaimed += ids.Count;
                Log($"Mission({phase}/{groupType}) claimed {ids.Count}: {FormatItems(rewardResp.RewardInfo?.ItemList)}");
            }
            catch (NetworkManager.ApiErrorException ex) when (ids.Count > 1 && ex.ErrorCode == ErrorCode.MissionNotOpenMission)
            {
                var claimedInGroup = 0;
                var claimedItems = new List<IUserItem>();
                foreach (var missionId in ids)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var singleResp = await _nm.SendRequest<RewardMissionRequest, RewardMissionResponse>(
                            new RewardMissionRequest { TargetMissionIdList = new List<long> { missionId } });
                        SyncTutorialState(_nm.UserSyncData);
                        claimedInGroup++;
                        totalClaimed++;
                        if (singleResp.RewardInfo?.ItemList != null)
                        {
                            claimedItems.AddRange(singleResp.RewardInfo.ItemList);
                        }
                    }
                    catch (NetworkManager.ApiErrorException singleEx) when (singleEx.ErrorCode is not ErrorCode.UncaughtException and not ErrorCode.CommonNoSession)
                    {
                        // Locked (e.g. Day 2+ Beginner mission) or already received
                    }
                }
                Log($"Mission({phase}/{groupType}) claimed {claimedInGroup}/{ids.Count} one-by-one: {FormatItems(claimedItems)}");
            }
            catch (NetworkManager.ApiErrorException ex)
            {
                Log($"Mission({phase}/{groupType}) claim skipped: {ex.ErrorCode}");
            }
        }

        if (totalClaimed == 0)
            Log($"Mission({phase}): no claimable missions");
    }

    private async Task ClaimPresentsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var listResp = await _nm.SendRequest<PresentApi.GetListRequest, PresentApi.GetListResponse>(
                new PresentApi.GetListRequest { LanguageType = LanguageType.enUS });
            var pending = (listResp.userPresentDtoInfos ?? new List<UserPresentDtoInfo>()).Where(p => !p.IsReceived).ToList();
            if (pending.Count == 0)
            {
                Log("Presents: empty");
                return;
            }

            try
            {
                var resp = await _nm.SendRequest<ReceiveItemRequest, ReceiveItemResponse>(
                    new ReceiveItemRequest { LanguageType = LanguageType.enUS });
                Log($"Presents claimed {pending.Count} mail(s): {FormatItems(resp.ResultItems?.Select(r => r.Item))}");
            }
            catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode.ToString().Contains("OverLimitCount", StringComparison.OrdinalIgnoreCase))
            {
                var claimed = 0;
                foreach (var p in pending)
                {
                    try
                    {
                        await _nm.SendRequest<ReceiveItemRequest, ReceiveItemResponse>(
                            new ReceiveItemRequest { LanguageType = LanguageType.enUS, PresentGuid = p.Guid });
                        claimed++;
                    }
                    catch (NetworkManager.ApiErrorException)
                    {
                        // Ignore individual overflow item
                    }
                }
                Log($"Presents claimed one-by-one: {claimed}/{pending.Count}");
            }
        }
        catch (NetworkManager.ApiErrorException ex)
        {
            Log($"Presents skipped: {ex.ErrorCode}");
        }
    }

    private async Task ClaimLoginBonusesAsync(GetMypageResponse mypageResp, CancellationToken ct)
    {
        // 1. Limited-time login bonuses
        var limitedIds = (mypageResp.MypageInfo?.MypageIconInfos ?? new())
            .Where(d => d.TransferDetailInfo?.TransferSpotType == TransferSpotType.LimitedLoginBonus)
            .Select(d => d.TransferDetailInfo.NumberInfo1)
            .Where(id => id > 0)
            .ToHashSet();

        if (mypageResp.ReceivableLimitedLoginBonusId > 0)
            limitedIds.Add(mypageResp.ReceivableLimitedLoginBonusId);

        foreach (var limitedId in limitedIds.OrderBy(x => x))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = await _nm.SendRequest<GetLimitedLoginBonusInfoRequest, GetLimitedLoginBonusInfoResponse>(
                    new GetLimitedLoginBonusInfoRequest { LimitedLoginBonusId = limitedId });
                var rewardListMb = LimitedLoginBonusRewardListTable.GetById(limitedId);
                if (rewardListMb?.DailyRewardList == null) continue;

                foreach (var daily in rewardListMb.DailyRewardList)
                {
                    if (info.ReceivedDateList?.Contains(daily.Date) == true) continue;
                    if (info.TotalLoginCount < daily.Date) continue;
                    try
                    {
                        var resp = await _nm.SendRequest<ReceiveDailyLimitedLoginBonusRequest, ReceiveDailyLimitedLoginBonusResponse>(
                            new ReceiveDailyLimitedLoginBonusRequest { LimitedLoginBonusId = limitedId, ReceiveDate = daily.Date });
                        Log($"LimitedLoginBonus({limitedId}) daily #{daily.Date}: {FormatItems(resp.RewardItemList?.Select(x => x.Item))}");
                    }
                    catch (NetworkManager.ApiErrorException ex)
                    {
                        Log($"LimitedLoginBonus({limitedId}) daily #{daily.Date} skipped: {ex.ErrorCode}");
                    }
                }

                if (rewardListMb.ExistSpecialReward
                    && rewardListMb.SpecialRewardItem != null
                    && info.TotalLoginCount >= rewardListMb.SpecialRewardItem.Date
                    && !info.IsReceivedSpecialReward)
                {
                    try
                    {
                        var resp = await _nm.SendRequest<ReceiveSpecialLimitedLoginBonusRequest, ReceiveSpecialLimitedLoginBonusResponse>(
                            new ReceiveSpecialLimitedLoginBonusRequest { LimitedLoginBonusId = limitedId });
                        Log($"LimitedLoginBonus({limitedId}) special: {FormatItems(resp.RewardItemList?.Select(x => x.Item))}");
                    }
                    catch (NetworkManager.ApiErrorException ex)
                    {
                        Log($"LimitedLoginBonus({limitedId}) special skipped: {ex.ErrorCode}");
                    }
                }
            }
            catch (NetworkManager.ApiErrorException ex)
            {
                Log($"LimitedLoginBonus({limitedId}) info skipped: {ex.ErrorCode}");
            }
        }

        // 2. Monthly login bonus (server day resets at 04:00 local server time)
        ct.ThrowIfCancellationRequested();
        try
        {
            var monthlyInfo = await _nm.SendRequest<GetMonthlyLoginBonusInfoRequest, GetMonthlyLoginBonusInfoResponse>(
                new GetMonthlyLoginBonusInfoRequest());
            var activeDay = _timeManager.ServerNow.AddHours(-4).Day;
            if (monthlyInfo.ReceivedDailyRewardDayList?.Contains(activeDay) != true)
            {
                var dailyResp = await _nm.SendRequest<ReceiveDailyLoginBonusRequest, ReceiveDailyLoginBonusResponse>(
                    new ReceiveDailyLoginBonusRequest { ReceiveDay = activeDay });
                Log($"MonthlyLoginBonus day {activeDay}: {FormatItems(dailyResp.RewardItemList)}");
            }

            var monthlyMb = MonthlyLoginBonusTable.GetById(monthlyInfo.MonthlyLoginBonusId);
            var monthlyRewardsMb = monthlyMb == null ? null : MonthlyLoginBonusRewardListTable.GetById(monthlyMb.RewardListId);
            var updatedInfo = await _nm.SendRequest<GetMonthlyLoginBonusInfoRequest, GetMonthlyLoginBonusInfoResponse>(
                new GetMonthlyLoginBonusInfoRequest());
            var totalDays = updatedInfo.ReceivedDailyRewardDayList?.Count ?? 0;
            if (monthlyRewardsMb?.LoginCountRewardList != null)
            {
                foreach (var countReward in monthlyRewardsMb.LoginCountRewardList)
                {
                    if (countReward.DayCount <= totalDays
                        && updatedInfo.ReceivedLoginCountRewardDayList?.Contains(countReward.DayCount) != true)
                    {
                        var countResp = await _nm.SendRequest<ReceiveLoginCountBonusRequest, ReceiveLoginCountBonusResponse>(
                            new ReceiveLoginCountBonusRequest { ReceiveDayCount = countReward.DayCount });
                        Log($"MonthlyLoginCountBonus({countReward.DayCount}d): {FormatItems(countResp.RewardItemList)}");
                    }
                }
            }
        }
        catch (NetworkManager.ApiErrorException ex)
        {
            Log($"MonthlyLoginBonus skipped: {ex.ErrorCode}");
        }
    }

    private async Task<(int Pulls, PlatinumRateSummary? Rates)> PullPlatinumGachaAsync(
        TargetRule targetRule,
        bool queryDropRates,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var listResp = await _nm.SendRequest<GachaApi.GetListRequest, GachaApi.GetListResponse>(new GachaApi.GetListRequest());
        LogGachaBanners("Platinum gacha/getList", listResp.GachaCaseInfoList);

        var cases = listResp.GachaCaseInfoList ?? new List<GachaCaseInfo>();
        var platinum = SelectPlatinumBanner(cases);
        if (platinum == null)
        {
            Log("WARNING: Platinum Gacha banner not found in gacha/getList.");
            return (0, null);
        }

        var totalPulls = 0;
        var currentCase = platinum;
        var queriedCaseIds = new HashSet<long>();
        PlatinumRateSummary? rateSummary = null;
        var checkedPostPullMissions = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var bannerName = GetBannerName(currentCase);
            if (queryDropRates && !queriedCaseIds.Contains(currentCase.GachaCaseId))
            {
                queriedCaseIds.Add(currentCase.GachaCaseId);
                var rateButton = (currentCase.GachaButtonInfoList ?? new List<GachaButtonInfo>())
                    .OrderByDescending(b => b.LotteryCount)
                    .FirstOrDefault();
                if (rateButton != null)
                {
                    try
                    {
                        rateSummary = await QueryPlatinumRatesAsync(currentCase.GachaCaseId, bannerName, rateButton.GachaButtonId, targetRule);
                    }
                    catch (NetworkManager.ApiErrorException ex) when (ex.ErrorCode is not ErrorCode.UncaughtException and not ErrorCode.CommonNoSession)
                    {
                        Log($"QueryPlatinumRatesAsync(case={currentCase.GachaCaseId}, btn={rateButton.GachaButtonId}) skipped: {ex.ErrorCode}");
                    }
                }
            }

            var buttons = currentCase.GachaButtonInfoList ?? new List<GachaButtonInfo>();

            // Priority: free/0-cost -> 10x tickets -> 10x free diamonds -> 1x tickets -> 1x free diamonds
            var nextButton = buttons
                .Where(b => CanAffordGachaButton(b, allowDiamonds: true))
                .OrderByDescending(b => b.ConsumeUserItem == null || b.ConsumeUserItem.ItemCount == 0)
                .ThenByDescending(b => b.ConsumeUserItem?.ItemType == ItemType.GachaTicket)
                .ThenByDescending(b => b.LotteryCount)
                .FirstOrDefault();

            if (nextButton == null) break;

            var costDesc = nextButton.ConsumeUserItem == null
                ? "Free"
                : $"{SafeItemName(nextButton.ConsumeUserItem.ItemType, nextButton.ConsumeUserItem.ItemId)} x{nextButton.ConsumeUserItem.ItemCount}";
            Log($"Drawing {bannerName} (case={currentCase.GachaCaseId}, btn={nextButton.GachaButtonId}, count={nextButton.LotteryCount}, cost={costDesc}, freeDiamonds={_nm.UserSyncData.GetUserItemCount(ItemType.CurrencyFree)})");

            var previousCaseId = currentCase.GachaCaseId;
            var drawResp = await _nm.SendRequest<DrawRequest, DrawResponse>(new DrawRequest { GachaButtonId = nextButton.GachaButtonId });
            totalPulls += (int) nextButton.LotteryCount;
            RecordDrawResponse($"{bannerName} ({nextButton.LotteryCount}x)", drawResp);

            var updated = drawResp.GachaCaseInfoList != null
                ? SelectPlatinumBanner(drawResp.GachaCaseInfoList)
                : null;
            if (updated != null)
            {
                currentCase = updated;
            }
            else
            {
                var refreshed = await _nm.SendRequest<GachaApi.GetListRequest, GachaApi.GetListResponse>(new GachaApi.GetListRequest());
                currentCase = SelectPlatinumBanner(refreshed.GachaCaseInfoList ?? new List<GachaCaseInfo>()) ?? currentCase;
            }

            if (!checkedPostPullMissions && (previousCaseId == 20 || totalPulls >= 10))
            {
                checkedPostPullMissions = true;
                await ClaimAllMissionsAsync("Post-Platinum-Pull", ct);
            }
        }

        Log($"Platinum Gacha finished: {totalPulls} total pulls, remaining free diamonds={_nm.UserSyncData.GetUserItemCount(ItemType.CurrencyFree)}");
        return (totalPulls, rateSummary);
    }

    private GachaCaseInfo? SelectPlatinumBanner(List<GachaCaseInfo> cases)
    {
        var candidates = cases
            .Where(c => c.GachaCategoryType == GachaCategoryType.Character
                        && c.GachaGroupType == GachaGroupType.None
                        && c.GachaCaseId != OrtegaConst.Tutorial.TutorialGachaCaseId)
            .ToList();

        return candidates.FirstOrDefault(c => c.GachaCaseId == 1)
            ?? candidates.FirstOrDefault(c => c.GachaCaseId == 20)
            ?? candidates.FirstOrDefault(c =>
            {
                var name = GetBannerName(c);
                return name.Contains("Prayer of The Cursed", StringComparison.OrdinalIgnoreCase)
                       || name.Contains("Platinum", StringComparison.OrdinalIgnoreCase);
            });
    }

    private async Task<PlatinumRateSummary> QueryPlatinumRatesAsync(long gachaCaseId, string bannerName, long buttonId, TargetRule targetRule)
    {
        var resp = await _nm.SendRequest<GetLotteryItemListRequest, GetLotteryItemListResponse>(
            new GetLotteryItemListRequest { GachaButtonId = buttonId });

        var normalList = resp.GachaItemRateList ?? new List<GachaItemRate>();
        var specialList = resp.GachaItemRateSpecialList ?? new List<GachaItemRate>();

        var normalByChar = normalList
            .Where(x => x.Item != null && x.Item.ItemType == ItemType.Character)
            .GroupBy(x => x.Item.ItemId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.LotteryRate));

        var specialByChar = specialList
            .Where(x => x.Item != null && x.Item.ItemType == ItemType.Character)
            .GroupBy(x => x.Item.ItemId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.LotteryRate));

        var srItems = normalList.Where(x => x.CharacterRarityFlags == CharacterRarityFlags.SR).ToList();
        var srNormalSum = srItems.Sum(x => x.LotteryRate);
        var srSpecialSum = specialList.Where(x => x.CharacterRarityFlags == CharacterRarityFlags.SR).Sum(x => x.LotteryRate);

        var rarityRates = new List<RarityRateEntry>();
        var allRarities = (resp.GachaRarityRateList ?? new List<GachaRarityRate>())
            .Select(r => r.CharacterRarityFlags)
            .Concat((resp.GachaRarityRateSpecialList ?? new List<GachaRarityRate>()).Select(r => r.CharacterRarityFlags))
            .Distinct();
        foreach (var rarity in allRarities)
        {
            var nr = resp.GachaRarityRateList?.FirstOrDefault(r => r.CharacterRarityFlags == rarity)?.LotteryRate ?? 0;
            var sr = resp.GachaRarityRateSpecialList?.FirstOrDefault(r => r.CharacterRarityFlags == rarity)?.LotteryRate ?? 0;
            rarityRates.Add(new RarityRateEntry(rarity, nr, sr));
        }

        var targetRates = new List<GachaRateEntry>();
        foreach (var req in targetRule.DistinctTargets)
        {
            var nr = normalByChar.GetValueOrDefault(req.CharacterId);
            var sr = specialByChar.GetValueOrDefault(req.CharacterId);
            targetRates.Add(new GachaRateEntry(req.CharacterId, req.DisplayName, CharacterRarityFlags.SR, nr, sr));
        }

        var summary = new PlatinumRateSummary
        {
            GachaCaseId = gachaCaseId,
            BannerName = bannerName,
            ButtonId = buttonId,
            TotalPoolSize = normalList.Count,
            SrCharacterCount = srItems.Count,
            SrNormalRateSum = srNormalSum,
            SrSpecialRateSum = srSpecialSum,
            RarityRates = rarityRates,
            TargetRates = targetRates
        };

        Log($"Platinum gacha/getLotteryItemList (btn={buttonId}): PoolSize={summary.TotalPoolSize}, SRCount={summary.SrCharacterCount}, SRRateSum={summary.SrNormalRateSum:0.######} (Special={summary.SrSpecialRateSum:0.######})");
        foreach (var rr in summary.RarityRates)
        {
            Log($"  Rarity {rr.Rarity}: Normal={rr.NormalRate:0.######}, Special={rr.SpecialRate:0.######}");
        }
        foreach (var tr in summary.TargetRates)
        {
            Log($"  Target {tr.Name} (id={tr.CharacterId}): Normal={tr.NormalRate:0.######}, Special={tr.SpecialRate:0.######}");
        }

        return summary;
    }

    private void LogGachaBanners(string context, List<GachaCaseInfo>? cases)
    {
        if (cases == null || cases.Count == 0)
        {
            Log($"{context}: 0 banners");
            return;
        }

        Log($"{context}: {cases.Count} banner(s):");
        foreach (var c in cases.OrderBy(x => x.DisplayOrder))
        {
            var name = GetBannerName(c);
            var buttons = string.Join("; ", (c.GachaButtonInfoList ?? new List<GachaButtonInfo>()).Select(b =>
            {
                var item = b.ConsumeUserItem;
                var cost = item == null ? "Free" : $"{item.ItemType}({item.ItemId})x{item.ItemCount}[own={_nm.UserSyncData.GetUserItemCount(item.ItemType, item.ItemId)}]";
                return $"btn={b.GachaButtonId}:{b.LotteryCount}x@{cost}";
            }));
            Log($"  Banner case={c.GachaCaseId} ui={c.GachaCaseUiId} '{name}' cat={c.GachaCategoryType} grp={c.GachaGroupType} | {buttons}");
        }
    }

    private string GetBannerName(GachaCaseInfo c)
    {
        var ui = GachaCaseUiTable.GetById(c.GachaCaseUiId);
        if (ui == null) return c.GachaCaseId.ToString(CultureInfo.InvariantCulture);
        var name = RerollOptions.GetText(_enTexts, ui.NameKey);
        return string.IsNullOrWhiteSpace(name) ? $"Case#{c.GachaCaseId}" : name;
    }

    private bool CanAffordGachaButton(GachaButtonInfo btn, bool allowDiamonds)
    {
        var cost = btn.ConsumeUserItem;
        if (cost == null || cost.ItemCount <= 0) return true;
        if (cost.ItemType != ItemType.GachaTicket && !(allowDiamonds && cost.ItemType == ItemType.CurrencyFree))
            return false;
        return _nm.UserSyncData.GetUserItemCount(cost.ItemType, cost.ItemId) >= cost.ItemCount;
    }

    private void RecordDrawResponse(string label, DrawResponse resp)
    {
        SyncTutorialState(_nm.UserSyncData);
        var rewards = resp.GachaRewardItemList ?? new List<GachaResultItem>();
        var bonus = resp.BonusRewardItemList ?? new List<GachaResultItem>();
        _allDrawnItems.AddRange(rewards);
        _allDrawnItems.AddRange(bonus);

        if (resp.CharacterReleaseItemList != null) _allReleasedOrAddedItems.AddRange(resp.CharacterReleaseItemList);
        if (resp.GachaRewardAddItemList != null) _allReleasedOrAddedItems.AddRange(resp.GachaRewardAddItemList);

        var desc = rewards.Concat(bonus).Select(r =>
        {
            if (r.ItemType == ItemType.Character)
            {
                var mb = CharacterTable.GetById(r.ItemId);
                var name = mb == null ? $"Char#{r.ItemId}" : RerollOptions.GetEnglishShortName(mb, _enTexts);
                return $"{name} [{r.CharacterRarityFlags}]{(r.IsSentPresentBox ? "(mail)" : "")}";
            }
            return $"{SafeItemName(r.ItemType, r.ItemId)} x{r.ItemCount}";
        });
        Log($"Draw {label}: {string.Join(", ", desc)}");
    }

    private (
        Dictionary<long, int> Counts,
        List<CharacterCopySummary> TargetSummaries,
        List<CharacterCopySummary> PulledSrs)
        ComputeCharacterSummaries(TargetRule targetRule, TargetRule? nearMissRule)
    {
        var roster = _nm.UserSyncData.UserCharacterDtoInfos ?? new List<UserCharacterDtoInfo>();
        var items = _nm.UserSyncData.UserItemDtoInfo ?? new List<UserItemDtoInfo>();

        var allCharIds = roster.Select(c => c.CharacterId)
            .Concat(_allDrawnItems.Where(i => i.ItemType is ItemType.Character or ItemType.CharacterFragment).Select(i => i.ItemId))
            .Concat(items.Where(i => i.ItemType == ItemType.CharacterFragment && i.ItemCount > 0).Select(i => i.ItemId))
            .Concat(targetRule.DistinctTargets.Select(t => t.CharacterId))
            .Concat(nearMissRule?.DistinctTargets.Select(t => t.CharacterId) ?? Enumerable.Empty<long>())
            .Distinct()
            .ToList();

        var counts = new Dictionary<long, int>();
        var summaries = new Dictionary<long, CharacterCopySummary>();

        foreach (var charId in allCharIds)
        {
            var mb = CharacterTable.GetById(charId);
            var name = mb == null ? $"Char#{charId}" : RerollOptions.GetEnglishName(mb, _enTexts);
            var rarity = mb?.RarityFlags ?? CharacterRarityFlags.None;

            var rosterEntries = roster.Where(c => c.CharacterId == charId).ToList();
            var rosterGuids = rosterEntries.Select(c => c.Guid).Where(g => !string.IsNullOrEmpty(g)).ToHashSet();

            var drawnCharEntries = _allDrawnItems.Where(i => i.ItemType == ItemType.Character && i.ItemId == charId).ToList();
            var drawnGuids = drawnCharEntries.Select(i => i.Guid).Where(g => !string.IsNullOrEmpty(g)).ToHashSet();
            var guidlessDrawnCount = drawnCharEntries
                .Where(i => string.IsNullOrEmpty(i.Guid))
                .Sum(i => (int) Math.Max(1, i.ItemCount));

            var uniqueCopyCount = rosterGuids.Union(drawnGuids).Count()
                                  + rosterEntries.Count(c => string.IsNullOrEmpty(c.Guid))
                                  + guidlessDrawnCount;

            var fragmentCount = items
                .Where(i => i.ItemType == ItemType.CharacterFragment && i.ItemId == charId)
                .Sum(i => i.ItemCount);

            var fragCopies = mb is { RequireFragmentCount: > 0 }
                ? (int) (fragmentCount / mb.RequireFragmentCount)
                : 0;

            var totalCopies = uniqueCopyCount + fragCopies;
            counts[charId] = totalCopies;
            summaries[charId] = new CharacterCopySummary(
                charId,
                name,
                rarity,
                totalCopies,
                rosterEntries.Count,
                drawnCharEntries.Count,
                fragmentCount);
        }

        var targetSummaries = targetRule.DistinctTargets
            .Select(t => summaries[t.CharacterId])
            .ToList();

        var pulledSrs = summaries.Values
            .Where(s => s.TotalCopies > 0 && (s.Rarity >= CharacterRarityFlags.SR || _allDrawnItems.Any(i => i.ItemType == ItemType.Character && i.ItemId == s.CharacterId && i.CharacterRarityFlags >= CharacterRarityFlags.SR)))
            .OrderByDescending(s => s.TotalCopies)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();

        return (counts, targetSummaries, pulledSrs);
    }

    private async Task<(bool Linked, bool Verified)> LinkOrtegaAccountAsync(long userId, string clientKey, string linkPassword)
    {
        // auth/addSnsAccount targets the Auth server (prd1-auth), which requires an Auth access token
        // rather than the Game server token held after user/loginPlayer.
        await _nm.SendRequest<CreateAccessTokenRequest, CreateAccessTokenResponse>(new CreateAccessTokenRequest
        {
            UserId = userId,
            ClientKey = clientKey
        });

        var linkResp = await _nm.SendRequest<AddSnsAccountRequest, AddSnsAccountResponse>(new AddSnsAccountRequest
        {
            SnsType = SnsType.OrtegaId,
            Password = linkPassword,
            AppleIdToken = string.Empty,
            GoogleAuthorizationCode = string.Empty,
            TwitterAccessToken = string.Empty,
            TwitterAccessTokenSecret = string.Empty
        });

        var mapLinked = linkResp.UserSyncData?.DataLinkageMap?.GetValueOrDefault(SnsType.OrtegaId) == true
            || _nm.UserSyncData.DataLinkageMap?.GetValueOrDefault(SnsType.OrtegaId) == true
            || linkResp.UserSyncData?.IsDataLinkage == true
            || _nm.UserSyncData.IsDataLinkage == true;

        Log($"auth/addSnsAccount OK: DataLinkageMap[OrtegaId]={linkResp.UserSyncData?.DataLinkageMap?.GetValueOrDefault(SnsType.OrtegaId)}, IsDataLinkage={linkResp.UserSyncData?.IsDataLinkage}");
        return (true, mapLinked);
    }

    private static List<string> BuildCountryCandidates(TimeServerMB timeServerMb)
    {
        var list = (timeServerMb.CountryCodeList ?? Array.Empty<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Put GB first if available in the TimeServer country list for predictable EU routing
        var gbIndex = list.FindIndex(c => c.Equals("GB", StringComparison.OrdinalIgnoreCase));
        if (gbIndex > 0)
        {
            var gb = list[gbIndex];
            list.RemoveAt(gbIndex);
            list.Insert(0, gb);
        }

        if (list.Count == 0) list.Add("GB");
        return list;
    }

    private static string GeneratePlayerName()
    {
        const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
        Span<char> buf = stackalloc char[8];
        buf[0] = 'P';
        buf[1] = 'l';
        for (var i = 2; i < buf.Length; i++)
        {
            buf[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        }
        return new string(buf);
    }

    private static string GenerateLinkPassword(int length = 12)
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string all = upper + lower + digits;

        var chars = new char[Math.Clamp(length, ClientConst.Sns.LinkPasswordMinLength, ClientConst.Sns.LinkPasswordMaxLength)];
        chars[0] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[1] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[2] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[3] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[4] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        chars[5] = digits[RandomNumberGenerator.GetInt32(digits.Length)];

        for (var i = 6; i < chars.Length; i++)
        {
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        }

        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    private PullResourceSnapshot CapturePullResourceSnapshot(PullResourceSnapshot? baseline = null)
    {
        var data = _nm.UserSyncData;
        var freeDiamonds = data.GetUserItemCount(ItemType.CurrencyFree);
        var paidDiamonds = data.GetUserItemCount(ItemType.CurrencyPaid);

        var ticketCounts = (data.UserItemDtoInfo ?? new List<UserItemDtoInfo>())
            .Where(i => i.ItemType is ItemType.GachaTicket or ItemType.LuckyChanceGachaTicket)
            .GroupBy(i => (i.ItemType, i.ItemId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.ItemCount));

        var keys = new HashSet<(ItemType ItemType, long ItemId)>(
            ticketCounts.Where(kv => kv.Value > 0).Select(kv => kv.Key));

        if (baseline != null)
        {
            foreach (var t in baseline.GachaTickets)
            {
                keys.Add((t.ItemType, t.ItemId));
            }
        }

        var tickets = keys
            .OrderBy(k => k.ItemType)
            .ThenBy(k => k.ItemId)
            .Select(k => new GachaTicketBalance(
                k.ItemType,
                k.ItemId,
                SafeItemName(k.ItemType, k.ItemId),
                ticketCounts.GetValueOrDefault(k, 0)))
            .ToList();

        return new PullResourceSnapshot(freeDiamonds, paidDiamonds, tickets);
    }

    private string FormatItems(IEnumerable<IUserItem>? items)
    {
        if (items == null) return "none";
        var parts = items
            .Where(i => i.ItemCount > 0)
            .GroupBy(i => (i.ItemType, i.ItemId))
            .Select(g => $"{SafeItemName(g.Key.ItemType, g.Key.ItemId)} x{g.Sum(x => x.ItemCount)}")
            .ToList();
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    private string SafeItemName(ItemType itemType, long itemId)
    {
        try
        {
            if (itemType == ItemType.Character)
            {
                var ch = CharacterTable.GetById(itemId);
                if (ch != null) return RerollOptions.GetEnglishShortName(ch, _enTexts);
            }
            return ItemUtil.GetItemName(itemType, itemId);
        }
        catch
        {
            return $"{itemType}({itemId})";
        }
    }
}
