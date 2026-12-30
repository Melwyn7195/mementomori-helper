import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { ChevronDown, Loader2, Square, Terminal } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Badge } from '@/components/ui/badge';
import {
    DropdownMenu,
    DropdownMenuContent,
    DropdownMenuLabel,
    DropdownMenuSeparator,
    DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { useAccountStore } from '@/store/accountStore';
import { formatAutomationElapsed, getAutomationSourceKey, useAutomationStore } from '@/store/automationStore';
import { useLogStore } from '@/store/logStore';
import { useTranslation } from '@/hooks/useTranslation';
import { useToast } from '@/hooks/use-toast';

export function RunningAutomationIndicator() {
    const { t } = useTranslation();
    const { toast } = useToast();
    const navigate = useNavigate();
    const userId = useAccountStore((s) => s.currentAccountId);
    const { running, stoppingIds, stoppingAll, stopOne, stopAll } = useAutomationStore();
    const setViewState = useLogStore((s) => s.setViewState);
    const [nowMs, setNowMs] = useState(() => Date.now());

    useEffect(() => {
        if (running.length === 0) return;
        const id = setInterval(() => setNowMs(Date.now()), 1000);
        return () => clearInterval(id);
    }, [running.length]);

    if (!userId) return null;

    const handleStopOne = async (executionId: string, displayName: string) => {
        try {
            const stopped = await stopOne(userId, executionId);
            if (stopped) {
                toast({ title: t('RUNNING_AUTO_STOP_REQUESTED', [displayName]) });
            }
        } catch (error) {
            console.error('Failed to stop automation:', error);
            toast({
                variant: 'destructive',
                title: t('RUNNING_AUTO_STOP_FAILED'),
            });
        }
    };

    const handleStopAll = async () => {
        try {
            const count = await stopAll(userId);
            toast({ title: t('RUNNING_AUTO_STOP_ALL_REQUESTED', [count]) });
        } catch (error) {
            console.error('Failed to stop all automations:', error);
            toast({
                variant: 'destructive',
                title: t('RUNNING_AUTO_STOP_FAILED'),
            });
        }
    };

    if (running.length === 0) {
        return (
            <DropdownMenu>
                <DropdownMenuTrigger asChild>
                    <Button variant="ghost" size="sm" className="hidden gap-1.5 text-muted-foreground md:inline-flex">
                        <span className="h-2 w-2 rounded-full bg-muted-foreground/40" />
                        <span className="text-xs">{t('RUNNING_AUTO_IDLE')}</span>
                    </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-64 p-3">
                    <p className="text-xs text-muted-foreground">{t('RUNNING_AUTO_NONE')}</p>
                    <Button
                        variant="outline"
                        size="sm"
                        className="mt-2 w-full"
                        onClick={() => navigate('/automation')}
                    >
                        {t('RUNNING_AUTO_OPEN_PAGE')}
                    </Button>
                </DropdownMenuContent>
            </DropdownMenu>
        );
    }

    const first = running[0];
    const firstStopping = first.stopRequested || Boolean(stoppingIds[first.executionId]);
    const triggerLabel =
        running.length === 1
            ? `${first.displayName}${
                  first.stepIndex && first.totalSteps ? ` (${first.stepIndex}/${first.totalSteps})` : ''
              }`
            : t('RUNNING_AUTO_COUNT', [running.length]);

    return (
        <div className="flex items-center gap-1">
            <DropdownMenu>
                <DropdownMenuTrigger asChild>
                    <Button
                        variant="outline"
                        size="sm"
                        className="gap-1.5 border-emerald-500/50 bg-emerald-500/10 text-emerald-700 hover:bg-emerald-500/20 dark:text-emerald-300"
                    >
                        <Loader2 className="h-3.5 w-3.5 animate-spin shrink-0" />
                        <span className="max-w-[140px] truncate text-xs font-medium">{triggerLabel}</span>
                        <ChevronDown className="h-3.5 w-3.5 shrink-0 opacity-70" />
                    </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-80 p-2">
                    <DropdownMenuLabel className="flex items-center justify-between px-2 py-1 text-xs">
                        <span>{t('RUNNING_AUTO_TITLE')}</span>
                        <Badge variant="secondary" className="text-[10px]">
                            {running.length}
                        </Badge>
                    </DropdownMenuLabel>
                    <DropdownMenuSeparator />
                    <div className="max-h-72 space-y-2 overflow-y-auto py-1">
                        {running.map((item) => {
                            const isStopping = item.stopRequested || Boolean(stoppingIds[item.executionId]);
                            return (
                                <div key={item.executionId} className="rounded-md border bg-card p-2.5 text-xs">
                                    <div className="flex items-start justify-between gap-2">
                                        <div className="min-w-0">
                                            <div className="flex items-center gap-1.5">
                                                <span className="truncate font-semibold">{item.displayName}</span>
                                                <Badge variant="outline" className="shrink-0 text-[10px]">
                                                    {t(getAutomationSourceKey(item.source))}
                                                </Badge>
                                            </div>
                                            {item.currentActionName && (
                                                <p className="mt-1 truncate text-muted-foreground">
                                                    {item.currentActionName}
                                                </p>
                                            )}
                                            <div className="mt-1.5 flex items-center gap-2 text-[11px] text-muted-foreground tabular-nums">
                                                {item.stepIndex && item.totalSteps && (
                                                    <Badge variant="secondary" className="h-4 px-1.5 text-[10px]">
                                                        {t('RUNNING_AUTO_STEP', [item.stepIndex, item.totalSteps])}
                                                    </Badge>
                                                )}
                                                <span>{formatAutomationElapsed(item.startedAtUtc, nowMs)}</span>
                                            </div>
                                        </div>
                                        <Button
                                            size="sm"
                                            variant="destructive"
                                            className="h-7 shrink-0 px-2 text-xs"
                                            disabled={isStopping}
                                            onClick={() => handleStopOne(item.executionId, item.displayName)}
                                        >
                                            {isStopping ? (
                                                <>
                                                    <Loader2 className="mr-1 h-3 w-3 animate-spin" />
                                                    {t('RUNNING_AUTO_STOPPING')}
                                                </>
                                            ) : (
                                                <>
                                                    <Square className="mr-1 h-3 w-3 fill-current" />
                                                    {t('RUNNING_AUTO_STOP')}
                                                </>
                                            )}
                                        </Button>
                                    </div>
                                </div>
                            );
                        })}
                    </div>
                    <DropdownMenuSeparator />
                    <div className="flex items-center justify-between gap-2 pt-1">
                        <Button
                            variant="ghost"
                            size="sm"
                            className="h-7 gap-1 px-2 text-xs"
                            onClick={() => setViewState('expanded')}
                        >
                            <Terminal className="h-3.5 w-3.5" />
                            {t('GLOBAL_LOG_VIEW_LOGS')}
                        </Button>
                        {running.length > 1 && (
                            <Button
                                variant="destructive"
                                size="sm"
                                className="h-7 px-2 text-xs"
                                disabled={stoppingAll}
                                onClick={handleStopAll}
                            >
                                {stoppingAll ? (
                                    <Loader2 className="mr-1 h-3 w-3 animate-spin" />
                                ) : (
                                    <Square className="mr-1 h-3 w-3 fill-current" />
                                )}
                                {t('RUNNING_AUTO_STOP_ALL')}
                            </Button>
                        )}
                    </div>
                </DropdownMenuContent>
            </DropdownMenu>

            {running.length === 1 && (
                <Button
                    variant="destructive"
                    size="icon"
                    className="h-8 w-8 shrink-0"
                    title={t('RUNNING_AUTO_STOP')}
                    disabled={firstStopping}
                    onClick={() => handleStopOne(first.executionId, first.displayName)}
                >
                    {firstStopping ? (
                        <Loader2 className="h-3.5 w-3.5 animate-spin" />
                    ) : (
                        <Square className="h-3.5 w-3.5 fill-current" />
                    )}
                </Button>
            )}
        </div>
    );
}
