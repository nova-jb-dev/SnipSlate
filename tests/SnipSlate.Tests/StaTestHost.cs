using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Application = System.Windows.Application;

namespace SnipSlate.Tests;

internal static class StaTestHost
{
    private static readonly object InitLock = new();
    private static readonly object RunLock = new();
    private static Dispatcher? _dispatcher;

    public static void Run(Action action)
    {
        EnsureStarted();

        // Serialize STA test execution so nested Dispatcher.PushFrame calls inside one test
        // can never allow another parallel test class to re-enter the shared WPF STA thread.
        lock (RunLock)
        {
            Exception? captured = null;
            _dispatcher!.Invoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });

            if (captured is not null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }
    }

    private static void EnsureStarted()
    {
        if (_dispatcher is not null) return;

        lock (InitLock)
        {
            if (_dispatcher is not null) return;

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;

            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current is null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/SnipSlate;component/Styles/Theme.Dark.xaml", UriKind.Absolute)
                        });
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/SnipSlate;component/Styles/Icons.xaml", UriKind.Absolute)
                        });
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/SnipSlate;component/Styles/ModernTheme.xaml", UriKind.Absolute)
                        });
                    }

                    _dispatcher = Dispatcher.CurrentDispatcher;
                }
                catch (Exception ex)
                {
                    startupError = ex;
                }
                finally
                {
                    ready.Set();
                }

                if (startupError is null)
                {
                    Dispatcher.Run();
                }
            })
            {
                IsBackground = true,
                Name = "SnipSlate-STA-TestHost"
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            if (startupError is not null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }
        }
    }
}
