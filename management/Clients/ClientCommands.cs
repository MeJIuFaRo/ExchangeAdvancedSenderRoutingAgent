using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Xml.Linq;
using static AdvancedSenderRouting.Texts;

namespace AdvancedSenderRouting
{
    internal sealed partial class Session
    {
        public IEnumerable<Command> Commands()
        {
            string rules = T("Правила", "Rules");
            yield return new Command(rules, "test", T("Проверить", "Test route"), _ => Test());
            yield return new Command(rules, "reload", T("Обновить", "Reload"), _ => Load(false));
            yield return new Command(rules, "view", T("Просмотр XML", "View XML"), _ => ui.Display(State, work.ToString()));
            if (Editor)
            {
                yield return new Command(rules, "add", T("Добавить", "Add"), _ => EditRule(-1, false));
                yield return new Command(rules, "edit", T("Изменить", "Edit"), i => EditRule(i, false), true);
                yield return new Command(rules, "copy", T("Копия", "Duplicate"), i => EditRule(i, true), true);
                yield return new Command(rules, "toggle", T("Вкл./выкл.", "Toggle"), Toggle, true);
                yield return new Command(rules, "up", T("Вверх", "Up"), i => Move(i, -1), true);
                yield return new Command(rules, "down", T("Вниз", "Down"), i => Move(i, 1), true);
                yield return new Command(rules, "delete", T("Удалить", "Delete"), Delete, true);

                string changes = T("Публикация", "Publication");
                yield return new Command(changes, "draft", T("Открыть черновик", "Load draft"), _ => Load(true));
                yield return new Command(changes, "save", T("Сохранить черновик", "Save draft"), _ => Save());
                yield return new Command(changes, "diff", T("Сравнить", "Compare"), _ => Review(false));
                yield return new Command(changes, "publish", T("Опубликовать", "Publish"), _ => Review(true));
                yield return new Command(changes, "history", T("История и откат", "History and rollback"), _ => History());
            }

            string logs = T("Журналы", "Logs");
            yield return new Command(logs, "routing", T("Маршрутизация", "Routing log"), _ => Logs("routing"));
            yield return new Command(logs, "audit", T("Аудит", "Audit log"), _ => Logs("audit"));
            if (!Admin) yield break;

            yield return new Command(logs, "clear", T("Очистить журнал маршрутизации", "Clear routing log"), _ =>
            {
                if (ui.Confirm(T("Очистить журнал?", "Clear log?"),
                       T("Записи маршрутизации будут удалены. Журнал аудита сохранится.",
                         "Routing entries will be removed. The audit log is preserved.")))
                    Call("clear");
            });
            string settings = T("Настройки", "Settings");
            yield return new Command(settings, "settings", T("Маршрутизация и алиасы", "Routing and aliases"), _ => Settings());
            yield return new Command(settings, "domains", T("Локальные домены", "Local domains"), _ => Domains());
            yield return new Command(settings, "logging", T("Запись журналов", "File logging"), _ => Logging());
            string access = T("Доступ", "Access");
            yield return new Command(access, "roles", T("Пользователи и группы", "Users and groups"), _ => Roles(false));
            yield return new Command(access, "grant", T("Назначить роль", "Assign role"), _ => Grant());
            yield return new Command(access, "revoke", T("Отозвать доступ", "Revoke access"), _ => Roles(true));
            string server = T("Сервер", "Server");
            yield return new Command(server, "web", T("Настроить HTTPS", "Configure HTTPS"), _ => WebSetup(true));
            yield return new Command(server, "web-off", T("Отключить HTTPS", "Disable HTTPS"), _ => WebSetup(false));
            yield return new Command(server, "connector", T("Создать Send Connector", "Create Send Connector"), _ => Connector());
            yield return new Command(server, "restart", T("Перезапустить транспорт", "Restart transport"), _ =>
            {
                string title = T("Перезапустить транспорт?", "Restart transport?");
                if (!ui.Confirm(title, T("На этом сервере обработка почты временно приостановится.",
                                         "Mail processing on this server will pause briefly."))) return;
                Call("restart");
                ui.Display("MSExchangeTransport", T("Служба перезапущена.", "Service restarted."));
            });
        }

        private void Logs(string kind)
        {
            string title = kind == "routing" ? T("Маршрутизация", "Routing log") : T("Аудит", "Audit log");
            string body = Call("logs", "kind", kind).text;
            ui.Display(title, string.IsNullOrEmpty(body) ? T("Нет записей.", "No entries.") : body);
        }

        private static bool Flag(XElement options, string key, bool defaultValue)
        {
            bool yes;
            return bool.TryParse((string)options.Element(key), out yes) ? yes : defaultValue;
        }

        private void Settings()
        {
            var options = work.Root.Element("settings") ?? new XElement("settings");
            var keys = new[] { "enableSendAsAlias", "enableSenderBasedRouting", "bypassLocalRecipients",
                               "routeByHeaderFrom", "validateProxyAddresses", "blockIfNoAlias" };
            var labels = new[] { T("Определять алиас автоматически", "Detect aliases automatically"),
                T("Маршрутизация по отправителю", "Route by sender"),
                T("Пропускать локальных получателей", "Bypass local recipients"),
                T("Сопоставлять по From (P2)", "Match From header (P2)"),
                T("Сверять домен From с алиасом", "Check From against alias domain"),
                T("Пропускать замену при несовпадении", "Skip rewrite on mismatch") };
            var defaults = new[] { true, true, true, false, true, false };
            var fields = keys.Select((key, i) => new Field(labels[i], Flag(options, key, defaults[i]))).ToArray();
            if (!ui.Ask(T("Маршрутизация и алиасы", "Routing and aliases"),
                   T("Если домены не совпадают, можно пропустить замену From. Маршрутизация продолжится. Опубликуйте изменения для применения.",
                     "A mismatch may skip the From rewrite. Routing continues. Publish changes to apply them."), fields)) return;
            options = Ensure("settings");
            for (int i = 0; i < keys.Length; i++)
                options.SetElementValue(keys[i], fields[i].Value);
            Dirty = true;
        }

        private void Domains()
        {
            var field = new Field(T("Домены", "Domains"),
                string.Join(", ", work.Root.Elements("localDomains").Elements("domain").Select(n => n.Value)));
            if (!ui.Ask(T("Локальные домены", "Local domains"),
               T("Перечислите домены через запятую. Опубликуйте изменения для применения.",
                 "Separate domains with commas. Publish changes to apply them."), field)) return;
            var domains = field.Value.Split(',', ';').Select(s => s.Trim().TrimStart('@'))
                .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var node = Ensure("localDomains");
            node.Elements("domain").Remove();
            node.Add(domains.Select(domain => new XElement("domain", domain)));
            Dirty = true;
        }

        private void Logging()
        {
            var options = work.Root.Element("logging") ?? new XElement("logging");
            var enabled = new Field(T("Запись в файл", "File logging"), Flag(options, "enableFileLogging", false));
            var level = new Field(T("Уровень", "Level"), (string)options.Element("logLevel") ?? "Info",
                new[] { "None", "Error", "Warning", "Info", "Debug", "Verbose" });
            var size = new Field(T("Размер файла, МБ", "File size, MB"), (string)options.Element("maxLogFileSizeMB") ?? "10");
            var count = new Field(T("Число файлов", "Number of files"), (string)options.Element("maxLogFiles") ?? "5");
            if (!ui.Ask(T("Журнал маршрутизации", "Routing log"),
                       T("Опубликуйте изменения для применения.", "Publish changes to apply them."),
                       enabled, level, size, count)) return;
            options = Ensure("logging");
            options.SetElementValue("enableFileLogging", enabled.Value);
            options.SetElementValue("logLevel", level.Value);
            options.SetElementValue("maxLogFileSizeMB", size.Value);
            options.SetElementValue("maxLogFiles", count.Value);
            Dirty = true;
        }

        private static string AccountName(string sid)
        {
            try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch (IdentityNotMappedException) { return sid; }
            catch (SystemException) { return sid; }
        }

        private void Roles(bool revoke)
        {
            var entries = Call("roles").roles;
            var sids = entries.Keys.ToArray();
            var names = ui.Wait(() => sids.Select(sid => AccountName(sid) + "   /   " + RoleName(entries[sid])).ToArray());
            if (!revoke)
            {
                ui.Display(T("Пользователи и группы", "Users and groups"),
                    string.Join(Environment.NewLine, names.Select((name, i) => name + "    " + sids[i])));
                return;
            }
            if (names.Length == 0) return;
            var field = new Field(T("Учётная запись", "Account"), sids[0], sids, names);
            var title = T("Отозвать доступ", "Revoke access");
            if (!ui.Ask(title, T("Выберите пользователя или группу.", "Choose a user or group."), field)) return;
            string description = names[Array.IndexOf(sids, field.Value)] + Environment.NewLine + field.Value;
            if (!ui.Confirm(title, description)) return;
            Call("revoke", "sid", field.Value);
            LoadAfterRoleChange();
        }

        private void Grant()
        {
            var account = new Field(T("Пользователь или группа", "User or group"));
            var roles = new[] { "Reader", "Editor", "Administrator" };
            var role = new Field(T("Роль", "Role"), "Reader", roles, roles.Select(RoleName).ToArray());
            var title = T("Назначить роль", "Assign role");
            if (!ui.Ask(title, @"DOMAIN\name", account, role)) return;
            if (!ui.Confirm(title, account.Value + "   /   " + RoleName(role.Value))) return;
            Call("grant", "account", account.Value, "role", role.Value);
            LoadAfterRoleChange();
        }

        private void LoadAfterRoleChange()
        {
            status = Call("status");
            ui.Display(T("Доступ", "Access"), T("Права обновлены.", "Permissions updated."));
        }

        private void Connector()
        {
            var host = new Field("Smart host");
            var port = new Field(T("SMTP-порт", "SMTP port"), "25");
            var space = new Field(T("Адресное пространство", "Address space"));
            string title = T("Создание Send Connector", "Create Send Connector");
            string warning = T("Коннектор создаётся в организации Exchange. Исходящий сервер",
                               "This creates an organization-wide Exchange connector. Source server") +
                "   " + Environment.MachineName;
            if (!ui.Ask(title, warning, host, port, space)) return;
            if (!ui.Confirm(title, warning + Environment.NewLine + space.Value + " → " + host.Value + ":" + port.Value)) return;
            Call("connector", "host", host.Value, "port", port.Value, "addressSpace", space.Value);
            ui.Display(title, T("Коннектор готов.", "Connector ready."));
        }

        private static Field Certificates()
        {
            using (var store = new X509Store(StoreName.My, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                var certificates = store.Certificates.Cast<X509Certificate2>()
                    .Where(c => c.HasPrivateKey && c.NotBefore <= DateTime.Now && c.NotAfter > DateTime.Now)
                    .OrderByDescending(c => c.NotAfter).ToArray();
                if (certificates.Length == 0) throw new InvalidOperationException(
                    T(@"В LocalMachine\My нет действующих сертификатов с закрытым ключом.",
                      @"No current certificates with a private key in LocalMachine\My."));
                return new Field(T("Сертификат", "Certificate"), certificates[0].Thumbprint,
                    certificates.Select(c => c.Thumbprint).ToArray(),
                    certificates.Select(c => c.GetNameInfo(X509NameType.DnsName, false) + "  " +
                        c.NotAfter.ToString("yyyy-MM-dd") + "  " + c.Thumbprint).ToArray());
            }
        }

        private void WebSetup(bool enable)
        {
            status = Call("status");
            if (!Admin) throw new UnauthorizedAccessException();
            string title = T("Веб-управление", "Web management");
            if (enable)
            {
                if (!string.IsNullOrEmpty(status.web))
                {
                    ui.Display(title, status.web + Environment.NewLine +
                        T("Сначала отключите прежнюю привязку HTTPS.", "Disable the active HTTPS binding before replacing it."));
                    return;
                }
                var host = new Field("FQDN", ui.Wait(() => Dns.GetHostEntry(Environment.MachineName).HostName));
                var port = new Field(T("HTTPS-порт", "HTTPS port"), "8443");
                var certificate = ui.Wait(Certificates);
                if (!ui.Ask(title, T("Выберите сертификат для полного имени сервера. Потребуется подтверждение Windows.",
                    "Choose a certificate matching the server FQDN. Windows will request elevation."), host, port, certificate)) return;
                if (!ui.Confirm(title, "https://" + host.Value + ":" + port.Value + "/" + Environment.NewLine + certificate.Value)) return;
                ui.Wait(() => { LocalService.ConfigureWeb(host.Value, port.Value, certificate.Value); return true; });
            }
            else
            {
                if (!ui.Confirm(title, T("Отключить веб-управление? ", "Disable web management? ") + status.web)) return;
                ui.Wait(() => { LocalService.ConfigureWeb(null, null, null); return true; });
            }
            // The service discovers binding changes on its next timer tick.
            // Report the actual listener state instead of claiming immediate success.
            status = ui.Wait(() =>
            {
                for (int attempt = 0; ; attempt++)
                {
                    var current = request("status", new string[0]);
                    if (enable == !string.IsNullOrEmpty(current.web) || attempt == 12) return current;
                    System.Threading.Thread.Sleep(500);
                }
            });
            if (enable != !string.IsNullOrEmpty(status.web))
                throw new InvalidOperationException(T(
                    "Служба не подтвердила состояние HTTPS. Проверьте журнал приложений Windows.",
                    "The service has not confirmed the HTTPS change. Check the Windows Application log."));
            ui.Display(title, enable ? status.web : T("HTTPS отключён.", "HTTPS disabled."));
        }
    }
}
