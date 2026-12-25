import { useEffect, useMemo, useState } from 'react';
import { ArrowLeft, ArrowRight, Loader2, Plus, Search, X } from 'lucide-react';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Checkbox } from '@/components/ui/checkbox';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { CharacterIcon } from '@/components/character/CharacterIcon';
import { type TierRow } from '@/api/autopilot-service';
import ortegaClient from '@/api/ortega-client';
import { DeckUseContentType } from '@/api/generated/deckUseContentType';
import { CharacterRarityFlags } from '@/api/generated/characterRarityFlags';
import type { CharacterMB } from '@/api/generated/characterMB';
import type { UserCharacterDtoInfo } from '@/api/generated/userCharacterDtoInfo';
import type { UserCharacterInfo } from '@/api/generated/userCharacterInfo';
import type { UserDeckDtoInfo } from '@/api/generated/userDeckDtoInfo';
import { useMasterTable } from '@/hooks/useMasterData';
import { useAccountStore } from '@/store/accountStore';
import { useToast } from '@/hooks/use-toast';
import { useTranslation } from '@/hooks/useTranslation';
import { cn } from '@/lib/utils';

const DECK_OPTIONS: { type: DeckUseContentType; labelKey: string }[] = [
    { type: DeckUseContentType.Boss, labelKey: 'TT_DECK_BOSS' },
    { type: DeckUseContentType.Auto, labelKey: 'TT_DECK_AUTO' },
    { type: DeckUseContentType.Infinite, labelKey: 'TT_DECK_INFINITE' },
    { type: DeckUseContentType.BattleLeagueOffense, labelKey: 'TT_DECK_ARENA_ATK' },
    { type: DeckUseContentType.BattleLeagueDefense, labelKey: 'TT_DECK_ARENA_DEF' },
    { type: DeckUseContentType.DungeonBattle, labelKey: 'TT_DECK_CAVE' },
    { type: DeckUseContentType.LocalRaid, labelKey: 'TT_DECK_RAID' },
];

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

interface TeamFormationDialogProps {
    open: boolean;
    onOpenChange: (open: boolean) => void;
    rows: TierRow[];
    onSaved: () => Promise<void> | void;
}

export function TeamFormationDialog({ open, onOpenChange, rows, onSaved }: TeamFormationDialogProps) {
    const { t } = useTranslation();
    const { toast } = useToast();
    const userId = useAccountStore((s) => s.currentAccountId);
    const userSyncData = useAccountStore((s) => (s.currentAccountId ? s.userSyncDataByAccountId[s.currentAccountId] : null));
    const { data: characterTable } = useMasterTable<CharacterMB>('CharacterTable');

    const [selectedDeck, setSelectedDeck] = useState<DeckUseContentType>(DeckUseContentType.Boss);
    const [slots, setSlots] = useState<(string | null)[]>(() => Array(SLOT_COUNT).fill(null));
    const [activeSlot, setActiveSlot] = useState<number>(0);
    const [applyAll, setApplyAll] = useState(false);
    const [query, setQuery] = useState('');
    const [saving, setSaving] = useState(false);
    const [loadingDecks, setLoadingDecks] = useState(false);

    // Always refresh UserSyncData when the dialog opens so levels/links/decks are up to date
    useEffect(() => {
        if (!open) return;
        let cancelled = false;
        const hasCached = Boolean(userSyncData?.userDeckDtoInfos && userSyncData?.userCharacterDtoInfos);
        if (!hasCached) setLoadingDecks(true);
        ortegaClient.user.getUserData({})
            .catch(() => {})
            .finally(() => {
                if (!cancelled) setLoadingDecks(false);
            });
        return () => { cancelled = true; };
    }, [open]);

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

    // Sync slots whenever dialog opens or selectedDeck changes
    useEffect(() => {
        if (!open) return;
        const deck = userSyncData?.userDeckDtoInfos?.find((d) => d.deckUseContentType === selectedDeck);
        const next = readDeckSlots(deck);
        setSlots(next);
        const firstEmpty = next.findIndex((g) => g === null);
        setActiveSlot(firstEmpty >= 0 ? firstEmpty : 0);
    }, [open, selectedDeck, userSyncData]);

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
            setSlots(next);
            setActiveSlot(existingIdx);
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
        setSlots(next);

        const nextEmpty = next.findIndex((g) => g === null);
        if (nextEmpty >= 0) setActiveSlot(nextEmpty);
    };

    const swapSlots = (a: number, b: number) => {
        if (b < 0 || b >= SLOT_COUNT) return;
        const next = [...slots];
        [next[a], next[b]] = [next[b], next[a]];
        setSlots(next);
        setActiveSlot(b);
    };

    const clearSlot = (idx: number) => {
        const next = [...slots];
        next[idx] = null;
        setSlots(next);
        setActiveSlot(idx);
    };

    const handleSave = async () => {
        if (!userId) return;
        const guids = slots.filter((g): g is string => g !== null);
        if (guids.length === 0) return;

        setSaving(true);
        try {
            const targets = applyAll ? DECK_OPTIONS.map((d) => d.type) : [selectedDeck];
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
            await onSaved();
            toast({ title: t('TT_TEAM_SAVED') });
            onOpenChange(false);
        } catch (e) {
            toast({ title: t('TT_TEAM_APPLY_FAILED'), description: String(e), variant: 'destructive' });
        } finally {
            setSaving(false);
        }
    };

    const filledCount = slots.filter(Boolean).length;

    return (
        <Dialog open={open} onOpenChange={onOpenChange}>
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
                            <Select value={String(selectedDeck)} onValueChange={(v) => setSelectedDeck(Number(v) as DeckUseContentType)}>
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

                        <label className="flex items-center gap-2 text-xs text-muted-foreground cursor-pointer select-none">
                            <Checkbox checked={applyAll} onCheckedChange={(c) => setApplyAll(c === true)} />
                            <span>{t('TT_APPLY_ALL_DECKS')}</span>
                        </label>
                    </div>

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
                                        onClick={() => setActiveSlot(idx)}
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
                                            <div className="flex flex-1 flex-col items-center justify-center text-muted-foreground">
                                                <Plus className="h-5 w-5" />
                                                <span className="mt-1 text-[11px]">{t('TT_EMPTY_SLOT')}</span>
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
                    <Button type="button" onClick={handleSave} disabled={saving || filledCount === 0}>
                        {saving && <Loader2 className="mr-2 h-4 w-4 animate-spin" />}
                        {t('TT_SAVE_TEAM')}
                    </Button>
                </DialogFooter>
            </DialogContent>
        </Dialog>
    );
}
