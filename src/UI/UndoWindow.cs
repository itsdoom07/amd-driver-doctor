using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;

namespace AmdDriverDoctor.UI
{
    /// <summary>Lists earlier runs of fixes and lets the user pick one to undo.</summary>
    internal static class UndoWindow
    {
        /// <summary>Returns the chosen backup, or null when the user closed the window.</summary>
        public static BackupRecord Choose(Window owner, IList<BackupRecord> history)
        {
            BackupRecord chosen = null;
            Window window = new Window();
            window.Title = "Undo fixes";
            window.Owner = owner;
            window.Width = 480;
            window.MaxHeight = 560;
            window.SizeToContent = SizeToContent.Height;
            window.ResizeMode = ResizeMode.NoResize;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Background = Ui.Brush("Page");
            window.Foreground = Ui.Brush("Ink");
            window.FontFamily = owner.FontFamily;
            window.UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            Ui.UseDarkTitleBar(window);
            window.Content = Build(history, delegate(BackupRecord record)
            {
                chosen = record;
                window.DialogResult = true;
            });
            window.PreviewKeyDown += delegate(object sender, System.Windows.Input.KeyEventArgs args)
            {
                if (args.Key == System.Windows.Input.Key.Escape) window.Close();
            };
            window.ShowDialog();
            return chosen;
        }

        internal static FrameworkElement Build(IList<BackupRecord> history, System.Action<BackupRecord> onPick)
        {
            StackPanel list = new StackPanel { Margin = new Thickness(24, 20, 24, 24) };
            list.Children.Add(Ui.Title("Which changes do you want to undo?", 17));
            TextBlock intro = Ui.Words("Each entry puts settings back to how they were before that run. Cleared caches aren't listed, because they rebuild by themselves.", 13, "InkSoft");
            intro.LineHeight = 19;
            intro.Margin = new Thickness(0, 4, 0, 6);
            list.Children.Add(intro);

            foreach (BackupRecord record in history)
            {
                if (record.Undone) continue;
                BackupRecord current = record;
                Grid row = new Grid { Margin = new Thickness(0, 14, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel words = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
                string when = Text.DayAndTime(record.CreatedLocal());
                words.Children.Add(Ui.Title(when, 14));
                words.Children.Add(Ui.Words(Names(record), 13, "InkSoft"));
                row.Children.Add(words);

                Button undo = Ui.Button("Undo", "QuietButton", delegate { onPick(current); });
                undo.VerticalAlignment = VerticalAlignment.Top;
                AutomationProperties.SetName(undo, "Undo changes from " + when);
                Grid.SetColumn(undo, 1);
                row.Children.Add(undo);
                list.Children.Add(row);
            }

            return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        }

        internal static bool NeedsRestart(BackupRecord record)
        {
            foreach (string id in record.FixIds)
            {
                Fix fix = FixCatalog.Find(id);
                if (fix != null && fix.NeedsRestart) return true;
            }
            return false;
        }

        private static string Names(BackupRecord record)
        {
            List<string> names = new List<string>();
            foreach (string id in record.FixIds)
            {
                Fix fix = FixCatalog.Find(id);
                names.Add(fix == null ? id : fix.Title);
            }
            return string.Join("\n", names.ToArray());
        }
    }
}
