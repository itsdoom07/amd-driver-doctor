using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace AmdDriverDoctor.Core
{
    /// <summary>The real registry, always through the 64-bit view.</summary>
    public sealed class WindowsRegistry : IRegistry
    {
        private static RegistryKey OpenRoot(RegRoot root)
        {
            return RegistryKey.OpenBaseKey(
                root == RegRoot.LocalMachine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
                RegistryView.Registry64);
        }

        public bool KeyExists(RegRoot root, string path)
        {
            using (RegistryKey hive = OpenRoot(root))
            using (RegistryKey key = hive.OpenSubKey(path, false))
                return key != null;
        }

        public RegValue Read(RegRoot root, string path, string name)
        {
            using (RegistryKey hive = OpenRoot(root))
            using (RegistryKey key = hive.OpenSubKey(path, false))
            {
                if (key == null) return null;
                object data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return data == null ? null : new RegValue(key.GetValueKind(name), data);
            }
        }

        public void Write(RegRoot root, string path, string name, RegValue value)
        {
            using (RegistryKey hive = OpenRoot(root))
            using (RegistryKey key = hive.CreateSubKey(path))
            {
                if (key == null) throw new InvalidOperationException("Windows did not open the registry key for writing.");
                key.SetValue(name, value.Data, value.Kind);
            }
        }

        public void DeleteValue(RegRoot root, string path, string name)
        {
            using (RegistryKey hive = OpenRoot(root))
            {
                using (RegistryKey check = hive.OpenSubKey(path, false))
                {
                    if (check == null || check.GetValue(name) == null) return;
                }
                using (RegistryKey key = hive.OpenSubKey(path, true))
                {
                    if (key != null) key.DeleteValue(name, false);
                }
            }
        }

        public void DeleteKeyIfEmpty(RegRoot root, string path)
        {
            using (RegistryKey hive = OpenRoot(root))
            {
                using (RegistryKey key = hive.OpenSubKey(path, false))
                {
                    if (key == null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
                }
                hive.DeleteSubKey(path, false);
            }
        }
    }

    /// <summary>Reads the Windows event log with filters that run inside Windows.</summary>
    public sealed class WindowsEventSource : IEventSource
    {
        public IEnumerable<EventRow> Read(EventQuery query)
        {
            List<EventRow> rows = new List<EventRow>();
            EventLogQuery native = new EventLogQuery(query.Log, PathType.LogName, BuildFilter(query));
            using (EventLogReader reader = new EventLogReader(native))
            {
                int failures = 0;
                while (true)
                {
                    try
                    {
                        using (EventRecord record = reader.ReadEvent())
                        {
                            if (record == null) break;
                            EventRow row = ToRow(record, query.WithNames);
                            if (row != null) rows.Add(row);
                        }
                    }
                    catch (EventLogNotFoundException)
                    {
                        throw;
                    }
                    catch (EventLogException)
                    {
                        // A few damaged records must not hide the rest, but a reader that only fails must stop.
                        if (++failures > 20) throw;
                    }
                }
            }
            return rows;
        }

        public DateTime? OldestEntry(string log)
        {
            using (EventLogReader reader = new EventLogReader(new EventLogQuery(log, PathType.LogName)))
            using (EventRecord record = reader.ReadEvent())
                return record == null ? null : record.TimeCreated;
        }

        internal static string BuildFilter(EventQuery query)
        {
            List<string> system = new List<string>();
            if (!string.IsNullOrEmpty(query.Provider))
                system.Add("Provider[@Name='" + query.Provider + "']");
            if (query.Ids.Length > 0)
            {
                List<string> ids = new List<string>();
                foreach (int id in query.Ids) ids.Add("EventID=" + id.ToString(CultureInfo.InvariantCulture));
                system.Add("(" + string.Join(" or ", ids.ToArray()) + ")");
            }
            if (query.Days > 0)
            {
                long milliseconds = query.Days * 24L * 60L * 60L * 1000L;
                system.Add("TimeCreated[timediff(@SystemTime) <= " + milliseconds.ToString(CultureInfo.InvariantCulture) + "]");
            }

            List<string> parts = new List<string>();
            if (system.Count > 0) parts.Add("System[" + string.Join(" and ", system.ToArray()) + "]");
            if (!string.IsNullOrEmpty(query.DataEquals)) parts.Add("EventData[Data='" + query.DataEquals + "']");
            return parts.Count == 0 ? "*" : "*[" + string.Join(" and ", parts.ToArray()) + "]";
        }

        private static EventRow ToRow(EventRecord record, bool withNames)
        {
            if (!record.TimeCreated.HasValue) return null;
            EventRow row = new EventRow();
            row.Time = record.TimeCreated.Value;
            row.Id = record.Id;
            foreach (EventProperty property in record.Properties)
                row.Values.Add(property.Value == null ? "" : Convert.ToString(property.Value, CultureInfo.InvariantCulture));
            if (withNames) ReadNames(record, row);
            return row;
        }

        private static void ReadNames(EventRecord record, EventRow row)
        {
            try
            {
                XmlDocument document = new XmlDocument();
                document.XmlResolver = null;
                document.LoadXml(record.ToXml());
                foreach (XmlNode node in document.GetElementsByTagName("Data"))
                {
                    XmlAttribute name = node.Attributes == null ? null : node.Attributes["Name"];
                    if (name != null) row.Named[name.Value] = node.InnerText;
                }
            }
            catch (XmlException)
            {
                // The positional values are still usable.
            }
        }
    }

    public sealed class WindowsWmi : IWmi
    {
        public IList<IDictionary<string, object>> Query(string scope, string wql)
        {
            List<IDictionary<string, object>> rows = new List<IDictionary<string, object>>();
            EnumerationOptions options = new EnumerationOptions();
            options.Timeout = TimeSpan.FromSeconds(30);
            options.ReturnImmediately = true;
            using (ManagementObjectSearcher searcher =
                   new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), options))
            using (ManagementObjectCollection results = searcher.Get())
            {
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        foreach (PropertyData property in item.Properties) row[property.Name] = property.Value;
                        rows.Add(row);
                    }
                }
            }
            return rows;
        }
    }

    /// <summary>Monitors that are switched on, with their current and highest refresh rates.</summary>
    public sealed class WindowsDisplays : IDisplaySource
    {
        private const int AttachedToDesktop = 0x1;
        private const int PrimaryDevice = 0x4;
        private const int CurrentSettings = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public short SpecVersion;
            public short DriverVersion;
            public short Size;
            public short DriverExtra;
            public int Fields;
            public int PositionX;
            public int PositionY;
            public int DisplayOrientation;
            public int DisplayFixedOutput;
            public short Color;
            public short Duplex;
            public short YResolution;
            public short TTOption;
            public short Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public short LogPixels;
            public int BitsPerPel;
            public int PelsWidth;
            public int PelsHeight;
            public int DisplayFlags;
            public int DisplayFrequency;
            public int IcmMethod;
            public int IcmIntent;
            public int MediaType;
            public int DitherType;
            public int Reserved1;
            public int Reserved2;
            public int PanningWidth;
            public int PanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string device, int index, ref DisplayDevice info, int flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode settings);

        public IList<DisplayInfo> GetDisplays()
        {
            List<DisplayInfo> displays = new List<DisplayInfo>();
            for (int index = 0; ; index++)
            {
                DisplayDevice device = new DisplayDevice();
                device.Size = Marshal.SizeOf(typeof(DisplayDevice));
                if (!EnumDisplayDevices(null, index, ref device, 0)) break;
                if ((device.StateFlags & AttachedToDesktop) == 0) continue;

                DevMode current = NewMode();
                if (!EnumDisplaySettings(device.DeviceName, CurrentSettings, ref current)) continue;

                DisplayInfo display = new DisplayInfo();
                display.DeviceName = device.DeviceName;
                display.AdapterName = device.DeviceString;
                display.Width = current.PelsWidth;
                display.Height = current.PelsHeight;
                display.Hz = current.DisplayFrequency;
                display.MaxHz = HighestRate(device.DeviceName, current);
                display.IsPrimary = (device.StateFlags & PrimaryDevice) != 0;
                displays.Add(display);
            }
            return displays;
        }

        private static int HighestRate(string deviceName, DevMode current)
        {
            int highest = current.DisplayFrequency;
            for (int mode = 0; ; mode++)
            {
                DevMode candidate = NewMode();
                if (!EnumDisplaySettings(deviceName, mode, ref candidate)) break;
                if (candidate.PelsWidth == current.PelsWidth &&
                    candidate.PelsHeight == current.PelsHeight &&
                    candidate.DisplayFrequency > highest)
                    highest = candidate.DisplayFrequency;
            }
            return highest;
        }

        private static DevMode NewMode()
        {
            DevMode mode = new DevMode();
            mode.Size = (short)Marshal.SizeOf(typeof(DevMode));
            return mode;
        }
    }

    public sealed class WindowsProcesses : IProcessSource
    {
        public IList<string> RunningNames()
        {
            List<string> names = new List<string>();
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        names.Add(process.ProcessName);
                    }
                    catch (InvalidOperationException)
                    {
                        // It closed while the list was being read.
                    }
                }
            }
            return names;
        }
    }

    public sealed class WindowsCommands : ICommandRunner
    {
        public CommandResult Run(string fileName, string arguments, Action<string> onLine)
        {
            ProcessStartInfo start = new ProcessStartInfo(fileName, arguments);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;

            StringBuilder output = new StringBuilder();
            object gate = new object();
            DataReceivedEventHandler received = delegate(object sender, DataReceivedEventArgs args)
            {
                if (args.Data == null) return;
                // sfc.exe writes UTF-16, which arrives here with a null after each character.
                string line = args.Data.Replace("\0", "").Trim();
                if (line.Length == 0) return;
                lock (gate)
                {
                    output.AppendLine(line);
                    if (onLine != null) onLine(line);
                }
            };

            using (Process process = new Process())
            {
                process.StartInfo = start;
                process.OutputDataReceived += received;
                process.ErrorDataReceived += received;
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();

                CommandResult result = new CommandResult();
                result.ExitCode = process.ExitCode;
                lock (gate) result.Output = output.ToString();
                return result;
            }
        }
    }
}
