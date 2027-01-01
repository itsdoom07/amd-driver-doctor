using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace AmdDriverDoctor.Core
{
    /// <summary>Wording helpers. The app's text is English, so dates use one fixed culture.</summary>
    public static class Text
    {
        private static readonly CultureInfo Fixed = CultureInfo.InvariantCulture;

        public static string Count(int number, string singular)
        {
            return Count(number, singular, singular + "s");
        }

        public static string Count(int number, string singular, string plural)
        {
            return number.ToString("N0", Fixed) + " " + (number == 1 ? singular : plural);
        }

        public static string Times(int number)
        {
            if (number == 1) return "once";
            if (number == 2) return "twice";
            return number.ToString("N0", Fixed) + " times";
        }

        public static string Size(long bytes)
        {
            if (bytes < 1024L) return Count((int)Math.Max(0, bytes), "byte");
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("0", Fixed) + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024.0 * 1024.0)).ToString("0", Fixed) + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0", Fixed) + " GB";
        }

        public static string Day(DateTime time)
        {
            return time.ToString("MMM d", Fixed);
        }

        public static string FullDay(DateTime time)
        {
            return time.ToString("MMM d, yyyy", Fixed);
        }

        public static string DayAndTime(DateTime time)
        {
            return time.ToString("MMM d, HH:mm", Fixed);
        }

        /// <summary>Joins as "a", "a and b" or "a, b and c".</summary>
        public static string List(IList<string> items)
        {
            if (items == null || items.Count == 0) return "";
            if (items.Count == 1) return items[0];
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) text.Append(i == items.Count - 1 ? " and " : ", ");
                text.Append(items[i]);
            }
            return text.ToString();
        }
    }

    /// <summary>Compares dotted version numbers. Anything unreadable compares as unknown.</summary>
    public static class VersionText
    {
        public static int? Compare(string left, string right)
        {
            Version a, b;
            if (!Version.TryParse(Clean(left), out a) || !Version.TryParse(Clean(right), out b)) return null;
            return a.CompareTo(b);
        }

        private static string Clean(string text)
        {
            return text == null ? "" : text.Trim();
        }
    }

    /// <summary>Turns registry values into text for the backup file, and back.</summary>
    public static class RegValueText
    {
        public static string Encode(RegValue value)
        {
            switch (value.Kind)
            {
                case RegistryValueKind.DWord:
                    return ((int)value.Data).ToString(CultureInfo.InvariantCulture);
                case RegistryValueKind.QWord:
                    return ((long)value.Data).ToString(CultureInfo.InvariantCulture);
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString:
                    return (string)value.Data;
                case RegistryValueKind.Binary:
                    return Convert.ToBase64String((byte[])value.Data);
                case RegistryValueKind.MultiString:
                    List<string> parts = new List<string>();
                    foreach (string part in (string[])value.Data)
                        parts.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(part)));
                    return string.Join("|", parts.ToArray());
                default:
                    throw new NotSupportedException("Registry type " + value.Kind + " can't be backed up.");
            }
        }

        public static RegValue Decode(string kindName, string text)
        {
            RegistryValueKind kind;
            if (!Enum.TryParse(kindName, out kind) || !Enum.IsDefined(typeof(RegistryValueKind), kind))
                throw new FormatException("Unknown registry type in the backup: " + kindName);
            if (text == null) throw new FormatException("The backup is missing a value.");

            switch (kind)
            {
                case RegistryValueKind.DWord:
                    return new RegValue(kind, int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                case RegistryValueKind.QWord:
                    return new RegValue(kind, long.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString:
                    return new RegValue(kind, text);
                case RegistryValueKind.Binary:
                    return new RegValue(kind, Convert.FromBase64String(text));
                case RegistryValueKind.MultiString:
                    if (text.Length == 0) return new RegValue(kind, new string[0]);
                    List<string> parts = new List<string>();
                    foreach (string part in text.Split('|'))
                        parts.Add(Encoding.UTF8.GetString(Convert.FromBase64String(part)));
                    return new RegValue(kind, parts.ToArray());
                default:
                    throw new FormatException("Registry type " + kind + " can't be restored.");
            }
        }
    }
}
