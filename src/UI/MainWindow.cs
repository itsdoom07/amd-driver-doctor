using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;
using AmdDriverDoctor.Reporting;
using AmdDriverDoctor.Scanning;
using Microsoft.Win32;

namespace AmdDriverDoctor.UI
{
    /// <summary>What the window needs from the rest of the app. Tests swap in fakes.</summary>
    internal sealed class AppServices
    {
        public Func<Action<int, int>, ScanData> Scan;
        public Func<List<BackupRecord>> History;
        public Func<List<string>, Action<string>, List<FixResult>> ApplyUser;
        public Func<List<string>, bool, Action<string>, RunReport> ApplyMachine;
        public Func<BackupRecord, Action<string>, RunReport> Undo;

        public static AppServices ForThisPc()
        {
            AppServices services = new AppServices();
            services.Scan = delegate(Action<int, int> progress)
            {
                return new Scanner(ScanSources.ForThisPc()).Scan(DateTime.Now, progress);
            };
            services.History = delegate
            {
                List<BackupRecord> all = AppFolders.UserBackups().List();
                all.AddRange(AppFolders.MachineBackups().List());
                all.Sort(delegate(BackupRecord a, BackupRecord b) { return string.CompareOrdinal(b.Id, a.Id); });
                return all;
            };
            services.ApplyUser = delegate(List<string> ids, Action<string> progress)
            {
                return UserEngine().Apply(ids, progress);
            };
            services.ApplyMachine = delegate(List<string> ids, bool restorePoint, Action<string> progress)
            {
                HelperRequest request = new HelperRequest { Run = Guid.NewGuid(), MakeRestorePoint = restorePoint };
                request.FixIds.AddRange(ids);
                return Administrator.Carry(request, progress);
            };
            services.Undo = delegate(BackupRecord record, Action<string> progress)
            {
                if (record.Scope == FixScope.Machine.ToString())
                    return Administrator.Carry(new HelperRequest { IsUndo = true, Run = Guid.NewGuid(), BackupId = record.Id }, progress);
                RunReport report = new RunReport { Finished = true };
                try
                {
                    report.Undo = UserEngine().Undo(record.Id);
                }
                catch (InvalidDataException error)
                {
                    report.Error = error.Message;
                }
                return report;
            };
            return services;
        }

        private static FixEngine UserEngine()
        {
            return new FixEngine(new WindowsRegistry(), AppFolders.UserBackups(), CacheLocations.ForCurrentUser(), null,
                delegate { return DateTime.UtcNow; });
        }
    }

    /// <summary>The app's main window.</summary>
    internal sealed class MainWindow
    {
        public readonly Window Window;

        private readonly AppServices services;
        private readonly TextBlock gpuName, driverLine, headline, summary, chartTitle, fixTitle, fixIntro, fixStep;
        private readonly Button saveButton, undoButton, scanButton, applyButton;
        private readonly CheckBox restorePoint;
        private readonly Panel chips, leadDetails, findings, fixList;
        private readonly FrameworkElement results, busy, chartCard, fixFooter;
        private readonly ContentControl chartHost;
        private readonly ProgressBar busyBar;

        /// <summary>Ticks the user changed by hand, kept when the advice changes.</summary>
        private readonly Dictionary<string, bool> choices = new Dictionary<string, bool>();
        private readonly List<CheckBox> fixBoxes = new List<CheckBox>();

        private ScanData data;
        private Diagnosis diagnosis;
        private List<BackupRecord> history = new List<BackupRecord>();
        private Symptoms symptoms = Symptoms.None;
        private bool working;
        /// <summary>True while settings are being changed, when closing would hide the outcome.</summary>
        private bool changing;

        public MainWindow(AppServices services)
        {
            this.services = services;
            Window = Ui.LoadXaml<Window>("MainWindow.xaml");
            Ui.UseDarkTitleBar(Window);
            SetIcon();

            gpuName = Find<TextBlock>("GpuName");
            driverLine = Find<TextBlock>("DriverLine");
            headline = Find<TextBlock>("Headline");
            summary = Find<TextBlock>("Summary");
            chartTitle = Find<TextBlock>("ChartTitle");
            fixTitle = Find<TextBlock>("FixTitle");
            fixIntro = Find<TextBlock>("FixIntro");
            fixStep = Find<TextBlock>("FixStep");
            saveButton = Find<Button>("SaveButton");
            undoButton = Find<Button>("UndoButton");
            scanButton = Find<Button>("ScanButton");
            applyButton = Find<Button>("ApplyButton");
            restorePoint = Find<CheckBox>("RestorePoint");
            chips = Find<Panel>("SymptomChips");
            leadDetails = Find<Panel>("LeadDetails");
            findings = Find<Panel>("Findings");
            fixList = Find<Panel>("FixList");
            results = Find<FrameworkElement>("Results");
            busy = Find<FrameworkElement>("Busy");
            chartCard = Find<FrameworkElement>("ChartCard");
            fixFooter = Find<FrameworkElement>("FixFooter");
            chartHost = Find<ContentControl>("ChartHost");
            busyBar = Find<ProgressBar>("BusyBar");

            AddChip("Screen flashes", Symptoms.Flashes);
            AddChip("Black screens", Symptoms.BlackScreens);
            AddChip("Game crashes", Symptoms.Crashes);
            AddChip("Stutter", Symptoms.Stutter);

            scanButton.Click += delegate { StartScan(); };
            saveButton.Click += delegate { SaveReport(); };
            undoButton.Click += delegate { ShowUndo(); };
            applyButton.Click += delegate { ApplySelected(); };
            Window.Closing += delegate(object sender, CancelEventArgs args)
            {
                // Closing now would leave the administrator step running with nobody to report to.
                if (!changing) return;
                args.Cancel = true;
                fixStep.Text = "Please wait until this finishes. You can close the app right after.";
            };
        }

        private T Find<T>(string name) where T : class
        {
            T element = Window.FindName(name) as T;
            if (element == null) throw new InvalidOperationException("The window has no " + name + ".");
            return element;
        }

        private void SetIcon()
        {
            using (Stream stream = typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico"))
            {
                if (stream == null) return;
                Window.Icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
        }

        private void AddChip(string text, Symptoms symptom)
        {
            ToggleButton chip = new ToggleButton { Content = text, Style = Ui.Style("Chip") };
            RoutedEventHandler changed = delegate
            {
                symptoms = chip.IsChecked == true ? symptoms | symptom : symptoms & ~symptom;
                if (data != null) Refresh();
            };
            chip.Checked += changed;
            chip.Unchecked += changed;
            chips.Children.Add(chip);
        }

        // ---- Scanning ----

        public async void StartScan()
        {
            if (working) return;
            busyBar.Value = 0;
            results.Visibility = Visibility.Collapsed;
            busy.Visibility = Visibility.Visible;
            if (data == null)
            {
                gpuName.Text = "AMD Driver Doctor";
                driverLine.Text = "Looking for your graphics card";
            }
            SetWorking(true);
            try
            {
                Action<int, int> progress = delegate(int done, int total)
                {
                    Window.Dispatcher.BeginInvoke(new Action(delegate { busyBar.Value = Math.Max(busyBar.Value, (double)done / total); }));
                };
                ScanData scanned = await Task.Run(delegate { return services.Scan(progress); });
                history = await Task.Run(delegate { return services.History(); });
                Show(scanned);
            }
            finally
            {
                SetWorking(false);
                busy.Visibility = Visibility.Collapsed;
                results.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Shows a finished scan.</summary>
        public void Show(ScanData scanned)
        {
            data = scanned;
            choices.Clear();
            Refresh();
        }

        internal void SetSymptoms(Symptoms seen)
        {
            symptoms = seen;
            Symptoms[] order = { Symptoms.Flashes, Symptoms.BlackScreens, Symptoms.Crashes, Symptoms.Stutter };
            for (int i = 0; i < order.Length; i++) ((ToggleButton)chips.Children[i]).IsChecked = (seen & order[i]) != 0;
        }

        private void Refresh()
        {
            diagnosis = Analyzer.Analyze(data, symptoms, history);

            GpuInfo gpu = data.PrimaryAmd;
            gpuName.Text = gpu == null ? "No AMD graphics card" : gpu.Name;
            driverLine.Text = gpu == null ? "AMD Driver Doctor" : DriverText(gpu);
            headline.Text = diagnosis.Headline;
            summary.Text = diagnosis.Summary;

            bool showChart = diagnosis.Incidents.Count > 0;
            chartCard.Visibility = showChart ? Visibility.Visible : Visibility.Collapsed;
            chartTitle.Text = "Graphics faults per day, last " + data.WindowDays + " days";
            chartHost.Content = showChart ? new FaultChart(data, diagnosis.Incidents) : null;

            ShowFindings();
            ShowPlan();
            UpdateButtons();
        }

        private static string DriverText(GpuInfo gpu)
        {
            List<string> parts = new List<string>();
            if (!string.IsNullOrEmpty(gpu.AdrenalinVersion)) parts.Add("Adrenalin " + gpu.AdrenalinVersion);
            if (!string.IsNullOrEmpty(gpu.DriverVersion)) parts.Add("Driver " + gpu.DriverVersion);
            if (gpu.DriverDate.HasValue) parts.Add("Released " + Text.FullDay(gpu.DriverDate.Value));
            return string.Join("   ", parts.ToArray());
        }

        // ---- Findings ----

        private void ShowFindings()
        {
            findings.Children.Clear();
            leadDetails.Children.Clear();
            if (diagnosis.Lead != null) AddDetails(leadDetails, diagnosis.Lead);
            List<Finding> good = new List<Finding>();
            foreach (Finding finding in diagnosis.Findings)
            {
                if (finding == diagnosis.Lead) continue;
                if (finding.Severity == Severity.Good) good.Add(finding);
                else findings.Children.Add(Card(finding));
            }
            foreach (Finding finding in good) findings.Children.Add(GoodLine(finding));

            if (data.Gaps.Count > 0)
            {
                List<string> areas = new List<string>();
                foreach (ScanGap gap in data.Gaps) areas.Add(gap.Area.ToLowerInvariant());
                TextBlock note = Ui.Words("Couldn't check: " + Text.List(areas) + ".", 13, "InkSoft");
                note.Margin = new Thickness(0, 16, 0, 0);
                findings.Children.Add(note);
            }
        }

        private UIElement Card(Finding finding)
        {
            StackPanel words = new StackPanel();
            words.Children.Add(Ui.Title(finding.Title, 15));
            TextBlock detail = Ui.Words(finding.Detail, 13, "InkSoft");
            detail.LineHeight = 20;
            detail.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(detail);

            AddDetails(words, finding);

            Grid row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            TextBlock icon = Ui.Icon(finding.Severity);
            icon.Margin = new Thickness(0, 3, 0, 0);
            icon.ToolTip = ReportWriter.LevelName(finding.Severity);
            AutomationProperties.SetName(icon, ReportWriter.LevelName(finding.Severity));
            row.Children.Add(icon);
            Grid.SetColumn(words, 1);
            row.Children.Add(words);

            Border card = new Border();
            card.BorderBrush = Ui.Brush("Line");
            card.BorderThickness = new Thickness(0, 0, 0, 1);
            card.Padding = new Thickness(0, 18, 0, 18);
            card.Child = row;
            return card;
        }

        /// <summary>Adds the evidence and links of a finding.</summary>
        private void AddDetails(Panel words, Finding finding)
        {
            if (finding.Evidence.Count > 0)
            {
                TextBlock evidence = Ui.Words(string.Join("\n", finding.Evidence.ToArray()), 13, "Ink");
                evidence.LineHeight = 20;
                evidence.Margin = new Thickness(0, 8, 0, 0);
                words.Children.Add(evidence);
            }
            if (finding.Links.Count > 0)
            {
                WrapPanel links = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                foreach (GuideLink link in finding.Links)
                {
                    GuideLink target = link;
                    Button button = Ui.Button(link.Label, "LinkButton", delegate { Open(target); });
                    button.Margin = new Thickness(0, 0, 20, 0);
                    links.Children.Add(button);
                }
                words.Children.Add(links);
            }
        }

        private static UIElement GoodLine(Finding finding)
        {
            Grid row = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Ui.Named(Ui.Icon(Severity.Good), ReportWriter.LevelName(Severity.Good)));
            StackPanel words = new StackPanel();
            words.Children.Add(Ui.Words(finding.Title, 14, "Ink"));
            words.Children.Add(Ui.Words(finding.Detail, 13, "InkSoft"));
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            return row;
        }

        private void Open(GuideLink link)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(link.Target) { UseShellExecute = true }))
                {
                }
            }
            catch (Win32Exception error)
            {
                Tell("Windows couldn't open that. " + error.Message);
            }
        }

        // ---- Fixes ----

        private void ShowPlan()
        {
            fixList.Children.Clear();
            fixBoxes.Clear();
            if (diagnosis.Plan.Count == 0)
            {
                fixTitle.Text = "No fixes needed";
                fixIntro.Text = data.PrimaryAmd == null
                    ? "Fixes appear here on PCs with AMD graphics."
                    : "If you notice a problem, choose it on the left and the app will suggest what to try.";
                return;
            }

            fixTitle.Text = "Choose your fixes";
            fixIntro.Text = "Recommended ones are ticked. Settings are backed up first, so you can undo them.";
            bool optionalHeading = false;
            foreach (PlannedFix planned in diagnosis.Plan)
            {
                if (!planned.Recommended && !optionalHeading)
                {
                    optionalHeading = true;
                    TextBlock heading = Ui.Title("Optional", 13);
                    heading.Margin = new Thickness(0, 18, 0, 0);
                    heading.Foreground = Ui.Brush("InkSoft");
                    fixList.Children.Add(heading);
                }
                fixList.Children.Add(FixItem(planned));
            }
        }

        private UIElement FixItem(PlannedFix planned)
        {
            Fix fix = planned.Fix;
            StackPanel words = new StackPanel();
            words.Children.Add(Ui.Title(fix.Title, 14));
            TextBlock what = Ui.Words(fix.What, 13, "InkSoft");
            what.LineHeight = 19;
            what.Margin = new Thickness(0, 3, 0, 0);
            words.Children.Add(what);

            TextBlock why = Ui.Words("Why: " + string.Join(" ", planned.Reasons.ToArray()), 13, "Ink");
            why.LineHeight = 19;
            why.Margin = new Thickness(0, 6, 0, 0);
            words.Children.Add(why);

            // The downside appears at the moment of choosing, and doesn't crowd the list before that.
            TextBlock note = Ui.Words("Good to know: " + fix.Note, 13, "InkSoft");
            note.LineHeight = 19;
            note.Margin = new Thickness(0, 6, 0, 0);
            words.Children.Add(note);

            List<string> tags = new List<string>();
            if (fix.Scope == FixScope.Machine) tags.Add("Asks for administrator");
            if (fix.NeedsRestart) tags.Add("Needs a restart");
            if (tags.Count > 0)
            {
                TextBlock tagLine = Ui.Words(string.Join("   ", tags.ToArray()), 12, "InkSoft");
                tagLine.Margin = new Thickness(0, 6, 0, 0);
                words.Children.Add(tagLine);
            }

            CheckBox box = new CheckBox { Content = words, Style = Ui.Style("Tick"), Margin = new Thickness(0, 16, 0, 0), Tag = fix };
            AutomationProperties.SetName(box, fix.Title);
            AutomationProperties.SetAutomationId(box, "fix-" + fix.Id);
            bool chosen;
            box.IsChecked = choices.TryGetValue(fix.Id, out chosen) ? chosen : planned.Recommended;
            note.Visibility = box.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            RoutedEventHandler changed = delegate
            {
                bool on = box.IsChecked == true;
                choices[fix.Id] = on;
                note.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                UpdateButtons();
            };
            box.Checked += changed;
            box.Unchecked += changed;
            fixBoxes.Add(box);
            return box;
        }

        private List<Fix> Selected()
        {
            List<Fix> fixes = new List<Fix>();
            foreach (CheckBox box in fixBoxes)
            {
                if (box.IsChecked == true) fixes.Add((Fix)box.Tag);
            }
            return fixes;
        }

        private void UpdateButtons()
        {
            List<Fix> selected = Selected();
            bool machine = false;
            foreach (Fix fix in selected) machine |= fix.Scope == FixScope.Machine;
            applyButton.Content = selected.Count == 0 ? "Choose a fix to apply" : "Apply " + Text.Count(selected.Count, "fix", "fixes");
            applyButton.IsEnabled = !working && selected.Count > 0;
            fixFooter.Visibility = fixBoxes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            restorePoint.Visibility = machine ? Visibility.Visible : Visibility.Collapsed;
            restorePoint.IsEnabled = !working;
            scanButton.IsEnabled = !working;
            saveButton.IsEnabled = !working && data != null;
            undoButton.IsEnabled = !working && CanUndoAny();
            chips.IsEnabled = !working;
            foreach (CheckBox box in fixBoxes) box.IsEnabled = !working;
        }

        private bool CanUndoAny()
        {
            foreach (BackupRecord record in history)
            {
                if (!record.Undone) return true;
            }
            return false;
        }

        private void SetWorking(bool on)
        {
            working = on;
            UpdateButtons();
        }

        private async void ApplySelected()
        {
            if (working) return;
            List<string> machine = new List<string>();
            List<string> user = new List<string>();
            foreach (Fix fix in Selected()) (fix.Scope == FixScope.Machine ? machine : user).Add(fix.Id);
            if (machine.Count + user.Count == 0) return;
            bool makeRestorePoint = restorePoint.IsChecked == true && machine.Count > 0;

            changing = true;
            SetWorking(true);
            fixStep.Visibility = Visibility.Visible;
            fixStep.Text = machine.Count > 0 ? "Waiting for administrator permission" : "Applying fixes";
            Action<string> progress = ShowStep;
            List<FixResult> outcome = new List<FixResult>();
            string error = null;
            bool? restorePointMade = null;
            try
            {
                if (machine.Count > 0)
                {
                    RunReport report = await Task.Run(delegate { return services.ApplyMachine(machine, makeRestorePoint, progress); });
                    if (report.Results != null) outcome.AddRange(report.Results);
                    error = report.Error;
                    restorePointMade = report.RestorePointMade;
                }
                if (user.Count > 0)
                    outcome.AddRange(await Task.Run(delegate { return services.ApplyUser(user, progress); }));

                changing = false;
                ShowStep("Checking the result");
                data = await Task.Run(delegate { return services.Scan(delegate { }); });
                history = await Task.Run(delegate { return services.History(); });
            }
            finally
            {
                changing = false;
                SetWorking(false);
                fixStep.Visibility = Visibility.Collapsed;
            }
            choices.Clear();
            Refresh();
            ShowOutcome(outcome, error, restorePointMade);
        }

        private void ShowStep(string step)
        {
            Window.Dispatcher.BeginInvoke(new Action(delegate { if (working) fixStep.Text = step; }));
        }

        /// <summary>Puts the results above the list of remaining fixes.</summary>
        internal void ShowOutcome(List<FixResult> outcome, string error, bool? restorePointMade)
        {
            StackPanel panel = new StackPanel();
            bool restart = false;
            int failed = 0;
            foreach (FixResult result in outcome)
            {
                Fix fix = FixCatalog.Find(result.FixId);
                if (fix == null) continue;
                if (result.State == FixState.Failed) failed++;
                restart |= result.State == FixState.Done && fix.NeedsRestart;
                string message = result.Message;
                if (result.State == FixState.Done && fix.NeedsRestart) message = "Done.";
                panel.Children.Add(OutcomeLine(result.State == FixState.Failed ? Severity.Problem : Severity.Good, fix.Title, message));
            }
            if (error != null) panel.Children.Add(OutcomeLine(Severity.Warning, "Not everything was applied", error));
            if (restorePointMade == false)
                panel.Children.Add(OutcomeLine(Severity.Info, "No restore point was made",
                    "Windows allows one a day and needs System Protection to be on. Your settings were still backed up by this app."));

            fixTitle.Text = restart ? "Restart your PC to finish" : failed > 0 || error != null ? "Some fixes didn't work" : "Fixes applied";
            fixIntro.Text = restart
                ? "The changes take effect after a restart. Use the PC as usual for a few days, then scan again."
                : "Use the PC as usual for a few days, then scan again to see if it helped.";

            Border box = new Border { Background = Ui.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 2, 14, 14), Child = panel };
            fixList.Children.Insert(0, box);
        }

        private static UIElement OutcomeLine(Severity severity, string title, string message)
        {
            Grid row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Ui.Named(Ui.Icon(severity), ReportWriter.LevelName(severity)));
            StackPanel words = new StackPanel();
            words.Children.Add(Ui.Title(title, 13));
            words.Children.Add(Ui.Words(message, 13, "InkSoft"));
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            return row;
        }

        // ---- Report and undo ----

        private void SaveReport()
        {
            SaveFileDialog dialog = new SaveFileDialog();
            dialog.FileName = "AMD Driver Doctor report.txt";
            dialog.Filter = "Text file (*.txt)|*.txt";
            if (dialog.ShowDialog(Window) != true) return;
            try
            {
                File.WriteAllText(dialog.FileName, ReportWriter.Write(data, diagnosis, AppInfo.Version), new UTF8Encoding(true));
            }
            catch (IOException error)
            {
                Tell("The report couldn't be saved. " + error.Message);
            }
            catch (UnauthorizedAccessException error)
            {
                Tell("The report couldn't be saved. " + error.Message);
            }
        }

        private async void ShowUndo()
        {
            if (working) return;
            BackupRecord record = UndoWindow.Choose(Window, history);
            if (record == null) return;

            changing = true;
            SetWorking(true);
            fixStep.Visibility = Visibility.Visible;
            fixStep.Text = "Putting your settings back";
            RunReport report;
            try
            {
                Action<string> progress = ShowStep;
                report = await Task.Run(delegate { return services.Undo(record, progress); });
                changing = false;
                data = await Task.Run(delegate { return services.Scan(delegate { }); });
                history = await Task.Run(delegate { return services.History(); });
            }
            finally
            {
                changing = false;
                SetWorking(false);
                fixStep.Visibility = Visibility.Collapsed;
            }
            choices.Clear();
            Refresh();
            ShowUndoOutcome(report, UndoWindow.NeedsRestart(record));
        }

        internal void ShowUndoOutcome(RunReport report, bool needsRestart)
        {
            bool worked = report.Error == null && report.Undo != null && report.Undo.Errors.Count == 0;
            StackPanel panel = new StackPanel();
            if (!worked)
            {
                string reason = report.Error ?? (report.Undo == null ? "The app didn't get an answer." : string.Join(" ", report.Undo.Errors.ToArray()));
                panel.Children.Add(OutcomeLine(Severity.Problem, "Your settings weren't all put back", reason));
            }
            else
            {
                panel.Children.Add(OutcomeLine(Severity.Good, Text.Count(report.Undo.Restored, "setting") + " put back",
                    needsRestart ? "Restart the PC for it to take effect." : "You don't need to restart."));
                if (report.Undo.LeftAlone != null && report.Undo.LeftAlone.Count > 0)
                    panel.Children.Add(OutcomeLine(Severity.Info, "Left alone: " + Text.List(report.Undo.LeftAlone),
                        "Something else changed this after the fix, so the newer value was kept."));
            }
            fixTitle.Text = worked ? "Fixes undone" : "Undo didn't finish";
            fixIntro.Text = "";
            fixList.Children.Insert(0, new Border
            {
                Background = Ui.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 2, 14, 14), Child = panel
            });
        }

        private void Tell(string message)
        {
            MessageBox.Show(Window, message, "AMD Driver Doctor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
