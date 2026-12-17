using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace OptiToggle
{
    public static class NativeWin32
    {
        private const int HWND_BROADCAST = 0xffff;
        private const uint WM_SETTINGCHANGE = 0x001A;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint PROCESS_SUSPEND_RESUME = 0x0800;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        private const int SystemMemoryListInformation = 80;
        private const int MemoryFlushModifiedList = 3;
        private const int MemoryPurgeStandbyList = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privileges;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_MEMORY_LIST_INFORMATION
        {
            public IntPtr ZeroPageCount;
            public IntPtr FreePageCount;
            public IntPtr ModifiedPageCount;
            public IntPtr ModifiedNoWritePageCount;
            public IntPtr BadPageCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public IntPtr[] PageCountByPriority;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public IntPtr[] RepurposedPagesByPriority;
            public IntPtr ModifiedPageCountPageFile;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            UIntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out UIntPtr lpdwResult);

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr processHandle);

        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr processHandle);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryTimerResolution(out uint minimumResolution, out uint maximumResolution, out uint currentResolution);

        [DllImport("ntdll.dll")]
        private static extern int NtSetTimerResolution(uint desiredResolution, bool setResolution, out uint currentResolution);

        [DllImport("ntdll.dll")]
        private static extern int NtSetSystemInformation(int systemInformationClass, ref int systemInformation, int systemInformationLength);

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int systemInformationClass, ref SYSTEM_MEMORY_LIST_INFORMATION info, int systemInformationLength, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

        public static bool IsAdministrator()
        {
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static void BroadcastEnvironmentChange(string area)
        {
            try
            {
                UIntPtr result;
                SendMessageTimeout(
                    new IntPtr(HWND_BROADCAST),
                    WM_SETTINGCHANGE,
                    UIntPtr.Zero,
                    area ?? "Environment",
                    SMTO_ABORTIFHUNG,
                    1000,
                    out result);
            }
            catch { }
        }

        public static bool TrimProcessWorkingSet(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return EmptyWorkingSet(p.Handle);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SuspendProcess(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                return NtSuspendProcess(h) == 0;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static bool ResumeProcess(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                return NtResumeProcess(h) == 0;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static double QueryTimerResolutionMs()
        {
            try
            {
                uint minR, maxR, curR;
                if (NtQueryTimerResolution(out minR, out maxR, out curR) == 0)
                {
                    return Math.Round(curR / 10000.0, 3);
                }
            }
            catch { }
            return 15.625;
        }

        public static bool SetTimerResolutionHalfMs(bool enable, out double actualMs)
        {
            actualMs = QueryTimerResolutionMs();
            try
            {
                uint curR;
                uint minR, maxR, nowR;
                NtQueryTimerResolution(out minR, out maxR, out nowR);
                uint target = maxR > 0 ? maxR : 5000;
                int status = NtSetTimerResolution(target, enable, out curR);
                if (status == 0)
                {
                    actualMs = Math.Round(curR / 10000.0, 3);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static double QueryStandbyRamGB()
        {
            try
            {
                SYSTEM_MEMORY_LIST_INFORMATION info = new SYSTEM_MEMORY_LIST_INFORMATION();
                info.PageCountByPriority = new IntPtr[8];
                info.RepurposedPagesByPriority = new IntPtr[8];
                int retLen = 0;
                int size = Marshal.SizeOf(typeof(SYSTEM_MEMORY_LIST_INFORMATION));
                if (NtQuerySystemInformation(SystemMemoryListInformation, ref info, size, out retLen) == 0)
                {
                    long pages = 0;
                    for (int i = 0; i < 8; i++)
                    {
                        pages += info.PageCountByPriority[i].ToInt64();
                    }
                    double bytes = pages * 4096.0;
                    return Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 2);
                }
            }
            catch { }
            return 0.0;
        }

        public static bool PurgeStandbyList(out string message)
        {
            if (!IsAdministrator())
            {
                message = "Administrator privileges required to purge Standby Memory List.";
                return false;
            }
            try
            {
                if (!EnablePrivilege("SeProfileSingleProcessPrivilege"))
                {
                    message = "Failed to acquire SeProfileSingleProcessPrivilege.";
                    return false;
                }
                double before = QueryStandbyRamGB();
                int flushMod = MemoryFlushModifiedList;
                NtSetSystemInformation(SystemMemoryListInformation, ref flushMod, sizeof(int));
                int purgeCmd = MemoryPurgeStandbyList;
                int st = NtSetSystemInformation(SystemMemoryListInformation, ref purgeCmd, sizeof(int));
                double after = QueryStandbyRamGB();
                if (st == 0)
                {
                    message = string.Format("Purged Standby List: {0:0.00} GB -> {1:0.00} GB.", before, after);
                    return true;
                }
                message = "NtSetSystemInformation failed (status 0x" + st.ToString("X") + ").";
                return false;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        private static bool EnablePrivilege(string privilegeName)
        {
            IntPtr token;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                return false;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, privilegeName, out luid)) return false;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privileges.Luid = luid;
                tp.Privileges.Attributes = SE_PRIVILEGE_ENABLED;
                return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }

        public static bool RelaunchAsAdmin(string exePath, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exePath;
                psi.Arguments = args ?? "";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void RestartExplorer()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("explorer");
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        procs[i].Kill();
                        procs[i].WaitForExit(3000);
                    }
                    catch { }
                }
                ProcessStartInfo psi = new ProcessStartInfo("explorer.exe");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        public static void EnableDarkTitleBar(IntPtr hwnd, int bgrCaptionColor)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
                DwmSetWindowAttribute(hwnd, 35, ref bgrCaptionColor, 4);
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODEW
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public uint dmFields; public int dmX, dmY; public uint dmOrient, dmFixedOut;
            public short dmColor, dmDuplex, dmYRes, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public ushort dmLogPixels; public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmFlags, dmFrequency;
            public uint r1, r2, r3, r4, r5, r6, r7, r8;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICEW
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, ref DEVMODEW devMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevicesW(string device, uint devNum, ref DISPLAY_DEVICEW dev, uint flags);

        public class DisplayInfo
        {
            public string Adapter { get; set; }
            public uint Width { get; set; }
            public uint Height { get; set; }
            public uint CurrentHz { get; set; }
            public uint MaxHz { get; set; }
        }

        public static List<DisplayInfo> EnumDisplays()
        {
            List<DisplayInfo> list = new List<DisplayInfo>();
            try
            {
                for (uint i = 0; ; i++)
                {
                    DISPLAY_DEVICEW dd = new DISPLAY_DEVICEW();
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICEW));
                    if (!EnumDisplayDevicesW(null, i, ref dd, 0)) break;
                    if ((dd.StateFlags & 1) == 0) continue;

                    DEVMODEW now = new DEVMODEW();
                    now.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODEW));
                    if (!EnumDisplaySettingsW(dd.DeviceName, -1, ref now)) continue;

                    DisplayInfo di = new DisplayInfo
                    {
                        Adapter = dd.DeviceString,
                        Width = now.dmPelsWidth,
                        Height = now.dmPelsHeight,
                        CurrentHz = now.dmFrequency,
                        MaxHz = now.dmFrequency
                    };
                    for (int m = 0; ; m++)
                    {
                        DEVMODEW mode = new DEVMODEW();
                        mode.dmSize = now.dmSize;
                        if (!EnumDisplaySettingsW(dd.DeviceName, m, ref mode)) break;
                        if (mode.dmPelsWidth == now.dmPelsWidth && mode.dmPelsHeight == now.dmPelsHeight && mode.dmFrequency > di.MaxHz)
                            di.MaxHz = mode.dmFrequency;
                    }
                    list.Add(di);
                }
            }
            catch { }
            return list;
        }
    }
}
