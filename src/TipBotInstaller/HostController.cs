using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace TipBotInstaller
{
    internal sealed class HostController
    {
        private readonly InstallPaths _paths;
        internal HostController(InstallPaths paths) { _paths = paths; }

        internal bool IsRunning()
        {
            List<Process> processes = FindExactProcesses();
            try { return processes.Count != 0; }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        internal void Start()
        {
            if (!File.Exists(_paths.HostExe)) throw new InstallerException("Streamer.bot executable is missing.");
            List<Process> processes = FindExactProcesses();
            try
            {
                foreach (Process process in processes)
                    if (Activate(process)) return;
            }
            finally { foreach (Process process in processes) process.Dispose(); }
            Launch();
        }

        private void Launch()
        {
            var start = new ProcessStartInfo
            {
                FileName = _paths.HostExe,
                WorkingDirectory = _paths.AppRoot,
                UseShellExecute = true
            };
            using (Process process = Process.Start(start))
                if (process == null) throw new InstallerException("Unable to start Streamer.bot.");
        }

        internal void StopGracefully()
        {
            List<Process> processes = FindExactProcesses();
            if (processes.Count == 0) return;
            var elapsed = Stopwatch.StartNew();
            try
            {
                foreach (Process process in processes)
                {
                    bool closeSent = false;
                    while (!process.HasExited)
                    {
                        if (elapsed.ElapsedMilliseconds >= 90000)
                            throw new InstallerException("Close Streamer.bot manually and retry the configuration step.");
                        if (!closeSent)
                        {
                            Activate(process);
                            process.Refresh();
                            if (process.MainWindowHandle != IntPtr.Zero) closeSent = process.CloseMainWindow();
                        }
                        TryConfirmClose(process);
                        process.WaitForExit(250);
                    }
                }
            }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static bool Activate(Process process)
        {
            try
            {
                process.Refresh();
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) window = FindProcessWindow(process.Id);
                if (window == IntPtr.Zero) return false;
                ShowWindowAsync(window, 9);
                SetForegroundWindow(window);
                return true;
            }
            catch { return false; }
        }

        private static IntPtr FindProcessWindow(int processId)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((window, parameter) =>
            {
                uint owner;
                GetWindowThreadProcessId(window, out owner);
                if (owner != (uint)processId) return true;
                int length = GetWindowTextLength(window);
                if (length == 0) return true;
                var title = new StringBuilder(length + 1);
                GetWindowText(window, title, title.Capacity);
                if (title.ToString().IndexOf("Streamer.bot", StringComparison.OrdinalIgnoreCase) < 0) return true;
                found = window;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static void TryConfirmClose(Process process)
        {
            try
            {
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) window = FindProcessWindow(process.Id);
                AutomationElement root = AutomationElement.FromHandle(window);
                if (root == null) return;
                var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, "OkButton");
                AutomationElement button = root.FindFirst(TreeScope.Descendants, condition);
                if (button == null || button.Current.Name != "Yes") return;
                InvokePattern invoke = button.GetCurrentPattern(InvokePattern.Pattern) as InvokePattern;
                if (invoke != null) invoke.Invoke();
            }
            catch { }
        }

        private List<Process> FindExactProcesses()
        {
            var result = new List<Process>();
            foreach (Process process in Process.GetProcessesByName("Streamer.bot"))
            {
                try
                {
                    string path = Path.GetFullPath(process.MainModule.FileName);
                    if (string.Equals(path, _paths.HostExe, StringComparison.OrdinalIgnoreCase)) result.Add(process);
                    else process.Dispose();
                }
                catch { process.Dispose(); throw; }
            }
            return result;
        }

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int maximum);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    }
}
