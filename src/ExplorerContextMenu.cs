using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace WingMultitrackSplitter
{
    /// <summary>
    /// Installs and uninstalls per-user (HKCU) Windows Explorer right-click context menu entries
    /// and optionally adds wing-split to the user's PATH so it can be run from any terminal.
    /// Does NOT require Administrator privileges.
    /// </summary>
    public static class ExplorerContextMenu
    {
        private const string VerbPrimary = "WingMultitrackSplit";
        private const string VerbSkipSilent = "WingMultitrackSplitActive";

        private static readonly string[] TargetRegistryRoots = new[]
        {
            @"Software\Classes\Directory\shell",
            @"Software\Classes\Directory\Background\shell",
            @"Software\Classes\Drive\shell",
            @"Software\Classes\SystemFileAssociations\.bin\shell",
            @"Software\Classes\SystemFileAssociations\.wav\shell"
        };

        public static string GetExecutablePath()
        {
            return Assembly.GetExecutingAssembly().Location;
        }

        public static void Install(bool addToUserPath)
        {
            string exePath = GetExecutablePath();
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                throw new FileNotFoundException("Could not locate wing-split.exe for registration.", exePath);
            }

            // Use the custom icon embedded inside wing-split.exe
            string iconPrimary = string.Format("\"{0}\",0", exePath);
            string iconSkipSilent = string.Format("\"{0}\",0", exePath);

            foreach (string root in TargetRegistryRoots)
            {
                bool isFileTarget = root.IndexOf("SystemFileAssociations", StringComparison.OrdinalIgnoreCase) >= 0;
                string argPlaceholder = isFileTarget ? "\"%1\"" : "\"%V\"";

                RegisterVerb(
                    root + @"\" + VerbPrimary,
                    "Split WING Session to WAV Tracks...",
                    iconPrimary,
                    string.Format("\"{0}\" --explorer {1}", exePath, argPlaceholder));

                RegisterVerb(
                    root + @"\" + VerbSkipSilent,
                    "Split WING Session (Skip Silent Channels)...",
                    iconSkipSilent,
                    string.Format("\"{0}\" --explorer --skip-silent {1}", exePath, argPlaceholder));
            }

            if (addToUserPath)
            {
                AddDirectoryToUserPath(Path.GetDirectoryName(exePath));
            }

            NotifyShellAssociationsChanged();
        }

        public static void Uninstall(bool removeFromUserPath)
        {
            string exePath = GetExecutablePath();

            foreach (string root in TargetRegistryRoots)
            {
                DeleteSubKeyTreeSafe(root + @"\" + VerbPrimary);
                DeleteSubKeyTreeSafe(root + @"\" + VerbSkipSilent);
            }

            if (removeFromUserPath && !string.IsNullOrEmpty(exePath))
            {
                RemoveDirectoryFromUserPath(Path.GetDirectoryName(exePath));
            }

            NotifyShellAssociationsChanged();
        }

        public static bool IsInstalled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell\" + VerbPrimary + @"\command", false))
            {
                return key != null && key.GetValue(null) != null;
            }
        }

        private static void RegisterVerb(string subKeyPath, string displayText, string icon, string commandLine)
        {
            using (RegistryKey verbKey = Registry.CurrentUser.CreateSubKey(subKeyPath))
            {
                if (verbKey == null)
                    throw new InvalidOperationException("Failed to create registry key HKCU\\" + subKeyPath);

                verbKey.SetValue(null, displayText, RegistryValueKind.String);
                verbKey.SetValue("MUIVerb", displayText, RegistryValueKind.String);
                if (!string.IsNullOrEmpty(icon))
                {
                    verbKey.SetValue("Icon", icon, RegistryValueKind.String);
                }

                using (RegistryKey cmdKey = verbKey.CreateSubKey("command"))
                {
                    if (cmdKey == null)
                        throw new InvalidOperationException("Failed to create command subkey under HKCU\\" + subKeyPath);
                    cmdKey.SetValue(null, commandLine, RegistryValueKind.String);
                }
            }
        }

        private static void DeleteSubKeyTreeSafe(string subKeyPath)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(subKeyPath, false);
            }
            catch
            {
            }
        }

        private static void AddDirectoryToUserPath(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            using (RegistryKey env = Registry.CurrentUser.OpenSubKey("Environment", true))
            {
                if (env == null) return;
                string current = (env.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "";
                string[] parts = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string p in parts)
                {
                    if (string.Equals(p.Trim().TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        return; // already present
                }
                string updated = string.IsNullOrWhiteSpace(current)
                    ? dir
                    : current.TrimEnd(';') + ";" + dir;
                env.SetValue("Path", updated, RegistryValueKind.ExpandString);
            }
        }

        private static void RemoveDirectoryFromUserPath(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            using (RegistryKey env = Registry.CurrentUser.OpenSubKey("Environment", true))
            {
                if (env == null) return;
                string current = (env.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "";
                string[] parts = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                System.Collections.Generic.List<string> kept = new System.Collections.Generic.List<string>();
                bool changed = false;
                foreach (string p in parts)
                {
                    if (string.Equals(p.Trim().TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        changed = true;
                        continue;
                    }
                    kept.Add(p);
                }
                if (changed)
                {
                    env.SetValue("Path", string.Join(";", kept.ToArray()), RegistryValueKind.ExpandString);
                }
            }
        }

        private static void NotifyShellAssociationsChanged()
        {
            try
            {
                SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
            }
            catch
            {
            }
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    }
}
