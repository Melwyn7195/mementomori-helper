import React, { useMemo, useState } from 'react';
import { Card, CardContent, CardHeader, CardTitle, CardDescription } from '@/components/ui/card';
import { Switch } from '@/components/ui/switch';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Input } from '@/components/ui/input';
import { Button } from '@/components/ui/button';
import { Badge } from '@/components/ui/badge';
import {
    Dialog,
    DialogContent,
    DialogFooter,
    DialogHeader,
    DialogTitle,
} from '@/components/ui/dialog';
import { Plus, X, Swords, Mountain, Search, Pencil, Check } from 'lucide-react';
import { useItemName } from '@/hooks/useItemName';
import { ItemType } from '@/api/generated/itemType';
import { PvpOption } from '@/api/generated/pvpOption';
import { DungeonBattleConfig } from '@/api/generated/dungeonBattleConfig';
import { ShopDiscountItem } from '@/api/generated/shopDiscountItem';
import { TargetSelectStrategy } from '@/api/generated/targetSelectStrategy';
import { CharacterFilterStrategy } from '@/api/generated/characterFilterStrategy';
import { useTranslation } from '@/hooks/useTranslation';

interface SelectableShopItem {
    itemType: ItemType;
    itemId: number;
    name: string;
}

const MAX_RENDERED_ITEMS = 150;

function clampDiscountPercent(value: number): number {
    if (!Number.isFinite(value)) return 0;
    return Math.max(0, Math.min(99, Math.trunc(value)));
}

interface BattleSectionProps {
    battleLeague: PvpOption;
    legendLeague: PvpOption;
    dungeonBattle: DungeonBattleConfig;
    onUpdatePvp: (key: 'battleLeague' | 'legendLeague', config: PvpOption) => void;
    onUpdateDungeon: (config: DungeonBattleConfig) => void;
}

export function BattleSection({
    battleLeague,
    legendLeague,
    dungeonBattle,
    onUpdatePvp,
    onUpdateDungeon,
}: BattleSectionProps) {
   const { getItemName, isLoading, masterTables } = useItemName();
   const { t } = useTranslation();

   const [shopDialogOpen, setShopDialogOpen] = useState(false);
   const [editingIndex, setEditingIndex] = useState<number | null>(null);
   const [searchQuery, setSearchQuery] = useState('');
   const [typeFilter, setTypeFilter] = useState<string>('all');
   const [selectedItem, setSelectedItem] = useState<{ itemType: ItemType; itemId: number } | null>(null);
   const [minDiscountInput, setMinDiscountInput] = useState<number>(0);

   const catalogItems = useMemo<SelectableShopItem[]>(() => {
       if (isLoading) return [];
       const seen = new Set<string>();
       const result: SelectableShopItem[] = [];

       const addEntry = (itemType: ItemType, itemId: number) => {
           if (itemType === ItemType.None || itemId <= 0) return;
           const key = `${itemType}:${itemId}`;
           if (seen.has(key)) return;
           seen.add(key);
           const name = getItemName(itemType, itemId);
           if (name) {
               result.push({ itemType, itemId, name });
           }
       };

       masterTables.ItemTable?.forEach(m => addEntry(m.itemType, m.itemId));
       masterTables.SphereTable?.forEach(m => addEntry(ItemType.Sphere, m.id));
       masterTables.TreasureChestTable?.forEach(m => addEntry(ItemType.TreasureChest, m.id));
       masterTables.EquipmentSetMaterialTable?.forEach(m => addEntry(ItemType.EquipmentSetMaterial, m.id));
       masterTables.EquipmentSetMaterialBoxTable?.forEach(m => addEntry(ItemType.EquipmentSetMaterialBox, m.id));
       masterTables.EquipmentCompositeTable?.forEach(m => addEntry(ItemType.EquipmentFragment, m.id));
       masterTables.EquipmentTable?.forEach(m => addEntry(ItemType.Equipment, m.id));
       masterTables.CharacterTable?.forEach(m => addEntry(ItemType.CharacterFragment, m.id));

       result.sort((a, b) => a.itemType - b.itemType || a.itemId - b.itemId);
       return result;
   }, [isLoading, masterTables, getItemName]);

   const availableItemTypes = useMemo(() => {
       const types = new Set<ItemType>();
       catalogItems.forEach(item => types.add(item.itemType));
       return Array.from(types).sort((a, b) => a - b);
   }, [catalogItems]);

   const filteredCatalogItems = useMemo(() => {
       const query = searchQuery.trim().toLowerCase();
       return catalogItems.filter(item => {
           if (typeFilter !== 'all' && item.itemType.toString() !== typeFilter) {
               return false;
           }
           if (!query) return true;
           return (
               item.name.toLowerCase().includes(query) ||
               item.itemId.toString().includes(query) ||
               (ItemType[item.itemType]?.toLowerCase().includes(query) ?? false)
           );
       });
   }, [catalogItems, searchQuery, typeFilter]);

   const openAddShopDialog = () => {
       setEditingIndex(null);
       setSearchQuery('');
       setTypeFilter('all');
       setSelectedItem(null);
       setMinDiscountInput(0);
       setShopDialogOpen(true);
   };

   const openEditShopDialog = (index: number, item: ShopDiscountItem) => {
       setEditingIndex(index);
       setSearchQuery('');
       setTypeFilter('all');
       setSelectedItem({ itemType: item.itemType, itemId: item.itemId });
       setMinDiscountInput(clampDiscountPercent(item.minDiscountPercent));
       setShopDialogOpen(true);
   };

   const handleConfirmShopDialog = () => {
       if (!selectedItem) return;
       const clampedDiscount = clampDiscountPercent(minDiscountInput);
       const next = [...(dungeonBattle.shopTargetItems || [])];

       if (editingIndex !== null && next[editingIndex]) {
           next[editingIndex] = {
               ...next[editingIndex],
               itemType: selectedItem.itemType,
               itemId: selectedItem.itemId,
               minDiscountPercent: clampedDiscount,
           };
       } else {
           next.push({
               itemType: selectedItem.itemType,
               itemId: selectedItem.itemId,
               minDiscountPercent: clampedDiscount,
               itemCount: 1,
           });
       }

       onUpdateDungeon({ ...dungeonBattle, shopTargetItems: next });
       setShopDialogOpen(false);
   };

   const handleInlineDiscountChange = (index: number, rawValue: string) => {
       const parsed = parseInt(rawValue, 10);
       const next = [...(dungeonBattle.shopTargetItems || [])];
       if (!next[index]) return;
       next[index] = {
           ...next[index],
           minDiscountPercent: clampDiscountPercent(parsed),
       };
       onUpdateDungeon({ ...dungeonBattle, shopTargetItems: next });
   };

   const getStrategyText = (strategy: TargetSelectStrategy) => {
       switch (strategy) {
           case TargetSelectStrategy.Random:
               return t('SETTINGS_BATTLE_STRATEGY_RANDOM');
           case TargetSelectStrategy.LowestBattlePower:
               return t('SETTINGS_BATTLE_STRATEGY_LOWEST_BP');
           case TargetSelectStrategy.HighestBattlePower:
               return t('SETTINGS_BATTLE_STRATEGY_HIGHEST_BP');
           default:
               return t('SETTINGS_BATTLE_STRATEGY_RANDOM');
       }
   };

   const renderPvpSettings = (title: string, config: PvpOption, type: 'battleLeague' | 'legendLeague') => {
        const handleStrategyChange = (val: string) => {
            onUpdatePvp(type, { ...config, selectStrategy: parseInt(val) });
        };

        const handleExcludeIdsChange = (val: string) => {
            const ids = val.split(',').map(id => parseInt(id.trim())).filter(id => !isNaN(id));
            onUpdatePvp(type, { ...config, excludePlayerIds: ids });
        };

        const handleMaxBattlesChange = (val: string) => {
            const parsed = parseInt(val, 10);
            onUpdatePvp(type, { ...config, maxBattles: Number.isFinite(parsed) && parsed >= 0 ? parsed : 0 });
        };

        const removeFilter = (index: number) => {
            const newFilters = [...config.characterFilters];
            newFilters.splice(index, 1);
            onUpdatePvp(type, { ...config, characterFilters: newFilters });
        };

        const addFilter = () => {
            const newFilters = [...config.characterFilters, { characterId: 0, filterStrategy: CharacterFilterStrategy.Character }];
            onUpdatePvp(type, { ...config, characterFilters: newFilters });
        };

        return (
            <Card>
                <CardHeader>
                    <div className="flex items-center space-x-2">
                        <Swords className="h-5 w-5 text-primary" />
                        <CardTitle>{title}</CardTitle>
                    </div>
                    <CardDescription>{t('SETTINGS_BATTLE_PVP_DESC')}</CardDescription>
                </CardHeader>
                <CardContent className="space-y-4">
                    <div className="space-y-2">
                        <Label>{t('SETTINGS_BATTLE_OPPONENT_STRATEGY')}</Label>
                        <Select
                            value={config.selectStrategy?.toString() ?? TargetSelectStrategy.Random.toString()}
                            onValueChange={handleStrategyChange}
                        >
                            <SelectTrigger>
                                <SelectValue />
                            </SelectTrigger>
                            <SelectContent>
                                <SelectItem value={TargetSelectStrategy.Random.toString()}>{t('SETTINGS_BATTLE_STRATEGY_RANDOM')}</SelectItem>
                                <SelectItem value={TargetSelectStrategy.LowestBattlePower.toString()}>{t('SETTINGS_BATTLE_STRATEGY_LOWEST_BP')}</SelectItem>
                                <SelectItem value={TargetSelectStrategy.HighestBattlePower.toString()}>{t('SETTINGS_BATTLE_STRATEGY_HIGHEST_BP')}</SelectItem>
                            </SelectContent>
                        </Select>
                    </div>

                    <div className="space-y-2">
                        <Label>{t('SETTINGS_BATTLE_EXCLUDE_PLAYER_IDS')}</Label>
                        <Input
                            value={(config.excludePlayerIds || []).join(', ')}
                            onChange={(e) => handleExcludeIdsChange(e.target.value)}
                            placeholder={t('SETTINGS_BATTLE_EXCLUDE_PLACEHOLDER')}
                        />
                    </div>

                    <div className="space-y-2">
                        <Label>{t('SETTINGS_BATTLE_MAX_BATTLES')}</Label>
                        <Input
                            type="number"
                            min={0}
                            value={config.maxBattles ?? 0}
                            onChange={(e) => handleMaxBattlesChange(e.target.value)}
                        />
                        <p className="text-xs text-muted-foreground">{t('SETTINGS_BATTLE_MAX_BATTLES_DESC')}</p>
                    </div>

                    <div className="space-y-2">
                        <div className="flex items-center justify-between">
                            <Label>{t('SETTINGS_BATTLE_CHARACTER_FILTER')}</Label>
                            <Button variant="outline" size="sm" onClick={addFilter}>
                                <Plus className="mr-2 h-4 w-4" />
                                {t('SETTINGS_BATTLE_ADD_CHARACTER')}
                            </Button>
                        </div>
                        <div className="flex flex-wrap gap-2 pt-1">
                            {(config.characterFilters || []).map((filter, idx) => (
                                <Badge key={idx} variant="secondary" className="flex items-center space-x-1 py-1.5 px-3">
                                    <span>{getItemName(ItemType.Character, filter.characterId)}</span>
                                    <X
                                        className="ml-2 h-3 w-3 cursor-pointer hover:text-destructive"
                                        onClick={() => removeFilter(idx)}
                                    />
                                </Badge>
                            ))}
                            {(config.characterFilters || []).length === 0 && (
                                <p className="text-sm text-muted-foreground italic">{t('SETTINGS_BATTLE_NO_CHARACTER_FILTER')}</p>
                            )}
                        </div>
                    </div>
                </CardContent>
            </Card>
        );
    };

    return (
        <div className="space-y-6">
            <div className="grid gap-6 md:grid-cols-2">
                {renderPvpSettings(t('[LockEquipmentDeckTypeLeague]'), battleLeague, 'battleLeague')}
                {renderPvpSettings(t('SETTINGS_BATTLE_LEGEND_TITLE'), legendLeague, 'legendLeague')}
            </div>

            <Card>
                <CardHeader>
                    <div className="flex items-center space-x-2">
                        <Mountain className="h-5 w-5 text-primary" />
                        <CardTitle>{t('[CommonHeaderDungeonBattleLabel]')}</CardTitle>
                    </div>
                    <CardDescription>{t('SETTINGS_BATTLE_DUNGEON_DESC')}</CardDescription>
                </CardHeader>
                <CardContent className="space-y-6">
                    <div className="flex items-center justify-between space-x-2 rounded-lg border p-3">
                        <Label className="flex flex-col space-y-1">
                            <span>{t('SETTINGS_BATTLE_PREFER_CHEST')}</span>
                            <span className="font-normal text-xs text-muted-foreground text-wrap">{t('SETTINGS_BATTLE_PREFER_CHEST_DESC')}</span>
                        </Label>
                        <Switch
                            checked={dungeonBattle.preferTreasureChest}
                            onCheckedChange={(checked) => onUpdateDungeon({ ...dungeonBattle, preferTreasureChest: checked })}
                        />
                    </div>

                    <div className="flex items-center justify-between space-x-2 rounded-lg border p-3">
                        <Label className="flex flex-col space-y-1">
                            <span>{t('SETTINGS_BATTLE_AUTO_UNEQUIP')}</span>
                            <span className="font-normal text-xs text-muted-foreground text-wrap">{t('SETTINGS_BATTLE_AUTO_UNEQUIP_DESC')}</span>
                        </Label>
                        <Switch
                            checked={dungeonBattle.autoRemoveEquipment}
                            onCheckedChange={(checked) => onUpdateDungeon({ ...dungeonBattle, autoRemoveEquipment: checked })}
                        />
                    </div>

                    <div className="flex items-center justify-between space-x-2 rounded-lg border p-3">
                        <Label className="flex flex-col space-y-1">
                            <span>{t('SETTINGS_BATTLE_SKIP_FLOORS_1_2')}</span>
                            <span className="font-normal text-xs text-muted-foreground text-wrap">{t('SETTINGS_BATTLE_SKIP_FLOORS_1_2_DESC')}</span>
                        </Label>
                        <Switch
                            checked={!!dungeonBattle.skipFloors1And2}
                            onCheckedChange={(checked) => onUpdateDungeon({ ...dungeonBattle, skipFloors1And2: checked })}
                        />
                    </div>

                    <div className="space-y-2">
                        <Label>{t('SETTINGS_BATTLE_MAX_RECOVERY')}</Label>
                        <Input
                            type="number"
                            min={0}
                            max={99}
                            value={dungeonBattle.maxUseRecoveryItem}
                            onChange={(e) => onUpdateDungeon({ ...dungeonBattle, maxUseRecoveryItem: parseInt(e.target.value) || 0 })}
                        />
                    </div>

                    <div className="space-y-2">
                        <Label>{t('SETTINGS_BATTLE_SHOP_TARGETS')}</Label>
                        <div className="grid gap-2">
                            {(dungeonBattle.shopTargetItems || []).map((item, idx) => (
                                <div key={`${item.itemType}-${item.itemId}-${idx}`} className="flex items-center justify-between gap-2 rounded border p-2 text-sm">
                                    <div className="flex items-center gap-2 min-w-0 flex-1">
                                        <span className="truncate font-medium">
                                            {getItemName(item.itemType, item.itemId)}
                                        </span>
                                        <span className="text-xs text-muted-foreground shrink-0">
                                            #{item.itemId}
                                        </span>
                                    </div>
                                    <div className="flex items-center gap-2 shrink-0">
                                        <div className="flex items-center gap-1.5">
                                            <span className="text-xs text-muted-foreground hidden sm:inline">
                                                {t('SETTINGS_BATTLE_MIN_DISCOUNT_LABEL')}
                                            </span>
                                            <Input
                                                type="number"
                                                min={0}
                                                max={99}
                                                value={item.minDiscountPercent}
                                                onChange={(e) => handleInlineDiscountChange(idx, e.target.value)}
                                                className="w-16 h-8 text-right px-2"
                                                aria-label={t('SETTINGS_BATTLE_MIN_DISCOUNT_LABEL')}
                                            />
                                            <span className="text-xs text-muted-foreground">%</span>
                                        </div>
                                        <Button
                                            variant="ghost"
                                            size="icon"
                                            className="h-8 w-8"
                                            onClick={() => openEditShopDialog(idx, item)}
                                            aria-label={t('SETTINGS_BATTLE_SHOP_TARGET_EDIT')}
                                        >
                                            <Pencil className="h-3.5 w-3.5" />
                                        </Button>
                                        <Button
                                            variant="ghost"
                                            size="icon"
                                            className="h-8 w-8 text-muted-foreground hover:text-destructive"
                                            onClick={() => {
                                                const next = [...(dungeonBattle.shopTargetItems || [])];
                                                next.splice(idx, 1);
                                                onUpdateDungeon({ ...dungeonBattle, shopTargetItems: next });
                                            }}
                                        >
                                            <X className="h-4 w-4" />
                                        </Button>
                                    </div>
                                </div>
                            ))}
                            {(dungeonBattle.shopTargetItems || []).length === 0 && (
                                <p className="text-sm text-muted-foreground italic">{t('SETTINGS_BATTLE_NO_SHOP_TARGETS')}</p>
                            )}
                            <Button
                                variant="outline"
                                size="sm"
                                className="w-full"
                                onClick={openAddShopDialog}
                            >
                                <Plus className="mr-2 h-4 w-4" />
                                {t('SETTINGS_BATTLE_ADD_SHOP_TARGET')}
                            </Button>
                        </div>
                    </div>
                </CardContent>
            </Card>

            <Dialog open={shopDialogOpen} onOpenChange={setShopDialogOpen}>
                <DialogContent className="sm:max-w-lg">
                    <DialogHeader>
                        <DialogTitle>
                            {editingIndex !== null
                                ? t('SETTINGS_BATTLE_SHOP_TARGET_EDIT')
                                : t('SETTINGS_BATTLE_ADD_SHOP_TARGET')}
                        </DialogTitle>
                    </DialogHeader>

                    <div className="space-y-4 py-2">
                        <div className="flex flex-col sm:flex-row gap-2">
                            <div className="relative flex-1">
                                <Search className="absolute left-2.5 top-2.5 h-4 w-4 text-muted-foreground" />
                                <Input
                                    value={searchQuery}
                                    onChange={(e) => setSearchQuery(e.target.value)}
                                    placeholder={t('SETTINGS_BATTLE_SEARCH_ITEM_PLACEHOLDER')}
                                    className="pl-8"
                                />
                            </div>
                            <Select value={typeFilter} onValueChange={setTypeFilter}>
                                <SelectTrigger className="sm:w-44">
                                    <SelectValue />
                                </SelectTrigger>
                                <SelectContent>
                                    <SelectItem value="all">{t('SETTINGS_BATTLE_ALL_ITEM_TYPES')}</SelectItem>
                                    {availableItemTypes.map(itemType => (
                                        <SelectItem key={itemType} value={itemType.toString()}>
                                            {ItemType[itemType] || `Type ${itemType}`}
                                        </SelectItem>
                                    ))}
                                </SelectContent>
                            </Select>
                        </div>

                        <div className="space-y-1.5">
                            <Label>{t('SETTINGS_BATTLE_SELECT_ITEM')}</Label>
                            <div className="max-h-60 overflow-y-auto rounded-md border divide-y">
                                {filteredCatalogItems.slice(0, MAX_RENDERED_ITEMS).map(item => {
                                    const isSelected =
                                        selectedItem?.itemType === item.itemType &&
                                        selectedItem?.itemId === item.itemId;
                                    return (
                                        <button
                                            key={`${item.itemType}-${item.itemId}`}
                                            type="button"
                                            onClick={() => setSelectedItem({ itemType: item.itemType, itemId: item.itemId })}
                                            className={`w-full flex items-center justify-between px-3 py-2 text-left text-sm transition-colors hover:bg-accent ${
                                                isSelected ? 'bg-primary/10 text-primary font-medium' : ''
                                            }`}
                                        >
                                            <span className="truncate pr-2">{item.name}</span>
                                            <span className="flex items-center gap-2 text-xs text-muted-foreground shrink-0">
                                                <span>{ItemType[item.itemType] || item.itemType} #{item.itemId}</span>
                                                {isSelected && <Check className="h-4 w-4 text-primary" />}
                                            </span>
                                        </button>
                                    );
                                })}
                                {filteredCatalogItems.length === 0 && (
                                    <div className="p-4 text-center text-sm text-muted-foreground">
                                        {isLoading ? t('COMMON_LOADING') : t('SETTINGS_BATTLE_NO_MATCHING_ITEMS')}
                                    </div>
                                )}
                            </div>
                        </div>

                        <div className="space-y-2">
                            <Label htmlFor="shop-target-min-discount">{t('SETTINGS_BATTLE_MIN_DISCOUNT_LABEL')}</Label>
                            <div className="flex items-center gap-2">
                                <Input
                                    id="shop-target-min-discount"
                                    type="number"
                                    min={0}
                                    max={99}
                                    value={minDiscountInput}
                                    onChange={(e) => setMinDiscountInput(clampDiscountPercent(parseInt(e.target.value, 10)))}
                                />
                                <span className="text-sm text-muted-foreground">%</span>
                            </div>
                        </div>
                    </div>

                    <DialogFooter>
                        <Button variant="outline" onClick={() => setShopDialogOpen(false)}>
                            {t('COMMON_CANCEL')}
                        </Button>
                        <Button onClick={handleConfirmShopDialog} disabled={!selectedItem}>
                            {t('COMMON_CONFIRM')}
                        </Button>
                    </DialogFooter>
                </DialogContent>
            </Dialog>
        </div>
    );
}
