import { create } from 'zustand';
import { jobsApi, type RunningAutomationDto } from '@/api/jobs-service';

interface AutomationState {
    accountId: number | null;
    running: RunningAutomationDto[];
    stoppingIds: Record<string, boolean>;
    stoppingAll: boolean;
    setAccount: (accountId: number | null) => void;
    setRunning: (accountId: number, items: RunningAutomationDto[]) => void;
    refresh: (accountId: number) => Promise<void>;
    stopOne: (accountId: number, executionId: string) => Promise<boolean>;
    stopAll: (accountId: number) => Promise<number>;
}

export function formatAutomationElapsed(startedAtUtc: string, nowMs: number): string {
    const startMs = Date.parse(startedAtUtc);
    if (Number.isNaN(startMs)) return '00:00';
    const totalSeconds = Math.max(0, Math.floor((nowMs - startMs) / 1000));
    const hours = Math.floor(totalSeconds / 3600);
    const minutes = Math.floor((totalSeconds % 3600) / 60);
    const seconds = totalSeconds % 60;
    const pad = (n: number) => String(n).padStart(2, '0');
    return hours > 0 ? `${pad(hours)}:${pad(minutes)}:${pad(seconds)}` : `${pad(minutes)}:${pad(seconds)}`;
}

export function getAutomationSourceKey(source: string): string {
    switch (source) {
        case 'Scheduled':
            return 'RUNNING_AUTO_SOURCE_SCHEDULED';
        case 'Manual':
            return 'RUNNING_AUTO_SOURCE_MANUAL';
        case 'Autopilot':
            return 'RUNNING_AUTO_SOURCE_AUTOPILOT';
        case 'Background':
            return 'RUNNING_AUTO_SOURCE_BACKGROUND';
        default:
            return source;
    }
}

export const useAutomationStore = create<AutomationState>()((set, get) => ({
    accountId: null,
    running: [],
    stoppingIds: {},
    stoppingAll: false,

    setAccount: (accountId) => {
        if (get().accountId === accountId) return;
        set({
            accountId,
            running: [],
            stoppingIds: {},
            stoppingAll: false,
        });
    },

    setRunning: (accountId, items) => {
        set((state) => {
            if (state.accountId !== accountId) return state;
            const activeIds = new Set(items.map((item) => item.executionId));
            const nextStoppingIds: Record<string, boolean> = {};
            for (const [id, val] of Object.entries(state.stoppingIds)) {
                if (val && activeIds.has(id)) {
                    nextStoppingIds[id] = true;
                }
            }
            return {
                running: items,
                stoppingIds: nextStoppingIds,
                stoppingAll: items.length === 0 ? false : state.stoppingAll,
            };
        });
    },

    refresh: async (accountId) => {
        try {
            const items = await jobsApi.getRunning(accountId);
            if (get().accountId !== accountId) return;
            get().setRunning(accountId, items);
        } catch (error) {
            console.error('Failed to refresh running automations:', error);
        }
    },

    stopOne: async (accountId, executionId) => {
        set((state) => ({
            stoppingIds: { ...state.stoppingIds, [executionId]: true },
        }));
        try {
            const res = await jobsApi.stopExecution(accountId, executionId);
            if (get().accountId === accountId && res.stopped) {
                set((state) => ({
                    running: state.running.map((item) =>
                        item.executionId === executionId ? { ...item, stopRequested: true } : item
                    ),
                }));
            }
            return res.stopped;
        } catch (error) {
            set((state) => {
                const next = { ...state.stoppingIds };
                delete next[executionId];
                return { stoppingIds: next };
            });
            throw error;
        }
    },

    stopAll: async (accountId) => {
        set({ stoppingAll: true });
        try {
            const res = await jobsApi.stopAll(accountId);
            if (get().accountId === accountId) {
                set((state) => ({
                    running: state.running.map((item) => ({ ...item, stopRequested: true })),
                }));
            }
            return res.stoppedCount;
        } catch (error) {
            set({ stoppingAll: false });
            throw error;
        }
    },
}));
