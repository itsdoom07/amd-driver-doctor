using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace AmdDriverDoctor.Core
{
    public enum RegRoot
    {
        LocalMachine,
        CurrentUser
    }

    /// <summary>A registry value with its type, so a restore puts back exactly what was there.</summary>
    public sealed class RegValue
    {
        public readonly RegistryValueKind Kind;
        public readonly object Data;

        public RegValue(RegistryValueKind kind, object data)
        {
            if (data == null) throw new ArgumentNullException("data");
            Kind = kind;
            Data = data;
        }

        public static RegValue Dword(int value)
        {
            return new RegValue(RegistryValueKind.DWord, value);
        }

        /// <summary>The value as a whole number, or null when it is not one.</summary>
        public long? AsNumber()
        {
            if (Data is int) return (uint)(int)Data;
            if (Data is long) return (long)Data;
            return null;
        }

        public bool SameAs(RegValue other)
        {
            if (other == null || other.Kind != Kind) return false;
            return string.Equals(RegValueText.Encode(this), RegValueText.Encode(other), StringComparison.Ordinal);
        }
    }

    public interface IRegistry
    {
        bool KeyExists(RegRoot root, string path);
        /// <summary>Returns null when the key or the value does not exist.</summary>
        RegValue Read(RegRoot root, string path, string name);
        /// <summary>Creates the key when needed.</summary>
        void Write(RegRoot root, string path, string name, RegValue value);
        /// <summary>Does nothing when the value does not exist.</summary>
        void DeleteValue(RegRoot root, string path, string name);
        /// <summary>Removes a key only when it holds no values and no subkeys.</summary>
        void DeleteKeyIfEmpty(RegRoot root, string path);
    }

    public sealed class EventQuery
    {
        public string Log;
        public string Provider;
        public int[] Ids = new int[0];
        /// <summary>Only events with a data field equal to this text.</summary>
        public string DataEquals;
        /// <summary>How far back to read. Zero reads the whole log.</summary>
        public int Days;
        /// <summary>Also read field names, which is slower.</summary>
        public bool WithNames;
    }

    public sealed class EventRow
    {
        public DateTime Time;
        public int Id;
        public List<string> Values = new List<string>();
        public Dictionary<string, string> Named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A field by position, or an empty string when the event does not have it.</summary>
        public string At(int index)
        {
            if (index < 0 || index >= Values.Count) return "";
            return Values[index] ?? "";
        }

        /// <summary>A field by name, or an empty string when the event does not have it.</summary>
        public string Get(string name)
        {
            string value;
            return Named.TryGetValue(name, out value) && value != null ? value : "";
        }
    }

    public interface IEventSource
    {
        IEnumerable<EventRow> Read(EventQuery query);
        DateTime? OldestEntry(string log);
    }

    public interface IWmi
    {
        IList<IDictionary<string, object>> Query(string scope, string wql);
    }

    public interface IDisplaySource
    {
        IList<DisplayInfo> GetDisplays();
    }

    public interface IProcessSource
    {
        IList<string> RunningNames();
    }

    public sealed class CommandResult
    {
        public int ExitCode;
        public string Output = "";
    }

    public interface ICommandRunner
    {
        /// <summary>Runs a program without a window and reports each line as it arrives.</summary>
        CommandResult Run(string fileName, string arguments, Action<string> onLine);
    }
}
