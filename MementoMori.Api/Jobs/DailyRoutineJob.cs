using Quartz;
using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;

namespace MementoMori.Api.Jobs;

/// <summary>
/// Daily Routine scheduled job
/// </summary>
public class DailyRoutineJob : AccountJobBase
{
    private readonly GameActionService _gameActionService;

    public DailyRoutineJob(
        AccountManager accountManager,
        ILogger<DailyRoutineJob> logger,
        IServiceProvider serviceProvider,
        GameActionService gameActionService)
        : base(accountManager, logger, serviceProvider)
    {
        _gameActionService = gameActionService;
    }

    protected override async Task ExecuteAsync(IJobExecutionContext context, AccountContext accountContext)
    {
        var userId = accountContext.AccountInfo.UserId;
        Logger.LogInformation("Starting DailyRoutineJob for user {UserId}", userId);
        await _gameActionService.ExecuteSingleActionAsync(userId, "DailyRoutine");
    }
}
