using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;
using AmdDriverDoctor.UI;

namespace AmdDriverDoctor.Tests
{
    /// <summary>Builds the real window with invented data and draws it to a file, without showing it.</summary>
    public static class WindowTests
    {
        private const int Width = 1120;
        private const int Height = 800;

        private static void EnsureTheme()
        {
            if (Application.Current != null) return;
            Ui.LoadTheme(new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown });
        }

        private static MainWindow Open(ScanData data, Symptoms symptoms)
        {
            EnsureTheme();
            MainWindow main = new MainWindow(new AppServices());
            main.Show(data);
            main.SetSymptoms(symptoms);
            return main;
        }

        private static void Draw(FrameworkElement root, string name, int width, int height, double scale)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            RenderTargetBitmap bitmap = new RenderTargetBitmap(
                (int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "screens");
            Directory.CreateDirectory(folder);
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream file = File.Create(Path.Combine(folder, name + ".png"))) encoder.Save(file);
        }

        private static FrameworkElement Root(MainWindow main)
        {
            FrameworkElement root = (FrameworkElement)main.Window.Content;
            // Fonts are set on the window, which is never shown here.
            main.Window.Content = null;
            ContentControl host = new ContentControl
            {
                Content = root, FontFamily = main.Window.FontFamily, FontSize = main.Window.FontSize,
                Foreground = main.Window.Foreground, UseLayoutRounding = true
            };
            return host;
        }

        private static T Named<T>(MainWindow main, string name) where T : class
        {
            return (T)main.Window.FindName(name);
        }

        public static void ATroubledPcIsShown()
        {
            MainWindow main = Open(Sample.Troubled(), Symptoms.Flashes);
            Check.Equal("AMD Radeon RX 7800 XT", Named<TextBlock>(main, "GpuName").Text, "card");
            Check.Contains("stopped responding 10 times", Named<TextBlock>(main, "Headline").Text, "headline");
            Check.Equal("Apply 3 fixes", (string)Named<Button>(main, "ApplyButton").Content, "button counts the ticked fixes");
            Check.Equal(Visibility.Visible, Named<CheckBox>(main, "RestorePoint").Visibility, "restore point option");
            Draw(Root(main), "troubled", Width, Height, 1.5);
        }

        public static void AHealthyPcIsShown()
        {
            MainWindow main = Open(Sample.Healthy(), Symptoms.None);
            Check.Equal("No fixes needed", Named<TextBlock>(main, "FixTitle").Text, "fix panel");
            Check.Equal(Visibility.Collapsed, Named<Border>(main, "FixFooter").Visibility, "no button without fixes");
            Check.Equal(Visibility.Collapsed, Named<Border>(main, "ChartCard").Visibility, "no empty chart");
            Draw(Root(main), "healthy", Width, Height, 1);
        }

        public static void APcWithoutAmdIsShown()
        {
            ScanData data = new ScanData { Taken = Sample.Now };
            data.Gpus.Add(new GpuInfo { Name = "NVIDIA GeForce RTX 4090", PnpDeviceId = @"PCI\VEN_10DE\1" });
            MainWindow main = Open(data, Symptoms.Flashes);
            Check.Equal("No AMD graphics card found", Named<TextBlock>(main, "Headline").Text, "headline");
            Draw(Root(main), "no-amd", Width, Height, 1);
        }

        public static void TheSmallestWindowStillFits()
        {
            MainWindow main = Open(Sample.Troubled(), Symptoms.None);
            Draw(Root(main), "small", 900, 600, 1);
        }

        public static void ResultsAreShown()
        {
            MainWindow main = Open(Sample.Troubled(), Symptoms.None);
            List<FixResult> outcome = new List<FixResult>
            {
                FixResult.Of(FixIds.OverlayOff, FixState.Done, "Done. Restart the PC for it to take effect."),
                FixResult.Of(FixIds.ClearCache, FixState.Done, "Freed 3.2 GB. 2 items in use were left alone."),
                FixResult.Of(FixIds.RepairWindows, FixState.Failed, "The Windows image repair stopped with code 0x800F081F. Check your internet connection and try again.")
            };
            main.ShowOutcome(outcome, null, false);
            Check.Equal("Restart your PC to finish", Named<TextBlock>(main, "FixTitle").Text, "title");
            Draw(Root(main), "results", Width, Height, 1);
        }

        public static void ADeclinedPromptIsNotCalledSuccess()
        {
            MainWindow main = Open(Sample.Troubled(), Symptoms.None);
            main.ShowOutcome(new List<FixResult>(), "Administrator permission wasn't given, so no PC-wide settings were changed.", null);
            Check.Equal("Some fixes didn't work", Named<TextBlock>(main, "FixTitle").Text, "title");
        }

        public static void UndoChoicesAreShown()
        {
            EnsureTheme();
            BackupRecord record = BackupRecord.New(FixScope.Machine, Sample.Now.ToUniversalTime());
            record.FixIds.Add(FixIds.OverlayOff);
            record.FixIds.Add(FixIds.TimeoutReset);
            FrameworkElement content = UndoWindow.Build(new[] { record }, delegate { });
            Draw(new Border { Background = Ui.Brush("Page"), Child = content }, "undo", 480, 260, 1);
            Check.True(UndoWindow.NeedsRestart(record), "restart is mentioned");
        }
    }
}
