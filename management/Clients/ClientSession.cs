using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;
using static AdvancedSenderRouting.Texts;

namespace AdvancedSenderRouting
{
    internal sealed class Reply
    {
        public bool ok { get; set; }
        public string error { get; set; }
        public string user { get; set; }
        public string role { get; set; }
        public string web { get; set; }
        public string xml { get; set; }
        public string version { get; set; }
        public string revision { get; set; }
        public string[] versions { get; set; }
        public string text { get; set; }
        public string result { get; set; }
        public Dictionary<string, string> roles { get; set; }
    }

    internal sealed class Prediction
    {
        public string From { get; set; }
        public string Envelope { get; set; }
        public Route[] Routes { get; set; }
        public sealed class Route
        {
            public int Rule { get; set; }
            public string AddressSpace { get; set; }
            public bool Local { get; set; }
        }
    }

    // Both clients use the same commands and form descriptors, including prompts
    // for every action that modifies published state.
    internal sealed class Field
    {
        public readonly string Label;
        public string Value;
        public readonly string[] Choices;
        public readonly string[] Captions;
        public Field(string label, string value = "", string[] choices = null, string[] captions = null)
        {
            Label = label;
            Value = value ?? "";
            Choices = choices;
            Captions = captions ?? choices;
        }
        public Field(string label, bool value) : this(label, value ? "true" : "false",
            new[] { "true", "false" }, new[] { T("Да", "Yes"), T("Нет", "No") }) {}
    }

    internal interface IView
    {
        bool Ask(string title, string hint, params Field[] fields);
        void Display(string title, string body);
        bool Confirm(string title, string body);
        TResult Wait<TResult>(Func<TResult> operation);
    }

    internal sealed class Command
    {
        public readonly string Group, Name, Key;
        public readonly bool NeedsRule;
        public readonly Action<int> Execute;
        public Command(string group, string key, string name, Action<int> execute, bool needsRule = false)
        {
            Group = group; Key = key; Name = name; Execute = execute; NeedsRule = needsRule;
        }
    }

    internal sealed partial class Session
    {
        private readonly IView ui;
        private readonly Func<string, string[], Reply> request;
        private Reply status;
        private string version, revision;
        private XDocument active, work;
        public bool Dirty { get; private set; }
        public bool LoadedDraft { get; private set; }
        public bool Admin { get { return status.role == "Administrator"; } }
        public bool Editor { get { return Admin || status.role == "Editor"; } }
        public string User { get { return status.user + "   /   " + RoleName(status.role); } }
        public string Web { get { return status.web; } }
        public string State
        {
            get
            {
                return Dirty ? T("Не сохранено", "Unsaved") :
                    LoadedDraft ? T("Черновик", "Draft") : T("Опубликовано", "Published");
            }
        }
        public int Selection { get; set; }
        public XElement[] Rules { get { return Items(work).ToArray(); } }

        public Session(IView view, Func<string, string[], Reply> request)
        {
            ui = view;
            this.request = request;
            Load(false);
        }

        private Reply Call(string action, params string[] pairs)
        {
            return ui.Wait(() => request(action, pairs));
        }

        private static XDocument Parse(string xml)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = 512 * 1024 };
            using (var text = new StringReader(xml))
            using (var reader = XmlReader.Create(text, settings))
                return XDocument.Load(reader);
        }
        private static IEnumerable<XElement> Items(XDocument doc)
        {
            return doc.Root.Elements("routingRules").Elements("rule");
        }
        private XElement Ensure(string node)
        {
            var element = work.Root.Element(node);
            if (element == null) { element = new XElement(node); work.Root.Add(element); }
            return element;
        }
        private void Load(bool draft)
        {
            if (Dirty && !ui.Confirm(T("Загрузить", "Load"),
                    T("Отменить несохранённые изменения?", "Discard unsaved changes?"))) return;
            var identity = Call("status");
            var snapshot = Call("read");
            var original = Parse(snapshot.xml);
            var candidate = new XDocument(original);
            var saved = identity.role == "Reader" ? null : Call("draft");
            bool found = saved != null && !string.IsNullOrEmpty(saved.revision);
            bool rebase = draft && found && saved.version != snapshot.version;
            if (draft && !found)
            {
                ui.Display(T("Черновик", "Draft"), T("Сохранённого черновика нет.", "There is no saved draft."));
                return;
            }
            if (draft && found)
            {
                var previous = Parse(saved.xml);
                if (rebase)
                {
                    if (!ui.Confirm(T("Конфигурация изменилась", "Configuration changed"),
                        T("Взять только правила из черновика, сохранив актуальные настройки? Проверьте отличия перед публикацией.",
                          "Use only draft rules and keep current settings? Review the changes before publishing."))) return;
                    candidate.Root.Element("routingRules")?.Remove();
                    candidate.Root.Add(previous.Root.Element("routingRules") ?? new XElement("routingRules"));
                }
                else candidate = previous;
            }
            status = identity;
            active = original; work = candidate;
            version = snapshot.version; revision = found ? saved.revision : "";
            LoadedDraft = draft; Dirty = rebase; Selection = 0;
        }

        private bool Save()
        {
            if (!LoadedDraft && !string.IsNullOrEmpty(revision) &&
                !ui.Confirm(T("Заменить черновик", "Replace draft"),
                            T("Перезаписать предыдущий черновик?", "Overwrite your previous draft?"))) return false;
            revision = Call("save", "version", version, "revision", revision, "xml", work.ToString()).revision;
            LoadedDraft = true; Dirty = false;
            return true;
        }

        private string Changes()
        {
            var before = Items(active).ToArray();
            var after = Rules;
            var text = new StringBuilder();
            for (int i = 0; i < Math.Max(before.Length, after.Length); i++)
            {
                if (i < before.Length && i < after.Length && XNode.DeepEquals(before[i], after[i])) continue;
                text.AppendLine("#" + (i + 1));
                if (i < before.Length) text.AppendLine("- " + before[i]);
                if (i < after.Length) text.AppendLine("+ " + after[i]);
            }
            foreach (var name in new[] { "settings", "logging", "localDomains" })
            {
                var left = active.Root.Element(name);
                var right = work.Root.Element(name);
                if (XNode.DeepEquals(left, right)) continue;
                text.AppendLine("- " + left);
                text.AppendLine("+ " + right);
            }
            return text.ToString();
        }

        private void Review(bool publish)
        {
            var diff = Changes();
            var title = publish ? T("Опубликовать изменения?", "Publish these changes?") :
                                  T("Изменения", "Changes");
            if (diff.Length == 0)
            {
                ui.Display(title, T("Изменений нет.", "No changes."));
                return;
            }
            if (!publish) { ui.Display(title, diff); return; }
            if (!ui.Confirm(title, diff)) return;
            if ((Dirty || !LoadedDraft) && !Save()) return;
            Call("publish", "version", version, "revision", revision);
            Dirty = false; LoadedDraft = false;
            Load(false);
        }

        private void History()
        {
            var versions = Call("history").versions;
            string title = T("История и откат", "History and rollback");
            if (versions.Length == 0)
            {
                ui.Display(title, T("Предыдущих версий нет.", "No previous versions."));
                return;
            }
            var choice = new Field(T("Версия", "Version"), versions[0], versions);
            if (!ui.Ask(title, T("Выберите версию для восстановления.", "Choose a version to restore."), choice)) return;
            string note = Admin ? T("Восстановить конфигурацию?", "Restore this configuration?") :
                T("Восстановить только правила и алиасы?", "Restore only rules and aliases?");
            if (Dirty) note += T(" Несохранённые изменения будут потеряны.", " Unsaved changes will be lost.");
            if (!ui.Confirm(title, note + Environment.NewLine + choice.Value)) return;
            Call("rollback", "version", version, "target", choice.Value);
            Dirty = false;
            Load(false);
        }

        public static bool Enabled(XElement rule)
        {
            bool yes;
            return !bool.TryParse((string)rule.Attribute("enabled"), out yes) || yes;
        }
        public static string Attr(XElement rule, string name) { return (string)rule.Attribute(name) ?? ""; }
        public static string Condition(XElement rule, string party)
        {
            string address = Attr(rule, party + "Address");
            string domain = Attr(rule, party + "Domain");
            if (address != "") return address;
            if (domain == "") return "*";
            return domain.Contains("*") || domain.Contains("?") ? domain : "@" + domain.TrimStart('@');
        }
        private void EditRule(int index, bool copy)
        {
            var previous = index < 0 ? new XElement("rule") : Rules[index];
            var attributes = new[] { "name", "senderAddress", "senderDomain", "recipientAddress",
                "recipientDomain", "addressSpace", "sendAsAlias" };
            var labels = new[] { T("Название", "Name"), T("Адрес отправителя", "Sender address"),
                T("Домен отправителя", "Sender domain"), T("Адрес получателя", "Recipient address"),
                T("Домен получателя", "Recipient domain"), T("Адресное пространство", "Address space"),
                T("Псевдоним или @домен", "Alias or @domain") };
            var fields = attributes.Select((name, i) => new Field(labels[i], Attr(previous, name))).ToList();
            fields.Add(new Field(T("Включено", "Enabled"), Enabled(previous)));
            if (copy) fields[0].Value += T(" (копия)", " (copy)");
            string hint = T("Укажите адрес или домен отправителя. Адрес имеет приоритет. Маски * и ? разрешены. Оставьте получателя пустым для всех.",
                            "Enter a sender address or domain. Address takes precedence. Use * and ? as wildcards. Leave recipient empty to match all.");
            while (ui.Ask(T("Правило", "Routing rule"), hint, fields.ToArray()))
            {
                if (fields[1].Value.Length == 0 && fields[2].Value.Length == 0)
                {
                    hint = T("Заполните адрес или домен отправителя.", "Enter a sender address or domain.");
                    continue;
                }
                var item = new XElement(previous);
                for (int i = 0; i < attributes.Length; i++)
                    item.SetAttributeValue(attributes[i], fields[i].Value == "" ? null : fields[i].Value);
                item.SetAttributeValue("enabled", fields.Last().Value);
                if (index < 0) { Ensure("routingRules").Add(item); Selection = Rules.Length - 1; }
                else if (copy) { previous.AddAfterSelf(item); Selection = index + 1; }
                else { previous.ReplaceWith(item); Selection = index; }
                Dirty = true;
                return;
            }
        }
        private void Move(int index, int direction)
        {
            var rules = Rules;
            int destination = index + direction;
            if (destination < 0 || destination >= rules.Length) return;
            var item = rules[index];
            item.Remove();
            if (direction < 0) rules[destination].AddBeforeSelf(item);
            else rules[destination].AddAfterSelf(item);
            Selection = destination; Dirty = true;
        }
        private void Delete(int index)
        {
            var rule = Rules[index];
            if (!ui.Confirm(T("Удалить правило?", "Delete this rule?"), rule.ToString())) return;
            rule.Remove(); Dirty = true;
            Selection = Math.Max(0, Math.Min(index, Rules.Length - 1));
        }
        private void Toggle(int index)
        {
            var rule = Rules[index];
            rule.SetAttributeValue("enabled", !Enabled(rule));
            Dirty = true; Selection = index;
        }

        private void Test()
        {
            var envelope = new Field("MAIL FROM (P1)");
            var from = new Field("From (P2)");
            var sender = new Field("Sender");
            var recipients = new Field(T("Получатели", "Recipients"));
            string title = T("Проверка маршрута", "Test routing") + " • " + State;
            if (!ui.Ask(title, T("Адреса получателей через запятую. Письмо отправляться не будет.",
                "Separate recipient addresses with commas. No email will be sent."), envelope, from, sender, recipients)) return;
            string[] addresses = recipients.Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (addresses.Length == 0) throw new ArgumentException(T("Укажите получателя.", "Enter at least one recipient."));
            string result = Call("test", "envelope", envelope.Value, "from", from.Value, "sender", sender.Value,
                "recipients", string.Join(",", addresses), "xml", work.ToString()).result;
            var prediction = new JavaScriptSerializer().Deserialize<Prediction>(result);
            var rules = Rules;
            var msg = new StringBuilder();
            msg.AppendLine("MAIL FROM   " + (prediction.Envelope ?? envelope.Value));
            msg.AppendLine("From        " + (prediction.From ?? from.Value)).AppendLine();
            for (int i = 0; i < prediction.Routes.Length; i++)
            {
                var route = prediction.Routes[i];
                string reason = route.Local ? T("Локальная доставка", "Local delivery") :
                    route.Rule < 0 ? T("Нет совпадения", "No match") :
                    "#" + (route.Rule + 1) + " " + Attr(rules[route.Rule], "name");
                msg.AppendLine(addresses[i] + "  →  " + (route.AddressSpace ?? "Exchange") + "   [" + reason + "]");
            }
            ui.Display(title, msg.ToString());
        }
    }
}
