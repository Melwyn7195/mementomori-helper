import { useEffect, useMemo, useState } from 'react';
import {
    Dialog,
    DialogContent,
    DialogDescription,
    DialogFooter,
    DialogHeader,
    DialogTitle,
} from '@/components/ui/dialog';
import {
    AlertDialog,
    AlertDialogAction,
    AlertDialogCancel,
    AlertDialogContent,
    AlertDialogDescription,
    AlertDialogFooter,
    AlertDialogHeader,
    AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { useAccountStore } from '@/store/accountStore';
import { useMasterStore } from '@/store/masterStore';
import { useTranslation } from '@/hooks/useTranslation';
import { toast } from '@/hooks/use-toast';
import { ortegaApi } from '@/api/ortega-client';
import { parseOrtegaError } from '@/lib/errorHandler';
import { getUserItemCount } from '@/lib/itemUtils';
import { EquipmentIconManager, SphereIconManager } from '@/lib/asset-manager';
import {
    formatSphereStat,
    getRarityColor,
    getRarityName,
    getSlotIcon,
    getSlotName,
    getSphereSlotUnlockCost,
    isAttackRuneSlot,
} from '@/lib/equipmentUtils';
import {
    CharacterMB,
    EquipmentMB,
    EquipmentRarityFlags,
    EquipmentSlotType,
    ItemType,
    SphereMB,
    UserEquipmentDtoInfo,
} from '@/api/generated';
import { Coins, Gem, Loader2, Lock, Search, Shield, Swords, Unlock, X } from 'lucide-react';

interface RuneEditDialogProps {
    equipmentGuid: string | null;
    open: boolean;
    onOpenChange: (open: boolean) => void;
}

type DraftSlots = [number, number, number, number];

function getDefaultSlotIndex(slots: DraftSlots, unlockedCount: number): number | null {
    if (unlockedCount <= 0) return null;
    const emptyIdx = slots.findIndex((id, idx) => idx < unlockedCount && id === 0);
    return emptyIdx !== -1 ? emptyIdx : 0;
}

function getInitialSlots(equipment: UserEquipmentDtoInfo | null): DraftSlots {
    if (!equipment) return [0, 0, 0, 0];
    return [
        equipment.sphereId1 || 0,
        equipment.sphereId2 || 0,
        equipment.sphereId3 || 0,
        equipment.sphereId4 || 0,
    ];
}

export function RuneEditDialog({ equipmentGuid, open, onOpenChange }: RuneEditDialogProps) {
    const { t } = useTranslation();
    const getTable = useMasterStore((state) => state.getTable);
    const currentUserSyncData = useAccountStore((state) =>
        state.currentAccountId ? state.userSyncDataByAccountId[state.currentAccountId] ?? null : null
    );

    const [equipmentMap, setEquipmentMap] = useState<Record<number, EquipmentMB>>({});
    const [sphereMap, setSphereMap] = useState<Record<number, SphereMB>>({});
    const [characterMap, setCharacterMap] = useState<Record<number, CharacterMB>>({});

    // Load master tables when dialog opens
    useEffect(() => {
        if (!open) return;
        let cancelled = false;
        Promise.all([
            getTable<EquipmentMB>('EquipmentTable'),
            getTable<SphereMB>('SphereTable'),
            getTable<CharacterMB>('CharacterTable'),
        ])
            .then(([eqTable, sTable, cTable]) => {
                if (cancelled) return;
                const eqM: Record<number, EquipmentMB> = {};
                eqTable.forEach((m) => { eqM[m.id] = m; });
                setEquipmentMap(eqM);

                const sM: Record<number, SphereMB> = {};
                sTable.forEach((m) => { sM[m.id] = m; });
                setSphereMap(sM);

                const cM: Record<number, CharacterMB> = {};
                cTable.forEach((m) => { cM[m.id] = m; });
                setCharacterMap(cM);
            })
            .catch((err) => {
                console.error('Failed to load rune edit master tables:', err);
            });

        return () => {
            cancelled = true;
        };
    }, [open, getTable]);

    const equipment = useMemo(() => {
        const list = currentUserSyncData?.userEquipmentDtoInfos;
        if (!equipmentGuid || !list) return null;
        return list.find((eq) => eq.guid === equipmentGuid) ?? null;
    }, [currentUserSyncData, equipmentGuid]);

    return (
        <Dialog open={open} onOpenChange={onOpenChange}>
            <DialogContent className="max-w-3xl max-h-[90vh] flex flex-col">
                <DialogHeader>
                    <DialogTitle className="flex items-center gap-2">
                        <Gem className="h-5 w-5 text-purple-500" />
                        {t('RUNE_EDIT_TITLE')}
                    </DialogTitle>
                    <DialogDescription className="sr-only">
                        {t('RUNE_EDIT_TITLE')}
                    </DialogDescription>
                </DialogHeader>

                {open && equipment ? (
                    <RuneEditDialogBody
                        key={equipment.guid}
                        equipment={equipment}
                        equipmentMap={equipmentMap}
                        sphereMap={sphereMap}
                        characterMap={characterMap}
                        onClose={() => onOpenChange(false)}
                    />
                ) : (
                    <div className="py-10 text-center text-sm text-muted-foreground">
                        {t('RUNE_EDIT_EQUIPMENT_NOT_FOUND')}
                    </div>
                )}
            </DialogContent>
        </Dialog>
    );
}

interface RuneEditDialogBodyProps {
    equipment: UserEquipmentDtoInfo;
    equipmentMap: Record<number, EquipmentMB>;
    sphereMap: Record<number, SphereMB>;
    characterMap: Record<number, CharacterMB>;
    onClose: () => void;
}

function RuneEditDialogBody({
    equipment,
    equipmentMap,
    sphereMap,
    characterMap,
    onClose,
}: RuneEditDialogBodyProps) {
    const { t } = useTranslation();
    const currentUserSyncData = useAccountStore((state) =>
        state.currentAccountId ? state.userSyncDataByAccountId[state.currentAccountId] ?? null : null
    );

    const [draftSlots, setDraftSlots] = useState<DraftSlots>(() => getInitialSlots(equipment));
    const [selectedSlotIndex, setSelectedSlotIndex] = useState<number | null>(() =>
        getDefaultSlotIndex(getInitialSlots(equipment), equipment.sphereUnlockedCount || 0)
    );
    const [searchQuery, setSearchQuery] = useState('');
    const [saving, setSaving] = useState(false);
    const [unlocking, setUnlocking] = useState(false);
    const [confirmUnlockSlot, setConfirmUnlockSlot] = useState<{ slotIndex: number; diamondCost: number } | null>(null);

    const equipmentMaster = equipmentMap[equipment.equipmentId];

    const originalSlots: DraftSlots = useMemo(
        () => [
            equipment.sphereId1 || 0,
            equipment.sphereId2 || 0,
            equipment.sphereId3 || 0,
            equipment.sphereId4 || 0,
        ],
        [equipment]
    );

    const gold = useMemo(
        () => getUserItemCount(currentUserSyncData?.userItemDtoInfo, ItemType.Gold, 1),
        [currentUserSyncData]
    );

    const diamonds = useMemo(
        () => getUserItemCount(currentUserSyncData?.userItemDtoInfo, ItemType.CurrencyFree, 1, true),
        [currentUserSyncData]
    );

    const ownedSphereCounts = useMemo(() => {
        const counts: Record<number, number> = {};
        const items = currentUserSyncData?.userItemDtoInfo ?? [];
        for (const item of items) {
            if (item.itemType === ItemType.Sphere && item.itemCount > 0) {
                counts[item.itemId] = (counts[item.itemId] || 0) + item.itemCount;
            }
        }
        return counts;
    }, [currentUserSyncData]);

    const equippedByName = useMemo(() => {
        const chars = currentUserSyncData?.userCharacterDtoInfos;
        if (!equipment.characterGuid || !chars) return null;
        const char = chars.find((c) => c.guid === equipment.characterGuid);
        if (!char) return null;
        const master = characterMap[char.characterId];
        return master ? t(master.nameKey) : null;
    }, [equipment.characterGuid, currentUserSyncData, characterMap, t]);

    const unlockedCount = equipment.sphereUnlockedCount || 0;
    const slotType = equipmentMaster?.slotType ?? EquipmentSlotType.Weapon;
    const isAttackSlot = isAttackRuneSlot(slotType);
    const rarity = equipmentMaster?.rarityFlags ?? EquipmentRarityFlags.None;
    const equipmentName = equipmentMaster
        ? t(equipmentMaster.nameKey)
        : t('CHARACTER_DETAIL_EQUIPMENT_FALLBACK', [equipment.equipmentId]);

    const hasChanges =
        draftSlots[0] !== originalSlots[0] ||
        draftSlots[1] !== originalSlots[1] ||
        draftSlots[2] !== originalSlots[2] ||
        draftSlots[3] !== originalSlots[3];

    const hasAnyEquippedInDraft = draftSlots.some((id) => id !== 0);

    // Categories used in slots OTHER than selectedSlotIndex
    const usedCategoriesInOtherSlots = useMemo(() => {
        const set = new Set<number>();
        draftSlots.forEach((id, idx) => {
            if (idx !== selectedSlotIndex && id > 0) {
                const s = sphereMap[id];
                if (s) set.add(s.categoryId);
            }
        });
        return set;
    }, [draftSlots, selectedSlotIndex, sphereMap]);

    // Available runes in inventory (accounting for unsaved draft changes)
    const availableRunes = useMemo(() => {
        const candidateIds = new Set<number>();
        Object.keys(ownedSphereCounts).forEach((k) => candidateIds.add(Number(k)));
        originalSlots.forEach((id) => { if (id > 0) candidateIds.add(id); });

        const q = searchQuery.trim().toLowerCase();
        const result: Array<{ sphere: SphereMB; availableCount: number; sameCategoryEquipped: boolean }> = [];

        candidateIds.forEach((sphereId) => {
            const sphere = sphereMap[sphereId];
            if (!sphere || sphere.isAttackType !== isAttackSlot) return;

            const bagCount = ownedSphereCounts[sphereId] || 0;
            const inOrig = originalSlots.filter((id) => id === sphereId).length;
            const inDraft = draftSlots.filter((id) => id === sphereId).length;
            const availableCount = bagCount + inOrig - inDraft;
            if (availableCount <= 0) return;

            const name = t(sphere.nameKey);
            const stat = formatSphereStat(sphere, t);
            if (q && !name.toLowerCase().includes(q) && !stat.toLowerCase().includes(q)) {
                return;
            }

            result.push({
                sphere,
                availableCount,
                sameCategoryEquipped: usedCategoriesInOtherSlots.has(sphere.categoryId),
            });
        });

        result.sort((a, b) => {
            if (b.sphere.lv !== a.sphere.lv) return b.sphere.lv - a.sphere.lv;
            return a.sphere.categoryId - b.sphere.categoryId;
        });

        return result;
    }, [ownedSphereCounts, originalSlots, draftSlots, sphereMap, isAttackSlot, searchQuery, t, usedCategoriesInOtherSlots]);

    const handleSelectRune = (sphereId: number) => {
        if (selectedSlotIndex === null || selectedSlotIndex >= unlockedCount) return;
        const next: DraftSlots = [...draftSlots] as DraftSlots;
        next[selectedSlotIndex] = sphereId;
        setDraftSlots(next);

        // Move to next empty unlocked slot if available
        const nextEmpty = next.findIndex((id, idx) => idx < unlockedCount && idx !== selectedSlotIndex && id === 0);
        if (nextEmpty !== -1) {
            setSelectedSlotIndex(nextEmpty);
        }
    };

    const handleUnequipSlot = (slotIndex: number) => {
        const next: DraftSlots = [...draftSlots] as DraftSlots;
        next[slotIndex] = 0;
        setDraftSlots(next);
        setSelectedSlotIndex(slotIndex);
    };

    const handleUnequipAll = () => {
        setDraftSlots([0, 0, 0, 0]);
        if (unlockedCount > 0) setSelectedSlotIndex(0);
    };

    const handleReset = () => {
        setDraftSlots([...originalSlots] as DraftSlots);
    };

    const executeUnlockSlot = async (slotIndex: number) => {
        setUnlocking(true);
        try {
            await ortegaApi.equipment.unlockSphereSlot({
                equipmentGuid: equipment.guid,
                unlockCount: 1,
            });
            setSelectedSlotIndex(slotIndex);
            toast({
                title: t('RUNE_EDIT_UNLOCK_SUCCESS', [slotIndex + 1]),
            });
        } catch (err) {
            toast({
                variant: 'destructive',
                title: t('RUNE_EDIT_UNLOCK_FAILED'),
                description: parseOrtegaError(err).message,
            });
        } finally {
            setUnlocking(false);
            setConfirmUnlockSlot(null);
        }
    };

    const handleUnlockClick = (slotIndex: number) => {
        const cost = getSphereSlotUnlockCost(unlockedCount, equipmentMaster);
        if (!cost) return;

        if (cost.currency === 'gold') {
            void executeUnlockSlot(slotIndex);
        } else {
            setConfirmUnlockSlot({ slotIndex, diamondCost: cost.amount });
        }
    };

    const handleSave = async () => {
        if (!hasChanges) return;
        setSaving(true);
        try {
            await ortegaApi.equipment.changeSphere({
                sphereChangeInfos: [
                    {
                        equipmentGuid: equipment.guid,
                        sphereId1: draftSlots[0],
                        sphereId2: draftSlots[1],
                        sphereId3: draftSlots[2],
                        sphereId4: draftSlots[3],
                    },
                ],
                isFromSphereEquipmentListView: false,
            });
            toast({
                title: t('RUNE_EDIT_SAVE_SUCCESS'),
            });
        } catch (err) {
            toast({
                variant: 'destructive',
                title: t('RUNE_EDIT_SAVE_FAILED'),
                description: parseOrtegaError(err).message,
            });
        } finally {
            setSaving(false);
        }
    };

    const nextUnlockCost = getSphereSlotUnlockCost(unlockedCount, equipmentMaster);

    return (
        <>
            <div className="flex-1 overflow-y-auto space-y-4 pr-1">
                {/* Equipment & Balance Header */}
                <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 rounded-lg border p-3 bg-muted/30">
                    <div className="flex items-center gap-3 min-w-0">
                        <div className="w-12 h-12 rounded-lg bg-muted flex items-center justify-center overflow-hidden border border-border/50 shrink-0">
                            <img
                                src={EquipmentIconManager.getUrl(equipment.equipmentId)}
                                alt={equipmentName}
                                className="w-full h-full object-contain"
                                onError={(e) => {
                                    (e.target as HTMLImageElement).style.display = 'none';
                                    (e.target as HTMLImageElement).parentElement!.innerHTML = getSlotIcon(slotType);
                                }}
                            />
                        </div>
                        <div className="min-w-0">
                            <div className="flex items-center gap-2 flex-wrap">
                                <span className="font-semibold truncate">{equipmentName}</span>
                                <Badge className={`${getRarityColor(rarity)} text-white text-xs px-1.5 py-0`}>
                                    {getRarityName(rarity)}
                                </Badge>
                            </div>
                            <div className="flex items-center gap-2 flex-wrap text-xs text-muted-foreground mt-1">
                                <span>{t(getSlotName(slotType))}</span>
                                <Badge variant="outline" className="text-[11px] px-1.5 py-0 gap-1">
                                    {isAttackSlot ? (
                                        <>
                                            <Swords className="h-3 w-3 text-red-500" />
                                            {t('RUNE_EDIT_TYPE_ATTACK')}
                                        </>
                                    ) : (
                                        <>
                                            <Shield className="h-3 w-3 text-blue-500" />
                                            {t('RUNE_EDIT_TYPE_DEFENSE')}
                                        </>
                                    )}
                                </Badge>
                                {equippedByName && (
                                    <span className="text-green-600 dark:text-green-400">
                                        {t('EQUIPMENT_EQUIPPED_BY', [equippedByName])}
                                    </span>
                                )}
                            </div>
                        </div>
                    </div>

                    <div className="flex items-center gap-3 text-xs shrink-0">
                        <div className="flex items-center gap-1 rounded bg-background border px-2 py-1">
                            <Coins className="h-3.5 w-3.5 text-yellow-500" />
                            <span className="font-medium">{gold.toLocaleString()}</span>
                        </div>
                        <div className="flex items-center gap-1 rounded bg-background border px-2 py-1">
                            <Gem className="h-3.5 w-3.5 text-cyan-500" />
                            <span className="font-medium">{diamonds.toLocaleString()}</span>
                        </div>
                    </div>
                </div>

                {/* 4 Rune Slots */}
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
                    {([0, 1, 2, 3] as const).map((slotIndex) => {
                        const isUnlocked = slotIndex < unlockedCount;
                        const isNextUnlockable = slotIndex === unlockedCount;
                        const sphereId = draftSlots[slotIndex];
                        const sphere = sphereId > 0 ? sphereMap[sphereId] : undefined;
                        const isSelected = selectedSlotIndex === slotIndex;

                        if (isUnlocked) {
                            return (
                                <div
                                    key={slotIndex}
                                    role="button"
                                    tabIndex={0}
                                    onClick={() => setSelectedSlotIndex(slotIndex)}
                                    onKeyDown={(e) => {
                                        if (e.key === 'Enter' || e.key === ' ') {
                                            e.preventDefault();
                                            setSelectedSlotIndex(slotIndex);
                                        }
                                    }}
                                    className={`rounded-lg border p-2.5 flex items-center justify-between gap-2 transition-colors cursor-pointer ${
                                        isSelected
                                            ? 'border-purple-500 bg-purple-50/60 dark:bg-purple-950/30 ring-1 ring-purple-500'
                                            : 'hover:bg-muted/50'
                                    }`}
                                >
                                    <div className="flex items-center gap-2.5 min-w-0">
                                        <div className="w-10 h-10 rounded-md border bg-muted flex items-center justify-center shrink-0 overflow-hidden">
                                            {sphere ? (
                                                <img
                                                    src={SphereIconManager.getUrl(sphere.categoryId, sphere.lv)}
                                                    alt={t(sphere.nameKey)}
                                                    className="w-8 h-8 object-contain"
                                                />
                                            ) : (
                                                <span className="text-sm text-muted-foreground">◇</span>
                                            )}
                                        </div>
                                        <div className="min-w-0">
                                            <div className="flex items-center gap-1.5">
                                                <span className="text-[11px] text-muted-foreground">
                                                    {t('RUNE_EDIT_SLOT_LABEL', [slotIndex + 1])}
                                                </span>
                                                {sphere && (
                                                    <Badge variant="secondary" className="text-[10px] px-1 py-0">
                                                        Lv.{sphere.lv}
                                                    </Badge>
                                                )}
                                            </div>
                                            {sphere ? (
                                                <>
                                                    <div className="text-sm font-medium truncate">{t(sphere.nameKey)}</div>
                                                    <div className="text-xs text-purple-600 dark:text-purple-400 truncate">
                                                        {formatSphereStat(sphere, t)}
                                                    </div>
                                                </>
                                            ) : (
                                                <div className="text-xs text-muted-foreground italic">
                                                    {t('RUNE_EDIT_SLOT_EMPTY')}
                                                </div>
                                            )}
                                        </div>
                                    </div>

                                    {sphereId > 0 && (
                                        <Button
                                            type="button"
                                            variant="ghost"
                                            size="icon"
                                            className="h-7 w-7 shrink-0 text-muted-foreground hover:text-destructive"
                                            aria-label={t('RUNE_EDIT_UNEQUIP')}
                                            onClick={(e) => {
                                                e.stopPropagation();
                                                handleUnequipSlot(slotIndex);
                                            }}
                                        >
                                            <X className="h-4 w-4" />
                                        </Button>
                                    )}
                                </div>
                            );
                        }

                        // Locked slot
                        const canAfford =
                            nextUnlockCost !== null &&
                            (nextUnlockCost.currency === 'gold'
                                ? gold >= nextUnlockCost.amount
                                : diamonds >= nextUnlockCost.amount);

                        return (
                            <div
                                key={slotIndex}
                                className="rounded-lg border border-dashed p-2.5 flex items-center justify-between gap-2 bg-muted/20"
                            >
                                <div className="flex items-center gap-2.5 min-w-0">
                                    <div className="w-10 h-10 rounded-md border border-dashed bg-muted/50 flex items-center justify-center shrink-0">
                                        <Lock className="h-4 w-4 text-muted-foreground" />
                                    </div>
                                    <div className="min-w-0">
                                        <div className="text-[11px] text-muted-foreground">
                                            {t('RUNE_EDIT_SLOT_LABEL', [slotIndex + 1])}
                                        </div>
                                        <div className="text-xs text-muted-foreground">
                                            {isNextUnlockable
                                                ? t('RUNE_EDIT_SLOT_LOCKED')
                                                : t('RUNE_EDIT_UNLOCK_PREVIOUS_FIRST')}
                                        </div>
                                    </div>
                                </div>

                                {isNextUnlockable && (
                                    <Button
                                        type="button"
                                        size="sm"
                                        variant="outline"
                                        disabled={!nextUnlockCost || !canAfford || unlocking || saving}
                                        onClick={() => handleUnlockClick(slotIndex)}
                                        className="shrink-0 gap-1.5"
                                    >
                                        {unlocking ? (
                                            <Loader2 className="h-3.5 w-3.5 animate-spin" />
                                        ) : (
                                            <Unlock className="h-3.5 w-3.5" />
                                        )}
                                        {nextUnlockCost ? (
                                            nextUnlockCost.currency === 'gold' ? (
                                                <span>{t('RUNE_EDIT_UNLOCK_GOLD', [nextUnlockCost.amount.toLocaleString()])}</span>
                                            ) : (
                                                <span>{t('RUNE_EDIT_UNLOCK_DIAMOND', [nextUnlockCost.amount.toLocaleString()])}</span>
                                            )
                                        ) : (
                                            <span>{t('RUNE_EDIT_UNLOCK_UNAVAILABLE')}</span>
                                        )}
                                    </Button>
                                )}
                            </div>
                        );
                    })}
                </div>

                {/* Rune Picker */}
                <div className="space-y-2.5 rounded-lg border p-3">
                    <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-2">
                        <div className="text-sm font-medium">
                            {selectedSlotIndex !== null
                                ? t('RUNE_EDIT_PICKER_TITLE', [selectedSlotIndex + 1])
                                : t('RUNE_EDIT_UNLOCK_SLOT_TO_EQUIP')}
                        </div>
                        <div className="relative w-full sm:w-64">
                            <Search className="h-4 w-4 text-muted-foreground absolute left-2.5 top-1/2 -translate-y-1/2" />
                            <Input
                                value={searchQuery}
                                onChange={(e) => setSearchQuery(e.target.value)}
                                placeholder={t('RUNE_EDIT_SEARCH_PLACEHOLDER')}
                                className="pl-8 h-8 text-sm"
                                disabled={selectedSlotIndex === null}
                            />
                        </div>
                    </div>

                    {selectedSlotIndex === null ? (
                        <div className="py-6 text-center text-xs text-muted-foreground">
                            {t('RUNE_EDIT_UNLOCK_SLOT_TO_EQUIP')}
                        </div>
                    ) : availableRunes.length === 0 ? (
                        <div className="py-6 text-center text-xs text-muted-foreground">
                            {t('RUNE_EDIT_NO_MATCHING_RUNES')}
                        </div>
                    ) : (
                        <div className="grid grid-cols-1 sm:grid-cols-2 gap-2 max-h-60 overflow-y-auto pr-1">
                            {availableRunes.map(({ sphere, availableCount, sameCategoryEquipped }) => {
                                const disabled = sameCategoryEquipped;
                                return (
                                    <button
                                        key={sphere.id}
                                        type="button"
                                        disabled={disabled}
                                        onClick={() => handleSelectRune(sphere.id)}
                                        className={`text-left rounded-md border p-2 flex items-center gap-2.5 transition-colors ${
                                            disabled
                                                ? 'opacity-50 cursor-not-allowed bg-muted/40'
                                                : 'hover:bg-accent hover:border-purple-400 cursor-pointer'
                                        }`}
                                    >
                                        <div className="w-9 h-9 rounded bg-muted flex items-center justify-center shrink-0 overflow-hidden">
                                            <img
                                                src={SphereIconManager.getUrl(sphere.categoryId, sphere.lv)}
                                                alt={t(sphere.nameKey)}
                                                className="w-7 h-7 object-contain"
                                            />
                                        </div>
                                        <div className="flex-1 min-w-0">
                                            <div className="flex items-center justify-between gap-1">
                                                <span className="text-sm font-medium truncate">
                                                    {t(sphere.nameKey)}
                                                </span>
                                                <Badge variant="outline" className="text-[10px] px-1 py-0 shrink-0">
                                                    ×{availableCount}
                                                </Badge>
                                            </div>
                                            <div className="flex items-center justify-between gap-1 mt-0.5">
                                                <span className="text-xs text-purple-600 dark:text-purple-400 truncate">
                                                    {formatSphereStat(sphere, t)}
                                                </span>
                                                {sameCategoryEquipped && (
                                                    <Badge variant="secondary" className="text-[10px] px-1 py-0 shrink-0">
                                                        {t('RUNE_EDIT_SAME_TYPE_EQUIPPED')}
                                                    </Badge>
                                                )}
                                            </div>
                                        </div>
                                    </button>
                                );
                            })}
                        </div>
                    )}
                </div>
            </div>

            <DialogFooter className="flex-wrap gap-2 sm:justify-between pt-2 border-t">
                <div className="flex items-center gap-2">
                    <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        disabled={!hasAnyEquippedInDraft || saving || unlocking}
                        onClick={handleUnequipAll}
                    >
                        {t('RUNE_EDIT_UNEQUIP_ALL')}
                    </Button>
                    <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        disabled={!hasChanges || saving || unlocking}
                        onClick={handleReset}
                    >
                        {t('RUNE_EDIT_RESET')}
                    </Button>
                </div>
                <div className="flex items-center gap-2">
                    <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={onClose}
                        disabled={saving}
                    >
                        {t('[CommonCancelLabel]')}
                    </Button>
                    <Button
                        type="button"
                        size="sm"
                        disabled={!hasChanges || saving || unlocking}
                        onClick={handleSave}
                    >
                        {saving && <Loader2 className="h-4 w-4 animate-spin mr-1.5" />}
                        {t('RUNE_EDIT_SAVE')}
                    </Button>
                </div>
            </DialogFooter>

            <AlertDialog
                open={confirmUnlockSlot !== null}
                onOpenChange={(nextOpen) => {
                    if (!nextOpen && !unlocking) setConfirmUnlockSlot(null);
                }}
            >
                <AlertDialogContent>
                    <AlertDialogHeader>
                        <AlertDialogTitle>{t('RUNE_EDIT_UNLOCK_CONFIRM_TITLE')}</AlertDialogTitle>
                        <AlertDialogDescription>
                            {confirmUnlockSlot
                                ? t('RUNE_EDIT_UNLOCK_CONFIRM_DESC', [
                                      confirmUnlockSlot.slotIndex + 1,
                                      equipmentName,
                                      confirmUnlockSlot.diamondCost.toLocaleString(),
                                      diamonds.toLocaleString(),
                                      Math.max(0, diamonds - confirmUnlockSlot.diamondCost).toLocaleString(),
                                  ])
                                : null}
                        </AlertDialogDescription>
                    </AlertDialogHeader>
                    <AlertDialogFooter>
                        <AlertDialogCancel disabled={unlocking}>{t('[CommonCancelLabel]')}</AlertDialogCancel>
                        <AlertDialogAction
                            disabled={unlocking}
                            onClick={(e) => {
                                e.preventDefault();
                                if (confirmUnlockSlot) {
                                    void executeUnlockSlot(confirmUnlockSlot.slotIndex);
                                }
                            }}
                        >
                            {unlocking && <Loader2 className="h-4 w-4 animate-spin mr-1.5" />}
                            {t('RUNE_EDIT_UNLOCK_CONFIRM_ACTION')}
                        </AlertDialogAction>
                    </AlertDialogFooter>
                </AlertDialogContent>
            </AlertDialog>
        </>
    );
}
