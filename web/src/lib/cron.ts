// Quartz cron "秒 分 时 日 月 周" ↔ 每小时 / 每天 / 每周; 解析不了的保持自定义文本
export type Mode = 'hourly' | 'daily' | 'weekly' | 'custom';
export const DAYS = ['MON', 'TUE', 'WED', 'THU', 'FRI', 'SAT', 'SUN'] as const;

export interface Parsed { mode: Mode; minute: number; hours: number[]; day: string }

const num = (s: string, max: number) => (/^\d+$/.test(s) && +s <= max ? +s : null);
const mod = (n: number, m: number) => ((n % m) + m) % m;
const hhmm = (h: number, m: number) => `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`;

export function parseCron(cron: string): Parsed {
    const custom: Parsed = { mode: 'custom', minute: 0, hours: [4], day: 'MON' };
    const p = cron.trim().split(/\s+/);
    if (p.length < 6 || p.length > 7 || p[0] !== '0' || p[3] !== '?' || p[4] !== '*' || (p[6] && p[6] !== '*')) return custom;
    const minute = num(p[1], 59);
    if (minute == null) return custom;
    let hours: number[] | null = null;
    if (p[2] === '*') hours = [];
    else if (/^\d+\/\d+$/.test(p[2])) {
        const [start, step] = p[2].split('/').map(Number); // "0/4" → 0,4,8,...
        hours = step > 0 && start < 24 ? Array.from({ length: Math.ceil((24 - start) / step) }, (_, i) => start + i * step) : null;
    } else {
        const list = p[2].split(',').map((h) => num(h, 23));
        hours = list.every((h) => h != null) ? (list as number[]) : null;
    }
    if (hours == null) return custom;
    if (p[5] === '*') return hours.length === 0 ? { mode: 'hourly', minute, hours: [4], day: 'MON' } : { mode: 'daily', minute, hours, day: 'MON' };
    if ((DAYS as readonly string[]).includes(p[5]) && hours.length === 1) return { mode: 'weekly', minute, hours, day: p[5] };
    return custom;
}

export function buildCron({ mode, minute, hours, day }: Parsed): string {
    const h = [...new Set(hours)].sort((a, b) => a - b).join(',');
    if (mode === 'hourly') return `0 ${minute} * ? * *`;
    if (mode === 'weekly') return `0 ${minute} ${hours[0]} ? * ${day}`;
    return `0 ${minute} ${h} ? * *`;
}

export function shiftParsedCron(parsed: Parsed, deltaMinutes: number): Parsed {
    if (parsed.mode === 'custom' || deltaMinutes === 0) {
        return parsed;
    }
    if (parsed.mode === 'hourly') {
        return { ...parsed, minute: mod(parsed.minute + deltaMinutes, 60) };
    }
    if (parsed.mode === 'daily') {
        const minute = mod(parsed.minute + deltaMinutes, 60);
        const hours = [
            ...new Set(
                parsed.hours.map((h) => Math.floor(mod(h * 60 + parsed.minute + deltaMinutes, 1440) / 60))
            ),
        ].sort((a, b) => a - b);
        return { ...parsed, minute, hours };
    }
    const total = parsed.hours[0] * 60 + parsed.minute + deltaMinutes;
    const dayShift = Math.floor(total / 1440);
    const shifted = mod(total, 1440);
    const dayIndex = DAYS.indexOf(parsed.day as (typeof DAYS)[number]);
    const day = dayIndex >= 0 ? DAYS[mod(dayIndex + dayShift, 7)] : parsed.day;
    return {
        ...parsed,
        minute: shifted % 60,
        hours: [Math.floor(shifted / 60)],
        day,
    };
}

export function formatParsedCronSummary(parsed: Parsed, dayNames?: Record<string, string>): string {
    if (parsed.mode === 'hourly') {
        return `:${String(parsed.minute).padStart(2, '0')}`;
    }
    if (parsed.mode === 'daily') {
        return parsed.hours.map((h) => hhmm(h, parsed.minute)).join(', ');
    }
    if (parsed.mode === 'weekly') {
        const dayLabel = dayNames?.[parsed.day] ?? parsed.day;
        return `${dayLabel} ${hhmm(parsed.hours[0], parsed.minute)}`;
    }
    return '';
}
