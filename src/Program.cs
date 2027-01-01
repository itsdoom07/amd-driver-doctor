using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;
using AmdDriverDoctor.Reporting;
using AmdDriverDoctor.Scanning;
using AmdDriverDoctor.UI;

[assembly: AssemblyTitle("AMD Driver Doctor")]
[assembly: AssemblyProduct("AMD Driver Doctor")]
[assembly: AssemblyDescription("Finds and fixes common causes of AMD graphics trouble on Windows")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]
// Without this, .NET runs the app with the behaviour of version 4.0, which blurs text on scaled monitors.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace AmdDriverDoctor
{
    internal static class AppInfo
    {
        public static string Version
        {
            get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); }
        }
    }

    public static class Program
    {
        /// <summary>
        /// Without arguments this opens the window. "--report file.txt" scans and writes a report.
        /// "--helper ..." is how the window starts its administrator step.
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == HelperRequest.Switch) return MachineWork.RunHelper(args);
            if (args.Length == 2 && args[0] == "--report") return WriteReport(args[1]);
            if (args.Length > 0) return 2;

            Application application = new Application();
            application.DispatcherUnhandledException += OnUnhandled;
            Ui.LoadTheme(application);
            MainWindow main = new MainWindow(AppServices.ForThisPc());
            main.Window.Loaded += delegate { main.StartScan(); };
            return application.Run(main.Window);
        }

        private static int WriteReport(string path)
        {
            ScanData data = new Scanner(ScanSources.ForThisPc()).Scan(DateTime.Now, null);
            Diagnosis diagnosis = Analyzer.Analyze(data, Symptoms.None, null);
            try
            {
                File.WriteAllText(path, ReportWriter.Write(data, diagnosis, AppInfo.Version), new UTF8Encoding(true));
                return 0;
            }
            catch (IOException)
            {
                return 1;
            }
            catch (UnauthorizedAccessException)
            {
                return 1;
            }
        }

        private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs args)
        {
            args.Handled = true;
            MessageBox.Show(
                "Something went wrong and the app has to close.\n\n" + args.Exception.Message +
                "\n\nAny settings it changed are backed up. Open the app again and choose Undo fixes if you need them back.",
                "AMD Driver Doctor", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.Exit(1);
        }
    }
}
