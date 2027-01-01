using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.UI
{
    /// <summary>
    /// Incidents per day, with a marker under each day the driver changed, so a pattern that
    /// starts with a driver is visible at a glance.
    /// </summary>
    internal sealed class FaultChart : Canvas
    {
        private const double LeftGutter = 22;
        private const double TopGutter = 6;
        private const double BottomGutter = 40;
        private const double MaxBarWidth = 24;
        private const double Gap = 2;
        private const double MarkerSize = 9;

        private readonly ScanData data;
        private readonly int[] perDay;
        private readonly List<Incident>[] incidentsPerDay;
        private readonly DateTime firstDay;

        public FaultChart(ScanData data, IList<Incident> incidents)
        {
            this.data = data;
            firstDay = data.WindowStart.Date;
            int days = (int)(data.Taken.Date - firstDay).TotalDays + 1;
            perDay = new int[days];
            incidentsPerDay = new List<Incident>[days];
            for (int i = 0; i < days; i++) incidentsPerDay[i] = new List<Incident>();
            foreach (Incident incident in incidents)
            {
                int day = DayIndex(incident.Start);
                if (day < 0 || day >= days) continue;
                perDay[day]++;
                incidentsPerDay[day].Add(incident);
            }
            ClipToBounds = true;
            SizeChanged += delegate { Draw(); };
            AutomationProperties.SetName(this, Describe(incidents.Count));
        }

        private string Describe(int total)
        {
            return Text.Count(total, "graphics fault") + " in the last " + data.WindowDays + " days. " +
                   Text.Count(Changes().Count, "driver change") + ".";
        }

        private int DayIndex(DateTime time)
        {
            return (int)(time.Date - firstDay).TotalDays;
        }

        private List<DriverChange> Changes()
        {
            List<DriverChange> changes = new List<DriverChange>();
            foreach (DriverChange change in data.DriverChanges)
            {
                if (change.Time >= firstDay && !change.IsBasicDriver) changes.Add(change);
            }
            return changes;
        }

        private void Draw()
        {
            Children.Clear();
            double plotWidth = ActualWidth - LeftGutter;
            double plotHeight = ActualHeight - TopGutter - BottomGutter;
            if (plotWidth < 60 || plotHeight < 20) return;

            int highest = 1;
            foreach (int count in perDay) highest = Math.Max(highest, count);
            int top = NiceTop(highest);
            double baseline = TopGutter + plotHeight;
            double slot = plotWidth / perDay.Length;
            double barWidth = Math.Max(2, Math.Min(MaxBarWidth, slot - Gap));

            int step = top <= 4 ? 1 : top / 4;
            for (int value = step; value <= top; value += step)
            {
                double y = Math.Round(baseline - plotHeight * value / top);
                AddLine(LeftGutter, y, ActualWidth, "Line");
                if (value == top || (top % 2 == 0 && value == top / 2)) AddLabel(value.ToString(), 0, y - 8, LeftGutter - 8, TextAlignment.Right);
            }

            for (int day = 0; day < perDay.Length; day++)
            {
                if (perDay[day] == 0) continue;
                double x = LeftGutter + day * slot + (slot - barWidth) / 2;
                AddBar(day, x, barWidth, plotHeight * perDay[day] / top, baseline);
            }
            AddLine(LeftGutter, baseline, ActualWidth, "Axis");

            foreach (DriverChange change in Changes())
            {
                double center = LeftGutter + (DayIndex(change.Time) + 0.5) * slot;
                AddMarker(change, center, baseline + 9);
            }

            AddLabel(Text.Day(firstDay), LeftGutter, baseline + 20, 80, TextAlignment.Left);
            AddLabel("Today", ActualWidth - 80, baseline + 20, 80, TextAlignment.Right);
            AddLegend(baseline + 20);
        }

        private void AddLegend(double y)
        {
            if (Changes().Count == 0) return;
            StackPanel legend = new StackPanel { Orientation = Orientation.Horizontal };
            legend.Children.Add(new Border { Child = Diamond(), Width = MarkerSize, Height = MarkerSize, Margin = new Thickness(0, 2, 7, 0) });
            legend.Children.Add(Ui.Words("Driver changed", 12, "InkSoft"));
            legend.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(legend, LeftGutter + (ActualWidth - LeftGutter - legend.DesiredSize.Width) / 2);
            SetTop(legend, y);
            Children.Add(legend);
        }

        private void AddBar(int day, double x, double width, double height, double baseline)
        {
            double radius = Math.Min(4, width / 2);
            Border bar = new Border();
            bar.Width = width;
            bar.Height = Math.Max(3, height);
            bar.Background = Ui.Brush("Fault");
            bar.CornerRadius = new CornerRadius(radius, radius, 0, 0);
            bar.VerticalAlignment = VerticalAlignment.Bottom;

            // The whole column reacts, because the bars themselves are thin.
            Border hit = new Border();
            hit.Width = width + Gap;
            hit.Height = baseline - TopGutter;
            hit.Background = Brushes.Transparent;
            hit.Child = bar;
            string count = Text.Count(perDay[day], "graphics fault");
            string date = Text.FullDay(firstDay.AddDays(day));
            AddTip(hit, count, date + "\n" + Kinds(incidentsPerDay[day]),
                delegate(bool on) { bar.Background = Ui.Brush(on ? "FaultHover" : "Fault"); });
            AutomationProperties.SetName(hit, date + ", " + count);
            SetLeft(hit, x - Gap / 2);
            SetTop(hit, TopGutter);
            Children.Add(hit);
        }

        private void AddMarker(DriverChange change, double center, double y)
        {
            Border hit = new Border { Width = 24, Height = 18, Background = Brushes.Transparent, Child = Diamond() };
            AddTip(hit, "Driver changed", Text.FullDay(change.Time) + "\n" + change.Version, null);
            AutomationProperties.SetName(hit, Text.FullDay(change.Time) + ", driver changed to " + change.Version);
            SetLeft(hit, center - hit.Width / 2);
            SetTop(hit, y - hit.Height / 2);
            Children.Add(hit);
        }

        private static Polygon Diamond()
        {
            Polygon diamond = new Polygon();
            double half = MarkerSize / 2;
            diamond.Points = new PointCollection
            {
                new Point(half, 0), new Point(MarkerSize, half), new Point(half, MarkerSize), new Point(0, half)
            };
            diamond.Fill = Ui.Brush("Ink");
            diamond.Width = MarkerSize;
            diamond.Height = MarkerSize;
            diamond.HorizontalAlignment = HorizontalAlignment.Center;
            diamond.VerticalAlignment = VerticalAlignment.Center;
            return diamond;
        }

        private static void AddTip(FrameworkElement element, string strong, string soft, Action<bool> highlight)
        {
            StackPanel words = new StackPanel();
            words.Children.Add(Ui.Title(strong, 13));
            words.Children.Add(Ui.Words(soft, 12, "InkSoft"));
            ToolTip tip = new ToolTip { Content = words, PlacementTarget = element };
            element.ToolTip = tip;
            ToolTipService.SetInitialShowDelay(element, 0);
            ToolTipService.SetShowDuration(element, 60000);

            // Keyboard users get the same details as mouse users.
            element.Focusable = true;
            element.FocusVisualStyle = Ui.Style("FocusRing");
            element.GotKeyboardFocus += delegate { tip.IsOpen = true; if (highlight != null) highlight(true); };
            element.LostKeyboardFocus += delegate { tip.IsOpen = false; if (highlight != null) highlight(false); };
            element.MouseEnter += delegate(object sender, MouseEventArgs args) { if (highlight != null) highlight(true); };
            element.MouseLeave += delegate(object sender, MouseEventArgs args) { if (highlight != null) highlight(false); };
            KeyboardNavigation.SetIsTabStop(element, true);
        }

        private static string Kinds(List<Incident> incidents)
        {
            List<string> lines = new List<string>();
            foreach (FaultKind kind in new[] { FaultKind.Hang, FaultKind.BlackScreen, FaultKind.Internal })
            {
                int count = 0;
                foreach (Incident incident in incidents)
                {
                    if (incident.Kind == kind) count++;
                }
                if (count > 0) lines.Add(FaultCodes.Describe(kind) + (count > 1 ? " x" + count : ""));
            }
            return string.Join("\n", lines.ToArray());
        }

        private static int NiceTop(int highest)
        {
            if (highest <= 4) return highest;
            return (highest + 3) / 4 * 4;
        }

        private void AddLine(double from, double y, double to, string brush)
        {
            Rectangle line = new Rectangle { Width = Math.Max(0, to - from), Height = 1, Fill = Ui.Brush(brush), IsHitTestVisible = false };
            SetLeft(line, from);
            SetTop(line, y);
            Children.Add(line);
        }

        private void AddLabel(string text, double x, double y, double width, TextAlignment alignment)
        {
            TextBlock label = Ui.Words(text, 12, "InkSoft");
            label.Width = width;
            label.TextAlignment = alignment;
            label.TextWrapping = TextWrapping.NoWrap;
            label.IsHitTestVisible = false;
            SetLeft(label, x);
            SetTop(label, y);
            Children.Add(label);
        }
    }
}
