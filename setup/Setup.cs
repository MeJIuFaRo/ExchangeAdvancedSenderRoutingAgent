using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AdvancedSenderRouting.Setup
{
    internal sealed class Setup
    {
        private string action = "";
        private bool quiet;
        private bool russian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        private string Language { get { return russian ? "ru" : "en"; } }
        private string Text(string ru, string en) { return russian ? ru : en; }

        private bool Parse(string[] args)
        {
            bool languageSpecified = false;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                switch (arg)
                {
                    case "/help":
                    case "/install":
                    case "/repair":
                    case "/uninstall":
                    case "/check":
                        if (action.Length != 0) return false;
                        action = arg;
                        break;
                    case "/quiet":
                        if (quiet) return false;
                        quiet = true;
                        break;
                    case "/lang":
                        if (languageSpecified || ++i >= args.Length) return false;
                        languageSpecified = true;
                        string lang = args[i].ToLowerInvariant();
                        if (lang != "ru" && lang != "en") return false;
                        russian = lang == "ru";
                        break;
                    default:
                        return false;
                }
            }
            return !quiet || (action.Length != 0 && action != "/help");
        }

        private void Usage()
        {
            Console.WriteLine("Setup.exe [/install | /repair | /uninstall | /check] [/lang ru|en] [/quiet]");
            Console.WriteLine("Setup.exe /help [/lang ru|en]");
            Console.WriteLine(Text(
                "Без команды открывается окно установки. На Server Core укажите команду.",
                "Omit the action to open the setup window. Server Core requires an action."));
            Console.WriteLine(Text(
                "Установка, восстановление и удаление могут перезапустить службу транспорта Exchange. Данные при удалении сохраняются.",
                "Installation, repair and removal may restart Exchange Transport. Removal keeps your data."));
            Console.WriteLine(Text(
                "Для /quiet заранее откройте консоль от имени администратора.",
                "Run /quiet from an elevated console."));
        }

        private static bool DesktopAvailable()
        {
            string type = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                "InstallationType", "") as string;
            return Environment.UserInteractive && !string.Equals(type, "Server Core", StringComparison.OrdinalIgnoreCase);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Setup setup = new Setup();
            if (!setup.Parse(args)) { setup.Usage(); return 2; }
            if (setup.action == "/help") { setup.Usage(); return 0; }
            try
            {
                if (setup.action == "" && !DesktopAvailable()) { setup.Usage(); return 2; }
                if (!Environment.Is64BitProcess)
                    throw new PlatformNotSupportedException(setup.Text("Требуется Windows x64.", "Windows x64 is required."));
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                        return setup.Elevate();
                }
                if (setup.action == "") return setup.ShowWindow();
                return setup.RunScript(setup.action, null);
            }
            catch (Exception ex)
            {
                if (!setup.quiet) Console.Error.WriteLine(ex.Message);
                Win32Exception native = ex as Win32Exception;
                return native != null && native.NativeErrorCode == 1223 ? 1223 : 1;
            }
        }

        private int Elevate()
        {
            if (quiet || !Environment.UserInteractive) return 740; // ERROR_ELEVATION_REQUIRED
            string exe = Assembly.GetExecutingAssembly().Location;
            // Reconstruct from validated choices. No command interpreter or raw user arguments.
            ProcessStartInfo start = new ProcessStartInfo(exe, (action + " /lang " + Language).Trim())
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe)
            };
            using (Process child = Process.Start(start))
            {
                child.WaitForExit();
                Console.WriteLine(Text("Код завершения ", "Exit code ") + child.ExitCode);
                return child.ExitCode;
            }
        }

        private int RunScript(string operation, Action<string> output)
        {
            string root = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string script = Path.Combine(root, operation == "/uninstall" ? "uninstall.ps1" : "install.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException(Text("Файл не найден ", "Missing file ") + script);
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            string arguments = "-NoLogo -NoProfile -NonInteractive -File \"" + script + "\" -Language " + Language;
            if (operation == "/check") arguments += " -CheckOnly";
            if (operation == "/repair") arguments += " -Repair";
            bool redirect = output != null || quiet;
            ProcessStartInfo start = new ProcessStartInfo(shell, arguments)
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = redirect,
                RedirectStandardOutput = redirect, RedirectStandardError = redirect
            };
            if (redirect) start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
            using (Process child = new Process { StartInfo = start })
            {
                if (redirect)
                {
                    DataReceivedEventHandler receive = (sender, e) =>
                    {
                        if (output != null && e.Data != null) output(e.Data);
                    };
                    child.OutputDataReceived += receive;
                    child.ErrorDataReceived += receive;
                }
                child.Start();
                if (redirect)
                {
                    child.BeginOutputReadLine();
                    child.BeginErrorReadLine();
                }
                child.WaitForExit();
                return child.ExitCode;
            }
        }

        // Keep WinForms out of the Server Core execution path.
        private int ShowWindow()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new InstallerWindow(this))
            {
                Application.Run(form);
                return form.ExitCode;
            }
        }

        private sealed class InstallerWindow : Form
        {
            private readonly Setup setup;
            private readonly Label details = new Label { AutoSize = true, Dock = DockStyle.Fill };
            private readonly Label status = new Label { AutoSize = true, Dock = DockStyle.Fill };
            private readonly TextBox log = new TextBox
            {
                ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                BackColor = SystemColors.Window
            };
            private readonly ComboBox languages = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
            private readonly Button check = new Button { AutoSize = true };
            private readonly Button install = new Button { AutoSize = true };
            private readonly Button repair = new Button { AutoSize = true };
            private readonly Button uninstall = new Button { AutoSize = true };
            private readonly FlowLayoutPanel actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            private bool busy;
            internal int ExitCode { get; private set; }

            internal InstallerWindow(Setup owner)
            {
                setup = owner;
                Text = "Advanced Sender Routing";
                StartPosition = FormStartPosition.CenterScreen;
                AutoScaleMode = AutoScaleMode.Dpi;
                Font = SystemFonts.MessageBoxFont;
                ClientSize = new Size(740, 450);
                MinimumSize = new Size(580, 400);
                var panel = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4
                };
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                actions.Margin = new Padding(0, 10, 0, 10);
                status.Margin = new Padding(3, 10, 3, 0);
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                actions.Controls.AddRange(new Control[] { languages, check, install, repair, uninstall });
                panel.Controls.Add(details, 0, 0);
                panel.Controls.Add(actions, 0, 1);
                panel.Controls.Add(log, 0, 2);
                panel.Controls.Add(status, 0, 3);
                Controls.Add(panel);
                languages.Items.AddRange(new object[] { "English", "Русский" });
                languages.SelectedIndexChanged += delegate
                {
                    setup.russian = languages.SelectedIndex == 1;
                    details.Text = setup.Text(
                        "Проверьте локальный сервер Exchange перед установкой. Установка, восстановление и удаление могут кратковременно прервать доставку почты при перезапуске службы транспорта. При удалении данные сохраняются.",
                        "Check this Exchange server before installing. Installation, repair and removal may briefly interrupt mail delivery while Exchange Transport restarts. Removal keeps your data.");
                    check.Text = setup.Text("Проверить", "Check");
                    install.Text = setup.Text("Установить или обновить", "Install or update");
                    repair.Text = setup.Text("Восстановить", "Repair");
                    uninstall.Text = setup.Text("Удалить", "Uninstall");
                    status.Text = setup.Text("Готово к работе", "Ready");
                };
                languages.SelectedIndex = setup.russian ? 1 : 0;
                check.Click += delegate { Run("/check"); };
                install.Click += delegate { Run("/install"); };
                repair.Click += delegate { Run("/repair"); };
                uninstall.Click += delegate { Run("/uninstall"); };
                FormClosing += (sender, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            }

            private async void Run(string operation)
            {
                if (busy) return;
                if (operation != "/check")
                {
                    string title = operation == "/install" ? install.Text : operation == "/repair" ? repair.Text : uninstall.Text;
                    if (MessageBox.Show(this, details.Text + Environment.NewLine + setup.Text("Продолжить?", "Continue?"),
                        title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        return;
                }
                busy = true;
                actions.Enabled = false;
                status.Text = setup.Text("Выполняется…", "Running…");
                log.Clear();
                try
                {
                    ExitCode = await Task.Run(() => setup.RunScript(operation, AppendLog));
                }
                catch (Exception ex)
                {
                    log.AppendText(ex.Message + Environment.NewLine);
                    ExitCode = 1;
                }
                status.Text = ExitCode == 0 ? setup.Text("Выполнено", "Completed")
                    : setup.Text("Ошибка. Код ", "Failed. Exit code ") + ExitCode;
                actions.Enabled = true;
                busy = false;
            }

            private void AppendLog(string line)
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new Action(() => log.AppendText(line + Environment.NewLine)));
            }
        }
    }
}
