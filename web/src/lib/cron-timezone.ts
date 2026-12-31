import { useSyncExternalStore } from 'react';

export type CronTimeDisplayMode = 'local' | 'server';

const STORAGE_KEY = 'mementomori.cronDisplayTimezone';
const listeners = new Set<() => void>();

function readStoredMode(): CronTimeDisplayMode {
    if (typeof window === 'undefined') {
        return 'local';
    }
    try {
        const raw = window.localStorage.getItem(STORAGE_KEY);
        return raw === 'server' || raw === 'local' ? raw : 'local';
    } catch {
        return 'local';
    }
}

let currentMode: CronTimeDisplayMode = readStoredMode();

function subscribe(listener: () => void): () => void {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
}

function getSnapshot(): CronTimeDisplayMode {
    return currentMode;
}

export function setCronTimeDisplayMode(mode: CronTimeDisplayMode): void {
    if (currentMode === mode) return;
    currentMode = mode;
    if (typeof window !== 'undefined') {
        try {
            window.localStorage.setItem(STORAGE_KEY, mode);
        } catch {
            // ignore storage errors
        }
    }
    for (const listener of listeners) {
        listener();
    }
}

export function useCronTimeDisplayMode(): [CronTimeDisplayMode, (mode: CronTimeDisplayMode) => void] {
    const mode = useSyncExternalStore<CronTimeDisplayMode>(subscribe, getSnapshot, () => 'local');
    return [mode, setCronTimeDisplayMode];
}

export function formatUtcOffsetLabel(offsetMinutes: number): string {
    const sign = offsetMinutes >= 0 ? '+' : '-';
    const abs = Math.abs(offsetMinutes);
    const hours = Math.floor(abs / 60);
    const minutes = abs % 60;
    return minutes === 0
        ? `UTC${sign}${hours}`
        : `UTC${sign}${hours}:${String(minutes).padStart(2, '0')}`;
}
