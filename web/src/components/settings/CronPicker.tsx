import { useCallback, useSyncExternalStore } from 'react';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Plus, RotateCcw, X } from 'lucide-react';
import { useTranslation } from '@/hooks/useTranslation';
import { useTimeManager } from '@/hooks/useTimeManager';
import { formatUtcOffsetLabel, useCronTimeDisplayMode } from '@/lib/cron-timezone';

import { buildCron, DAYS, formatParsedCronSummary, parseCron, shiftParsedCron, type Mode, type Parsed } from '@/lib/cron';

const hhmm = (h: number, m: number) => `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`;

/**
 * 给普通人用的定时选择: 每小时第几分 / 每天几点 (可多个) / 每周哪天几点 / 自定义 cron
 * 底层始终以服务器时间保存，界面支持按本地时间或服务器时间编辑与展示
 */
export function CronPicker({ value, onChange, defaultValue }: { value: string; onChange: (cron: string) => void; defaultValue?: string }) {
    const { t } = useTranslation();
    const [displayMode] = useCronTimeDisplayMode();
    const timeManager = useTimeManager();
    const serverDiffMs = useSyncExternalStore(
        useCallback((listener) => timeManager.subscribe(listener), [timeManager]),
        () => (timeManager.isInitialized() ? timeManager.getDiffFromUtcMs() : null)
    );

    const localOffsetMinutes = -new Date().getTimezoneOffset();
    const localOffsetLabel = formatUtcOffsetLabel(localOffsetMinutes);
    const serverOffsetMinutes = serverDiffMs !== null ? Math.round(serverDiffMs / 60000) : null;
    const serverOffsetLabel = serverOffsetMinutes !== null ? formatUtcOffsetLabel(serverOffsetMinutes) : '';
    const deltaMinutes = serverOffsetMinutes !== null ? localOffsetMinutes - serverOffsetMinutes : 0;
    const effectiveMode = displayMode === 'local' && serverOffsetMinutes !== null ? 'local' : 'server';

    const serverParsed = parseCron(value);
    const displayParsed =
        effectiveMode === 'local' && serverParsed.mode !== 'custom'
            ? shiftParsedCron(serverParsed, deltaMinutes)
            : serverParsed;

    const updateFromDisplay = (nextDisplay: Parsed) => {
        const nextServer = effectiveMode === 'local' ? shiftParsedCron(nextDisplay, -deltaMinutes) : nextDisplay;
        onChange(buildCron(nextServer));
    };

    const set = (patch: Partial<Parsed>) => updateFromDisplay({ ...displayParsed, ...patch });

    const setMode = (mode: Mode) => {
        if (mode === 'custom') return onChange(value);
        // 从每小时/自定义切到每天/每周时在服务器时间空间默认给 04:xx（重置后），Local 模式会自然换算显示
        if (displayParsed.mode === 'hourly' || displayParsed.mode === 'custom') {
            const baseServer: Parsed = {
                ...serverParsed,
                mode,
                hours: [4],
                minute: displayParsed.mode === 'hourly' ? serverParsed.minute : 0,
            };
            return onChange(buildCron(baseServer));
        }
        updateFromDisplay({
            ...displayParsed,
            mode,
            hours: mode === 'weekly' ? displayParsed.hours.slice(0, 1) : displayParsed.hours,
        });
    };

    const setTime = (i: number, time: string) => {
        const [h, m] = time.split(':').map(Number);
        if (Number.isNaN(h) || Number.isNaN(m)) return;
        const hours = [...displayParsed.hours];
        hours[i] = h;
        set({ hours, minute: m }); // 同一条 cron 只能有一个 "分", 所有时间共用
    };

    const dayNames = Object.fromEntries(DAYS.map((d) => [d, t(`CRON_DAY_${d}`)]));
    let hintText: string;
    if (displayParsed.mode === 'custom') {
        hintText = serverOffsetLabel
            ? t('CRON_CUSTOM_SERVER_ONLY_TZ', [serverOffsetLabel])
            : t('CRON_CUSTOM_SERVER_ONLY');
    } else if (effectiveMode === 'local' && serverOffsetMinutes !== null) {
        hintText = t('CRON_TZ_HINT_LOCAL', [
            localOffsetLabel,
            serverOffsetLabel,
            formatParsedCronSummary(serverParsed, dayNames),
        ]);
    } else if (serverOffsetMinutes !== null) {
        const localParsed = shiftParsedCron(serverParsed, deltaMinutes);
        hintText = t('CRON_TZ_HINT_SERVER', [
            serverOffsetLabel,
            localOffsetLabel,
            formatParsedCronSummary(localParsed, dayNames),
        ]);
    } else {
        hintText = t('CRON_SERVER_TIME');
    }

    return (
        <div className="flex flex-wrap items-center gap-2">
            <Select value={displayParsed.mode} onValueChange={(v) => setMode(v as Mode)}>
                <SelectTrigger className="h-9 w-36"><SelectValue /></SelectTrigger>
                <SelectContent>
                    <SelectItem value="hourly">{t('CRON_HOURLY')}</SelectItem>
                    <SelectItem value="daily">{t('CRON_DAILY')}</SelectItem>
                    <SelectItem value="weekly">{t('CRON_WEEKLY')}</SelectItem>
                    <SelectItem value="custom">{t('CRON_CUSTOM')}</SelectItem>
                </SelectContent>
            </Select>

            {displayParsed.mode === 'hourly' && (
                <label className="flex items-center gap-2 text-sm text-muted-foreground">
                    {t('CRON_AT_MINUTE')}
                    <Input type="number" min={0} max={59} value={displayParsed.minute} className="h-9 w-20"
                        onChange={(e) => set({ minute: Math.min(59, Math.max(0, Number(e.target.value) || 0)) })} />
                </label>
            )}

            {displayParsed.mode === 'daily' && (
                <>
                    {displayParsed.hours.map((h, i) => (
                        <span key={i} className="flex items-center">
                            <Input type="time" value={hhmm(h, displayParsed.minute)} onChange={(e) => setTime(i, e.target.value)} className="h-9 w-28" aria-label={t('CRON_TIME')} />
                            {displayParsed.hours.length > 1 && (
                                <Button variant="ghost" size="icon" className="h-8 w-8" onClick={() => set({ hours: displayParsed.hours.filter((_, j) => j !== i) })} aria-label={t('CRON_REMOVE_TIME')}>
                                    <X className="h-3.5 w-3.5" />
                                </Button>
                            )}
                        </span>
                    ))}
                    {displayParsed.hours.length < 24 && (
                        <Button variant="ghost" size="sm" onClick={() => set({ hours: [...displayParsed.hours, (Math.max(...displayParsed.hours) + 1) % 24] })}>
                            <Plus className="mr-1 h-4 w-4" />{t('CRON_ADD_TIME')}
                        </Button>
                    )}
                </>
            )}

            {displayParsed.mode === 'weekly' && (
                <>
                    <Select value={displayParsed.day} onValueChange={(day) => set({ day })}>
                        <SelectTrigger className="h-9 w-32"><SelectValue /></SelectTrigger>
                        <SelectContent>
                            {DAYS.map((d) => <SelectItem key={d} value={d}>{t(`CRON_DAY_${d}`)}</SelectItem>)}
                        </SelectContent>
                    </Select>
                    <Input type="time" value={hhmm(displayParsed.hours[0], displayParsed.minute)} onChange={(e) => setTime(0, e.target.value)} className="h-9 w-28" aria-label={t('CRON_TIME')} />
                </>
            )}

            {displayParsed.mode === 'custom' && (
                <Input value={value} onChange={(e) => onChange(e.target.value)} className="h-9 w-56 font-mono text-sm" placeholder="0 30 4 ? * *" aria-label={t('CRON_CUSTOM')} />
            )}

            {defaultValue && value !== defaultValue && (
                <Button variant="ghost" size="icon" className="h-8 w-8" onClick={() => onChange(defaultValue)} title={t('AUTO_RESET_DEFAULT')} aria-label={t('AUTO_RESET_DEFAULT')}>
                    <RotateCcw className="h-4 w-4" />
                </Button>
            )}
            <span className="text-xs text-muted-foreground">{hintText}</span>
        </div>
    );
}
