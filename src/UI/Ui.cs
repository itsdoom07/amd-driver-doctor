using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using AmdDriverDoctor.Analysis;

namespace AmdDriverDoctor.UI
{
    /// <summary>Small building blocks shared by the windows.</summary>
    internal static class Ui
    {
        private const string IconFont = "Segoe MDL2 Assets";

        public static T LoadXaml<T>(string name) where T : class
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidOperationException("The app is missing its " + name + " file.");
                return (T)XamlReader.Load(stream);
            }
        }

        /// <summary>Adds the colours and control styles once per process.</summary>
        public static void LoadTheme(Application application)
        {
            application.Resources.MergedDictionaries.Add(LoadXaml<ResourceDictionary>("Theme.xaml"));
        }

        public static Brush Brush(string key)
        {
            return (Brush)Application.Current.FindResource(key);
        }

        public static Style Style(string key)
        {
            return (Style)Application.Current.FindResource(key);
        }

        public static TextBlock Words(string text, double size, string brush)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = size;
            block.Foreground = Brush(brush);
            block.TextWrapping = TextWrapping.Wrap;
            return block;
        }

        public static TextBlock Title(string text, double size)
        {
            TextBlock block = Words(text, size, "Ink");
            block.FontWeight = FontWeights.SemiBold;
            return block;
        }

        public static TextBlock Icon(Severity severity)
        {
            TextBlock icon = new TextBlock();
            icon.FontFamily = new FontFamily(IconFont);
            icon.FontSize = 16;
            icon.Text = Glyph(severity);
            icon.Foreground = Brush(BrushName(severity));
            icon.VerticalAlignment = VerticalAlignment.Top;
            return icon;
        }

        public static string Glyph(Severity severity)
        {
            switch (severity)
            {
                case Severity.Problem: return "\uE783";
                case Severity.Warning: return "\uE7BA";
                case Severity.Suggestion: return "\uE82F";
                case Severity.Info: return "\uE946";
                default: return "\uE73E";
            }
        }

        public static string BrushName(Severity severity)
        {
            switch (severity)
            {
                case Severity.Problem: return "Problem";
                case Severity.Warning: return "Warning";
                case Severity.Suggestion: return "Link";
                case Severity.Info: return "Note";
                default: return "Good";
            }
        }

        public static Button Button(string text, string style, RoutedEventHandler onClick)
        {
            Button button = new Button();
            button.Content = text;
            button.Style = Style(style);
            button.Click += onClick;
            return button;
        }

        public static T Named<T>(T element, string automationName) where T : DependencyObject
        {
            AutomationProperties.SetName(element, automationName);
            return element;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        /// <summary>Asks Windows for a dark title bar. Older versions ignore it.</summary>
        public static void UseDarkTitleBar(Window window)
        {
            const int UseImmersiveDarkMode = 20;
            window.SourceInitialized += delegate
            {
                int on = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, UseImmersiveDarkMode, ref on, sizeof(int));
            };
        }
    }
}
