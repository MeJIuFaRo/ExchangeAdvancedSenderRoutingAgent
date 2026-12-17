using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace AdvancedSenderRouting
{
    // Exercise the same session/command code used by both local interfaces. Replace
    // only the native IPC boundary with direct calls into a temporary store.
    internal sealed class ClientChecks : IView
    {
        private const string Admin = "S-1-5-21-1-2-3-4242";
        private const string Editor = "S-1-5-21-1-2-3-4243";
        private const string Reader = "S-1-5-21-1-2-3-4244";
        private string current, displayed;
        private RoutingStore store;
        private bool approve = true;
        private Action<Field[]> answer;
        private int checks;

        private static void Main()
        {
            var path = Directory.CreateTempSubdirectory("routing-client-");
            try { new ClientChecks().Run(path.FullName); }
            finally { path.Delete(true); }
        }

        public bool Confirm(string title, string body) { displayed = body; return approve; }
        public bool Ask(string title, string hint, params Field[] fields)
        {
            if (answer != null) answer(fields);
            return true;
        }
        public void Display(string title, string body) { displayed = body; }
        public T Wait<T>(Func<T> operation) { return operation(); }

        private Reply Request(string action, string[] fields)
        {
            if (action == "status") return new Reply { ok = true, user = current, role = store.Role(current, null) };
            var request = new Dictionary<string, string> { { "action", action } };
            for (int i = 0; i < fields.Length; i += 2) request.Add(fields[i], fields[i+1]);
            var actual = store.Execute(current, null, request);
            var result = JsonSerializer.Deserialize<Reply>(JsonSerializer.Serialize(actual));
            if (!result.ok) throw new InvalidOperationException(result.error);
            return result;
        }

        private void Check(bool success, string name)
        {
            if (!success) throw new Exception(name);
            checks++;
        }
        private void Invoke(Session session, string key, int index = 0, Action<Field[]> response = null)
        {
            answer = response;
            session.Commands().Single(c => c.Key == key).Execute(index);
        }

        private void Run(string path)
        {
            var active = Path.Combine(path, "routing-config.xml");
            File.WriteAllText(active, "<configuration><routingRules><rule name='old' senderDomain='example.com' " +
                "addressSpace='route.example.org' /></routingRules></configuration>");
            File.WriteAllText(Path.Combine(path, "roles.json"), JsonSerializer.Serialize(
                new Dictionary<string, string> { { Admin, "Administrator" }, { Editor, "Editor" }, { Reader, "Reader" } }));
            var logs = Directory.CreateDirectory(Path.Combine(path, "Logs"));
            File.WriteAllText(Path.Combine(logs.FullName, "AdvancedSenderRouting.log"), "route log");
            store = new RoutingStore(path, (xml, envelope, from, sender, to) => JsonSerializer.Serialize(new
            {
                Routes = to.Select(r => new { Rule = 0, Local = false, AddressSpace = "route.example.org" })
            }));
            store.Audit(Admin, "sample", "visible");
            current = Reader;
            foreach (bool ru in new[] { false, true })
            {
                Texts.Russian = ru;
                var view = new Session(this, Request);
                Check(view.Commands().Select(c => c.Key).OrderBy(x => x)
                    .SequenceEqual(new[] { "audit", "reload", "routing", "test", "view" }), "reader commands");
                Check(view.User.Contains(ru ? "Читатель" : "Reader"), "language");
                Invoke(view, "routing");
                Check(displayed == "route log", "reader routing");
                Invoke(view, "audit");
                Check(displayed.Contains("visible"), "reader audit");
                Invoke(view, "test", 0, f => { f[0].Value = "a@example.com"; f[3].Value = "a@example.org,b@example.org"; });
                Check(displayed.Contains("#1 old") && displayed.Contains("b@example.org"), "simulation");
            }

            current = Editor;
            var edit = new Session(this, Request);
            Check(!edit.Commands().Any(c => c.Key == "clear" || c.Key == "settings"), "editor restrictions");
            Invoke(edit, "add", 0, f => {
                f[0].Value = "Тест & Example";
                f[1].Value = "ceo@example.com";
                f[5].Value = "route.second.org";
                f[6].Value = "@public.example";
            });
            Invoke(edit, "up", 1);
            Invoke(edit, "copy", 0);
            Invoke(edit, "toggle", 1);
            Check(!Session.Enabled(edit.Rules[1]), "toggle");
            Invoke(edit, "delete", 1);
            Check(edit.Rules.Length == 2 && edit.Dirty, "copy and delete");
            Invoke(edit, "diff");
            Check(displayed.Contains("Тест &amp; Example"), "escaped changes");
            Invoke(edit, "save");
            Check(!edit.Dirty && edit.LoadedDraft && !File.ReadAllText(active).Contains("second"), "staging");

            var next = new Session(this, Request);
            Invoke(next, "draft");
            approve = false;
            Invoke(next, "publish");
            Check(!File.ReadAllText(active).Contains("second"), "cancel publish");
            approve = true;
            Invoke(next, "publish");
            Check(File.ReadAllText(active).Contains("second") && !next.LoadedDraft, "publish");

            Invoke(next, "edit", 0, f => f[0].Value = "stale");
            Invoke(next, "save");
            current = Admin;
            var admin = new Session(this, Request);
            Invoke(admin, "domains", 0, f => f[0].Value = "corp.example.org, corp.example.org");
            Invoke(admin, "settings", 0, f => f[0].Value = "false");
            Invoke(admin, "logging", 0, f => f[0].Value = "true");
            Invoke(admin, "publish");
            Check(XDocument.Load(active).Descendants("domain").Count() == 1, "domain deduplication");

            current = Editor;
            var rebased = new Session(this, Request);
            Invoke(rebased, "draft");
            Check(rebased.Dirty && Session.Attr(rebased.Rules[0], "name") == "stale", "rebase draft");
            Invoke(rebased, "publish");
            Check(File.ReadAllText(active).Contains("corp.example.org"), "rebase preserved admin data");
            Invoke(rebased, "history", 0, f => f[0].Value = f[0].Choices.Last());
            Check(XDocument.Load(active).Descendants("rule").Count() == 1 &&
                  File.ReadAllText(active).Contains("corp.example.org"), "editor rollback restricted to rules");
            Console.WriteLine("Client session checks passed: " + checks);
        }
    }
}
