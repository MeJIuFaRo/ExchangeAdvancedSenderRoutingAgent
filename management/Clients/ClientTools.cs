using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace AdvancedSenderRouting
{
    internal static class Texts
    {
        public static bool Russian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        public static string T(string ru, string en) { return Russian ? ru : en; }
        public static string RoleName(string role)
        {
            switch (role)
            {
                case "Reader": return T("Читатель", "Reader");
                case "Editor": return T("Редактор", "Editor");
                case "Administrator": return T("Администратор", "Administrator");
                default: return role;
            }
        }
        public static string ServiceError(string message)
        {
            if (!Russian) return message;
            switch (message)
            {
                case "Access denied.": return "Доступ запрещён.";
                case "Wait for the current operation to finish.": return "Дождитесь завершения текущей операции.";
                case "Request failed.": return "Не удалось выполнить запрос.";
                case "Management operation failed.": return "Не удалось выполнить операцию управления.";
                case "Operation failed. Check credentials, permissions and server status.":
                    return "Операция не выполнена. Проверьте учётные данные, права доступа и состояние сервера.";
                case "The active configuration or draft has changed. Reload and review.":
                    return "Конфигурация или черновик изменились. Загрузите их заново и проверьте отличия.";
                case "Cannot remove the last administrator.": return "Нельзя удалить последнего администратора.";
                case "Unknown domain account or group.": return "Доменная учётная запись или группа не найдена.";
                case "Unknown assignment.": return "Назначение роли не найдено.";
                case "A domain account or group is required.": return "Укажите пользователя или группу домена.";
                case @"Use DOMAIN\account.": return @"Используйте формат ДОМЕН\имя.";
                case "Unknown configuration version.": return "Версия конфигурации не найдена.";
                case "Corrupted draft.": return "Черновик повреждён.";
                case "Invalid or unsafe XML.": return "Недопустимый или небезопасный XML.";
                case "Configuration is missing or too large.":
                case "Configuration is too large.": return "Проверьте размер конфигурации. Максимум 524 288 символов.";
                case "Invalid recipients.": return "Проверьте адреса и количество получателей.";
                case "Invalid log rotation limit.": return "Проверьте размер журнала и число файлов.";
                case "Invalid local domain.": return "Недопустимый локальный домен.";
                case "Invalid rule attribute.": return "Проверьте поля и длину значений правила.";
                case "Unexpected whitespace in routing pattern.": return "Удалите пробелы из шаблона адреса.";
                case "Alias must be an address or @domain.": return "Укажите полный адрес или @домен для алиаса.";
                case "Invalid connector address space.": return "Проверьте адресное пространство коннектора.";
                case "Invalid connector port or SMTP address space.": return "Проверьте порт и адресное пространство SMTP.";
                case "Invalid smart host.": return "Проверьте адрес Smart Host.";
                case "This SMTP address space is already in use.": return "Это адресное пространство SMTP уже занято.";
                case "A connector with this name exists. Verify its settings.": return "Коннектор с таким именем уже есть. Проверьте его параметры.";
                case "Cannot enumerate Send Connectors.": return "Не удалось получить список исходящих коннекторов.";
                case "Exchange rejected the Send Connector.": return "Exchange отклонил создание коннектора.";
                case "MSExchangeTransport is not running.": return "Служба MSExchangeTransport не запущена.";
                case "Timeout. Check MSExchangeTransport on the server.": return "Превышено время ожидания. Проверьте MSExchangeTransport.";
                case "Start failed. Check MSExchangeTransport on the server.": return "Ошибка запуска. Проверьте MSExchangeTransport.";
                default: return message;
            }
        }
        public static void SetLanguage(string[] args)
        {
            int opt = Array.IndexOf(args, "--lang");
            if (opt < 0) return;
            if (opt + 1 >= args.Length || (args[opt+1] != "en" && args[opt+1] != "ru"))
                throw new ArgumentException("--lang ru|en");
            Russian = args[opt+1] == "ru";
        }
    }

    // Only the Windows service can impersonate the client. Check the connected pipe
    // against SCM before sending any bytes, including when the service is restarting.
    internal static class LocalService
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenSCManager(string machine, string database, uint access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenService(IntPtr manager, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool QueryServiceStatusEx(IntPtr service, int info, [Out] uint[] status,
                                                uint length, out uint required);

        [DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr handle);

        public static void Verify(SafePipeHandle pipe)
        {
            uint pid, required;
            var status = new uint[9]; // SERVICE_STATUS_PROCESS
            IntPtr manager = OpenSCManager(null, null, 1); // SC_MANAGER_CONNECT
            IntPtr handle = IntPtr.Zero;
            try
            {
                if (manager != IntPtr.Zero)
                    handle = OpenService(manager, "RoutingService", 4); // SERVICE_QUERY_STATUS
                if (handle == IntPtr.Zero || !GetNamedPipeServerProcessId(pipe, out pid) || pid == 0 ||
                    !QueryServiceStatusEx(handle, 0, status, 36, out required) ||
                    status[1] != 4 || status[7] != pid) // SERVICE_RUNNING, dwProcessId
                    throw new IOException(Texts.T("Не удалось проверить процесс RoutingService.",
                        "The pipe server could not be verified against RoutingService."));
            }
            finally
            {
                if (handle != IntPtr.Zero) CloseServiceHandle(handle);
                if (manager != IntPtr.Zero) CloseServiceHandle(manager);
            }
        }

        public static void ConfigureWeb(string host, string port, string thumbprint)
        {
            string args = "--web-off";
            if (host != null)
            {
                int number;
                thumbprint = Regex.Replace(thumbprint, @"[\s\u200e\u200f]", "");
                if (!Regex.IsMatch(host, @"\A[A-Za-z0-9][A-Za-z0-9.-]*\.[A-Za-z0-9-]+\z") ||
                    !int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
                    number < 1024 || number > 65535 ||
                    !Regex.IsMatch(thumbprint, @"\A[0-9a-fA-F]{40}\z"))
                    throw new ArgumentException(Texts.T("Проверьте полное имя сервера, порт и отпечаток сертификата.",
                        "Check the server FQDN, port and certificate thumbprint."));
                args = "--web " + host + " " + number + " " + thumbprint;
            }
            string service = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RoutingService.exe");
            using (Process child = Process.Start(new ProcessStartInfo(service, args) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            }))
            {
                child.WaitForExit();
                if (child.ExitCode != 0)
                    throw new InvalidOperationException(Texts.T("Не удалось настроить HTTPS. Код ", "HTTPS configuration failed. Code ") + child.ExitCode);
            }
        }
    }
}
