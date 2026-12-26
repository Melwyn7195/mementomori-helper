using System.Reflection;
using Android.Content;
using Android.Content.PM;
using Android.Runtime;

namespace MementoMoriRerollApk;

/// <summary>
/// Foreground service hosting MementoMori.Reroll (Kestrel) so reroll sessions keep running in the background.
/// </summary>
[Register("io.github.melwyn7195.mementomorireroll.RerollServerService")]
public class RerollServerService : Service
{
    public const string Url = "http://127.0.0.1:5291";
    private const string Channel = "reroll_server";
    private const string ActionStop = "stop";
    public static Task? Server { get; private set; }

    public override Android.OS.IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
            Java.Lang.JavaSystem.Exit(0);
            return StartCommandResult.NotSticky;
        }

        var nm = (NotificationManager) GetSystemService(NotificationService)!;
        nm.CreateNotificationChannel(new NotificationChannel(Channel, "Reroll server", NotificationImportance.Low));
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var stop = PendingIntent.GetService(this, 1, new Intent(this, typeof(RerollServerService)).SetAction(ActionStop), PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(this, Channel)
            .SetContentTitle("MementoMori Reroll is running")
            .SetContentText("Local reroll server is active.")
            .SetSmallIcon(Resource.Mipmap.appicon)
            .SetContentIntent(open)
            .SetOngoing(true)
            .AddAction(new Notification.Action.Builder(null, "Stop", stop).Build())
            .Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartForeground(1, notification, ForegroundService.TypeSpecialUse);
        else StartForeground(1, notification);

        Server ??= Task.Run(() => RunServer(FilesDir!.AbsolutePath));
        return StartCommandResult.Sticky;
    }

    /// <summary>Runs MementoMori.Reroll in the app's writable data directory and awaits its task.</summary>
    private static void RunServer(string dataDir)
    {
        Directory.SetCurrentDirectory(dataDir);
        Environment.SetEnvironmentVariable("ASPNETCORE_CONTENTROOT", dataDir);
        Environment.SetEnvironmentVariable("ASPNETCORE_APPLICATIONNAME", "MementoMori.Reroll");
        Environment.SetEnvironmentVariable("ASPNETCORE_URLS", Url);

        var result = Assembly.Load("MementoMori.Reroll").EntryPoint!.Invoke(null, [new[] { "--no-browser" }]);
        if (result is Task task)
        {
            task.GetAwaiter().GetResult();
        }
    }
}
