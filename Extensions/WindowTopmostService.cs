using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace TrOCR.Extensions
{
    /// <summary>
    /// 任意窗口置顶：记录最近一个有效的外部前台窗口，支持全局快捷键切换置顶、
    /// 取消全部置顶，并按配置注册/注销热键。
    /// </summary>
    internal sealed class WindowTopmostService : IDisposable
    {
        public const int HotkeyId = 300;
        public const string DefaultHotkey = "Ctrl+Alt+T";

        private readonly IntPtr ownerHandle;
        private readonly Action<string, string, ToolTipIcon> notify;
        private readonly HashSet<IntPtr> pinnedWindows = new HashSet<IntPtr>();
        private readonly Timer tracker;

        private IntPtr lastTarget = IntPtr.Zero;
        private uint lastTargetPid;
        private string lastTargetTitle = string.Empty;

        private bool hotkeyRegistered;
        private string hotkeyText = DefaultHotkey;
        private bool disposed;

        public WindowTopmostService(IntPtr ownerHandle, Action<string, string, ToolTipIcon> notify)
        {
            this.ownerHandle = ownerHandle;
            this.notify = notify;

            tracker = new Timer();
            tracker.Interval = 250;
            tracker.Tick += OnTrackerTick;
            tracker.Start();
            RefreshTrackedTarget();
        }

        public bool HotkeyRegistered
        {
            get { return hotkeyRegistered; }
        }

        public string HotkeyText
        {
            get { return hotkeyText; }
        }

        public int PinnedCount
        {
            get { return pinnedWindows.Count; }
        }

        /// <summary>
        /// 注册或注销置顶快捷键。禁用时只注销热键并返回成功。
        /// </summary>
        public bool RegisterHotkey(bool enabled, string text, out string error)
        {
            error = null;
            UnregisterCurrent();

            hotkeyText = string.IsNullOrWhiteSpace(text) ? DefaultHotkey : text.Trim();
            if (!enabled || disposed)
            {
                return true;
            }

            uint modifiers;
            uint virtualKey;
            if (!TryParseHotkey(hotkeyText, out modifiers, out virtualKey))
            {
                error = "置顶快捷键“" + hotkeyText + "”格式无法识别，请使用类似 Ctrl+Alt+T 的写法。";
                return false;
            }

            if (!RegisterWithFallback(modifiers, virtualKey))
            {
                error = "快捷键 " + hotkeyText + " 可能已被其他程序占用，请到“设置 → 扩展”中更换。";
                return false;
            }

            hotkeyRegistered = true;
            return true;
        }

        /// <summary>
        /// 在主窗体 WndProc 中调用，处理置顶热键。返回 true 表示消息已被消费。
        /// </summary>
        public bool HandleHotkey(int id)
        {
            if (id != HotkeyId)
            {
                return false;
            }
            // 热键只由系统在快捷键真实触发时发送。这里不依赖 hotkeyRegistered 的内存状态，
            // 以便设置页重载或消息时序异常时仍能可靠工作。
            ToggleCurrent();
            return true;
        }

        /// <summary>
        /// 置顶/取消置顶当前目标窗口。
        /// </summary>
        public void ToggleCurrent()
        {
            if (disposed)
            {
                return;
            }

            string title;
            uint pid;
            IntPtr target = ResolveCurrentTarget(out title, out pid);
            if (target == IntPtr.Zero)
            {
                Notify("窗口置顶", "未找到可置顶的窗口。请先激活一个其他程序窗口，再按 " + hotkeyText + "。", ToolTipIcon.Info);
                return;
            }

            bool isTopmostNow;
            string error;
            if (!WindowManager.ToggleTopmost(target, out isTopmostNow, out error))
            {
                Notify("窗口置顶", string.IsNullOrEmpty(error) ? "无法修改该窗口的置顶状态。" : error, ToolTipIcon.Warning);
                return;
            }

            if (isTopmostNow)
            {
                pinnedWindows.Add(target);
                Notify("窗口已置顶", title, ToolTipIcon.Info);
            }
            else
            {
                pinnedWindows.Remove(target);
                Notify("已取消置顶", title, ToolTipIcon.Info);
            }
        }

        /// <summary>
        /// 取消本工具置顶过的全部窗口，返回成功取消的数量。
        /// </summary>
        public int ClearAll()
        {
            int cleared = 0;
            var snapshot = new List<IntPtr>(pinnedWindows);
            for (int i = 0; i < snapshot.Count; i++)
            {
                IntPtr hWnd = snapshot[i];
                if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
                {
                    continue;
                }
                if (!WindowManager.IsTopmost(hWnd))
                {
                    continue;
                }
                bool ok = NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE);
                if (ok && !WindowManager.IsTopmost(hWnd))
                {
                    cleared++;
                }
            }
            pinnedWindows.Clear();
            return cleared;
        }

        private IntPtr ResolveCurrentTarget(out string title, out uint pid)
        {
            title = string.Empty;
            pid = 0;

            IntPtr foreground = WindowManager.GetForegroundTarget(out title, out pid);
            if (foreground != IntPtr.Zero)
            {
                return foreground;
            }

            // 某些远程桌面/无前台焦点会话中 GetForegroundWindow 会返回 0。
            // 此时优先使用最近一次记录的外部窗口，否则使用 Z 序最高的可见外部窗口。
            if (lastTarget != IntPtr.Zero && NativeMethods.IsWindow(lastTarget))
            {
                IntPtr resolved = WindowManager.ResolveTarget(lastTarget, out title, out pid);
                if (resolved != IntPtr.Zero)
                {
                    return resolved;
                }
            }
            return WindowManager.GetTopVisibleExternalWindow(out title, out pid);
        }

        private void OnTrackerTick(object sender, EventArgs e)
        {
            if (disposed)
            {
                return;
            }
            RefreshTrackedTarget();
            if (pinnedWindows.Count > 0)
            {
                pinnedWindows.RemoveWhere(delegate(IntPtr h) { return !NativeMethods.IsWindow(h); });
            }
        }

        private void RefreshTrackedTarget()
        {
            string title;
            uint pid;
            IntPtr foreground = WindowManager.GetForegroundTarget(out title, out pid);
            if (foreground != IntPtr.Zero)
            {
                lastTarget = foreground;
                lastTargetPid = pid;
                lastTargetTitle = title;
            }
        }

        private void Notify(string title, string message, ToolTipIcon icon)
        {
            if (notify != null)
            {
                notify(title, message, icon);
            }
        }

        private bool RegisterWithFallback(uint modifiers, uint virtualKey)
        {
            if (ownerHandle == IntPtr.Zero)
            {
                return false;
            }
            if (NativeMethods.RegisterHotKey(ownerHandle, HotkeyId, modifiers | NativeMethods.MOD_NOREPEAT, virtualKey))
            {
                return true;
            }
            // 部分旧系统不支持 MOD_NOREPEAT，退回普通注册。
            return NativeMethods.RegisterHotKey(ownerHandle, HotkeyId, modifiers, virtualKey);
        }

        private void UnregisterCurrent()
        {
            if (hotkeyRegistered && ownerHandle != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.UnregisterHotKey(ownerHandle, HotkeyId);
                }
                catch
                {
                }
            }
            hotkeyRegistered = false;
        }

        /// <summary>
        /// 解析形如 Ctrl+Alt+T、Ctrl+Shift+F8 的快捷键文本。
        /// </summary>
        public static bool TryParseHotkey(string text, out uint modifiers, out uint virtualKey)
        {
            modifiers = 0;
            virtualKey = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] parts = text.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0)
                {
                    continue;
                }
                string lower = part.ToLowerInvariant();
                switch (lower)
                {
                    case "ctrl":
                    case "control":
                        modifiers |= NativeMethods.MOD_CONTROL;
                        continue;
                    case "alt":
                        modifiers |= NativeMethods.MOD_ALT;
                        continue;
                    case "shift":
                        modifiers |= NativeMethods.MOD_SHIFT;
                        continue;
                    case "win":
                    case "windows":
                        modifiers |= NativeMethods.MOD_WIN;
                        continue;
                }

                uint keyCode;
                if (!TryParseKey(part, out keyCode) || virtualKey != 0)
                {
                    return false;
                }
                virtualKey = keyCode;
            }

            return modifiers != 0 && virtualKey != 0;
        }

        private static bool TryParseKey(string part, out uint virtualKey)
        {
            virtualKey = 0;
            if (string.IsNullOrEmpty(part))
            {
                return false;
            }

            if (part.Length == 1)
            {
                char c = part[0];
                if (c >= 'a' && c <= 'z')
                {
                    virtualKey = (uint)(0x41 + (c - 'a'));
                    return true;
                }
                if (c >= 'A' && c <= 'Z')
                {
                    virtualKey = (uint)(0x41 + (c - 'A'));
                    return true;
                }
                if (c >= '0' && c <= '9')
                {
                    virtualKey = (uint)(0x30 + (c - '0'));
                    return true;
                }
            }

            string lower = part.ToLowerInvariant();
            if (lower.Length >= 2 && lower[0] == 'f')
            {
                int index;
                if (int.TryParse(lower.Substring(1), out index) && index >= 1 && index <= 12)
                {
                    virtualKey = (uint)(0x70 + index - 1);
                    return true;
                }
            }

            switch (lower)
            {
                case "space": virtualKey = 0x20; return true;
                case "tab": virtualKey = 0x09; return true;
                case "enter":
                case "return": virtualKey = 0x0D; return true;
                case "esc":
                case "escape": virtualKey = 0x1B; return true;
                case "backspace":
                case "back": virtualKey = 0x08; return true;
                case "insert":
                case "ins": virtualKey = 0x2D; return true;
                case "delete":
                case "del": virtualKey = 0x2E; return true;
                case "home": virtualKey = 0x24; return true;
                case "end": virtualKey = 0x23; return true;
                case "pageup":
                case "pgup": virtualKey = 0x21; return true;
                case "pagedown":
                case "pgdn": virtualKey = 0x22; return true;
                case "left": virtualKey = 0x25; return true;
                case "up": virtualKey = 0x26; return true;
                case "right": virtualKey = 0x27; return true;
                case "down": virtualKey = 0x28; return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            UnregisterCurrent();
            if (tracker != null)
            {
                try
                {
                    tracker.Stop();
                    tracker.Tick -= OnTrackerTick;
                    tracker.Dispose();
                }
                catch
                {
                }
            }
            // 注意：这里不主动取消已置顶的窗口，设置页重载扩展时保留用户已置顶状态。
            // 应用退出流程会先调用 ClearAll()。
        }
    }
}
