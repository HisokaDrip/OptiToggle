using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace OptiToggle
{
    public class SpaceFolderNode
    {
        public string Name { get; set; }
        public SpaceFolderNode Parent { get; set; }
        public long Size { get; set; }
        public int Files { get; set; }
        public bool Unreadable { get; set; }
        public List<SpaceFolderNode> Children { get; set; }

        public SpaceFolderNode()
        {
            Children = new List<SpaceFolderNode>();
        }

        public string FullPath
        {
            get
            {
                if (Parent == null) return Name;
                string p = Parent.FullPath;
                return p.EndsWith("\\", StringComparison.Ordinal) ? p + Name : p + "\\" + Name;
            }
        }
    }

    public class SpaceBigFile
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public DateTime Modified { get; set; }
    }

    /// <summary>Read-only disk space scanner that skips junctions/symlinks to prevent traversal loops.</summary>
    public class DiskSpaceScanner
    {
        private const long MinFolderBytes = 1L << 20;
        private const long MinLargeFileBytes = 50L << 20;

        private long _bytes;
        private int _files;

        public SpaceFolderNode Root { get; private set; }
        public List<SpaceBigFile> LargestFiles { get; private set; }
        public long BytesSoFar { get { return Interlocked.Read(ref _bytes); } }
        public int FilesSoFar { get { return _files; } }

        public DiskSpaceScanner()
        {
            LargestFiles = new List<SpaceBigFile>();
        }

        public void Scan(string path, CancellationToken cancel)
        {
            _bytes = 0;
            _files = 0;
            LargestFiles = new List<SpaceBigFile>();
            SpaceFolderNode root = new SpaceFolderNode { Name = path };
            ParallelOptions opts = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) };
            Walk(root, path.TrimEnd('\\'), 0, opts, cancel);
            LargestFiles = LargestFiles.OrderByDescending(f => f.Size).ToList();
            Root = root;
        }

        private void Walk(SpaceFolderNode folder, string fullPath, int depth, ParallelOptions opts, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            string queryPath = fullPath.Length == 2 && fullPath[1] == ':' ? fullPath + "\\" : fullPath;
            DirectoryInfo di = new DirectoryInfo(queryPath);
            List<DirectoryInfo> subDirs = new List<DirectoryInfo>();

            try
            {
                foreach (FileInfo fi in di.EnumerateFiles())
                {
                    cancel.ThrowIfCancellationRequested();
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    long sz = fi.Length;
                    folder.Size += sz;
                    folder.Files++;
                    if (sz >= MinLargeFileBytes)
                    {
                        lock (LargestFiles)
                        {
                            LargestFiles.Add(new SpaceBigFile { Path = fi.FullName, Size = sz, Modified = fi.LastWriteTime });
                        }
                    }
                }
                foreach (DirectoryInfo sub in di.EnumerateDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    subDirs.Add(sub);
                }
            }
            catch (UnauthorizedAccessException)
            {
                folder.Unreadable = true;
                return;
            }
            catch (IOException)
            {
                folder.Unreadable = true;
                return;
            }

            Interlocked.Add(ref _bytes, folder.Size);
            Interlocked.Add(ref _files, folder.Files);

            List<SpaceFolderNode> children = new List<SpaceFolderNode>();
            for (int i = 0; i < subDirs.Count; i++)
                children.Add(new SpaceFolderNode { Name = subDirs[i].Name, Parent = folder });

            if (depth < 3 && children.Count > 1)
                Parallel.ForEach(children, opts, c => Walk(c, c.FullPath, depth + 1, opts, cancel));
            else
                for (int i = 0; i < children.Count; i++) Walk(children[i], children[i].FullPath, depth + 1, opts, cancel);

            for (int i = 0; i < children.Count; i++)
            {
                folder.Size += children[i].Size;
                folder.Files += children[i].Files;
            }
            folder.Children = children.Where(c => c.Size >= MinFolderBytes || c.Unreadable).OrderByDescending(c => c.Size).ToList();
        }

        public static string FormatBytes(long b)
        {
            if (b < 0) b = 0;
            if (b >= (1L << 40)) return (b / 1099511627776.0).ToString("0.00") + " TB";
            if (b >= (1L << 30)) return (b / 1073741824.0).ToString("0.0") + " GB";
            if (b >= (1L << 20)) return (b / 1048576.0).ToString("0") + " MB";
            if (b >= (1L << 10)) return (b / 1024.0).ToString("0") + " KB";
            return b + " B";
        }
    }

    public enum AuditSeverity { Good, Info, Warn, Bad }

    public class SecurityCheckItem
    {
        public string Title { get; set; }
        public string Detail { get; set; }
        public AuditSeverity Severity { get; set; }
        public string ActionText { get; set; }
        public string ActionTarget { get; set; }
    }

    /// <summary>Read-only audit of Windows protections (inspired by RigTune security checks).</summary>
    public static class SecurityAuditor
    {
        public static List<SecurityCheckItem> RunAudit()
        {
            List<SecurityCheckItem> list = new List<SecurityCheckItem>();
            CheckAntivirus(list);
            CheckFirewall(list);
            CheckUac(list);
            CheckBootAndHvci(list);
            CheckExplorerAndSmartScreen(list);
            CheckRemoteDesktop(list);
            return list.OrderByDescending(i => i.Severity).ToList();
        }

        private static void CheckAntivirus(List<SecurityCheckItem> list)
        {
            try
            {
                bool anyOn = false;
                List<string> names = new List<string>();
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        using (o)
                        {
                            int state = Convert.ToInt32(o["productState"] ?? 0);
                            if (((state >> 12) & 0xF) == 1)
                            {
                                anyOn = true;
                                string name = Convert.ToString(o["displayName"] ?? "Antivirus");
                                if (!names.Contains(name)) names.Add(name);
                            }
                        }
                    }
                }
                list.Add(anyOn
                    ? new SecurityCheckItem { Title = "Antivirus Protection Active", Detail = string.Join(" + ", names.ToArray()) + " running.", Severity = AuditSeverity.Good }
                    : new SecurityCheckItem { Title = "No Active Antivirus Detected", Detail = "Turn Defender or your antivirus back on.", Severity = AuditSeverity.Bad, ActionText = "Open Security", ActionTarget = "windowsdefender://threat" });

                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT IsTamperProtected, RealTimeProtectionEnabled FROM MSFT_MpComputerStatus"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        using (o)
                        {
                            bool live = Convert.ToBoolean(o["RealTimeProtectionEnabled"] ?? false);
                            bool tamper = Convert.ToBoolean(o["IsTamperProtected"] ?? false);
                            if (live)
                            {
                                list.Add(tamper
                                    ? new SecurityCheckItem { Title = "Defender Tamper Protection", Detail = "Protected against silent tampering by background software.", Severity = AuditSeverity.Good }
                                    : new SecurityCheckItem { Title = "Tamper Protection Off", Detail = "Admin apps could alter Defender settings silently.", Severity = AuditSeverity.Warn, ActionText = "Security Settings", ActionTarget = "windowsdefender://threatsettings" });
                            }
                            break;
                        }
                    }
                }
            }
            catch { }
        }

        private static void CheckFirewall(List<SecurityCheckItem> list)
        {
            try
            {
                dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
                bool priv = (bool)policy.FirewallEnabled(2);
                bool pub = (bool)policy.FirewallEnabled(4);
                if (priv && pub)
                    list.Add(new SecurityCheckItem { Title = "Windows Firewall", Detail = "Enabled for Private and Public network profiles.", Severity = AuditSeverity.Good });
                else
                    list.Add(new SecurityCheckItem { Title = "Firewall Disabled", Detail = "Off for " + (!priv && !pub ? "Private & Public" : !priv ? "Private" : "Public") + " profiles.", Severity = AuditSeverity.Bad, ActionText = "Firewall Settings", ActionTarget = "windowsdefender://network" });
            }
            catch { }
        }

        private static void CheckUac(List<SecurityCheckItem> list)
        {
            bool existed;
            string lua = SystemProbe.ReadRegistryValueAsString("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", "DWord", out existed);
            if (existed && lua == "0")
                list.Add(new SecurityCheckItem { Title = "Administrator UAC Prompts Off", Detail = "Apps elevate without prompting.", Severity = AuditSeverity.Bad, ActionText = "UAC Settings", ActionTarget = "UserAccountControlSettings.exe" });
            else
                list.Add(new SecurityCheckItem { Title = "Administrator Prompts (UAC)", Detail = "Active — Windows prompts before granting Admin rights.", Severity = AuditSeverity.Good });
        }

        private static void CheckBootAndHvci(List<SecurityCheckItem> list)
        {
            bool exSec;
            string secure = SystemProbe.ReadRegistryValueAsString("HKLM", @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled", "DWord", out exSec);
            list.Add(exSec && secure == "1"
                ? new SecurityCheckItem { Title = "UEFI Secure Boot", Detail = "Active — verifies bootloaders at power-on.", Severity = AuditSeverity.Good }
                : new SecurityCheckItem { Title = "Secure Boot Off", Detail = "Some anti-cheat engines require Secure Boot enabled in BIOS.", Severity = AuditSeverity.Warn });
        }

        private static void CheckExplorerAndSmartScreen(List<SecurityCheckItem> list)
        {
            bool exExt;
            string hideExt = SystemProbe.ReadRegistryValueAsString("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", "DWord", out exExt);
            list.Add(!exExt || hideExt == "1"
                ? new SecurityCheckItem { Title = "File Extensions Hidden", Detail = "Showing extensions helps spot fake `.pdf.exe` files.", Severity = AuditSeverity.Info, ActionText = "Folder Options", ActionTarget = "control.exe" }
                : new SecurityCheckItem { Title = "File Extensions Visible", Detail = "Full filenames are shown in Explorer.", Severity = AuditSeverity.Good });

            bool exSs;
            string ss = SystemProbe.ReadRegistryValueAsString("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled", "String", out exSs);
            list.Add(exSs && string.Equals(ss, "Off", StringComparison.OrdinalIgnoreCase)
                ? new SecurityCheckItem { Title = "SmartScreen Filter Off", Detail = "Downloaded executables aren't screened before launch.", Severity = AuditSeverity.Warn, ActionText = "App & Browser", ActionTarget = "windowsdefender://appbrowser" }
                : new SecurityCheckItem { Title = "SmartScreen Filter", Detail = "Active for downloaded apps and installers.", Severity = AuditSeverity.Good });
        }

        private static void CheckRemoteDesktop(List<SecurityCheckItem> list)
        {
            bool exRdp;
            string deny = SystemProbe.ReadRegistryValueAsString("HKLM", @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections", "DWord", out exRdp);
            if (exRdp && deny == "0")
                list.Add(new SecurityCheckItem { Title = "Remote Desktop Enabled", Detail = "Inbound RDP connections are allowed on this PC.", Severity = AuditSeverity.Warn, ActionText = "RDP Settings", ActionTarget = "ms-settings:remotedesktop" });
        }
    }

    public static class SafeFileHelper
    {
        /// <summary>Replaces plain Directory.GetDirectories deletion with symlink/reparse safety.</summary>
        public static bool IsProtectedDirectory(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            try
            {
                DirectoryInfo di = new DirectoryInfo(path);
                if (!di.Exists) return false;
                return (di.Attributes & FileAttributes.ReparsePoint) != 0;
            }
            catch { return true; }
        }
    }
}
