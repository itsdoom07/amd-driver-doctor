using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Scanning
{
    /// <summary>Finds the graphics adapters and the driver each one runs on.</summary>
    public static class GpuProbe
    {
        private const string EnumPath = @"SYSTEM\CurrentControlSet\Enum\";
        private const string ClassPath = @"SYSTEM\CurrentControlSet\Control\Class\";

        public static List<GpuInfo> Read(IWmi wmi, IRegistry registry)
        {
            List<GpuInfo> gpus = new List<GpuInfo>();
            IList<IDictionary<string, object>> rows = wmi.Query(
                @"root\cimv2",
                "SELECT Name, PNPDeviceID, DriverVersion, DriverDate, InfFilename, ConfigManagerErrorCode FROM Win32_VideoController");

            foreach (IDictionary<string, object> row in rows)
            {
                GpuInfo gpu = new GpuInfo();
                gpu.Name = TextOf(row, "Name");
                gpu.PnpDeviceId = TextOf(row, "PNPDeviceID");
                gpu.DriverVersion = TextOf(row, "DriverVersion");
                gpu.InfName = TextOf(row, "InfFilename");
                gpu.ErrorCode = NumberOf(row, "ConfigManagerErrorCode");
                gpu.DriverDate = DateOf(row, "DriverDate");
                AddRegistryDetails(gpu, registry);
                gpus.Add(gpu);
            }
            return gpus;
        }

        /// <summary>Asks Windows whether the driver is signed. Slow, so the scanner runs it separately.</summary>
        public static bool? ReadSignature(IWmi wmi, string pnpDeviceId)
        {
            if (string.IsNullOrEmpty(pnpDeviceId)) return null;
            string escaped = pnpDeviceId.Replace(@"\", @"\\").Replace("'", @"\'");
            IList<IDictionary<string, object>> rows = wmi.Query(
                @"root\cimv2",
                "SELECT IsSigned FROM Win32_PnPSignedDriver WHERE DeviceID='" + escaped + "'");
            foreach (IDictionary<string, object> row in rows)
            {
                object value;
                if (row.TryGetValue("IsSigned", out value) && value is bool) return (bool)value;
            }
            return null;
        }

        private static void AddRegistryDetails(GpuInfo gpu, IRegistry registry)
        {
            if (string.IsNullOrEmpty(gpu.PnpDeviceId)) return;
            string classKey = StringValue(registry, EnumPath + gpu.PnpDeviceId, "Driver");
            if (string.IsNullOrEmpty(classKey)) return;

            string path = ClassPath + classKey;
            gpu.Provider = StringValue(registry, path, "ProviderName");
            gpu.AdrenalinVersion = StringValue(registry, path, "RadeonSoftwareVersion");
            if (string.IsNullOrEmpty(gpu.DriverVersion)) gpu.DriverVersion = StringValue(registry, path, "DriverVersion");

            RegValue memory = registry.Read(RegRoot.LocalMachine, path, "HardwareInformation.qwMemorySize");
            long? bytes = memory == null ? null : memory.AsNumber();
            if (bytes.HasValue && bytes.Value > 0) gpu.VramBytes = bytes.Value;
        }

        private static string StringValue(IRegistry registry, string path, string name)
        {
            RegValue value = registry.Read(RegRoot.LocalMachine, path, name);
            return value == null ? null : value.Data as string;
        }

        private static string TextOf(IDictionary<string, object> row, string name)
        {
            object value;
            return row.TryGetValue(name, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture).Trim()
                : null;
        }

        private static int NumberOf(IDictionary<string, object> row, string name)
        {
            object value;
            if (!row.TryGetValue(name, out value) || value == null) return 0;
            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch (Exception error)
            {
                if (error is FormatException || error is OverflowException || error is InvalidCastException) return 0;
                throw;
            }
        }

        private static DateTime? DateOf(IDictionary<string, object> row, string name)
        {
            string text = TextOf(row, name);
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                // Driver dates are calendar dates stored as UTC midnight, so keep them in UTC.
                return ManagementDateTimeConverter.ToDateTime(text).ToUniversalTime().Date;
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }
    }
}
