import { useEffect, useMemo, useState } from 'react';
import { ArrowLeft, ArrowRight, ExternalLink, Loader2, Plus, Search, X } from 'lucide-react';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Checkbox } from '@/components/ui/checkbox';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { CharacterIcon } from '@/components/character/CharacterIcon';
import { type TamamoCharacter, type TierRow } from '@/api/autopilot-service';
import ortegaClient from '@/api/ortega-client';
import { DeckUseContentType } from '@/api/generated/deckUseContentType';
import { CharacterRarityFlags } from '@/api/generated/characterRarityFlags';
import { TowerType } from '@/api/generated/towerType';
import type { CharacterMB } from '@/api/generated/characterMB';
import type { QuestMB } from '@/api/generated/questMB';
import type { UserCharacterInfo } from '@/api/generated/userCharacterInfo';
import type { UserDeckDtoInfo } from '@/api/generated/userDeckDtoInfo';
import { useMasterTable } from '@/hooks/useMasterData';
import { useAccountStore } from '@/store/accountStore';
import { useToast } from '@/hooks/use-toast';
import { useTranslation } from '@/hooks/useTranslation';
import { cn } from '@/lib/utils';

const MAIN_DECK_OPTIONS: { type: DeckUseContentType; labelKey: string }[] = [
    { type: DeckUseContentType.Boss, labelKey: 'TT_DECK_BOSS' },
    { type: DeckUseContentType.Auto, labelKey: 'TT_DECK_AUTO' },
    { type: DeckUseContentType.Infinite, labelKey: 'TT_DECK_INFINITE' },
    { type: DeckUseContentType.BattleLeagueOffense, labelKey: 'TT_DECK_ARENA_ATK' },
    { type: DeckUseContentType.BattleLeagueDefense, labelKey: 'TT_DECK_ARENA_DEF' },
    { type: DeckUseContentType.DungeonBattle, labelKey: 'TT_DECK_CAVE' },
    { type: DeckUseContentType.LocalRaid, labelKey: 'TT_DECK_RAID' },
];

const DECK_OPTIONS: { type: DeckUseContentType; labelKey: string }[] = [
    ...MAIN_DECK_OPTIONS,
    { type: DeckUseContentType.BlueTower, labelKey: '[TowerTypeBlue]' },
    { type: DeckUseContentType.RedTower, labelKey: '[TowerTypeRed]' },
    { type: DeckUseContentType.GreenTower, labelKey: '[TowerTypeGreen]' },
    { type: DeckUseContentType.YellowTower, labelKey: '[TowerTypeYellow]' },
];

const MAIN_DECK_TYPES = new Set(MAIN_DECK_OPTIONS.map((d) => d.type));

const SIM_DECK_CONFIG: Partial<Record<DeckUseContentType, { bk: string; towerType?: TowerType }>> = {
    [DeckUseContentType.Boss]: { bk: 'quest' },
    [DeckUseContentType.Infinite]: { bk: '1', towerType: TowerType.Infinite },
    [DeckUseContentType.BlueTower]: { bk: '2', towerType: TowerType.Blue },
    [DeckUseContentType.RedTower]: { bk: '3', towerType: TowerType.Red },
    [DeckUseContentType.GreenTower]: { bk: '4', towerType: TowerType.Green },
    [DeckUseContentType.YellowTower]: { bk: '5', towerType: TowerType.Yellow },
};

const SLOT_COUNT = 5;

const RARITY_MAX_LEVEL: Partial<Record<CharacterRarityFlags, number>> = {
    [CharacterRarityFlags.N]: 100,
    [CharacterRarityFlags.R]: 100,
    [CharacterRarityFlags.RPlus]: 100,
    [CharacterRarityFlags.SR]: 100,
    [CharacterRarityFlags.SRPlus]: 120,
    [CharacterRarityFlags.SSR]: 140,
    [CharacterRarityFlags.SSRPlus]: 160,
    [CharacterRarityFlags.UR]: 180,
    [CharacterRarityFlags.URPlus]: 200,
    [CharacterRarityFlags.LR]: 240,
};

interface EditableCharacter {
    guid: string;
    characterId: number;
    name: string;
    tier: string | null;
    level: number;
    linked: boolean;
    rarityFlags: CharacterRarityFlags;
    dto: UserCharacterInfo;
}

function readDeckSlots(deck: UserDeckDtoInfo | undefined): (string | null)[] {
    if (!deck) return Array(SLOT_COUNT).fill(null);
    const guids = [
        deck.userCharacterGuid1,
        deck.userCharacterGuid2,
        deck.userCharacterGuid3,
        deck.userCharacterGuid4,
        deck.userCharacterGuid5,
    ];
    return guids.map((g) => (g && g.trim().length > 0 ? g : null));
}

export interface TeamFormationPreset {
    label: string;
    characters: TamamoCharacter[];
}

interface TeamFormationDialogProps {
    open: boolean;
    onOpenChange: (open: boolean) => void;
    rows: TierRow[];
    onSaved: () => Promise<void> | void;
    preset?: TeamFormationPreset | null;
    defaultDeck?: DeckUseContentType;
    currentQuestStage?: string | null;
}

export function TeamFormationDialog({
    open,
    onOpenChange,
    rows,
    onSaved,
    preset,
    defaultDeck,
    currentQuestStage,
}: TeamFormationDialogProps) {
    return (
        <Dialog open={open} onOpenChange={onOpenChange}>
            {open && (
                <TeamFormationDialogBody
                    onOpenChange={onOpenChange}
                    rows={rows}
                    onSaved={onSaved}
                    preset={preset}
                    defaultDeck={defaultDeck}
                    currentQuestStage={currentQuestStage}
                />
            )}
        </Dialog>
    );
}

function TeamFormationDialogBody({
    onOpenChange,
    rows,
    onSaved,
    preset,
    defaultDeck,
    currentQuestStage,
}: Omit<TeamFormationDialogProps, 'open'>) {
    const { t, language } = useTranslation();
    const { toast } = useToast();
    const userId = useAccountStore((s) => s.currentAccountId);
    const userSyncData = useAccountStore((s) => (s.currentAccountId ? s.userSyncDataByAccountId[s.currentAccountId] : null));
    const { data: characterTable } = useMasterTable<CharacterMB>('CharacterTable');
    const { data: questTable } = useMasterTable<QuestMB>('QuestTable');

    const [selectedDeck, setSelectedDeck] = useState<DeckUseContentType>(defaultDeck ?? DeckUseContentType.Boss);
    const [editedSlots, setEditedSlots] = useState<(string | null)[] | null>(null);
    const [usingPreset, setUsingPreset] = useState(() => Boolean(preset));
    const [selectedSlot, setSelectedSlot] = useState<number | null>(null);
    const [applyAll, setApplyAll] = useState(false);
    const [query, setQuery] = useState('');
    const [saving, setSaving] = useState(false);
    const [simTrials, setSimTrials] = useState('1000');
    const [simTargetOverrides, setSimTargetOverrides] = useState<Partial<Record<DeckUseContentType, string>>>({});
    const [lastSimUrl, setLastSimUrl] = useState<string | null>(null);
    const [refreshDone, setRefreshDone] = useState(() =>
        Boolean(userSyncData?.userDeckDtoInfos && userSyncData?.userCharacterDtoInfos)
    );

    // Always refresh UserSyncData when the dialog opens so levels/links/decks are up to date
    useEffect(() => {
        let cancelled = false;
        ortegaClient.user.getUserData({})
            .catch(() => {})
            .finally(() => {
                if (!cancelled) setRefreshDone(true);
            });
        return () => { cancelled = true; };
    }, []);

    const loadingDecks = !refreshDone && !(userSyncData?.userDeckDtoInfos && userSyncData?.userCharacterDtoInfos);

    const characters = useMemo<EditableCharacter[]>(() => {
        const tierByCharId = new Map<number, string | null>();
        const nameByCharId = new Map<number, string>();
        for (const r of rows) {
            tierByCharId.set(r.characterId, r.tier);
            nameByCharId.set(r.characterId, r.name);
        }

        const charMbById = new Map<number, CharacterMB>();
        for (const mb of characterTable ?? []) {
            charMbById.set(mb.id, mb);
        }

        const linkGuids = new Set(
            (userSyncData?.userLevelLinkMemberDtoInfos ?? []).map((m) => m.userCharacterGuid)
        );
        const partyLevel = userSyncData?.userLevelLinkDtoInfo?.partyLevel ?? 0;

        const owned = userSyncData?.userCharacterDtoInfos ?? [];
        if (owned.length === 0) {
            return rows.map((r) => ({
                guid: r.guid,
                characterId: r.characterId,
                name: r.name,
                tier: r.tier,
                level: r.level,
                linked: r.linked,
                rarityFlags: r.rarityFlags,
                dto: {
                    guid: r.guid,
                    playerId: 0,
                    characterId: r.characterId,
                    level: r.level,
                    exp: 0,
                    rarityFlags: r.rarityFlags,
                    isLocked: false,
                    subLevel: 0,
                },
            }));
        }

        return owned
            .map((dto) => {
                const mb = charMbById.get(dto.characterId);
                const name = nameByCharId.get(dto.characterId) || (mb ? t(mb.nameKey) : `#${dto.characterId}`);
                const linked = linkGuids.has(dto.guid);
                const maxLv = dto.rarityFlags >= CharacterRarityFlags.LR
                    ? partyLevel
                    : (RARITY_MAX_LEVEL[dto.rarityFlags] ?? partyLevel);
                const level = linked ? Math.max(dto.level, Math.min(partyLevel, maxLv)) : dto.level;
                return {
                    guid: dto.guid,
                    characterId: dto.characterId,
                    name,
                    tier: tierByCharId.get(dto.characterId) ?? null,
                    level,
                    linked,
                    rarityFlags: dto.rarityFlags,
                    dto: { ...dto, subLevel: 0 },
                };
            })
            .sort((a, b) =>
                (b.linked ? 1 : 0) - (a.linked ? 1 : 0) ||
                b.level - a.level ||
                b.rarityFlags - a.rarityFlags ||
                a.name.localeCompare(b.name)
            );
    }, [rows, characterTable, userSyncData, t]);

    const byGuid = useMemo(() => new Map(characters.map((c) => [c.guid, c])), [characters]);

    const pickerCharacters = useMemo(() => {
        const seen = new Set<number>();
        const deduped: EditableCharacter[] = [];
        for (const c of characters) {
            if (seen.has(c.characterId)) continue;
            seen.add(c.characterId);
            deduped.push(c);
        }
        return deduped;
    }, [characters]);

    const bestByCharacterId = useMemo(
        () => new Map(pickerCharacters.map((c) => [c.characterId, c])),
        [pickerCharacters]
    );

    const presetResolution = useMemo(() => {
        if (!preset) {
            return {
                presetSlots: Array<string | null>(SLOT_COUNT).fill(null),
                hints: Array<string | null>(SLOT_COUNT).fill(null),
            };
        }
        const presetSlots: (string | null)[] = Array(SLOT_COUNT).fill(null);
        const hints: (string | null)[] = Array(SLOT_COUNT).fill(null);
        const usedCharIds = new Set<number>();
        for (let i = 0; i < SLOT_COUNT; i++) {
            const c = preset.characters[i];
            if (!c) continue;
            const owned = bestByCharacterId.get(c.characterId);
            if (owned && !usedCharIds.has(c.characterId)) {
                presetSlots[i] = owned.guid;
                usedCharIds.add(c.characterId);
            } else if (!owned) {
                hints[i] = c.name;
            }
        }
        return { presetSlots, hints };
    }, [preset, bestByCharacterId]);

    const missingSlotHints = useMemo(
        () => (usingPreset ? presetResolution.hints : Array<string | null>(SLOT_COUNT).fill(null)),
        [usingPreset, presetResolution.hints]
    );

    const slots = useMemo(() => {
        if (editedSlots) return editedSlots;
        if (usingPreset && preset) return presetResolution.presetSlots;
        const deck = userSyncData?.userDeckDtoInfos?.find((d) => d.deckUseContentType === selectedDeck);
        return readDeckSlots(deck);
    }, [editedSlots, usingPreset, preset, presetResolution.presetSlots, userSyncData, selectedDeck]);

    const activeSlot = useMemo(() => {
        if (selectedSlot !== null) return selectedSlot;
        const firstEmpty = slots.findIndex((g) => g === null);
        return firstEmpty >= 0 ? firstEmpty : 0;
    }, [selectedSlot, slots]);

    const presetCounts = useMemo(() => {
        if (!preset) return { ownedCount: 0, totalCount: 0 };
        const slice = preset.characters.slice(0, SLOT_COUNT);
        const ownedCount = slice.filter((c) => bestByCharacterId.has(c.characterId)).length;
        return { ownedCount, totalCount: slice.length };
    }, [preset, bestByCharacterId]);

    const isMainDeck = MAIN_DECK_TYPES.has(selectedDeck);
    const simConfig = SIM_DECK_CONFIG[selectedDeck];

    const defaultSimTarget = useMemo(() => {
        if (!simConfig) return '';
        if (selectedDeck === DeckUseContentType.Boss) {
            const nextQuestId = (userSyncData?.userBattleBossDtoInfo?.bossClearMaxQuestId ?? 0) + 1;
            const nextQuest = questTable?.find((q) => q.id === nextQuestId);
            return nextQuest?.memo || currentQuestStage || '';
        }
        if (simConfig.towerType !== undefined) {
            const towerInfo = userSyncData?.userTowerBattleDtoInfos?.find(
                (info) => info.towerType === simConfig.towerType
            );
            return towerInfo ? String((towerInfo.maxTowerBattleId ?? 0) + 1) : '1';
        }
        return '';
    }, [simConfig, selectedDeck, userSyncData, questTable, currentQuestStage]);

    const simTarget = simTargetOverrides[selectedDeck] ?? defaultSimTarget;
    const playerId = userSyncData?.userStatusDtoInfo?.playerId ?? userId;

    const simUrl = useMemo(() => {
        const bv = simTarget.trim();
        if (!simConfig || !playerId || !bv) return null;
        const params = new URLSearchParams({
            ap: String(playerId),
            ad: String(selectedDeck),
            bk: simConfig.bk,
            bv,
            n: simTrials,
            lang: language === 'jaJP' ? 'ja' : 'en',
        });
        return `https://tamamo.dev/BattleSimulator?${params.toString()}`;
    }, [simConfig, playerId, selectedDeck, simTarget, simTrials, language]);

    const handleDeckChange = (v: string) => {
        const nextDeck = Number(v) as DeckUseContentType;
        setSelectedDeck(nextDeck);
        setLastSimUrl(null);
        if (!MAIN_DECK_TYPES.has(nextDeck)) {
            setApplyAll(false);
        }
        if (!usingPreset) {
            setEditedSlots(null);
            setSelectedSlot(null);
        }
    };

    const handleResetToDeck = () => {
        setUsingPreset(false);
        setEditedSlots(null);
        setSelectedSlot(null);
    };

    const filteredCharacters = useMemo(() => {
        const q = query.trim().toLowerCase();
        return pickerCharacters.filter((c) => !q || c.name.toLowerCase().includes(q));
    }, [pickerCharacters, query]);

    const assignedCharacterIds = useMemo(() => {
        const ids = new Map<number, number>();
        slots.forEach((guid, idx) => {
            if (!guid) return;
            const char = byGuid.get(guid);
            if (char) ids.set(char.characterId, idx);
        });
        return ids;
    }, [slots, byGuid]);

    const handlePickCharacter = (char: EditableCharacter) => {
        const existingIdx = slots.indexOf(char.guid);
        if (existingIdx >= 0) {
            const next = [...slots];
            next[existingIdx] = null;
            setEditedSlots(next);
            setSelectedSlot(existingIdx);
            return;
        }

        const next = [...slots];
        // Prevent duplicate characterId in the same formation by replacing that slot
        const sameCharIdx = assignedCharacterIds.get(char.characterId);
        let targetIdx = activeSlot;
        if (sameCharIdx !== undefined) {
            targetIdx = sameCharIdx;
        } else if (next[targetIdx] !== null) {
            const firstEmpty = next.findIndex((g) => g === null);
            if (firstEmpty >= 0) targetIdx = firstEmpty;
        }

        next[targetIdx] = char.guid;
        setEditedSlots(next);

        const nextEmpty = next.findIndex((g) => g === null);
        if (nextEmpty >= 0) setSelectedSlot(nextEmpty);
    };

    const swapSlots = (a: number, b: number) => {
        if (b < 0 || b >= SLOT_COUNT) return;
        const next = [...slots];
        [next[a], next[b]] = [next[b], next[a]];
        setEditedSlots(next);
        setSelectedSlot(b);
    };

    const clearSlot = (idx: number) => {
        const next = [...slots];
        next[idx] = null;
        setEditedSlots(next);
        setSelectedSlot(idx);
    };

    const saveFormation = async () => {
        const guids = slots.filter((g): g is string => g !== null);
        if (guids.length === 0) return;

        const targets = applyAll && isMainDeck ? MAIN_DECK_OPTIONS.map((d) => d.type) : [selectedDeck];
        for (const deckType of targets) {
            const existing = userSyncData?.userDeckDtoInfos?.find((d) => d.deckUseContentType === deckType);
            const existingGuids = readDeckSlots(existing).filter((g): g is string => g !== null);
            if (existingGuids.length === guids.length && existingGuids.every((g, i) => g === guids[i])) {
                continue;
            }
            await ortegaClient.user.saveUsedDeck({
                copyPlayerId: 0,
                deckUseContentType: deckType,
                deckNo: existing?.deckNo ?? 1,
                userCharacterGuids: guids,
                useLockEquipmentInFriendBattle: false,
            });
        }
    };

    const handleSave = async () => {
        if (!userId || filledCount === 0) return;
        setSaving(true);
        try {
            await saveFormation();
            await onSaved();
            toast({ title: t('TT_TEAM_SAVED') });
            onOpenChange(false);
        } catch (e) {
            toast({ title: t('TT_TEAM_APPLY_FAILED'), description: String(e), variant: 'destructive' });
        } finally {
            setSaving(false);
        }
    };

    const handleSaveAndSimulate = async () => {
        if (!userId || !simUrl || filledCount === 0) return;
        const simTab = window.open('about:blank', '_blank');
        setLastSimUrl(null);
        setSaving(true);
        try {
            await saveFormation();
            await onSaved();
            if (simTab) {
                simTab.opener = null;
                simTab.location.href = simUrl;
            } else {
                setLastSimUrl(simUrl);
            }
            toast({ title: t('TM_SIM_SAVED_TITLE'), description: t('TM_SIM_SAVED_DESC') });
        } catch (e) {
            simTab?.close();
            toast({ title: t('TT_TEAM_APPLY_FAILED'), description: String(e), variant: 'destructive' });
        } finally {
            setSaving(false);
        }
    };

    const filledCount = slots.filter(Boolean).length;

    return (
        <DialogContent className="sm:max-w-2xl max-h-[90vh] flex flex-col">
                <DialogHeader>
                    <DialogTitle>{t('TT_EDIT_TEAM_TITLE')}</DialogTitle>
                    <DialogDescription>{t('TT_EDIT_TEAM_DESC')}</DialogDescription>
                </DialogHeader>

                <div className="space-y-4 overflow-y-auto pr-1">
                    <div className="flex flex-wrap items-center justify-between gap-3">
                        <div className="flex items-center gap-2">
                            <Label htmlFor="deck-select" className="text-xs font-medium text-muted-foreground">
                                {t('TT_DECK_LABEL')}
                            </Label>
                            <Select value={String(selectedDeck)} onValueChange={handleDeckChange}>
                                <SelectTrigger id="deck-select" className="h-8 w-48">
                                    <SelectValue />
                                </SelectTrigger>
                                <SelectContent>
                                    {DECK_OPTIONS.map((d) => (
                                        <SelectItem key={d.type} value={String(d.type)}>{t(d.labelKey)}</SelectItem>
                                    ))}
                                </SelectContent>
                            </Select>
                        </div>

                        <label className={cn(
                            'flex items-center gap-2 text-xs text-muted-foreground select-none',
                            isMainDeck ? 'cursor-pointer' : 'cursor-not-allowed opacity-50'
                        )}>
                            <Checkbox
                                checked={isMainDeck && applyAll}
                                disabled={!isMainDeck}
                                onCheckedChange={(c) => setApplyAll(c === true)}
                            />
                            <span>{t('TT_APPLY_ALL_DECKS')}</span>
                        </label>
                    </div>

                    {simConfig && (
                        <div className="space-y-1.5 rounded-lg border bg-muted/30 p-2.5 text-xs">
                            <div className="flex flex-wrap items-center gap-3">
                                <div className="flex items-center gap-1.5">
                                    <Label htmlFor="sim-target" className="whitespace-nowrap text-xs text-muted-foreground">
                                        {t('TM_SIM_TARGET')}
                                    </Label>
                                    <Input
                                        id="sim-target"
                                        value={simTarget}
                                        onChange={(e) => setSimTargetOverrides((prev) => ({ ...prev, [selectedDeck]: e.target.value }))}
                                        placeholder={selectedDeck === DeckUseContentType.Boss ? '25-1' : '1'}
                                        className="h-7 w-24 text-xs"
                                    />
                                </div>
                                <div className="flex items-center gap-1.5">
                                    <Label htmlFor="sim-trials" className="whitespace-nowrap text-xs text-muted-foreground">
                                        {t('TM_SIM_TRIALS')}
                                    </Label>
                                    <Select value={simTrials} onValueChange={setSimTrials}>
                                        <SelectTrigger id="sim-trials" className="h-7 w-24 text-xs">
                                            <SelectValue />
                                        </SelectTrigger>
                                        <SelectContent>
                                            <SelectItem value="100">100</SelectItem>
                                            <SelectItem value="500">500</SelectItem>
                                            <SelectItem value="1000">1000</SelectItem>
                                        </SelectContent>
                                    </Select>
                                </div>
                                {lastSimUrl && (
                                    <a
                                        href={lastSimUrl}
                                        target="_blank"
                                        rel="noopener noreferrer"
                                        className="inline-flex items-center gap-1 font-medium text-primary underline"
                                    >
                                        <ExternalLink className="h-3 w-3" />
                                        {t('TM_SIM_OPEN_LINK')}
                                    </a>
                                )}
                            </div>
                            <p className="text-[11px] text-muted-foreground">{t('TM_SIM_HINT')}</p>
                        </div>
                    )}

                    {usingPreset && preset && (
                        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border bg-muted/40 px-3 py-2 text-xs">
                            <span className="text-muted-foreground">
                                {presetCounts.ownedCount === presetCounts.totalCount
                                    ? t('TM_PRESET_BANNER_ALL_OWNED', [preset.label, presetCounts.totalCount])
                                    : t('TM_PRESET_BANNER', [preset.label, presetCounts.ownedCount, presetCounts.totalCount])}
                            </span>
                            <Button type="button" variant="ghost" size="sm" className="h-7 px-2 text-xs" onClick={handleResetToDeck}>
                                {t('TM_RESET_TO_DECK')}
                            </Button>
                        </div>
                    )}

                    {loadingDecks ? (
                        <div className="flex justify-center py-6">
                            <Loader2 className="h-5 w-5 animate-spin text-muted-foreground" />
                        </div>
                    ) : (
                        <div className="grid grid-cols-5 gap-2">
                            {slots.map((guid, idx) => {
                                const char = guid ? byGuid.get(guid) : undefined;
                                const isActive = activeSlot === idx;
                                return (
                                    <div
                                        key={idx}
                                        onClick={() => setSelectedSlot(idx)}
                                        className={cn(
                                            'relative flex flex-col items-center justify-between rounded-lg border p-2 text-center cursor-pointer transition-colors min-h-[112px]',
                                            isActive ? 'border-primary bg-primary/5 ring-1 ring-primary' : 'hover:bg-muted/50'
                                        )}
                                    >
                                        <span className="self-start text-[10px] font-semibold text-muted-foreground">
                                            #{idx + 1}
                                        </span>

                                        {char ? (
                                            <>
                                                <button
                                                    type="button"
                                                    onClick={(e) => { e.stopPropagation(); clearSlot(idx); }}
                                                    className="absolute right-1 top-1 rounded p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground"
                                                    aria-label={t('TT_REMOVE_SLOT')}
                                                >
                                                    <X className="h-3.5 w-3.5" />
                                                </button>
                                                <CharacterIcon userCharacterInfo={char.dto} size={44} userSyncData={userSyncData} />
                                                <div className="mt-1 w-full">
                                                    <p className="truncate text-xs font-medium">{char.name}</p>
                                                    <p className="text-[10px] tabular-nums text-muted-foreground">
                                                        Lv{char.level}{char.linked ? ` · ${t('TT_LINKED')}` : ''}
                                                    </p>
                                                </div>
                                                <div className="mt-1 flex items-center gap-1">
                                                    <Button
                                                        type="button"
                                                        variant="ghost"
                                                        size="icon"
                                                        className="h-6 w-6"
                                                        disabled={idx === 0}
                                                        onClick={(e) => { e.stopPropagation(); swapSlots(idx, idx - 1); }}
                                                        aria-label={t('TT_MOVE_LEFT')}
                                                    >
                                                        <ArrowLeft className="h-3 w-3" />
                                                    </Button>
                                                    <Button
                                                        type="button"
                                                        variant="ghost"
                                                        size="icon"
                                                        className="h-6 w-6"
                                                        disabled={idx === SLOT_COUNT - 1}
                                                        onClick={(e) => { e.stopPropagation(); swapSlots(idx, idx + 1); }}
                                                        aria-label={t('TT_MOVE_RIGHT')}
                                                    >
                                                        <ArrowRight className="h-3 w-3" />
                                                    </Button>
                                                </div>
                                            </>
                                        ) : (
                                            <div className="flex w-full flex-1 flex-col items-center justify-center text-muted-foreground">
                                                <Plus className="h-5 w-5" />
                                                <span className="mt-1 text-[11px]">{t('TT_EMPTY_SLOT')}</span>
                                                {missingSlotHints[idx] && (
                                                    <span
                                                        className="mt-0.5 max-w-full truncate px-1 text-[10px] text-muted-foreground/80"
                                                        title={missingSlotHints[idx]!}
                                                    >
                                                        {t('TM_MISSING_SLOT', [missingSlotHints[idx]!])}
                                                    </span>
                                                )}
                                            </div>
                                        )}
                                    </div>
                                );
                            })}
                        </div>
                    )}

                    <div className="space-y-2">
                        <div className="relative">
                            <Search className="absolute left-2.5 top-2.5 h-4 w-4 text-muted-foreground" />
                            <Input
                                value={query}
                                onChange={(e) => setQuery(e.target.value)}
                                placeholder={t('TT_SEARCH')}
                                className="pl-8"
                            />
                        </div>

                        <div className="grid max-h-60 grid-cols-2 gap-1.5 overflow-y-auto rounded-lg border p-2 sm:grid-cols-3">
                            {filteredCharacters.map((char) => {
                                const slotIdx = slots.indexOf(char.guid);
                                const selected = slotIdx >= 0;
                                return (
                                    <button
                                        key={char.guid}
                                        type="button"
                                        onClick={() => handlePickCharacter(char)}
                                        className={cn(
                                            'flex items-center gap-2 rounded-md border p-1.5 text-left text-xs transition-colors',
                                            selected ? 'border-primary bg-primary/10' : 'hover:bg-muted/60'
                                        )}
                                    >
                                        <CharacterIcon userCharacterInfo={char.dto} size={34} userSyncData={userSyncData} />
                                        <div className="min-w-0 flex-1">
                                            <p className="truncate font-medium">{char.name}</p>
                                            <p className="text-[11px] tabular-nums text-muted-foreground">
                                                Lv{char.level}
                                                {char.linked ? ` · ${t('TT_LINKED')}` : ''}
                                                {char.tier ? ` · ${char.tier}` : ''}
                                            </p>
                                        </div>
                                        {selected && (
                                            <span className="rounded bg-primary px-1.5 py-0.5 text-[10px] font-bold text-primary-foreground">
                                                #{slotIdx + 1}
                                            </span>
                                        )}
                                    </button>
                                );
                            })}
                        </div>
                    </div>
                </div>

                <DialogFooter>
                    <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
                        {t('COMMON_CANCEL')}
                    </Button>
                    {simConfig && (
                        <Button
                            type="button"
                            variant="secondary"
                            onClick={handleSaveAndSimulate}
                            disabled={saving || filledCount === 0 || !simUrl}
                        >
                            {saving ? <Loader2 className="mr-2 h-4 w-4 animate-spin" /> : <ExternalLink className="mr-2 h-4 w-4" />}
                            {t('TM_SIM_BUTTON')}
                        </Button>
                    )}
                    <Button type="button" onClick={handleSave} disabled={saving || filledCount === 0}>
                        {saving && <Loader2 className="mr-2 h-4 w-4 animate-spin" />}
                        {t('TT_SAVE_TEAM')}
                    </Button>
                </DialogFooter>
            </DialogContent>
    );
}
