/**
 * 时间管理器 - 处理服务器时间与本地时间的差异
 * 每个账户（userId）持有独立的实例
 */
export function formatUtcOffset(offsetMs: number): string {
    const totalMinutes = Math.round(offsetMs / 60000);
    if (totalMinutes === 0) return 'UTC+0';
    const sign = totalMinutes >= 0 ? '+' : '-';
    const absMinutes = Math.abs(totalMinutes);
    const hours = Math.floor(absMinutes / 60);
    const minutes = absMinutes % 60;
    if (minutes === 0) {
        return `UTC${sign}${hours}`;
    }
    return `UTC${sign}${hours}:${minutes.toString().padStart(2, '0')}`;
}

export function formatLocalUtcOffset(date?: Date): string {
    return formatUtcOffset(-(date ?? new Date()).getTimezoneOffset() * 60 * 1000);
}

export class TimeManager {
    private diffFromUtcMs: number = 0;
    private initialized: boolean = false;
    private listeners = new Set<() => void>();

    constructor() { }

    private notify(): void {
        for (const listener of this.listeners) {
            listener();
        }
    }

    /**
     * 设置时间偏移量
     * @param diffFromUtc 格式如 "+09:00:00" 或 "-05:00:00"
     */
    public setDiffFromUtc(diffFromUtc: string) {
        const prevDiff = this.diffFromUtcMs;
        const prevInitialized = this.initialized;

        if (!diffFromUtc) {
            this.diffFromUtcMs = 0;
            this.initialized = false;
            if (prevInitialized || prevDiff !== 0) {
                this.notify();
            }
            return;
        }

        const match = /^([+-]?)(\d{1,2}):(\d{2}):(\d{2})$/.exec(diffFromUtc.trim());
        if (!match) {
            console.error('Failed to parse diffFromUtc:', diffFromUtc);
            this.diffFromUtcMs = 0;
            this.initialized = false;
            if (prevInitialized || prevDiff !== 0) {
                this.notify();
            }
            return;
        }

        const sign = match[1] === '-' ? -1 : 1;
        const hours = Number.parseInt(match[2], 10);
        const minutes = Number.parseInt(match[3], 10);
        const seconds = Number.parseInt(match[4], 10);

        if (Number.isNaN(hours) || Number.isNaN(minutes) || Number.isNaN(seconds)) {
            console.error('Failed to parse diffFromUtc:', diffFromUtc);
            this.diffFromUtcMs = 0;
            this.initialized = false;
            if (prevInitialized || prevDiff !== 0) {
                this.notify();
            }
            return;
        }

        const nextDiff = sign * (hours * 3600 + minutes * 60 + seconds) * 1000;
        this.diffFromUtcMs = nextDiff;
        this.initialized = true;
        if (!prevInitialized || prevDiff !== nextDiff) {
            this.notify();
        }
    }

    public isInitialized(): boolean {
        return this.initialized;
    }

    public getDiffFromUtcMs(): number {
        return this.diffFromUtcMs;
    }

    public subscribe(listener: () => void): () => void {
        this.listeners.add(listener);
        return () => {
            this.listeners.delete(listener);
        };
    }

    public getServerUtcOffsetLabel(): string {
        return this.initialized ? formatUtcOffset(this.diffFromUtcMs) : '';
    }

    public formatTimestampInServerTime(timestamp: string | number | Date): string | null {
        if (!this.initialized) return null;
        const ms =
            timestamp instanceof Date
                ? timestamp.getTime()
                : typeof timestamp === 'number'
                  ? timestamp
                  : Date.parse(timestamp);
        if (Number.isNaN(ms)) return null;
        const d = new Date(ms + this.diffFromUtcMs);
        const pad = (n: number) => n.toString().padStart(2, '0');
        return `${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())} ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}`;
    }

    /**
     * 获取服务器本地时区偏移后的毫秒时间戳（用于按 UTC 字段读取服务器墙上时间）
     */
    public getServerLocalTimestampMs(): number {
        return Date.now() + this.diffFromUtcMs;
    }

    /**
     * 格式化服务器当前日期时间为 YYYY/MM/DD HH:mm:ss（不受浏览器时区与夏令时影响）
     */
    public formatServerDateTime(): string {
        const d = new Date(this.getServerLocalTimestampMs());
        const pad = (n: number) => n.toString().padStart(2, '0');
        return (
            `${d.getUTCFullYear()}/${pad(d.getUTCMonth() + 1)}/${pad(d.getUTCDate())} ` +
            `${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())}`
        );
    }

    /**
     * 获取当前服务器毫秒时间戳
     */
    public getServerNowMs(): number {
        // 本地 UTC 时间 + 偏移量
        const utcNow = Date.now() + (new Date().getTimezoneOffset() * 60 * 1000);
        return utcNow + this.diffFromUtcMs;
    }

    /**
     * 获取当前服务器秒时间戳
     */
    public getServerNowSeconds(): number {
        return Math.floor(this.getServerNowMs() / 1000);
    }

    /**
     * 计算两个时间戳之间的间隔，并格式化为 hh:mm:ss
     */
    public formatTimeSpan(ms: number): string {
        if (ms <= 0) return "00:00:00";
        const seconds = Math.floor((ms / 1000) % 60);
        const minutes = Math.floor((ms / (1000 * 60)) % 60);
        const hours = Math.floor(ms / (1000 * 60 * 60));

        return [
            hours.toString().padStart(2, '0'),
            minutes.toString().padStart(2, '0'),
            seconds.toString().padStart(2, '0')
        ].join(':');
    }
}

/** 按 userId 缓存的实例注册表 */
const registry = new Map<number, TimeManager>();

/**
 * 获取指定账户的 TimeManager 实例
 * @param userId 账户 ID（number）
 */
export function getTimeManager(userId: number): TimeManager {
    if (!registry.has(userId)) {
        registry.set(userId, new TimeManager());
    }
    return registry.get(userId)!;
}

/**
 * 清除指定账户的 TimeManager 实例（账户登出时调用）
 */
export function removeTimeManager(userId: number): void {
    registry.delete(userId);
}
