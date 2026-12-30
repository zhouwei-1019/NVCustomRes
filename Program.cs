using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

[assembly: AssemblyTitle("NVIDIA 自定义分辨率工具")]
[assembly: AssemblyProduct("NVIDIA Custom Resolution Manager")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace NVCustomRes
{
    public class GpuRegInfo
    {
        public string SubKeyPath { get; set; }
        public string FullPath { get; set; }
        public string DriverDesc { get; set; }
        public string[] NVModes { get; set; }
    }

    public class ResolutionPreset
    {
        public string ModeToken { get; set; }
        public bool Selected { get; set; }

        public string DisplayTitle
        {
            get
            {
                Match m = Regex.Match(ModeToken ?? "", @"^(\d+)x(\d+)x");
                if (m.Success)
                    return m.Groups[1].Value + " × " + m.Groups[2].Value;
                return ModeToken;
            }
        }

        public string AspectLabel
        {
            get
            {
                Match m = Regex.Match(ModeToken ?? "", @"^(\d+)x(\d+)x");
                if (!m.Success) return "";
                int w = int.Parse(m.Groups[1].Value);
                int h = int.Parse(m.Groups[2].Value);
                int g = Gcd(w, h);
                int rw = w / g;
                int rh = h / g;
                if (rw == 8 && rh == 5) { rw = 16; rh = 10; }
                if (rw > 40 || rh > 40)
                    return string.Format("{0:0.##}:1", (double)w / h);
                return rw + ":" + rh;
            }
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0) { int t = a % b; a = b; b = t; }
            return a == 0 ? 1 : a;
        }
    }

    public class ApplyResult
    {
        public bool Success { get; set; }
        public bool AnyChanged { get; set; }
        public string Message { get; set; }
        public string BackupFile { get; set; }
    }

    public enum PostApplyAction
    {
        None,
        Reboot,
        Shutdown
    }

    public static class RegistryHelper
    {
        private const string DisplayClassSubKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        private const string ClassRootSubKey = @"SYSTEM\CurrentControlSet\Control\Class";

        public static string AppDataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NVCustomRes");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string BackupDir
        {
            get
            {
                string dir = Path.Combine(AppDataDir, "Backups");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string PresetsFile
        {
            get { return Path.Combine(AppDataDir, "presets.txt"); }
        }

        public static List<ResolutionPreset> LoadPresets()
        {
            var list = new List<ResolutionPreset>();
            try
            {
                if (File.Exists(PresetsFile))
                {
                    foreach (string raw in File.ReadAllLines(PresetsFile, Encoding.UTF8))
                    {
                        string t = raw.Trim();
                        if (string.IsNullOrEmpty(t) || t.StartsWith("#")) continue;
                        bool selected = true;
                        if (t.StartsWith("0|") || t.StartsWith("1|"))
                        {
                            selected = t.StartsWith("1|");
                            t = t.Substring(2).Trim();
                        }
                        if (Regex.IsMatch(t, @"^\d+x\d+x\d+(,\d+)*$"))
                        {
                            if (!list.Any(x => string.Equals(x.ModeToken, t, StringComparison.OrdinalIgnoreCase)))
                                list.Add(new ResolutionPreset { ModeToken = t, Selected = selected });
                        }
                    }
                }
            }
            catch { }

            if (list.Count == 0)
            {
                list.Add(new ResolutionPreset { ModeToken = "3456x2160x8,16,32,64", Selected = true });
                list.Add(new ResolutionPreset { ModeToken = "1728x1080x8,16,32,64", Selected = true });
                SavePresets(list);
            }
            return list;
        }

        public static void SavePresets(IEnumerable<ResolutionPreset> presets)
        {
            try
            {
                var lines = presets.Select(p => (p.Selected ? "1|" : "0|") + p.ModeToken).ToArray();
                File.WriteAllLines(PresetsFile, lines, new UTF8Encoding(false));
            }
            catch { }
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public static List<GpuRegInfo> FindNvidiaKeys()
        {
            var candidates = new List<GpuRegInfo>();
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                ScanClassKey(hklm, DisplayClassSubKey, candidates, true);

                if (candidates.Count == 0)
                {
                    using (RegistryKey root = hklm.OpenSubKey(ClassRootSubKey, false))
                    {
                        if (root != null)
                        {
                            foreach (string guid in root.GetSubKeyNames())
                            {
                                ScanClassKey(hklm, ClassRootSubKey + "\\" + guid, candidates, false);
                            }
                        }
                    }
                }
            }

            var nvOnly = candidates.Where(c => (c.DriverDesc ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            return nvOnly.Count > 0 ? nvOnly : candidates;
        }

        private static void ScanClassKey(RegistryKey hklm, string classSubKey, List<GpuRegInfo> results, bool numericOnly)
        {
            try
            {
                using (RegistryKey cls = hklm.OpenSubKey(classSubKey, false))
                {
                    if (cls == null) return;
                    foreach (string child in cls.GetSubKeyNames())
                    {
                        if (numericOnly && !Regex.IsMatch(child, @"^\d{4}$")) continue;
                        string fullSub = classSubKey + "\\" + child;
                        try
                        {
                            using (RegistryKey sub = hklm.OpenSubKey(fullSub, false))
                            {
                                if (sub == null) continue;
                                object val = sub.GetValue("NV_Modes");
                                if (val != null)
                                {
                                    string[] modes = val as string[];
                                    if (modes == null)
                                        modes = new string[] { val.ToString() };

                                    string desc = sub.GetValue("DriverDesc") as string;
                                    if (string.IsNullOrEmpty(desc)) desc = "NVIDIA Display Adapter";

                                    results.Add(new GpuRegInfo
                                    {
                                        SubKeyPath = fullSub,
                                        FullPath = "HKEY_LOCAL_MACHINE\\" + fullSub,
                                        DriverDesc = desc,
                                        NVModes = modes
                                    });
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        public static bool ContainsMode(string[] nvModes, string modeToken)
        {
            if (nvModes == null || nvModes.Length == 0) return false;
            string pattern = @"(?i)(?<=^|\s)" + Regex.Escape(modeToken) + @"(?=\s|=|;|$)";
            foreach (string line in nvModes)
            {
                if (!string.IsNullOrEmpty(line) && Regex.IsMatch(line, pattern))
                    return true;
            }
            return false;
        }

        public static ApplyResult ApplyModes(List<string> targetModes, bool dryRun)
        {
            if (targetModes == null || targetModes.Count == 0)
                return new ApplyResult { Success = false, Message = "请至少勾选一个自定义分辨率。" };

            foreach (string m in targetModes)
            {
                if (!Regex.IsMatch(m, @"^\d+x\d+x\d+(,\d+)*$"))
                    return new ApplyResult { Success = false, Message = "分辨率格式无效：" + m };
            }

            List<GpuRegInfo> gpus = FindNvidiaKeys();
            if (gpus.Count == 0)
                return new ApplyResult { Success = false, Message = "未在注册表中找到包含 NV_Modes 的 NVIDIA 显卡项，请确认已安装 NVIDIA 驱动。" };

            bool anyChanged = false;
            string lastBackup = null;

            foreach (GpuRegInfo gpu in gpus)
            {
                string[] lines = gpu.NVModes;
                if (lines == null || lines.Length == 0)
                    return new ApplyResult { Success = false, Message = "NV_Modes 数值为空，已中止写入。" };

                int targetIdx = -1;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!string.IsNullOrEmpty(lines[i]) && Regex.IsMatch(lines[i], @"^\{\*\}[A-Za-z]+\s+"))
                    {
                        targetIdx = i;
                        break;
                    }
                }

                if (targetIdx < 0)
                    return new ApplyResult { Success = false, Message = "NV_Modes 格式与预期不符（未找到 {*} 开头行），已中止以防损坏配置。" };

                string targetLine = lines[targetIdx];
                var missing = new List<string>();
                foreach (string mode in targetModes)
                {
                    string pat = @"(?i)(?<=^|\s)" + Regex.Escape(mode) + @"(?=\s|=|;|$)";
                    if (!Regex.IsMatch(targetLine, pat))
                        missing.Add(mode);
                }

                if (missing.Count == 0)
                    continue;

                string insertStr = string.Join(" ", missing.ToArray());
                string newLine;
                Match m1 = Regex.Match(targetLine, @"^(\{\*\}[A-Za-z]+\s+\d+x\d+x[\d,]+)(\s+.*)$");
                if (m1.Success)
                {
                    newLine = m1.Groups[1].Value + " " + insertStr + m1.Groups[2].Value;
                }
                else
                {
                    Match m2 = Regex.Match(targetLine, @"^(\{\*\}[A-Za-z]+\s+)(.*)$");
                    if (m2.Success)
                        newLine = m2.Groups[1].Value + insertStr + " " + m2.Groups[2].Value;
                    else
                        return new ApplyResult { Success = false, Message = "无法定位 NV_Modes 插入位置，已中止。" };
                }

                if (dryRun)
                {
                    anyChanged = true;
                    continue;
                }

                // Export backup before writing
                try
                {
                    string leaf = Path.GetFileName(gpu.SubKeyPath);
                    string ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string backupFile = Path.Combine(BackupDir, string.Format("NV_Modes_{0}_{1}.reg", leaf, ts));
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = "reg.exe",
                        Arguments = string.Format("export \"HKLM\\{0}\" \"{1}\" /y", gpu.SubKeyPath, backupFile),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (Process p = Process.Start(psi))
                    {
                        p.WaitForExit(15000);
                        if (p.ExitCode == 0) lastBackup = backupFile;
                    }
                }
                catch { }

                string[] newLines = (string[])lines.Clone();
                newLines[targetIdx] = newLine;

                try
                {
                    using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (RegistryKey regKey = hklm.OpenSubKey(gpu.SubKeyPath, true))
                    {
                        if (regKey == null)
                            return new ApplyResult { Success = false, Message = "无法以管理员权限打开注册表项：" + gpu.SubKeyPath };

                        regKey.SetValue("NV_Modes", newLines, RegistryValueKind.MultiString);
                    }

                    // Verify write
                    using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (RegistryKey regKey = hklm.OpenSubKey(gpu.SubKeyPath, false))
                    {
                        string[] verify = regKey.GetValue("NV_Modes") as string[];
                        foreach (string mode in targetModes)
                        {
                            if (!ContainsMode(verify, mode))
                                return new ApplyResult { Success = false, Message = "写入校验失败，请检查是否被安全软件拦截。" };
                        }
                    }

                    anyChanged = true;
                }
                catch (Exception ex)
                {
                    return new ApplyResult { Success = false, Message = "写入注册表失败：" + ex.Message };
                }
            }

            if (!anyChanged)
            {
                return new ApplyResult
                {
                    Success = true,
                    AnyChanged = false,
                    Message = "所选分辨率均已存在于注册表中，无需重复写入。"
                };
            }

            return new ApplyResult
            {
                Success = true,
                AnyChanged = true,
                BackupFile = lastBackup,
                Message = dryRun
                    ? "[演练] 校验通过，将写入缺失的分辨率。"
                    : "已成功写入注册表并自动备份！重启或重新开机后即可生效。"
            };
        }
    }

    public class MainWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        // Palette
        private static readonly SolidColorBrush BgCanvas     = BrushFromHex("#0D1015");
        private static readonly SolidColorBrush BgCard       = BrushFromHex("#151A22");
        private static readonly SolidColorBrush BgCardHover  = BrushFromHex("#1D2530");
        private static readonly SolidColorBrush BgInput      = BrushFromHex("#0F1319");
        private static readonly SolidColorBrush BorderSubtle = BrushFromHex("#242C37");
        private static readonly SolidColorBrush AccentGreen  = BrushFromHex("#76B900");
        private static readonly SolidColorBrush AccentHover  = BrushFromHex("#88D400");
        private static readonly SolidColorBrush AccentPress  = BrushFromHex("#629A00");
        private static readonly SolidColorBrush TextPrimary  = BrushFromHex("#F0F4F8");
        private static readonly SolidColorBrush TextMuted    = BrushFromHex("#8A94A3");
        private static readonly SolidColorBrush PillOkBg     = BrushFromHex("#132E1C");
        private static readonly SolidColorBrush PillOkFg     = BrushFromHex("#4ADE80");
        private static readonly SolidColorBrush PillWarnBg   = BrushFromHex("#332610");
        private static readonly SolidColorBrush PillWarnFg   = BrushFromHex("#FBBF24");
        private static readonly SolidColorBrush PillErrBg    = BrushFromHex("#3A161C");
        private static readonly SolidColorBrush PillErrFg    = BrushFromHex("#F87171");
        private static readonly SolidColorBrush ChipBg       = BrushFromHex("#1A212C");
        private static readonly SolidColorBrush ChipHover    = BrushFromHex("#242E3D");
        private static readonly SolidColorBrush DangerHover  = BrushFromHex("#341B20");

        private static readonly string[] QuickPresets = new[]
        {
            "3840x1600",
            "3200x1800",
            "2560x1080",
            "2560x1440",
            "1920x1080"
        };

        private List<ResolutionPreset> _presets;
        private List<GpuRegInfo> _gpus;

        private TextBlock _gpuNameText;
        private TextBlock _gpuPathText;
        private Border _gpuDot;
        private StackPanel _presetListPanel;
        private TextBox _widthBox;
        private TextBox _heightBox;
        private Border _bannerBorder;
        private TextBlock _bannerText;
        private Button _applyRebootBtn;
        private Button _applyOnlyBtn;
        private Button _applyShutdownBtn;

        public MainWindow()
        {
            Title = "NVIDIA 自定义分辨率";
            Width = 540;
            SizeToContent = SizeToContent.Height;
            MinHeight = 520;
            MaxHeight = 820;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStyle = WindowStyle.None;
            Background = BgCanvas;
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
            Foreground = TextPrimary;

            var chrome = new WindowChrome
            {
                CaptionHeight = 46,
                CornerRadius = new CornerRadius(12),
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);

            try
            {
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
                {
                    if (icon != null)
                    {
                        this.Icon = Imaging.CreateBitmapSourceFromHIcon(
                            icon.Handle,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                    }
                }
            }
            catch { }

            SourceInitialized += OnSourceInitialized;

            _presets = RegistryHelper.LoadPresets();
            Content = BuildUI();
            RefreshState(null, false);
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch { }
        }

        private UIElement BuildUI()
        {
            var outer = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1)
            };

            var root = new StackPanel();
            outer.Child = root;

            // --- Custom Title Bar ---
            var titleBar = new Grid
            {
                Height = 46,
                Background = BrushFromHex("#11151C")
            };
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            };

            if (this.Icon != null)
            {
                titleLeft.Children.Add(new Image
                {
                    Source = this.Icon,
                    Width = 20,
                    Height = 20,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            titleLeft.Children.Add(new TextBlock
            {
                Text = "NVIDIA 自定义分辨率",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            titleLeft.Children.Add(new Border
            {
                Background = PillOkBg,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "NV_Modes",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = PillOkFg
                }
            });
            Grid.SetColumn(titleLeft, 0);
            titleBar.Children.Add(titleLeft);

            var winBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var minBtn = MakeCaptionButton("—", false);
            minBtn.Click += (s, e) => WindowState = WindowState.Minimized;
            var closeBtn = MakeCaptionButton("✕", true);
            closeBtn.Click += (s, e) => Close();
            winBtns.Children.Add(minBtn);
            winBtns.Children.Add(closeBtn);
            Grid.SetColumn(winBtns, 1);
            titleBar.Children.Add(winBtns);

            root.Children.Add(titleBar);
            root.Children.Add(new Border { Height = 1, Background = BorderSubtle });

            // --- Main Body ---
            var body = new StackPanel { Margin = new Thickness(20, 16, 20, 20) };
            root.Children.Add(body);

            // 1. GPU Status Card
            var gpuCard = MakeCard();
            var gpuGrid = new Grid();
            gpuGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            gpuGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            gpuGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _gpuDot = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = AccentGreen,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 12, 0)
            };
            Grid.SetColumn(_gpuDot, 0);
            gpuGrid.Children.Add(_gpuDot);

            var gpuTextStack = new StackPanel();
            _gpuNameText = new TextBlock
            {
                Text = "正在检测 NVIDIA 显卡...",
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary
            };
            _gpuPathText = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = TextMuted,
                Margin = new Thickness(0, 4, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            gpuTextStack.Children.Add(_gpuNameText);
            gpuTextStack.Children.Add(_gpuPathText);
            Grid.SetColumn(gpuTextStack, 1);
            gpuGrid.Children.Add(gpuTextStack);

            var headerActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };

            var backupBtn = MakeSecondaryButton("备份目录", 66, 28);
            backupBtn.FontSize = 11.5;
            backupBtn.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", RegistryHelper.BackupDir); }
                catch (Exception ex) { ShowBanner("无法打开备份目录：" + ex.Message, true); }
            };
            headerActions.Children.Add(backupBtn);

            var refreshBtn = MakeSecondaryButton("刷新", 48, 28);
            refreshBtn.FontSize = 11.5;
            refreshBtn.Margin = new Thickness(6, 0, 0, 0);
            refreshBtn.Click += (s, e) => RefreshState("已刷新注册表状态。", false);
            headerActions.Children.Add(refreshBtn);

            Grid.SetColumn(headerActions, 2);
            gpuGrid.Children.Add(headerActions);

            gpuCard.Child = gpuGrid;
            body.Children.Add(gpuCard);

            // 2. Resolution Selector Card
            var resCard = MakeCard();
            resCard.Margin = new Thickness(0, 14, 0, 0);
            var resStack = new StackPanel();

            var resHeader = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            resHeader.Children.Add(new TextBlock
            {
                Text = "选择要应用的自定义分辨率",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            resHeader.Children.Add(new TextBlock
            {
                Text = "勾选需要写入的项目",
                FontSize = 11.5,
                Foreground = TextMuted,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
            resStack.Children.Add(resHeader);

            var scroll = new ScrollViewer
            {
                MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            _presetListPanel = new StackPanel();
            scroll.Content = _presetListPanel;
            resStack.Children.Add(scroll);

            // Quick-add common resolution chips
            var quickPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            quickPanel.Children.Add(new TextBlock
            {
                Text = "快捷添加:",
                FontSize = 11.5,
                Foreground = TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 4)
            });

            foreach (string qp in QuickPresets)
            {
                string capturedQp = qp;
                var chip = new Button
                {
                    Content = "+ " + qp.Replace("x", "×"),
                    Height = 25,
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 6, 4),
                    FontSize = 11,
                    Foreground = BrushFromHex("#B0BAC6"),
                    BorderBrush = BorderSubtle,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                chip.Template = MakeFlatButtonTemplate(ChipBg, ChipHover, BgCard, 12);
                chip.Click += (s, e) => AddResolutionByString(capturedQp);
                quickPanel.Children.Add(chip);
            }
            resStack.Children.Add(quickPanel);

            // Manual custom resolution input row
            var addBorder = new Border
            {
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 10, 0, 0),
                Padding = new Thickness(0, 12, 0, 0)
            };
            var addGrid = new Grid();
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var addLabel = new TextBlock
            {
                Text = "自定义",
                FontSize = 12,
                Foreground = TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(addLabel, 0);
            addGrid.Children.Add(addLabel);

            var widthWrap = MakeInputBox("宽，如 3456", out _widthBox);
            Grid.SetColumn(widthWrap, 1);
            addGrid.Children.Add(widthWrap);

            var mulText = new TextBlock
            {
                Text = "×",
                FontSize = 14,
                Foreground = TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            Grid.SetColumn(mulText, 2);
            addGrid.Children.Add(mulText);

            var heightWrap = MakeInputBox("高，如 2160", out _heightBox);
            Grid.SetColumn(heightWrap, 3);
            addGrid.Children.Add(heightWrap);

            var addBtn = MakeSecondaryButton("+ 添加", 68, 32);
            addBtn.Margin = new Thickness(10, 0, 0, 0);
            addBtn.Click += OnAddPresetClick;
            Grid.SetColumn(addBtn, 4);
            addGrid.Children.Add(addBtn);

            addBorder.Child = addGrid;
            resStack.Children.Add(addBorder);

            resCard.Child = resStack;
            body.Children.Add(resCard);

            // 3. Feedback Banner
            _bannerBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 14, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _bannerText = new TextBlock
            {
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            };
            _bannerBorder.Child = _bannerText;
            body.Children.Add(_bannerBorder);

            // 4. Bottom Action Buttons: Apply & Reboot / Apply Only / Apply & Shutdown
            _applyRebootBtn = MakePrimaryButton("应用并重启电脑");
            _applyRebootBtn.Margin = new Thickness(0, 16, 0, 0);
            _applyRebootBtn.Click += (s, e) => ExecuteApplyFlow(PostApplyAction.Reboot);
            body.Children.Add(_applyRebootBtn);

            var subActionsGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            subActionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            subActionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            subActionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _applyOnlyBtn = MakeSecondaryButton("仅应用（稍后手动重启）", 0, 38);
            _applyOnlyBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            _applyOnlyBtn.FontWeight = FontWeights.Medium;
            _applyOnlyBtn.Click += (s, e) => ExecuteApplyFlow(PostApplyAction.None);
            Grid.SetColumn(_applyOnlyBtn, 0);
            subActionsGrid.Children.Add(_applyOnlyBtn);

            _applyShutdownBtn = MakeSecondaryButton("应用并关机", 0, 38);
            _applyShutdownBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            _applyShutdownBtn.FontWeight = FontWeights.Medium;
            _applyShutdownBtn.Template = MakeFlatButtonTemplate(BgCard, DangerHover, PillErrBg, 8);
            _applyShutdownBtn.Click += (s, e) => ExecuteApplyFlow(PostApplyAction.Shutdown);
            Grid.SetColumn(_applyShutdownBtn, 2);
            subActionsGrid.Children.Add(_applyShutdownBtn);

            body.Children.Add(subActionsGrid);

            return outer;
        }

        private void RefreshState(string optionalBanner, bool isError)
        {
            _gpus = RegistryHelper.FindNvidiaKeys();
            bool hasGpu = _gpus.Count > 0;
            if (!hasGpu)
            {
                _gpuDot.Background = PillErrFg;
                _gpuNameText.Text = "未检测到 NVIDIA 显卡 NV_Modes";
                _gpuPathText.Text = "请确认已安装 NVIDIA 显卡驱动";
            }
            else
            {
                GpuRegInfo primary = _gpus[0];
                _gpuDot.Background = AccentGreen;
                _gpuNameText.Text = primary.DriverDesc;
                string leaf = Path.GetFileName(primary.SubKeyPath);
                _gpuPathText.Text = @"HKLM\...\Control\Class\{4d36e968-...}\" + leaf;
                _gpuPathText.ToolTip = primary.FullPath;
            }

            _applyRebootBtn.IsEnabled = hasGpu;
            _applyOnlyBtn.IsEnabled = hasGpu;
            _applyShutdownBtn.IsEnabled = hasGpu;

            RebuildPresetRows();

            if (!string.IsNullOrEmpty(optionalBanner))
            {
                ShowBanner(optionalBanner, isError);
            }
            else if (hasGpu)
            {
                bool anyMissing = _presets.Any(p => p.Selected && !_gpus.All(g => RegistryHelper.ContainsMode(g.NVModes, p.ModeToken)));
                if (anyMissing)
                {
                    ShowBanner("检测到有未写入的分辨率，选择下方任一应用方式即可一键写入（写入前自动备份）。", false, true);
                }
                else
                {
                    ShowBanner("当前勾选的分辨率均已在注册表中生效；新增分辨率或更新驱动后点下方按钮即可。", false, false);
                }
            }
        }

        private void RebuildPresetRows()
        {
            _presetListPanel.Children.Clear();
            foreach (ResolutionPreset preset in _presets)
            {
                bool exists = _gpus != null && _gpus.Count > 0 &&
                              _gpus.All(g => RegistryHelper.ContainsMode(g.NVModes, preset.ModeToken));

                var rowBorder = new Border
                {
                    Background = BgInput,
                    BorderBrush = BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 9, 10, 9),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var cb = new CheckBox
                {
                    IsChecked = preset.Selected,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0),
                    Cursor = Cursors.Hand
                };
                ResolutionPreset captured = preset;
                cb.Checked += (s, e) => { captured.Selected = true; RegistryHelper.SavePresets(_presets); };
                cb.Unchecked += (s, e) => { captured.Selected = false; RegistryHelper.SavePresets(_presets); };
                Grid.SetColumn(cb, 0);
                rowGrid.Children.Add(cb);

                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
                titleRow.Children.Add(new TextBlock
                {
                    Text = preset.DisplayTitle,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                });

                string aspect = preset.AspectLabel;
                if (!string.IsNullOrEmpty(aspect))
                {
                    titleRow.Children.Add(new Border
                    {
                        Background = ChipBg,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = aspect,
                            FontSize = 10.5,
                            Foreground = TextMuted
                        }
                    });
                }

                infoStack.Children.Add(titleRow);
                infoStack.Children.Add(new TextBlock
                {
                    Text = preset.ModeToken,
                    FontSize = 11,
                    Foreground = TextMuted,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(infoStack, 1);
                rowGrid.Children.Add(infoStack);

                var pill = new Border
                {
                    Background = exists ? PillOkBg : PillWarnBg,
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(9, 3, 9, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 6, 0),
                    Child = new TextBlock
                    {
                        Text = exists ? "已在注册表" : "待写入",
                        FontSize = 11,
                        FontWeight = FontWeights.Medium,
                        Foreground = exists ? PillOkFg : PillWarnFg
                    }
                };
                Grid.SetColumn(pill, 2);
                rowGrid.Children.Add(pill);

                var delBtn = new Button
                {
                    Content = "×",
                    Width = 24,
                    Height = 24,
                    FontSize = 14,
                    Foreground = TextMuted,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "从列表中移除"
                };
                delBtn.Template = MakeFlatButtonTemplate(Brushes.Transparent, BrushFromHex("#2A1A1E"), BrushFromHex("#3A161C"), 6);
                delBtn.Click += (s, e) =>
                {
                    _presets.Remove(captured);
                    RegistryHelper.SavePresets(_presets);
                    RefreshState("已从列表移除 " + captured.DisplayTitle + "（不会删除已写入的注册表项）。", false);
                };
                Grid.SetColumn(delBtn, 3);
                rowGrid.Children.Add(delBtn);

                rowBorder.Child = rowGrid;
                _presetListPanel.Children.Add(rowBorder);
            }
        }

        private void AddResolutionByString(string wh)
        {
            string[] parts = wh.Split('x');
            if (parts.Length != 2) return;
            AddResolution(int.Parse(parts[0]), int.Parse(parts[1]));
        }

        private void AddResolution(int w, int h)
        {
            string token = string.Format("{0}x{1}x8,16,32,64", w, h);
            var existing = _presets.FirstOrDefault(p => string.Equals(p.ModeToken, token, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Selected = true;
                RegistryHelper.SavePresets(_presets);
                RefreshState("该分辨率已在列表中并已勾选：" + w + " × " + h, false);
                return;
            }

            _presets.Add(new ResolutionPreset { ModeToken = token, Selected = true });
            RegistryHelper.SavePresets(_presets);
            RefreshState("已添加 " + w + " × " + h + "，请点击下方按钮应用到注册表。", false);
        }

        private void OnAddPresetClick(object sender, RoutedEventArgs e)
        {
            string wText = (_widthBox.Text ?? "").Trim();
            string hText = (_heightBox.Text ?? "").Trim();
            int w, h;
            if (!int.TryParse(wText, out w) || !int.TryParse(hText, out h) || w < 320 || h < 200 || w > 16384 || h > 16384)
            {
                ShowBanner("请输入有效的宽度和高度（例如 3456 和 2160）。", true);
                return;
            }

            _widthBox.Text = "";
            _heightBox.Text = "";
            AddResolution(w, h);
        }

        private void ExecuteApplyFlow(PostApplyAction postAction)
        {
            var selected = _presets.Where(p => p.Selected).Select(p => p.ModeToken).ToList();
            if (selected.Count == 0)
            {
                ShowBanner("请先勾选至少一个要应用的分辨率。", true);
                return;
            }

            // Confirm power action intent upfront if user chose Reboot or Shutdown
            if (postAction == PostApplyAction.Reboot)
            {
                if (MessageBox.Show(this,
                    "将写入所选自定义分辨率并立即重启电脑，请确认已保存当前工作。\n是否继续？",
                    "应用并重启确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    return;
                }
            }
            else if (postAction == PostApplyAction.Shutdown)
            {
                if (MessageBox.Show(this,
                    "将写入所选自定义分辨率并立即关机，请确认已保存当前工作。\n是否继续？",
                    "应用并关机确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            // Check if all selected resolutions are already present
            _gpus = RegistryHelper.FindNvidiaKeys();
            bool alreadyAllPresent = _gpus.Count > 0 && selected.All(m => _gpus.All(g => RegistryHelper.ContainsMode(g.NVModes, m)));

            bool applySucceeded = false;
            string applyMessage = "";

            if (alreadyAllPresent)
            {
                applySucceeded = true;
                applyMessage = "所选分辨率均已存在于注册表中，无需重复写入。";
            }
            else if (RegistryHelper.IsAdministrator())
            {
                ApplyResult res = RegistryHelper.ApplyModes(selected, false);
                applySucceeded = res.Success;
                applyMessage = res.Message;
            }
            else
            {
                // Elevate helper worker to write registry cleanly
                string resultFile = Path.Combine(RegistryHelper.AppDataDir, "last_apply_result.txt");
                try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }

                string exePath = Assembly.GetExecutingAssembly().Location;
                string modesArg = string.Join(" ", selected.ToArray());

                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = string.Format("--apply \"{0}\" \"{1}\"", modesArg, resultFile),
                        Verb = "runas",
                        UseShellExecute = true
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit();
                    }

                    if (File.Exists(resultFile))
                    {
                        string[] lines = File.ReadAllLines(resultFile, Encoding.UTF8);
                        applySucceeded = lines.Length > 0 && lines[0] == "OK";
                        applyMessage = lines.Length > 2 ? lines[2] : (applySucceeded ? "写入成功！" : "写入失败。");
                    }
                    else
                    {
                        applySucceeded = false;
                        applyMessage = "未收到写入结果，请检查是否取消了管理员权限确认。";
                    }
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    ShowBanner("已取消管理员权限授权，未修改注册表。", true);
                    return;
                }
                catch (Exception ex)
                {
                    ShowBanner("启动提权进程失败：" + ex.Message, true);
                    return;
                }
            }

            RefreshState(applyMessage, !applySucceeded);
            if (!applySucceeded) return;

            if (postAction == PostApplyAction.Reboot)
            {
                TriggerPowerCommand("/r /t 3 /c \"正在重启以应用 NVIDIA 自定义分辨率设置\"", "应用完成！电脑将在 3 秒后重启...");
            }
            else if (postAction == PostApplyAction.Shutdown)
            {
                TriggerPowerCommand("/s /t 3 /c \"已写入 NVIDIA 自定义分辨率设置，正在关机\"", "应用完成！电脑将在 3 秒后关机...");
            }
            else
            {
                ShowBanner(alreadyAllPresent
                    ? "所选分辨率均已在注册表中，无需重复写入。"
                    : "已暂应用并自动备份！下次手动重启或重新开机后即可生效。", false, false);
            }
        }

        private void TriggerPowerCommand(string args, string bannerMsg)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown.exe",
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                ShowBanner(bannerMsg, false, true);
            }
            catch (Exception ex)
            {
                ShowBanner("注册表已写入，但执行电源命令失败：" + ex.Message + "，请手动重启或关机。", true);
            }
        }

        private void ShowBanner(string text, bool isError, bool isWarning = false)
        {
            _bannerText.Text = text;
            if (isError)
            {
                _bannerBorder.Background = PillErrBg;
                _bannerText.Foreground = PillErrFg;
            }
            else if (isWarning)
            {
                _bannerBorder.Background = PillWarnBg;
                _bannerText.Foreground = PillWarnFg;
            }
            else
            {
                _bannerBorder.Background = PillOkBg;
                _bannerText.Foreground = PillOkFg;
            }
            _bannerBorder.Visibility = Visibility.Visible;
        }

        // --- UI Builders ---
        private static SolidColorBrush BrushFromHex(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        private static Border MakeCard()
        {
            return new Border
            {
                Background = BgCard,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 14, 16, 14)
            };
        }

        private static Border MakeInputBox(string placeholder, out TextBox textBox)
        {
            var container = new Border
            {
                Height = 32,
                Background = BgInput,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };

            var grid = new Grid();
            var ph = new TextBlock
            {
                Text = placeholder,
                Foreground = BrushFromHex("#556070"),
                FontSize = 12,
                Margin = new Thickness(9, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            var tb = new TextBox
            {
                Background = Brushes.Transparent,
                Foreground = TextPrimary,
                CaretBrush = AccentGreen,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            tb.TextChanged += (s, e) =>
            {
                ph.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
            };
            tb.GotFocus += (s, e) => { container.BorderBrush = AccentGreen; };
            tb.LostFocus += (s, e) => { container.BorderBrush = BorderSubtle; };

            grid.Children.Add(ph);
            grid.Children.Add(tb);
            container.Child = grid;
            textBox = tb;
            return container;
        }

        private static Button MakeCaptionButton(string label, bool isClose)
        {
            var btn = new Button
            {
                Content = label,
                Width = 44,
                Height = 46,
                FontSize = 12,
                Foreground = TextMuted,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            WindowChrome.SetIsHitTestVisibleInChrome(btn, true);
            btn.Template = MakeFlatButtonTemplate(
                Brushes.Transparent,
                isClose ? BrushFromHex("#C42B1C") : BrushFromHex("#222933"),
                isClose ? BrushFromHex("#A82215") : BrushFromHex("#2D3644"),
                0);
            return btn;
        }

        private static Button MakePrimaryButton(string label)
        {
            var btn = new Button
            {
                Content = label,
                Height = 44,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#0A0D0A"),
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(0)
            };
            btn.Template = MakeFlatButtonTemplate(AccentGreen, AccentHover, AccentPress, 9);
            return btn;
        }

        private static Button MakeSecondaryButton(string label, double width, double height)
        {
            var btn = new Button
            {
                Content = label,
                Height = height,
                FontSize = 12.5,
                Foreground = TextPrimary,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            if (width > 0) btn.Width = width;
            btn.Template = MakeFlatButtonTemplate(BgCard, BgCardHover, BrushFromHex("#232C39"), 8);
            return btn;
        }

        private static ControlTemplate MakeFlatButtonTemplate(Brush normal, Brush hover, Brush pressed, double radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "bd");
            borderFactory.SetValue(Border.BackgroundProperty, normal);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            borderFactory.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });

            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenterFactory.SetBinding(ContentPresenter.MarginProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            borderFactory.AppendChild(presenterFactory);
            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hover, "bd"));
            template.Triggers.Add(hoverTrigger);

            var pressTrigger = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressTrigger.Setters.Add(new Setter(Border.BackgroundProperty, pressed, "bd"));
            template.Triggers.Add(pressTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "bd"));
            template.Triggers.Add(disabledTrigger);

            return template;
        }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // Elevated worker mode: --apply "<space-separated modes>" "<result file>"
            if (args != null && args.Length >= 3 && string.Equals(args[0], "--apply", StringComparison.OrdinalIgnoreCase))
            {
                var modes = args[1].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                string resultFile = args[2];
                ApplyResult res = RegistryHelper.ApplyModes(modes, false);
                try
                {
                    File.WriteAllLines(resultFile, new[]
                    {
                        res.Success ? "OK" : "ERR",
                        res.AnyChanged ? "CHANGED" : "UNCHANGED",
                        res.Message ?? ""
                    }, new UTF8Encoding(false));
                }
                catch { }
                return res.Success ? 0 : 1;
            }

            // CLI dry-run mode for automated testing
            if (args != null && args.Length >= 1 && string.Equals(args[0], "--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                var presets = RegistryHelper.LoadPresets();
                var gpus = RegistryHelper.FindNvidiaKeys();
                Console.WriteLine("GPUs: " + gpus.Count);
                foreach (var g in gpus)
                    Console.WriteLine("  " + g.DriverDesc + " | " + g.FullPath);
                var res = RegistryHelper.ApplyModes(presets.Select(p => p.ModeToken).ToList(), true);
                Console.WriteLine("DryRun: " + res.Success);
                return res.Success ? 0 : 1;
            }

            // Offscreen UI preview render mode for visual verification
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--render-preview", StringComparison.OrdinalIgnoreCase))
            {
                string outPng = args[1];
                var win = new MainWindow();
                var root = win.Content as FrameworkElement;
                root.Width = win.Width;
                root.Measure(new Size(win.Width, double.PositiveInfinity));
                root.Arrange(new Rect(new Point(0, 0), root.DesiredSize));
                root.UpdateLayout();

                int pw = (int)Math.Ceiling(root.ActualWidth);
                int ph = (int)Math.Ceiling(root.ActualHeight);
                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(outPng))
                    enc.Save(fs);
                return 0;
            }

            var app = new Application();
            app.Run(new MainWindow());
            return 0;
        }
    }
}
