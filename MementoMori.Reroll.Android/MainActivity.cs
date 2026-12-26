using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Webkit;

namespace MementoMoriRerollApk;

/// <summary>Edge-to-edge WebView host for the local MementoMori Reroll WebUI.</summary>
[Activity(Label = "@string/app_name", MainLauncher = true, Theme = "@android:style/Theme.Material.NoActionBar", LaunchMode = Android.Content.PM.LaunchMode.SingleTask,
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize | Android.Content.PM.ConfigChanges.KeyboardHidden)]
public class MainActivity : Activity, View.IOnApplyWindowInsetsListener
{
    private static readonly Color BgDark = Color.Rgb(15, 17, 23); // matches --bg: #0f1117 in Reroll WebUI
    private WebView _web = null!;
    private FrameLayout _root = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) Window!.SetDecorFitsSystemWindows(false);
        Window!.AddFlags(WindowManagerFlags.DrawsSystemBarBackgrounds);
        Window.SetStatusBarColor(OperatingSystem.IsAndroidVersionAtLeast(30) ? Color.Transparent : BgDark);

        if (OperatingSystem.IsAndroidVersionAtLeast(33)) RequestPermissions([Android.Manifest.Permission.PostNotifications], 0);
        StartForegroundService(new Intent(this, typeof(RerollServerService)));

        _web = new WebView(this);
        _web.Settings.JavaScriptEnabled = true;
        _web.Settings.DomStorageEnabled = true;
        _web.SetBackgroundColor(BgDark);
        _web.SetWebViewClient(new WebViewClient());

        _root = new FrameLayout(this);
        _root.SetBackgroundColor(BgDark);
        _root.AddView(_web, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        SetContentView(_root);
        _root.SetOnApplyWindowInsetsListener(this);
        ApplyDarkSystemBarIcons();

        _web.LoadData(
            "<body style='margin:0;background:#0f1117;color:#e6e9ef;font-family:sans-serif;padding:24px'>Starting MementoMori Reroll…</body>",
            "text/html",
            "utf-8");

        _ = Task.Run(async () =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            while (true)
            {
                if (RerollServerService.Server is { IsFaulted: true } s)
                {
                    RunOnUiThread(() => _web.LoadData(
                        $"<body style='margin:0;background:#0f1117;color:#f06565;font-family:monospace;padding:16px'><pre>{System.Net.WebUtility.HtmlEncode(s.Exception?.ToString())}</pre></body>",
                        "text/html",
                        "utf-8"));
                    return;
                }
                try { if ((await http.GetAsync(RerollServerService.Url)).IsSuccessStatusCode) break; } catch { }
                await Task.Delay(500);
            }
            RunOnUiThread(() => _web.LoadUrl(RerollServerService.Url));
        });
    }

    public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
    {
        int left, top, right, bottom;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            (left, top, right, bottom) = (i.Left, i.Top, i.Right, i.Bottom);
        }
        else
        {
#pragma warning disable CA1422, CS0618
            (left, top, right, bottom) = (insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422, CS0618
            if (OperatingSystem.IsAndroidVersionAtLeast(28) && insets.DisplayCutout is { } cutout)
            {
                left = Math.Max(left, cutout.SafeInsetLeft);
                top = Math.Max(top, cutout.SafeInsetTop);
                right = Math.Max(right, cutout.SafeInsetRight);
                bottom = Math.Max(bottom, cutout.SafeInsetBottom);
            }
        }
        if (_root.PaddingLeft != left || _root.PaddingTop != top || _root.PaddingRight != right || _root.PaddingBottom != bottom)
            _root.SetPadding(left, top, right, bottom);
        return insets;
    }

    private void ApplyDarkSystemBarIcons()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (Window!.InsetsController is not { } controller) return;
            var light = (int) (WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);
            controller.SetSystemBarsAppearance(0, light);
        }
        else if (OperatingSystem.IsAndroidVersionAtLeast(23))
        {
#pragma warning disable CS0618
            Window!.DecorView.SystemUiVisibility = (StatusBarVisibility) SystemUiFlags.LayoutStable;
#pragma warning restore CS0618
        }
    }

    public override void OnBackPressed()
    {
        if (_web.CanGoBack()) _web.GoBack();
        else MoveTaskToBack(true);
    }
}
