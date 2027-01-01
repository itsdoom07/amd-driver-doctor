using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Scanning
{
    /// <summary>The shader cache folders the app knows. Nothing outside this list is ever emptied.</summary>
    public sealed class CacheLocations
    {
        public readonly string LocalAppData;
        public readonly string LocalLow;

        private static readonly string[][] Local =
        {
            new[] { @"AMD\DxCache", "AMD DirectX 11 cache" },
            new[] { @"AMD\DxcCache", "AMD DirectX 12 cache" },
            new[] { @"AMD\VkCache", "AMD Vulkan cache" },
            new[] { @"AMD\OglCache", "AMD OpenGL cache" },
            new[] { @"AMD\GLCache", "AMD OpenGL cache (older)" },
            new[] { @"AMD\DX9Cache", "AMD DirectX 9 cache" },
            new[] { @"D3DSCache", "Windows DirectX cache" }
        };

        private static readonly string[][] Low =
        {
            new[] { @"AMD\DxCache", "AMD DirectX 11 cache (sandboxed apps)" },
            new[] { @"AMD\DxcCache", "AMD DirectX 12 cache (sandboxed apps)" }
        };

        public CacheLocations(string localAppData, string localLow)
        {
            if (string.IsNullOrEmpty(localAppData)) throw new ArgumentException("The local app data folder is unknown.");
            LocalAppData = Path.GetFullPath(localAppData);
            LocalLow = string.IsNullOrEmpty(localLow) ? null : Path.GetFullPath(localLow);
        }

        public static CacheLocations ForCurrentUser()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string low = string.IsNullOrEmpty(profile) ? null : Path.Combine(profile, @"AppData\LocalLow");
            return new CacheLocations(local, low);
        }

        public IList<CacheFolder> All()
        {
            List<CacheFolder> folders = new List<CacheFolder>();
            Add(folders, LocalAppData, Local);
            if (LocalLow != null) Add(folders, LocalLow, Low);
            return folders;
        }

        private static void Add(List<CacheFolder> folders, string root, string[][] entries)
        {
            foreach (string[] entry in entries)
            {
                CacheFolder folder = new CacheFolder();
                folder.Path = Path.Combine(root, entry[0]);
                folder.Label = entry[1];
                folders.Add(folder);
            }
        }
    }

    public static class CacheProbe
    {
        public static List<CacheFolder> Read(CacheLocations locations)
        {
            List<CacheFolder> found = new List<CacheFolder>();
            foreach (CacheFolder folder in locations.All())
            {
                if (!Directory.Exists(folder.Path) || Links.IsLink(folder.Path)) continue;
                Measure(folder.Path, folder);
                found.Add(folder);
            }
            return found;
        }

        private static void Measure(string path, CacheFolder total)
        {
            DirectoryInfo directory = new DirectoryInfo(path);
            try
            {
                foreach (FileInfo file in directory.EnumerateFiles())
                {
                    try
                    {
                        total.Bytes += file.Length;
                    }
                    catch (IOException)
                    {
                        // Deleted since it was listed.
                    }
                }
                foreach (DirectoryInfo child in directory.EnumerateDirectories())
                {
                    if (!Links.IsLink(child.FullName)) Measure(child.FullName, total);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // A folder this user can't open can't be cleared either.
            }
            catch (DirectoryNotFoundException)
            {
                // Deleted since it was listed.
            }
        }
    }

    public static class Links
    {
        /// <summary>True for junctions and symbolic links, which can lead outside the cache.</summary>
        public static bool IsLink(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
    }

    /// <summary>Lists AMD display drivers Windows keeps, which it can roll back to.</summary>
    public static class DriverStoreProbe
    {
        private static readonly Regex AmdPackage =
            new Regex(@"^[uc]0\d+\.inf_amd64_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex VersionLine =
            new Regex(@"^\s*DriverVer\s*=\s*(\d{1,2}/\d{1,2}/\d{4})\s*,\s*([\d.]+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private const int LinesToRead = 400;

        public static List<StoredDriver> Read(string repositoryPath)
        {
            List<StoredDriver> drivers = new List<StoredDriver>();
            if (!Directory.Exists(repositoryPath)) return drivers;

            foreach (string folder in Directory.EnumerateDirectories(repositoryPath))
            {
                string name = Path.GetFileName(folder);
                if (!AmdPackage.IsMatch(name)) continue;
                StoredDriver driver = ReadPackage(folder, name);
                if (driver != null) drivers.Add(driver);
            }
            drivers.Sort(delegate(StoredDriver a, StoredDriver b)
            {
                return VersionText.Compare(b.Version, a.Version) ?? 0;
            });
            return drivers;
        }

        private static StoredDriver ReadPackage(string folder, string name)
        {
            string inf = Path.Combine(folder, name.Substring(0, name.IndexOf(".inf", StringComparison.OrdinalIgnoreCase) + 4));
            if (!File.Exists(inf)) return null;
            try
            {
                int read = 0;
                foreach (string line in File.ReadLines(inf))
                {
                    if (++read > LinesToRead) break;
                    Match match = VersionLine.Match(line);
                    if (!match.Success) continue;

                    StoredDriver driver = new StoredDriver();
                    driver.PackageName = name.Substring(0, name.IndexOf('.'));
                    driver.Version = match.Groups[2].Value;
                    DateTime date;
                    if (DateTime.TryParseExact(match.Groups[1].Value, "M/d/yyyy", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out date))
                        driver.Date = date;
                    return driver;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
            return null;
        }
    }
}
