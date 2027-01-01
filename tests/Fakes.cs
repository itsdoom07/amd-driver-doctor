using System;
using System.Collections.Generic;
using System.IO;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Tests
{
    public sealed class FakeRegistry : IRegistry
    {
        private readonly Dictionary<string, Dictionary<string, RegValue>> keys =
            new Dictionary<string, Dictionary<string, RegValue>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Writing this value fails, as it does without permission.</summary>
        public string FailWritesTo;
        /// <summary>Writing this value appears to work but does not stick.</summary>
        public string IgnoreWritesTo;
        public int Writes;
        /// <summary>Called before every change.</summary>
        public Action BeforeChange;

        private static string KeyName(RegRoot root, string path)
        {
            return root + "\\" + path;
        }

        public FakeRegistry Set(RegRoot root, string path, string name, RegValue value)
        {
            Dictionary<string, RegValue> values;
            if (!keys.TryGetValue(KeyName(root, path), out values))
            {
                values = new Dictionary<string, RegValue>(StringComparer.OrdinalIgnoreCase);
                keys.Add(KeyName(root, path), values);
            }
            if (name != null) values[name] = value;
            return this;
        }

        public FakeRegistry Machine(string path, string name, int value)
        {
            return Set(RegRoot.LocalMachine, path, name, RegValue.Dword(value));
        }

        public FakeRegistry Machine(string path, string name, string value)
        {
            return Set(RegRoot.LocalMachine, path, name, new RegValue(Microsoft.Win32.RegistryValueKind.String, value));
        }

        public bool KeyExists(RegRoot root, string path)
        {
            return keys.ContainsKey(KeyName(root, path));
        }

        public RegValue Read(RegRoot root, string path, string name)
        {
            Dictionary<string, RegValue> values;
            RegValue value;
            return keys.TryGetValue(KeyName(root, path), out values) && values.TryGetValue(name, out value) ? value : null;
        }

        public void Write(RegRoot root, string path, string name, RegValue value)
        {
            if (BeforeChange != null) BeforeChange();
            if (name == FailWritesTo) throw new UnauthorizedAccessException("Access is denied.");
            Writes++;
            if (name == IgnoreWritesTo) return;
            Set(root, path, name, value);
        }

        public void DeleteValue(RegRoot root, string path, string name)
        {
            if (BeforeChange != null) BeforeChange();
            if (name == FailWritesTo) throw new UnauthorizedAccessException("Access is denied.");
            Writes++;
            Dictionary<string, RegValue> values;
            if (keys.TryGetValue(KeyName(root, path), out values)) values.Remove(name);
        }

        public void DeleteKeyIfEmpty(RegRoot root, string path)
        {
            Dictionary<string, RegValue> values;
            if (keys.TryGetValue(KeyName(root, path), out values) && values.Count == 0) keys.Remove(KeyName(root, path));
        }
    }

    /// <summary>Answers event queries by provider, id and data, like the real log does.</summary>
    public sealed class FakeEvents : IEventSource
    {
        private sealed class Entry
        {
            public string Log;
            public string Provider;
            public EventRow Row;
        }

        private readonly List<Entry> entries = new List<Entry>();
        public DateTime? Oldest;
        public string FailLog;

        public FakeEvents Add(string log, string provider, int id, DateTime time, params string[] values)
        {
            EventRow row = new EventRow();
            row.Id = id;
            row.Time = time;
            row.Values.AddRange(values);
            entries.Add(new Entry { Log = log, Provider = provider, Row = row });
            return this;
        }

        public FakeEvents AddNamed(string log, string provider, int id, DateTime time, params string[] namesAndValues)
        {
            Add(log, provider, id, time);
            EventRow row = entries[entries.Count - 1].Row;
            for (int i = 0; i + 1 < namesAndValues.Length; i += 2)
            {
                row.Named[namesAndValues[i]] = namesAndValues[i + 1];
                row.Values.Add(namesAndValues[i + 1]);
            }
            return this;
        }

        public FakeEvents Fault(DateTime logged, string code, string dumpPath, string reportId)
        {
            string[] values = new string[22];
            for (int i = 0; i < values.Length; i++) values[i] = "";
            values[2] = "LiveKernelEvent";
            values[5] = code;
            values[15] = dumpPath;
            values[19] = reportId;
            return Add("Application", "Windows Error Reporting", 1001, logged, values);
        }

        public FakeEvents Crash(DateTime time, string app, string module, string moduleVersion, string code, string offset)
        {
            return Add("Application", "Application Error", 1000, time,
                app, "1.0.0.0", "0", module, moduleVersion, "0", code, offset);
        }

        public FakeEvents Driver(DateTime time, string version, string inf)
        {
            return AddNamed("Microsoft-Windows-Kernel-PnP/Configuration", "Microsoft-Windows-Kernel-PnP", 400, time,
                "DeviceInstanceId", @"PCI\VEN_1002&DEV_747E&SUBSYS_00000000&REV_C8\1&2&3",
                "DriverName", inf, "ClassGuid", "{4d36e968-e325-11ce-bfc1-08002be10318}",
                "DriverVersion", version, "DriverProvider", "Advanced Micro Devices, Inc.", "Status", "0x0");
        }

        public IEnumerable<EventRow> Read(EventQuery query)
        {
            if (query.Log == FailLog) throw new UnauthorizedAccessException("Attempted to perform an unauthorized operation.");
            List<EventRow> rows = new List<EventRow>();
            foreach (Entry entry in entries)
            {
                if (entry.Log != query.Log) continue;
                if (!string.IsNullOrEmpty(query.Provider) && entry.Provider != query.Provider) continue;
                if (query.Ids.Length > 0 && Array.IndexOf(query.Ids, entry.Row.Id) < 0) continue;
                if (!string.IsNullOrEmpty(query.DataEquals) && !entry.Row.Values.Contains(query.DataEquals)) continue;
                rows.Add(entry.Row);
            }
            return rows;
        }

        public DateTime? OldestEntry(string log)
        {
            return Oldest;
        }
    }

    public sealed class FakeWmi : IWmi
    {
        public readonly List<IDictionary<string, object>> Controllers = new List<IDictionary<string, object>>();
        public object Signed = true;
        public bool FailSignature;
        public string LastSignatureQuery;

        public FakeWmi Gpu(string name, string pnpId, string version, string inf, uint error)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["Name"] = name;
            row["PNPDeviceID"] = pnpId;
            row["DriverVersion"] = version;
            row["DriverDate"] = "20260531000000.000000-000";
            row["InfFilename"] = inf;
            row["ConfigManagerErrorCode"] = error;
            Controllers.Add(row);
            return this;
        }

        public IList<IDictionary<string, object>> Query(string scope, string wql)
        {
            if (wql.Contains("Win32_VideoController")) return Controllers;
            LastSignatureQuery = wql;
            if (FailSignature) throw new InvalidOperationException("The service did not answer.");
            return new List<IDictionary<string, object>> { new Dictionary<string, object> { { "IsSigned", Signed } } };
        }
    }

    public sealed class FakeDisplays : IDisplaySource
    {
        public readonly List<DisplayInfo> Displays = new List<DisplayInfo>();

        public IList<DisplayInfo> GetDisplays()
        {
            return Displays;
        }
    }

    public sealed class FakeProcesses : IProcessSource
    {
        public readonly List<string> Names = new List<string>();
        public Action OnRead;

        public IList<string> RunningNames()
        {
            if (OnRead != null) OnRead();
            return Names;
        }
    }

    public sealed class FakeCommands : ICommandRunner
    {
        public readonly List<string> Ran = new List<string>();
        public readonly Dictionary<string, CommandResult> Results = new Dictionary<string, CommandResult>(StringComparer.OrdinalIgnoreCase);

        public FakeCommands Returns(string program, int exitCode, string output)
        {
            Results[program] = new CommandResult { ExitCode = exitCode, Output = output };
            return this;
        }

        public CommandResult Run(string fileName, string arguments, Action<string> onLine)
        {
            string name = Path.GetFileName(fileName);
            Ran.Add(name + " " + arguments);
            CommandResult result = Results[name];
            foreach (string line in result.Output.Split('\n'))
            {
                if (line.Trim().Length > 0) onLine(line.Trim());
            }
            return result;
        }
    }

    /// <summary>A private folder that is removed at the end of a test.</summary>
    public sealed class TempFolder : IDisposable
    {
        public readonly string Path;

        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "add-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string File(string relative, int bytes)
        {
            string full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full));
            System.IO.File.WriteAllBytes(full, new byte[bytes]);
            return full;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, true);
        }
    }
}
