import type { UserEquipmentDtoInfo, EquipmentMB, SphereMB } from '@/api/generated';
import { EquipmentSlotType } from '@/api/generated/equipmentSlotType';
import { EquipmentRarityFlags } from '@/api/generated/equipmentRarityFlags';
import { BattleParameterType } from '@/api/generated/battleParameterType';
import { BaseParameterType } from '@/api/generated/baseParameterType';
import { ChangeParameterType } from '@/api/generated/changeParameterType';

/**
 * 组合后的 UI 装备类型
 */
export interface UIEquipment extends UserEquipmentDtoInfo {
    master?: EquipmentMB;
    name: string;
    rarity: EquipmentRarityFlags;
    slotType: EquipmentSlotType;
    level: number;
    setName?: string;
    equippedByName?: string;
    power: number;
    sphereIds?: number[]; // 每个插槽的符石 ID (长度 4)
    sphereCategoryIds?: (number | undefined)[]; // 每个插槽的符石 categoryId
}

/**
 * 获取稀有度对应的颜色类名
 */
export function getRarityColor(rarity: EquipmentRarityFlags): string {
    if (rarity >= EquipmentRarityFlags.LR) return 'bg-gradient-to-r from-orange-500 to-red-600';
    if (rarity >= EquipmentRarityFlags.UR) return 'bg-yellow-500';
    if (rarity >= EquipmentRarityFlags.SSR) return 'bg-purple-600';
    if (rarity >= EquipmentRarityFlags.SR) return 'bg-blue-600';
    if (rarity >= EquipmentRarityFlags.R) return 'bg-blue-400';
    if (rarity >= EquipmentRarityFlags.S) return 'bg-green-500';
    if (rarity >= EquipmentRarityFlags.A) return 'bg-gray-500';
    return 'bg-gray-400';
}

/**
 * 获取稀有度名称
 */
export function getRarityName(rarity: EquipmentRarityFlags): string {
    if (rarity >= EquipmentRarityFlags.LR) return 'LR';
    if (rarity >= EquipmentRarityFlags.UR) return 'UR';
    if (rarity >= EquipmentRarityFlags.SSR) return 'SSR';
    if (rarity >= EquipmentRarityFlags.SR) return 'SR';
    if (rarity >= EquipmentRarityFlags.R) return 'R';
    if (rarity >= EquipmentRarityFlags.S) return 'S';
    if (rarity >= EquipmentRarityFlags.A) return 'A';
    if (rarity >= EquipmentRarityFlags.B) return 'B';
    if (rarity >= EquipmentRarityFlags.C) return 'C';
    if (rarity >= EquipmentRarityFlags.D) return 'D';
    return 'None';
}

/**
 * 获取装备部位对应的图标
 */
export function getSlotIcon(slot: EquipmentSlotType): string {
    const icons: Record<number, string> = {
        [EquipmentSlotType.Weapon]: '⚔️',
        [EquipmentSlotType.Sub]: '💍',
        [EquipmentSlotType.Gauntlet]: '🧤',
        [EquipmentSlotType.Helmet]: '🪖',
        [EquipmentSlotType.Armor]: '🦺',
        [EquipmentSlotType.Shoes]: '👖',
    };
    return icons[slot] || '📦';
}

/**
 * 获取装备部位的中文名称
 */
export function getSlotName(slot: EquipmentSlotType): string {
    const names: Record<number, string> = {
        [EquipmentSlotType.Weapon]: '[EquipmentSlotTypeWeapon]',
        [EquipmentSlotType.Sub]: '[EquipmentSlotTypeSub]',
        [EquipmentSlotType.Gauntlet]: '[EquipmentSlotTypeGauntlet]',
        [EquipmentSlotType.Helmet]: '[EquipmentSlotTypeHelmet]',
        [EquipmentSlotType.Armor]: '[EquipmentSlotTypeArmor]',
        [EquipmentSlotType.Shoes]: '[EquipmentSlotTypeShoes]',
    };
    return names[slot] || 'AUTO_TOWER_UNKNOWN';
}

/**
 * 计算装备的总战斗力
 */
export function calculateEquipmentPower(equipment: UserEquipmentDtoInfo, master?: EquipmentMB): number {
    let power = 0;

    // 1. 基础属性贡献 (来自 Master)
    if (master?.battleParameterChangeInfo) {
        const param = master.battleParameterChangeInfo;
        const weight = getStatWeight(param.battleParameterType);
        power += (param.value || 0) * weight;
    }

    // 2. 附加属性贡献 (来自四维)
    power += (equipment.additionalParameterMuscle || 0) * 1.2;
    power += (equipment.additionalParameterEnergy || 0) * 1.2;
    power += (equipment.additionalParameterIntelligence || 0) * 1.2;
    power += (equipment.additionalParameterHealth || 0) * 1.2;

    // 3. 强化等级加成
    power += (equipment.reinforcementLv || 0) * 100;

    // 4. 圣装/魔装加成
    power += (equipment.legendSacredTreasureLv || 0) * 50;
    power += (equipment.matchlessSacredTreasureLv || 0) * 50;

    // 5. 稀有度系数
    const rarity = master?.rarityFlags || EquipmentRarityFlags.None;
    let multiplier = 1.0;
    if (rarity >= EquipmentRarityFlags.LR) multiplier = 2.5;
    else if (rarity >= EquipmentRarityFlags.UR) multiplier = 2.0;
    else if (rarity >= EquipmentRarityFlags.SSR) multiplier = 1.6;
    else if (rarity >= EquipmentRarityFlags.SR) multiplier = 1.3;

    return Math.floor(power * multiplier);
}

function getStatWeight(type: BattleParameterType): number {
    const weights: Partial<Record<BattleParameterType, number>> = {
        [BattleParameterType.Hp]: 0.2,
        [BattleParameterType.AttackPower]: 2.0,
        [BattleParameterType.Defense]: 1.5,
        [BattleParameterType.Speed]: 5.0,
        [BattleParameterType.Hit]: 2.0,
        [BattleParameterType.Avoidance]: 2.0,
        [BattleParameterType.Critical]: 2.5,
        [BattleParameterType.CriticalResist]: 2.0,
        [BattleParameterType.DefensePenetration]: 3.0,
    };
    return weights[type] || 1.0;
}

/**
 * 格式化属性名称
 */
export function formatStatName(type: BattleParameterType): string {
    const names: Partial<Record<BattleParameterType, string>> = {
        [BattleParameterType.Hp]: '[BattleParameterTypeHp]',
        [BattleParameterType.AttackPower]: '[BattleParameterTypeAttackPower]',
        [BattleParameterType.Defense]: '[BattleParameterTypeDefense]',
        [BattleParameterType.Speed]: '[BattleParameterTypeSpeed]',
        [BattleParameterType.Hit]: '[BattleParameterTypeHit]',
        [BattleParameterType.Avoidance]: '[BattleParameterTypeAvoidance]',
        [BattleParameterType.Critical]: '[BattleParameterTypeCritical]',
        [BattleParameterType.CriticalResist]: '[BattleParameterTypeCriticalResist]',
        [BattleParameterType.DefensePenetration]: '[BattleParameterTypeDefensePenetration]',
        [BattleParameterType.HpDrain]: '[BattleParameterTypeHpDrain]',
        [BattleParameterType.DamageReflect]: '[BattleParameterTypeDamageReflect]',
    };
    return names[type] || `[BattleParameterType${BattleParameterType[type]}]`;
}

/**
 * 格式化属性值显示
 */
export function formatStatValue(type: BattleParameterType, value: number): string {
    const percentTypes = [
        BattleParameterType.Critical,
        BattleParameterType.CriticalResist,
        BattleParameterType.Hit,
        BattleParameterType.Avoidance,
        BattleParameterType.HpDrain,
        BattleParameterType.DamageReflect
    ];

    if (percentTypes.includes(type)) {
        return `+${(value / 100).toFixed(1)}%`;
    }

    return `+${value.toLocaleString()}`;
}

/**
 * 检查装备是否可以强化
 */
export function canEnhance(equipment: UIEquipment): boolean {
    return (equipment.reinforcementLv || 0) < 100;
}

/**
 * 检查装备是否可以打磨
 */
export function canRefine(equipment: UIEquipment): boolean {
    const rarity = equipment.rarity || EquipmentRarityFlags.None;
    return rarity >= EquipmentRarityFlags.R;
}

/**
 * 检查装备是否可以继承
 */
export function canInherit(equipment: UIEquipment): boolean {
    return (
        (equipment.reinforcementLv || 0) > 0 ||
        (equipment.legendSacredTreasureLv || 0) > 0 ||
        (equipment.matchlessSacredTreasureLv || 0) > 0
    );
}

/**
 * 计算符石插槽使用率
 */
export function getRuneSlotUsage(equipment: UserEquipmentDtoInfo): { used: number; total: number; percentage: number } {
    let used = 0;
    if (equipment.sphereId1) used++;
    if (equipment.sphereId2) used++;
    if (equipment.sphereId3) used++;
    if (equipment.sphereId4) used++;
    
    const total = equipment.sphereUnlockedCount || 0;
    const percentage = total > 0 ? Math.floor((used / total) * 100) : 0;
    return { used, total, percentage };
}

/**
 * 判断装备部位是否为攻击型符石槽位 (Weapon, Sub, Gauntlet)
 */
export function isAttackRuneSlot(slotType: EquipmentSlotType): boolean {
    return (
        slotType === EquipmentSlotType.Weapon ||
        slotType === EquipmentSlotType.Sub ||
        slotType === EquipmentSlotType.Gauntlet
    );
}

/**
 * 判断装备是否支持符石管理 (已解锁至少1个槽位，或配置了首个槽位开启金币)
 */
export function canManageRunes(equipment: UserEquipmentDtoInfo, master?: EquipmentMB): boolean {
    return (equipment.sphereUnlockedCount || 0) > 0 || (master?.goldRequiredToOpeningFirstSphereSlot ?? 0) > 0;
}

const DIAMOND_UNLOCK_COSTS: Record<number, number> = {
    1: 20,
    2: 50,
    3: 100,
};

/**
 * 获取解锁下一个符石槽位所需的货币与数量
 */
export function getSphereSlotUnlockCost(
    unlockedCount: number,
    master?: EquipmentMB
): { currency: 'gold' | 'diamond'; amount: number } | null {
    const firstSlotGold = master?.goldRequiredToOpeningFirstSphereSlot ?? 0;
    if (unlockedCount >= 4 || firstSlotGold <= 0) {
        return null;
    }
    if (unlockedCount === 0) {
        return { currency: 'gold', amount: firstSlotGold };
    }
    const diamondCost = DIAMOND_UNLOCK_COSTS[unlockedCount];
    return diamondCost !== undefined ? { currency: 'diamond', amount: diamondCost } : null;
}

function isPercentBattleParameter(type: BattleParameterType): boolean {
    return (
        (type >= BattleParameterType.CriticalDamageEnhance && type <= BattleParameterType.MagicCriticalDamageRelax) ||
        (type >= BattleParameterType.DamageReflect && type <= BattleParameterType.HpDrain)
    );
}

function formatChangeParameterValue(
    changeParameterType: ChangeParameterType,
    value: number,
    isPercentType: boolean
): string {
    if (changeParameterType === ChangeParameterType.CharacterLevelConstantMultiplicationAddition) {
        return `Lv × ${value.toLocaleString()}`;
    }
    if (changeParameterType === ChangeParameterType.AdditionPercent || isPercentType) {
        return `+${value / 100}%`;
    }
    return `+${value.toLocaleString()}`;
}

/**
 * 格式化符石属性加成文本
 */
export function formatSphereStat(
    sphere: SphereMB | undefined,
    t: (key: string, params?: unknown[]) => string
): string {
    if (!sphere) return '';

    const battleInfo = sphere.battleParameterChangeInfo;
    if (battleInfo && battleInfo.battleParameterType > 0 && battleInfo.value !== 0) {
        const label = t(formatStatName(battleInfo.battleParameterType));
        const valText = formatChangeParameterValue(
            battleInfo.changeParameterType,
            battleInfo.value,
            isPercentBattleParameter(battleInfo.battleParameterType)
        );
        return `${label} ${valText}`;
    }

    const baseInfo = sphere.baseParameterChangeInfo;
    if (baseInfo && baseInfo.baseParameterType > 0 && baseInfo.value !== 0) {
        const baseNameKeys: Partial<Record<BaseParameterType, string>> = {
            [BaseParameterType.Muscle]: '[BaseParameterTypeMuscle]',
            [BaseParameterType.Energy]: '[BaseParameterTypeEnergy]',
            [BaseParameterType.Intelligence]: '[BaseParameterTypeIntelligence]',
            [BaseParameterType.Health]: '[BaseParameterTypeHealth]',
        };
        const label = t(baseNameKeys[baseInfo.baseParameterType] || `[BaseParameterType${BaseParameterType[baseInfo.baseParameterType]}]`);
        const valText = formatChangeParameterValue(baseInfo.changeParameterType, baseInfo.value, false);
        return `${label} ${valText}`;
    }

    return sphere.descriptionKey ? t(sphere.descriptionKey) : '';
}

/**
 * 获取强化等级显示颜色
 */
export function getEnhanceLevelColor(enhanceLevel: number, maxLevel: number): string {
    const percentage = (enhanceLevel / maxLevel) * 100;

    if (percentage >= 90) return 'text-orange-500';
    if (percentage >= 70) return 'text-purple-500';
    if (percentage >= 50) return 'text-blue-500';
    if (percentage >= 30) return 'text-green-500';
    return 'text-gray-500';
}

/**
 * 排序装备列表
 */
export function sortEquipment(
    equipment: UIEquipment[],
    sortBy: 'level' | 'rarity' | 'enhance' | 'power'
): UIEquipment[] {
    return [...equipment].sort((a, b) => {
        switch (sortBy) {
            case 'level':
                return b.level - a.level;
            case 'rarity':
                return b.rarity - a.rarity;
            case 'enhance':
                return (b.reinforcementLv || 0) - (a.reinforcementLv || 0);
            case 'power':
                return b.power - a.power;
            default:
                return 0;
        }
    });
}
