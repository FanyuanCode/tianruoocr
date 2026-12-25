using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using TrOCR.Helper;

namespace TrOCR
{

    internal static class Program
    {
        public static float Factor = 1.0f;

        private static FmMain uiMainForm;

        [STAThread]
        public static void Main(string[] args)
        {
            var programStarted = new EventWaitHandle(false, EventResetMode.AutoReset, "天若OCR文字识别", out var needNew);
            if (!needNew)
            {
                programStarted.Set();
                CommonHelper.ShowHelpMsg("软件已经运行");
                return;
            }
            InitConfig();
            DealErrorConfig();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var version = Environment.OSVersion.Version;
            var value = new Version("6.1");
            Factor = CommonHelper.GetDpiFactor();
            if (version.CompareTo(value) >= 0)
            {
                CommonHelper.SetProcessDPIAware();
            }
            if (args.Length != 0 && args[0] == "更新")
            {
                new FmSetting
                {
                    Start_set = ""
                }.ShowDialog();
            }
            // 启动时不再自动访问旧版更新页面，避免旧版 update.exe 覆盖重构版。
            // 使用不绑定 MainForm 的 ApplicationContext：Application.Run(ApplicationContext)
            // 若传入窗体，会强制把主窗体设为可见，导致最小化的“耗时：”窗口出现在任务栏。
            // 这里由静态字段保持主窗体存活，消息循环、托盘图标、全局热键和扩展服务仍可正常工作。
            var mainForm = new FmMain();
            uiMainForm = mainForm;
            Application.Run(new ApplicationContext());
        }

        

        public static void CheckUpdate()
        {
            try
            {
                var html = CommonHelper.GetHtmlContent("https://www.jianshu.com/p/3afe79471cb9");
                if (string.IsNullOrEmpty(html))
                {
                    ShowUpdateMessage("检查更新失败：无法访问原版更新页面，请检查网络或代理设置。", true);
                    return;
                }

                var regex = Regex.Match(html, @"(?<=<pre><code>)[\s\S]+?(?=</code>)");
                if (!regex.Success)
                {
                    ShowUpdateMessage("检查更新失败：更新页面格式已变化，暂时无法解析版本信息。", true);
                    return;
                }

                var json = JObject.Parse(regex.Value.Trim());
                var versionToken = json["version"];
                var newVersion = versionToken == null ? string.Empty : versionToken.Value<string>();
                var curVersion = Application.ProductVersion;
                if (string.IsNullOrEmpty(newVersion))
                {
                    ShowUpdateMessage("检查更新失败：更新页面没有提供版本号。", true);
                    return;
                }
                if (!CheckVersion(newVersion, curVersion))
                {
                    ShowUpdateMessage("当前已是最新版本。\r\n当前版本：" + curVersion, false);
                    return;
                }

                // 重构版不能调用旧版 update.exe 覆盖自身，也不在检查更新时自动打开外部链接。
                var panToken = json["pan_url"];
                var mainToken = json["main_url"];
                var panUrl = panToken == null ? string.Empty : panToken.Value<string>();
                var mainUrl = mainToken == null ? string.Empty : mainToken.Value<string>();
                var message = "检测到原版天若 OCR 新版本：" + newVersion
                    + "\r\n当前重构版本：" + curVersion
                    + "\r\n\r\n为保护重构版，本软件不会自动下载或运行旧版 update.exe。";
                if (!string.IsNullOrEmpty(panUrl))
                {
                    message += "\r\n\r\n原版发布/下载地址：\r\n" + panUrl;
                }
                else if (!string.IsNullOrEmpty(mainUrl))
                {
                    message += "\r\n\r\n原版下载地址：\r\n" + mainUrl;
                }
                ShowUpdateMessage(message, false);
            }
            catch (Exception ex)
            {
                ShowUpdateMessage("检查更新失败：" + ex.Message, true);
            }
        }

        private static void ShowUpdateMessage(string message, bool warning)
        {
            Action show = delegate
            {
                var owner = uiMainForm != null && uiMainForm.IsHandleCreated && !uiMainForm.IsDisposed ? uiMainForm : null;
                MessageBox.Show(owner, message, "检查更新", MessageBoxButtons.OK,
                    warning ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            };

            try
            {
                if (uiMainForm != null && uiMainForm.IsHandleCreated && !uiMainForm.IsDisposed)
                {
                    if (uiMainForm.InvokeRequired)
                    {
                        uiMainForm.BeginInvoke(show);
                    }
                    else
                    {
                        show();
                    }
                }
                else
                {
                    show();
                }
            }
            catch
            {
            }
        }

        private static bool CheckVersion(string newVersion, string curVersion)
        {
            Version parsedNew;
            Version parsedCurrent;
            if (Version.TryParse(newVersion, out parsedNew) && Version.TryParse(curVersion, out parsedCurrent))
            {
                return parsedNew > parsedCurrent;
            }

            try
            {
                var arr1 = newVersion.Split('.');
                var arr2 = curVersion.Split('.');
                var count = Math.Max(arr1.Length, arr2.Length);
                for (int i = 0; i < count; i++)
                {
                    var n = i < arr1.Length ? Convert.ToInt32(arr1[i]) : 0;
                    var c = i < arr2.Length ? Convert.ToInt32(arr2[i]) : 0;
                    if (n != c)
                    {
                        return n > c;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static void InitConfig()
        {
            var path = AppDomain.CurrentDomain.BaseDirectory + "Data\\config.ini";
            if (!Directory.Exists(AppDomain.CurrentDomain.BaseDirectory + "Data"))
            {
                Directory.CreateDirectory(AppDomain.CurrentDomain.BaseDirectory + "Data");
            }

            if (!File.Exists(path))
            {
                using (File.Create(path))
                {
                }

                IniHelper.SetValue("配置", "接口", "搜狗");
                IniHelper.SetValue("配置", "开机自启", "True");
                IniHelper.SetValue("配置", "快速翻译", "True");
                IniHelper.SetValue("配置", "识别弹窗", "True");
                IniHelper.SetValue("配置", "窗体动画", "窗体");
                IniHelper.SetValue("配置", "记录数目", "20");
                IniHelper.SetValue("配置", "自动保存", "True");
                IniHelper.SetValue("配置", "截图位置", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                IniHelper.SetValue("配置", "翻译接口", "谷歌");
                IniHelper.SetValue("快捷键", "文字识别", "F4");
                IniHelper.SetValue("快捷键", "翻译文本", "F9");
                IniHelper.SetValue("快捷键", "记录界面", "请按下快捷键");
                IniHelper.SetValue("快捷键", "识别界面", "请按下快捷键");
                IniHelper.SetValue("密钥_百度", "secret_id", "ohqV495jygGi1ZxGje2WwsiK");
                IniHelper.SetValue("密钥_百度", "secret_key", "GvNvavR75zMUrq9qx0mnbk4K2ZUaPYUI");
                IniHelper.SetValue("代理", "代理类型", "系统代理");
                IniHelper.SetValue("代理", "服务器", "");
                IniHelper.SetValue("代理", "端口", "");
                IniHelper.SetValue("代理", "需要密码", "False");
                IniHelper.SetValue("代理", "服务器账号", "");
                IniHelper.SetValue("代理", "服务器密码", "");
                IniHelper.SetValue("更新", "检测更新", "True");
                IniHelper.SetValue("更新", "更新间隔", "True");
                IniHelper.SetValue("更新", "间隔时间", "24");
                IniHelper.SetValue("截图音效", "自动保存", "True");
                IniHelper.SetValue("截图音效", "音效路径", "Data\\screenshot.wav");
                IniHelper.SetValue("截图音效", "粘贴板", "False");
                IniHelper.SetValue("工具栏", "合并", "False");
                IniHelper.SetValue("工具栏", "分段", "False");
                IniHelper.SetValue("工具栏", "分栏", "False");
                IniHelper.SetValue("工具栏", "拆分", "False");
                IniHelper.SetValue("工具栏", "检查", "False");
                IniHelper.SetValue("工具栏", "翻译", "False");
                IniHelper.SetValue("工具栏", "顶置", "True");
                IniHelper.SetValue("取色器", "类型", "RGB");
                IniHelper.SetValue("扩展工具", "启用窗口置顶快捷键", "True");
                IniHelper.SetValue("扩展工具", "窗口置顶快捷键", "Ctrl+Alt+T");
            }
        }

        private static void DealErrorConfig()
        {
            if (IniHelper.GetValue("配置", "接口") == "发生错误")
            {
                IniHelper.SetValue("配置", "接口", "搜狗");
            }

            if (IniHelper.GetValue("配置", "开机自启") == "发生错误")
            {
                IniHelper.SetValue("配置", "开机自启", "True");
            }

            if (IniHelper.GetValue("配置", "快速翻译") == "发生错误")
            {
                IniHelper.SetValue("配置", "快速翻译", "True");
            }

            if (IniHelper.GetValue("配置", "识别弹窗") == "发生错误")
            {
                IniHelper.SetValue("配置", "识别弹窗", "True");
            }

            if (IniHelper.GetValue("配置", "窗体动画") == "发生错误")
            {
                IniHelper.SetValue("配置", "窗体动画", "窗体");
            }

            if (IniHelper.GetValue("配置", "记录数目") == "发生错误")
            {
                IniHelper.SetValue("配置", "记录数目", "20");
            }

            if (IniHelper.GetValue("配置", "自动保存") == "发生错误")
            {
                IniHelper.SetValue("配置", "自动保存", "True");
            }

            if (IniHelper.GetValue("配置", "翻译接口") == "发生错误")
            {
                IniHelper.SetValue("配置", "翻译接口", "谷歌");
            }

            if (IniHelper.GetValue("配置", "截图位置") == "发生错误")
            {
                IniHelper.SetValue("配置", "截图位置", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            }

            if (IniHelper.GetValue("快捷键", "文字识别") == "发生错误")
            {
                IniHelper.SetValue("快捷键", "文字识别", "F4");
            }

            if (IniHelper.GetValue("快捷键", "翻译文本") == "发生错误")
            {
                IniHelper.SetValue("快捷键", "翻译文本", "F9");
            }

            if (IniHelper.GetValue("快捷键", "记录界面") == "发生错误")
            {
                IniHelper.SetValue("快捷键", "记录界面", "请按下快捷键");
            }

            if (IniHelper.GetValue("快捷键", "识别界面") == "发生错误")
            {
                IniHelper.SetValue("快捷键", "识别界面", "请按下快捷键");
            }

            if (IniHelper.GetValue("密钥_百度", "secret_id") == "发生错误")
            {
                IniHelper.SetValue("密钥_百度", "secret_id", "YsZKG1wha34PlDOPYaIrIIKO");
            }

            if (IniHelper.GetValue("密钥_百度", "secret_key") == "发生错误")
            {
                IniHelper.SetValue("密钥_百度", "secret_key", "HPRZtdOHrdnnETVsZM2Nx7vbDkMfxrkD");
            }

            if (IniHelper.GetValue("代理", "代理类型") == "发生错误")
            {
                IniHelper.SetValue("代理", "代理类型", "系统代理");
            }

            if (IniHelper.GetValue("代理", "服务器") == "发生错误")
            {
                IniHelper.SetValue("代理", "服务器", "");
            }

            if (IniHelper.GetValue("代理", "端口") == "发生错误")
            {
                IniHelper.SetValue("代理", "端口", "");
            }

            if (IniHelper.GetValue("代理", "需要密码") == "发生错误")
            {
                IniHelper.SetValue("代理", "需要密码", "False");
            }

            if (IniHelper.GetValue("代理", "服务器账号") == "发生错误")
            {
                IniHelper.SetValue("代理", "服务器账号", "");
            }

            if (IniHelper.GetValue("代理", "服务器密码") == "发生错误")
            {
                IniHelper.SetValue("代理", "服务器密码", "");
            }

            if (IniHelper.GetValue("更新", "检测更新") == "发生错误")
            {
                IniHelper.SetValue("更新", "检测更新", "True");
            }

            if (IniHelper.GetValue("更新", "更新间隔") == "发生错误")
            {
                IniHelper.SetValue("更新", "更新间隔", "True");
            }

            if (IniHelper.GetValue("更新", "间隔时间") == "发生错误")
            {
                IniHelper.SetValue("更新", "间隔时间", "24");
            }

            if (IniHelper.GetValue("截图音效", "自动保存") == "发生错误")
            {
                IniHelper.SetValue("截图音效", "自动保存", "True");
            }

            if (IniHelper.GetValue("截图音效", "音效路径") == "发生错误")
            {
                IniHelper.SetValue("截图音效", "音效路径", "Data\\screenshot.wav");
            }

            if (IniHelper.GetValue("截图音效", "粘贴板") == "发生错误")
            {
                IniHelper.SetValue("截图音效", "粘贴板", "False");
            }

            if (IniHelper.GetValue("工具栏", "合并") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "合并", "False");
            }

            if (IniHelper.GetValue("工具栏", "拆分") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "拆分", "False");
            }

            if (IniHelper.GetValue("工具栏", "检查") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "检查", "False");
            }

            if (IniHelper.GetValue("工具栏", "翻译") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "翻译", "False");
            }

            if (IniHelper.GetValue("工具栏", "分段") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "分段", "False");
            }

            if (IniHelper.GetValue("工具栏", "分栏") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "分栏", "False");
            }

            if (IniHelper.GetValue("工具栏", "顶置") == "发生错误")
            {
                IniHelper.SetValue("工具栏", "顶置", "True");
            }

            if (IniHelper.GetValue("取色器", "类型") == "发生错误")
            {
                IniHelper.SetValue("取色器", "类型", "RGB");
            }

            if (IniHelper.GetValue("特殊", "ali_cookie") == "发生错误")
            {
                IniHelper.SetValue("特殊", "ali_cookie",
                    "cna=noXhE38FHGkCAXDve7YaZ8Tn; cnz=noXhE4/VhB8CAbZ773ApeV14; isg=BGJi2c2YTeeP6FG7S_Re8kveu-jEs2bNwToQnKz7jlWAfwL5lEO23eh9q3km9N5l; ");
            }

            if (IniHelper.GetValue("特殊", "ali_account") == "发生错误")
            {
                IniHelper.SetValue("特殊", "ali_account", "");
            }

            if (IniHelper.GetValue("特殊", "ali_password") == "发生错误")
            {
                IniHelper.SetValue("特殊", "ali_password", "");
            }

            if (IniHelper.GetValue("扩展工具", "启用窗口置顶快捷键") == "发生错误")
            {
                IniHelper.SetValue("扩展工具", "启用窗口置顶快捷键", "True");
            }

            if (IniHelper.GetValue("扩展工具", "窗口置顶快捷键") == "发生错误")
            {
                IniHelper.SetValue("扩展工具", "窗口置顶快捷键", "Ctrl+Alt+T");
            }
        }
    }
}
