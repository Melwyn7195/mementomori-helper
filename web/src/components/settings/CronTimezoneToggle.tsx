import { useCallback, useSyncExternalStore } from 'react';
import { useTranslation } from '@/hooks/useTranslation';
import { useTimeManager } from '@/hooks/useTimeManager';
import { formatUtcOffsetLabel, useCronTimeDisplayMode } from '@/lib/cron-timezone';
import { cn } from '@/lib/utils';

export function CronTimezoneToggle({ className }: { className?: string }) {
    const { t } = useTranslation();
    const [displayMode, setDisplayMode] = useCronTimeDisplayMode();
    const timeManager = useTimeManager();
    const serverDiffMs = useSyncExternalStore(
        useCallback((listener) => timeManager.subscribe(listener), [timeManager]),
        () => (timeManager.isInitialized() ? timeManager.getDiffFromUtcMs() : null)
    );

    const localOffsetMinutes = -new Date().getTimezoneOffset();
    const localOffsetLabel = formatUtcOffsetLabel(localOffsetMinutes);
    const serverOffsetMinutes = serverDiffMs !== null ? Math.round(serverDiffMs / 60000) : null;
    const serverOffsetLabel = serverOffsetMinutes !== null ? formatUtcOffsetLabel(serverOffsetMinutes) : null;
    const effectiveMode = displayMode === 'local' && serverOffsetMinutes !== null ? 'local' : 'server';

    return (
        <div
            className={cn('inline-flex items-center rounded-md border bg-muted p-0.5 text-xs', className)}
            role="group"
        >
            <button
                type="button"
                disabled={serverOffsetMinutes === null}
                title={serverOffsetMinutes === null ? t('CRON_TZ_SERVER_UNAVAILABLE') : undefined}
                onClick={() => setDisplayMode('local')}
                className={cn(
                    'rounded-sm px-2.5 py-1 font-medium transition-colors',
                    effectiveMode === 'local'
                        ? 'bg-background text-foreground shadow-sm'
                        : 'text-muted-foreground hover:text-foreground',
                    serverOffsetMinutes === null && 'cursor-not-allowed opacity-50'
                )}
            >
                {t('CRON_TZ_LOCAL_LABEL', [localOffsetLabel])}
            </button>
            <button
                type="button"
                onClick={() => setDisplayMode('server')}
                className={cn(
                    'rounded-sm px-2.5 py-1 font-medium transition-colors',
                    effectiveMode === 'server'
                        ? 'bg-background text-foreground shadow-sm'
                        : 'text-muted-foreground hover:text-foreground'
                )}
            >
                {serverOffsetLabel ? t('CRON_TZ_SERVER_LABEL', [serverOffsetLabel]) : t('CRON_SERVER_TIME')}
            </button>
        </div>
    );
}
