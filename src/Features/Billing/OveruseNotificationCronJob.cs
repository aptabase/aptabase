using Aptabase.Features.Notification;
using Features.Cache;
using Sgbj.Cron;

namespace Aptabase.Features.Billing;

public class OveruseNotificationCronJob : BackgroundService
{
    private readonly IBillingQueries _billingQueries;
    private readonly IEmailClient _emailClient;
    private readonly EnvSettings _env;
    private readonly ICache _cache;
    private readonly ILogger _logger;

    public OveruseNotificationCronJob(IBillingQueries billingQueries, IEmailClient emailClient, EnvSettings env, ICache cache, ILogger<OveruseNotificationCronJob> logger)
    {
        _billingQueries = billingQueries ?? throw new ArgumentNullException(nameof(billingQueries));
        _emailClient = emailClient ?? throw new ArgumentNullException(nameof(emailClient));
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested) 
        {
            try
            {
                _logger.LogInformation("OveruseNotificationCronJob is starting.");

                using var timer = new CronTimer("10 * * * *", TimeZoneInfo.Utc);

                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    _logger.LogInformation("Looking for accounts with events overuse.");
                    var usagePerApp = await _billingQueries.GetBillingUsageByApp(DateTime.UtcNow.Year, DateTime.UtcNow.Month);
                    var users = await _billingQueries.GetUserQuotaForApps(usagePerApp.Select(x => x.AppId).ToArray());
                    foreach (var user in users)
                    {
                        try
                        {
                            var quota = user.GetQuota();
                            var usage = usagePerApp.Where(x => user.AppIds.Contains(x.AppId)).Sum(x => x.Count);
                            var perc = usage * 1.0 / quota;
                            _logger.LogInformation("User {UserId} has used {Usage} ({Perc:P}) out of {Quota} events.", user.Id, usage, perc, quota);

                            var action = OveruseRules.Decide(usage, quota, user.LockLevel, user.LastOveruseAt, DateTime.UtcNow);
                            if (action == OveruseAction.None)
                                continue;

                            // The lock does not wait on the e-mail: it is applied even if the notice was already sent
                            if (action == OveruseAction.SoftLock)
                            {
                                _logger.LogInformation("User {UserId} has reached the limit, locking the dashboard.", user.Id);
                                await _billingQueries.LockForOveruse(user.Id, LockLevel.Soft);
                            }
                            else if (action == OveruseAction.HardLock)
                            {
                                _logger.LogInformation("User {UserId} is over the limit again or 20% beyond it, pausing ingestion.", user.Id);
                                await _billingQueries.LockForOveruse(user.Id, LockLevel.Hard);
                            }

                            var (subject, templateName) = GetSubjectTemplateName(action);
                            var cacheKey = $"OveruseNotification.{user.Id}.{templateName}.{DateTime.UtcNow.Year}-{DateTime.UtcNow.Month.ToString().PadLeft(2, '0')}";
                            if (await _cache.Exists(cacheKey))
                                continue; // Already sent notification

                            await _emailClient.SendEmailAsync(user.Email, subject, templateName, new()
                            {
                                { "name", user.Name.Split(" ").ElementAtOrDefault(0) ?? user.Name },
                                { "quota", quota.ToString("N0") },
                                { "url", _env.SelfBaseUrl },
                            }, cancellationToken);

                            await _cache.Set(cacheKey, DateTime.UtcNow.ToString("o"), TimeSpan.FromDays(10));
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "OveruseNotificationCronJob failed to process usage for user {UserId}.", user.Id);
                        }
                    }
                    _logger.LogInformation("Finished processing overuse notifications.");
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("OveruseNotificationCronJob stopped.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "OveruseNotificationCronJob crashed.");
            }
        }
    }

    // A soft and a hard lock send the same notice, once per month
    private static (string, string) GetSubjectTemplateName(OveruseAction action) => action switch
    {
        OveruseAction.SoftLock or OveruseAction.HardLock => ("ACTION REQUIRED: Event ingestion paused", "UsageLevel100"),
        OveruseAction.Warn90 => ("WARNING: You have used 90% of your monthly limit, incoming events will be dropped soon", "UsageLevel90"),
        OveruseAction.Warn80 => ("You have used 80% of your monthly limit, incoming events will be dropped soon", "UsageLevel80"),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}
