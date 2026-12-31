import React, { useCallback, useState, useSyncExternalStore } from 'react';
import { Card, CardContent, CardHeader, CardTitle, CardDescription } from '@/components/ui/card';
import { Switch } from '@/components/ui/switch';
import { Label } from '@/components/ui/label';
import { Button } from '@/components/ui/button';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Separator } from '@/components/ui/separator';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { RefreshCw, HelpCircle, Play, Loader2, Square } from 'lucide-react';
import { CronPicker } from './CronPicker';
import { CronTimezoneToggle } from './CronTimezoneToggle';
import { AutoJobModel } from '@/api/generated/autoJobModel';
import { useLocalizationStore } from '@/store/localization-store';
import { useAccountStore } from '@/store/accountStore';
import { useAutomationStore } from '@/store/automationStore';
import { useTimeManager } from '@/hooks/useTimeManager';
import { formatUtcOffsetLabel, useCronTimeDisplayMode } from '@/lib/cron-timezone';
import { jobsApi } from '@/api/jobs-service';
import { useToast } from '@/hooks/use-toast';

interface AutomationSectionProps {
    config: AutoJobModel;
    onChange: (config: AutoJobModel) => void;
    onResetCron: (key: keyof AutoJobModel) => void;
}


// 简单开关配置（没有 Cron）
const simpleSwitches: ReadonlyArray<{
    key: keyof AutoJobModel;
    labelKey: string;
    actionKey?: string;
}> = [
    { key: 'disableAll', labelKey: 'AUTO_SIMPLE_DISABLE_ALL' },
    { key: 'autoDungeonBattle', labelKey: 'AUTO_SIMPLE_DUNGEON', actionKey: 'DungeonBattle' },
    { key: 'autoUseItems', labelKey: 'AUTO_SIMPLE_USE_ITEMS', actionKey: 'AutoUseItems' },
    { key: 'autoFreeGacha', labelKey: 'AUTO_SIMPLE_FREE_GACHA', actionKey: 'FreeGacha' },
    { key: 'autoRankUpCharacter', labelKey: 'AUTO_SIMPLE_RANK_UP_CHARACTER', actionKey: 'CharacterRankUp' },
];

// 带 Cron 的配置项
const cronItems: ReadonlyArray<{
    switchKey: keyof AutoJobModel;
    cronKey: keyof AutoJobModel;
    labelKey: string;
    actionKey?: string;
}> = [
    { switchKey: 'autoPvp', cronKey: 'pvpJobCron', labelKey: 'AUTO_CRON_PVP', actionKey: 'ArenaPvp' },
    { switchKey: 'autoLegendLeague', cronKey: 'legendLeagueJobCron', labelKey: 'AUTO_CRON_LEGEND_LEAGUE', actionKey: 'LegendLeague' },
    { switchKey: 'autoLocalRaid', cronKey: 'autoLocalRaidJobCron', labelKey: 'AUTO_CRON_LOCAL_RAID', actionKey: 'LocalRaid' },
    { switchKey: 'autoBuyShopItem', cronKey: 'autoBuyShopItemJobCron', labelKey: 'AUTO_CRON_BUY_SHOP_ITEM', actionKey: 'ShopAutoBuy' },
    { switchKey: 'autoChangeGachaRelic', cronKey: 'autoChangeGachaRelicJobCron', labelKey: 'AUTO_CRON_CHANGE_GACHA_RELIC', actionKey: 'GachaRelicChange' },
    { switchKey: 'autoDrawGachaRelic', cronKey: 'autoDrawGachaRelicJobCron', labelKey: 'AUTO_CRON_DRAW_GACHA_RELIC', actionKey: 'GachaRelicDraw' },
    { switchKey: 'autoOpenGuildRaid', cronKey: 'guildRaidBossReleaseCron', labelKey: 'AUTO_CRON_OPEN_GUILD_RAID', actionKey: 'GuildRaidOpen' },
    { switchKey: 'autoDeployGuildDefense', cronKey: 'autoDeployGuildDefenseJobCron', labelKey: 'AUTO_CRON_DEPLOY_GUILD_DEFENSE', actionKey: 'GuildDefense' },
];

// Not scheduled; only run from the button (the old version's quick actions)
const manualActions = ['BountyQuestRemake', 'LegendInheritance', 'MatchlessInheritance'];

// 独立的 Cron 配置（没有对应的开关）
const standaloneCrons = [
    { key: 'dailyJobCron', labelKey: 'AUTO_STANDALONE_DAILY', actionKey: 'DailyJob' },
    { key: 'hourlyJobCron', labelKey: 'AUTO_STANDALONE_HOURLY', actionKey: 'HourlyJob' },
] as const;

export function AutomationSection({ config, onChange, onResetCron }: AutomationSectionProps) {
    const { t } = useLocalizationStore();
    const { currentAccountId } = useAccountStore();
    const { running: activeRuns, stoppingIds, stopOne } = useAutomationStore();
    const { toast } = useToast();
    const [running, setRunning] = useState<string | null>(null);
    const [displayMode] = useCronTimeDisplayMode();
    const timeManager = useTimeManager();
    const serverDiffMs = useSyncExternalStore(
        useCallback((listener) => timeManager.subscribe(listener), [timeManager]),
        () => (timeManager.isInitialized() ? timeManager.getDiffFromUtcMs() : null)
    );
    const localOffsetLabel = formatUtcOffsetLabel(-new Date().getTimezoneOffset());
    const serverOffsetLabel = serverDiffMs !== null ? formatUtcOffsetLabel(Math.round(serverDiffMs / 60000)) : '';
    const effectiveMode = displayMode === 'local' && serverDiffMs !== null ? 'local' : 'server';
    const serverTimeNote =
        effectiveMode === 'local' && serverOffsetLabel
            ? t('AUTO_CRON_LOCAL_EDIT_NOTE', [localOffsetLabel, serverOffsetLabel])
            : serverOffsetLabel
              ? t('AUTO_CRON_SERVER_TIME_NOTE', [serverOffsetLabel])
              : t('AUTO_CRON_SERVER_TIME_NOTE_GENERIC');

    const runNow = async (actionKey: string) => {
        if (!currentAccountId || running) return;
        setRunning(actionKey);
        try {
            const res = await jobsApi.runAction(currentAccountId, actionKey);
            if (res?.stopped) {
                toast({ title: t('RUNNING_AUTO_STOPPED_TOAST', [t(`ACTION_${actionKey}`)]) });
            } else {
                toast({ title: t('AUTO_RUN_NOW_DONE', [t(`ACTION_${actionKey}`)]) });
            }
        } catch (error) {
            console.error('Run action failed:', error);
            toast({ variant: 'destructive', title: t('AUTOMATION_TRIGGER_FAILED'), description: t('AUTOMATION_TRIGGER_FAILED_DESC') });
        } finally {
            setRunning(null);
        }
    };

    const stopNow = async (executionId: string, actionKey: string) => {
        if (!currentAccountId) return;
        try {
            const stopped = await stopOne(currentAccountId, executionId);
            if (stopped) {
                toast({ title: t('RUNNING_AUTO_STOP_REQUESTED', [t(`ACTION_${actionKey}`)]) });
            }
        } catch (error) {
            console.error('Stop action failed:', error);
            toast({ variant: 'destructive', title: t('RUNNING_AUTO_STOP_FAILED') });
        }
    };

    const runButton = (actionKey: string) => {
        const activeRun = activeRuns.find((r) => r.jobType === actionKey || r.currentActionKey === actionKey);
        if (activeRun) {
            const isStopping = activeRun.stopRequested || Boolean(stoppingIds[activeRun.executionId]);
            return (
                <Button
                    variant="destructive"
                    size="icon"
                    className="h-7 w-7 shrink-0"
                    title={t('RUNNING_AUTO_STOP')}
                    disabled={!currentAccountId || isStopping}
                    onClick={() => stopNow(activeRun.executionId, actionKey)}
                >
                    {isStopping ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Square className="h-3.5 w-3.5 fill-current" />}
                </Button>
            );
        }

        return (
            <Button variant="ghost" size="icon" className="h-7 w-7 shrink-0" title={t('AUTO_RUN_NOW')}
                disabled={!currentAccountId || running !== null} onClick={() => runNow(actionKey)}>
                {running === actionKey ? <Loader2 className="h-4 w-4 animate-spin" /> : <Play className="h-4 w-4" />}
            </Button>
        );
    };

    const handleSwitchChange = (key: keyof AutoJobModel, checked: boolean) => {
        onChange({ ...config, [key]: checked });
    };

    const handleCronChange = (key: keyof AutoJobModel, value: string) => {
        onChange({ ...config, [key]: value });
    };

    const handleActionToggle = (listKey: 'disabledDailyActions' | 'disabledHourlyActions', actionKey: string, enabled: boolean) => {
        const currentList = config[listKey] || [];
        let newList: string[];

        if (enabled) {
            newList = currentList.filter((k) => k !== actionKey);
        } else {
            newList = [...currentList, actionKey];
        }

        onChange({ ...config, [listKey]: newList });
    };

    // One switch for both jobs, so the raid team can be changed without the bot fighting first
    const guildRaidOn = !config.disabledDailyActions?.includes('GuildRaidBattle') && !config.disabledHourlyActions?.includes('GuildRaidBattle');
    const toggleGuildRaid = (on: boolean) => {
        const set = (list?: string[]) => [...(list ?? []).filter((k) => k !== 'GuildRaidBattle'), ...(on ? [] : ['GuildRaidBattle'])];
        onChange({ ...config, disabledDailyActions: set(config.disabledDailyActions), disabledHourlyActions: set(config.disabledHourlyActions) });
    };

    const renderActionList = (listKey: 'disabledDailyActions' | 'disabledHourlyActions') => {
        const disabledList = config[listKey] || [];
        const isDaily = listKey === 'disabledDailyActions';
        const defaultActions = isDaily
            ? ['DailyLoginBonus', 'VipDailyGift', 'MonthlyBoost', 'AutoBattleReward', 'FriendPointTransfer', 'PresentReceive', 'EquipmentReinforcement', 'BossQuickBattle', 'InfiniteTower', 'BossHighSpeedBattle', 'GvgReward', 'GuildCheckin', 'GuildRaidBattle', 'GuildTower', 'GuildDefense', 'FriendManage', 'AchievementReward', 'BountyQuestReward', 'BountyQuestDispatch', 'ArenaPvp', 'DungeonBattle', 'FreeGacha', 'CharacterRankUp', 'EquipmentCastAll',
                // Freebies: claim-only rewards (character memories can be kept as a diamond reserve by turning it off)
                'CharacterStoryReward', 'FriendMissionReward', 'PanelBingoReward', 'PopularityVoteReward', 'RentalRaidShareReward', 'EquipmentSynchroMission', 'MissionReward', 'AutoUseItems']
            : ['DailyLoginBonus', 'BountyQuestDispatch', 'PresentReceive', 'AutoBattleReward', 'GuildRaidBattle', 'GuildTower', 'GvgReward', 'FriendPointTransfer', 'BountyQuestReward', 'MissionReward', 'FreeGacha', 'AutoUseItems', 'BookSortAuto'];

        return (
            <div className="space-y-4">
                <div className="grid gap-2 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4 xl:grid-cols-6">
                    {defaultActions.map((actionKey) => (
                        <div key={actionKey} className="flex items-center justify-between space-x-2 rounded-lg border p-2">
                            <Label htmlFor={`${listKey}-${actionKey}`} className="flex flex-col space-y-1">
                                <span className="text-sm">{t(`ACTION_${actionKey}`)}</span>
                            </Label>
                            <div className="flex items-center gap-1">
                                {runButton(actionKey)}
                                <Switch
                                    id={`${listKey}-${actionKey}`}
                                    checked={!disabledList.includes(actionKey)}
                                    onCheckedChange={(checked) => handleActionToggle(listKey, actionKey, checked)}
                                />
                            </div>
                        </div>
                    ))}
                </div>
            </div>
        );
    };

    return (
        <div className="space-y-6">
            <Card>
                <CardHeader className="flex flex-row items-center justify-between space-y-0">
                    <div>
                        <CardTitle>{t('AUTO_CONFIG_TITLE')}</CardTitle>
                        <CardDescription>{t('AUTO_CONFIG_DESC')}</CardDescription>
                        <p className="mt-1 text-xs text-muted-foreground">{serverTimeNote}</p>
                    </div>
                    <div className="flex flex-wrap items-center gap-2">
                        <CronTimezoneToggle />
                        <Button variant="ghost" size="sm" asChild>
                            <a href="https://www.freeformatter.com/cron-expression-generator-quartz.html" target="_blank" rel="noreferrer">
                                <HelpCircle className="mr-2 h-4 w-4" />
                                {t('AUTO_CRON_HELP')}
                            </a>
                        </Button>
                    </div>
                </CardHeader>
                <CardContent className="space-y-6">
                    <div className="space-y-4">
                        <h4 className="text-sm font-semibold text-muted-foreground">{t('AUTO_BASIC_SWITCHES')}</h4>
                        <div className="grid gap-4 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4">
                            {simpleSwitches.map(({ key, labelKey, actionKey }) => (
                                <div key={key} className="flex items-center justify-between space-x-2 rounded-lg border p-2">
                                    <Label htmlFor={key} className="flex flex-col space-y-1">
                                        <span>{t(labelKey)}</span>
                                    </Label>
                                    <div className="flex items-center gap-1">
                                        {actionKey && runButton(actionKey)}
                                        <Switch
                                            id={key}
                                            checked={config[key] as boolean}
                                            onCheckedChange={(checked) => handleSwitchChange(key, checked)}
                                        />
                                    </div>
                                </div>
                            ))}
                            <div className="flex items-center justify-between space-x-2 rounded-lg border p-2">
                                <Label htmlFor="guildRaidBattle">{t('ACTION_GuildRaidBattle')}</Label>
                                <div className="flex items-center gap-1">
                                    {runButton('GuildRaidBattle')}
                                    <Switch id="guildRaidBattle" checked={guildRaidOn} onCheckedChange={toggleGuildRaid} />
                                </div>
                            </div>
                        </div>
                    </div>

                    <Separator />

                    <div className="space-y-4">
                        <div className="flex flex-wrap items-baseline justify-between gap-2">
                            <h4 className="text-sm font-semibold text-muted-foreground">{t('AUTO_CRON_TASKS')}</h4>
                            <span className="text-xs text-muted-foreground">{serverTimeNote}</span>
                        </div>
                        <div className="grid gap-4 sm:grid-cols-1 lg:grid-cols-2">
                            {cronItems.map(({ switchKey, cronKey, labelKey, actionKey }) => (
                                <div key={switchKey} className="space-y-2 rounded-lg border p-3">
                                    <div className="flex items-center justify-between">
                                        <Label htmlFor={switchKey} className="font-medium">{t(labelKey)}</Label>
                                        <div className="flex items-center gap-1">
                                            {actionKey && runButton(actionKey)}
                                            <Switch
                                                id={switchKey}
                                                checked={config[switchKey] as boolean}
                                                onCheckedChange={(checked) => handleSwitchChange(switchKey, checked)}
                                            />
                                        </div>
                                    </div>
                                    <div className="flex items-center gap-2">
                                        <div className="flex-1">
                                            <CronPicker value={config[cronKey] as string} onChange={(v) => handleCronChange(cronKey, v)} />
                                        </div>
                                        <Button
                                            variant="outline"
                                            size="icon"
                                            onClick={() => onResetCron(cronKey)}
                                            title={t('AUTO_RESET_DEFAULT')}
                                        >
                                            <RefreshCw className="h-4 w-4" />
                                        </Button>
                                    </div>
                                    {switchKey === 'autoDeployGuildDefense' && (
                                        <div className="flex items-center justify-between gap-2 pt-1">
                                            <Label htmlFor="guildDefensePartySize" className="text-xs text-muted-foreground">
                                                {t('AUTO_GUILD_DEFENSE_PARTY_SIZE')}
                                            </Label>
                                            <Select
                                                value={String(config.guildDefensePartySize ?? 0)}
                                                onValueChange={(val) => onChange({ ...config, guildDefensePartySize: Number(val) })}
                                            >
                                                <SelectTrigger id="guildDefensePartySize" className="h-8 w-52">
                                                    <SelectValue />
                                                </SelectTrigger>
                                                <SelectContent>
                                                    <SelectItem value="0">{t('AUTO_GUILD_DEFENSE_PARTY_SIZE_FREE')}</SelectItem>
                                                    <SelectItem value="2">{t('AUTO_GUILD_DEFENSE_PARTY_SIZE_N', ['2'])}</SelectItem>
                                                    <SelectItem value="3">{t('AUTO_GUILD_DEFENSE_PARTY_SIZE_N', ['3'])}</SelectItem>
                                                    <SelectItem value="4">{t('AUTO_GUILD_DEFENSE_PARTY_SIZE_N', ['4'])}</SelectItem>
                                                    <SelectItem value="5">{t('AUTO_GUILD_DEFENSE_PARTY_SIZE_N', ['5'])}</SelectItem>
                                                </SelectContent>
                                            </Select>
                                        </div>
                                    )}
                                </div>
                            ))}
                        </div>
                    </div>

                    <Separator />

                    <div className="space-y-4">
                        <div className="flex flex-wrap items-baseline justify-between gap-2">
                            <h4 className="text-sm font-semibold text-muted-foreground">{t('AUTO_OTHER_SCHEDULES')}</h4>
                            <span className="text-xs text-muted-foreground">{serverTimeNote}</span>
                        </div>
                        <div className="grid gap-x-6 gap-y-4 lg:grid-cols-2">
                            {standaloneCrons.map(({ key, labelKey, actionKey }) => (
                                <div key={key} className="space-y-2">
                                    <div className="flex items-center justify-between">
                                        <Label htmlFor={key} className="text-xs">{t(labelKey)}</Label>
                                        {runButton(actionKey)}
                                    </div>
                                    <div className="flex items-start gap-2">
                                        <div className="flex-1">
                                            <CronPicker value={config[key] as string} onChange={(v) => handleCronChange(key, v)} />
                                        </div>
                                        <Button
                                            variant="outline"
                                            size="icon"
                                            onClick={() => onResetCron(key)}
                                            title={t('AUTO_RESET_DEFAULT')}
                                        >
                                            <RefreshCw className="h-4 w-4" />
                                        </Button>
                                    </div>
                                </div>
                            ))}
                        </div>
                    </div>
                </CardContent>
            </Card>

            <Card>
                <CardHeader className="flex flex-row items-center justify-between space-y-0">
                    <div>
                        <CardTitle>{t('AUTO_TASK_ACTIONS_TITLE')}</CardTitle>
                        <CardDescription>{t('AUTO_TASK_ACTIONS_DESC')}</CardDescription>
                    </div>
                </CardHeader>
                <CardContent>
                    <Tabs defaultValue="daily" className="w-full">
                        <TabsList className="grid w-full grid-cols-3">
                            <TabsTrigger value="daily">{t('AUTO_DAILY_ACTIONS_TITLE')}</TabsTrigger>
                            <TabsTrigger value="hourly">{t('AUTO_HOURLY_ACTIONS_TITLE')}</TabsTrigger>
                            <TabsTrigger value="manual">{t('AUTO_MANUAL_ACTIONS_TITLE')}</TabsTrigger>
                        </TabsList>
                        <div className="mt-4">
                            <TabsContent value="daily" className="space-y-4">
                                {renderActionList('disabledDailyActions')}
                            </TabsContent>
                            <TabsContent value="hourly" className="space-y-4">
                                {renderActionList('disabledHourlyActions')}
                            </TabsContent>
                            <TabsContent value="manual" className="space-y-4">
                                <p className="text-sm text-muted-foreground">{t('AUTO_MANUAL_ACTIONS_DESC')}</p>
                                <div className="grid gap-2 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4">
                                    {manualActions.map((actionKey) => (
                                        <div key={actionKey} className="flex items-center justify-between space-x-2 rounded-lg border p-2">
                                            <span className="text-sm">{t(`ACTION_${actionKey}`)}</span>
                                            {runButton(actionKey)}
                                        </div>
                                    ))}
                                </div>
                            </TabsContent>
                        </div>
                    </Tabs>
                </CardContent>
            </Card>
        </div>
    );
}
