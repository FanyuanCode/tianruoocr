using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TrOCR.Extensions
{
    internal static class WindowManager
    {
        private const int GWL_STYLE = -16;
        private const long WS_CAPTION = 0x00C00000L;
        private const long WS_THICKFRAME = 0x00040000L;

        public static IntPtr GetForegroundTarget(out string title, out uint pid)
        {
            title = string.Empty;
            pid = 0;
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            return ResolveTarget(foreground, out title, out pid);
        }

        public static IntPtr ResolveTarget(IntPtr hWnd, out string title, out uint pid)
        {
            title = string.Empty;
            pid = 0;

            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            {
                return IntPtr.Zero;
            }

            IntPtr root = NativeMethods.GetAncestor(hWnd, NativeMethods.GA_ROOT);
            if (root != IntPtr.Zero)
            {
                hWnd = root;
            }

            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            {
                return IntPtr.Zero;
            }

            uint windowPid;
            NativeMethods.GetWindowThreadProcessId(hWnd, out windowPid);
            pid = windowPid;

            int currentPid = Process.GetCurrentProcess().Id;
            if (windowPid == (uint)currentPid)
            {
                return IntPtr.Zero;
            }

            if (!IsCandidateWindow(hWnd, windowPid))
            {
                return IntPtr.Zero;
            }

            title = GetFriendlyTitle(hWnd, windowPid);
            return hWnd;
        }

        public static bool IsCandidateWindow(IntPtr hWnd, uint pid)
        {
            if (!NativeMethods.IsWindow(hWnd) || !NativeMethods.IsWindowVisible(hWnd))
            {
                return false;
            }

            string className = GetClassName(hWnd);
            if (className == "Progman" || className == "WorkerW"
                || className == "Shell_TrayWnd" || className == "Shell_SecondaryTrayWnd"
                || className == "Windows.UI.Core.CoreWindow"
                || className == "ApplicationManager_DesktopShellWindow"
                || className == "DV2ControlHost" || className == "ForegroundStaging")
            {
                return false;
            }

            string exeName = GetProcessName(pid);
            string lowerExe = exeName.ToLowerInvariant();
            if (lowerExe == "explorer")
            {
                // 资源管理器只有带标题的窗口（文件夹等）才作为目标，桌面本身不处理。
                return HasNonEmptyTitle(hWnd);
            }
            if (lowerExe == "textinputhost" || lowerExe == "searchhost"
                || lowerExe == "searchapp" || lowerExe == "startmenuexperiencehost"
                || lowerExe == "shellexperiencehost" || lowerExe == "lockapp"
                || lowerExe == "systemsettings" && !HasNonEmptyTitle(hWnd))
            {
                return false;
            }

            if (HasNonEmptyTitle(hWnd))
            {
                return true;
            }

            return IsAppWindow(hWnd);
        }

        public static bool ToggleTopmost(IntPtr hWnd, out bool isTopmostNow, out string error)
        {
            isTopmostNow = false;
            error = null;

            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            {
                error = "目标窗口已经关闭或不可用。";
                return false;
            }

            bool currentlyTopmost = IsTopmost(hWnd);
            bool targetState = !currentlyTopmost;
            IntPtr insertAfter = targetState ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
            uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE;

            bool ok = NativeMethods.SetWindowPos(hWnd, insertAfter, 0, 0, 0, 0, flags);
            if (!ok)
            {
                int code = Marshal.GetLastWin32Error();
                error = "Windows 未能修改该窗口的置顶状态（错误代码 " + code.ToString() + "）。";
                return false;
            }

            isTopmostNow = IsTopmost(hWnd);
            if (isTopmostNow != targetState)
            {
                error = "窗口没有接受置顶状态修改。";
                return false;
            }

            return true;
        }

        public static bool IsTopmost(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            {
                return false;
            }
            long exStyle = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            return (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
        }

        /// <summary>
        /// 返回 Z 序最高的可见外部窗口。某些远程桌面/无前台焦点会话中 GetForegroundWindow 会返回 0，
        /// 此时用 Z 序作为“当前窗口”的可靠兜底。
        /// </summary>
        public static IntPtr GetTopVisibleExternalWindow(out string title, out uint pid)
        {
            title = string.Empty;
            pid = 0;
            IntPtr result = IntPtr.Zero;
            string resultTitle = string.Empty;
            uint resultPid = 0;

            NativeMethods.EnumWindowsProc callback = delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                {
                    return true;
                }

                string candidateTitle;
                uint candidatePid;
                if (ResolveTarget(hWnd, out candidateTitle, out candidatePid) != IntPtr.Zero)
                {
                    result = hWnd;
                    resultTitle = candidateTitle;
                    resultPid = candidatePid;
                    return false;
                }
                return true;
            };

            NativeMethods.EnumWindows(callback, IntPtr.Zero);
            if (result != IntPtr.Zero)
            {
                title = resultTitle;
                pid = resultPid;
            }
            return result;
        }
        public static IntPtr GetTargetAtPoint(Point screenPoint, IntPtr excludeWindow, out string title, out uint pid)
        {
            title = string.Empty;
            pid = 0;

            List<IntPtr> candidates = new List<IntPtr>();
            NativeMethods.EnumWindowsProc callback = delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == excludeWindow || !NativeMethods.IsWindowVisible(hWnd))
                {
                    return true;
                }

                NativeMethods.RECT rect;
                if (!NativeMethods.GetWindowRect(hWnd, out rect))
                {
                    return true;
                }

                if (screenPoint.X < rect.Left || screenPoint.X > rect.Right
                    || screenPoint.Y < rect.Top || screenPoint.Y > rect.Bottom)
                {
                    return true;
                }

                string candidateTitle;
                uint candidatePid;
                if (ResolveTarget(hWnd, out candidateTitle, out candidatePid) != IntPtr.Zero)
                {
                    candidates.Add(hWnd);
                }
                return true;
            };

            NativeMethods.EnumWindows(callback, IntPtr.Zero);

            // EnumWindows 按 Z 序从上到下枚举；排除遮罩后，第一个候选就是用户鼠标下方的窗口。
            for (int i = 0; i < candidates.Count; i++)
            {
                IntPtr candidate = candidates[i];
                string candidateTitle;
                uint candidatePid;
                if (ResolveTarget(candidate, out candidateTitle, out candidatePid) != IntPtr.Zero)
                {
                    title = candidateTitle;
                    pid = candidatePid;
                    return candidate;
                }
            }
            return IntPtr.Zero;
        }

        public static bool TryGetWindowBounds(IntPtr hWnd, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            NativeMethods.RECT rect;
            if (hWnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hWnd, out rect))
            {
                return false;
            }
            bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return bounds.Width > 0 && bounds.Height > 0;
        }

        public static bool IsUsableExternalWindow(IntPtr hWnd)
        {
            string title;
            uint pid;
            return ResolveTarget(hWnd, out title, out pid) != IntPtr.Zero;
        }

        public static string GetFriendlyTitle(IntPtr hWnd, uint pid)
        {
            string title = GetWindowTitle(hWnd);
            if (title.Length > 46)
            {
                title = title.Substring(0, 44) + "...";
            }

            string processName = GetProcessName(pid);
            string friendlyProcess = GetFriendlyProcessName(processName);
            if (string.IsNullOrEmpty(title))
            {
                return string.IsNullOrEmpty(friendlyProcess) ? "未命名窗口" : friendlyProcess;
            }
            if (string.IsNullOrEmpty(friendlyProcess))
            {
                return title;
            }
            return title + "  —  " + friendlyProcess;
        }

        private static bool HasNonEmptyTitle(IntPtr hWnd)
        {
            return GetWindowTitle(hWnd).Length > 0;
        }

        private static string GetWindowTitle(IntPtr hWnd)
        {
            try
            {
                int length = NativeMethods.GetWindowTextLength(hWnd);
                if (length <= 0)
                {
                    return string.Empty;
                }
                StringBuilder builder = new StringBuilder(length + 2);
                NativeMethods.GetWindowText(hWnd, builder, builder.Capacity);
                return builder.ToString().Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetClassName(IntPtr hWnd)
        {
            try
            {
                StringBuilder builder = new StringBuilder(256);
                NativeMethods.GetClassName(hWnd, builder, builder.Capacity);
                return builder.ToString();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsAppWindow(IntPtr hWnd)
        {
            long style = NativeMethods.GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64();
            return (style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) != 0;
        }

        private static string GetProcessName(uint pid)
        {
            if (pid == 0)
            {
                return string.Empty;
            }
            try
            {
                using (Process process = Process.GetProcessById((int)pid))
                {
                    return process.ProcessName ?? string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetFriendlyProcessName(string processName)
        {
            if (string.IsNullOrEmpty(processName))
            {
                return string.Empty;
            }

            string baseName = processName;
            try
            {
                baseName = Path.GetFileNameWithoutExtension(processName);
            }
            catch
            {
            }

            switch (baseName.ToLowerInvariant())
            {
                case "notepad": return "记事本";
                case "notepad++": return "Notepad++";
                case "explorer": return "文件资源管理器";
                case "chrome": return "Google Chrome";
                case "msedge": return "Microsoft Edge";
                case "firefox": return "Firefox";
                case "code": return "Visual Studio Code";
                case "devenv": return "Visual Studio";
                case "winword": return "Word";
                case "excel": return "Excel";
                case "powerpnt": return "PowerPoint";
                case "wechat": return "微信";
                case "weixin": return "微信";
                case "qq": return "QQ";
                case "telegram": return "Telegram";
                case "idea64": return "IntelliJ IDEA";
                case "pycharm64": return "PyCharm";
                case "windowsterminal": return "Windows Terminal";
                case "cmd": return "命令提示符";
                case "powershell": return "Windows PowerShell";
                case "pwsh": return "PowerShell";
                case "taskmgr": return "任务管理器";
                case "calculator": return "计算器";
                case "mspaint": return "画图";
                case "snippingtool": return "截图工具";
                case "applicationframehost": return "Windows 应用";
                case "systemsettings": return "设置";
                case "musicplayer": return "媒体播放器";
                case "vlc": return "VLC";
                case "photos": return "照片";
                case "msedgewebview2": return "WebView";
                default: return baseName;
            }
        }
    }
}
