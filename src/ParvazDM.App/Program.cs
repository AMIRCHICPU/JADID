using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace ParvazDM.App;

/// <summary>Single-instance entry point: a second launch brings the running window to the front.</summary>
public static class Program
{
    public const string InstanceKey = "ParvazDM.SingleInstance";

    [STAThread]
    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var current = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!current.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Block until the redirect is delivered, then exit this second process.
            var done = new ManualResetEventSlim();
            _ = Task.Run(async () =>
            {
                try { await current.RedirectActivationToAsync(activation); }
                finally { done.Set(); }
            });
            done.Wait(TimeSpan.FromSeconds(5));
            return 0;
        }

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(args.Contains("--minimized", StringComparer.OrdinalIgnoreCase));
        });
        return 0;
    }
}
