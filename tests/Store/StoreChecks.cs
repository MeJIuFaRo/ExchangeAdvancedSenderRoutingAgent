using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace AdvancedSenderRouting
{
    internal static class StoreChecks
    {
        private const string Admin = "S-1-5-21-1-2-3-1000";
        private const string Editor = "S-1-5-21-1-2-3-1001";
        private const string Reader = "S-1-5-21-1-2-3-1002";
        private const string Unknown = "S-1-5-21-1-2-3-1003";
        private static RoutingStore store;
        private static int assertions;
        private static bool engineOffline;

        private static void Check(bool success, string name)
        {
            if (!success) throw new Exception("Failed: " + name);
            assertions++;
        }

        private static Dictionary<string, object> Request(string user, string action, params string[] fields)
        {
            var request = new Dictionary<string, string> { { "action", action } };
            for (int i = 0; i < fields.Length; i += 2) request.Add(fields[i], fields[i + 1]);
            return store.Execute(user, null, request);
        }

        private static Dictionary<string, object> Ok(string user, string action, params string[] fields)
        {
            var response = Request(user, action, fields);
            Check((bool)response["ok"], action + ((bool)response["ok"] ? "" : ": " + response["error"]));
            return response;
        }

        private static void Denied(string user, string action, params string[] fields)
        {
            var response = Request(user, action, fields);
            Check(!(bool)response["ok"] && response.ContainsKey("error"), "unexpected success: " + action);
        }

        private static string Stage(string user, string version, string xml, string revision = "")
        {
            return (string)Ok(user, "save", "version", version, "xml", xml, "revision", revision)["revision"];
        }

        private static string Publish(string user, string version, string revision)
        {
            return (string)Ok(user, "publish", "version", version, "revision", revision)["version"];
        }

        private static string Simulate(string xml, string envelope, string from, string sender, string[] recipients)
        {
            if (engineOffline) throw new InvalidOperationException();
            return string.Join(";", recipients);
        }

        private static void Run(string root)
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string sample = File.ReadAllText(Path.Combine(baseDir, "routing-config.sample.xml"));
            Check(ConfigurationXml.Parse(sample).Descendants("rule").Count() == 32, "32 sample rules");
            string xml = File.ReadAllText(Path.Combine(baseDir, "routing-config.xml"));
            ConfigurationXml.Parse(xml);

            string active = Path.Combine(root, "routing-config.xml");
            File.WriteAllText(active, sample);
            File.WriteAllText(Path.Combine(root, "roles.json"), "{\"" + Admin + "\":\"Administrator\"}");
            string logs = Directory.CreateDirectory(Path.Combine(root, "Logs")).FullName;
            string routing = Path.Combine(logs, "AdvancedSenderRouting.log");
            string backup = Path.Combine(logs, "AdvancedSenderRouting.1.log");
            File.WriteAllText(routing, "маршрут");
            File.WriteAllText(backup, "archived");

            store = new RoutingStore(root, Simulate, name => {
                if (name == @"LAB\editor") return Editor;
                if (name == @"LAB\reader") return Reader;
                if (name == @"LAB\admin") return Admin;
                throw new InvalidDataException("Unknown test principal.");
            });
            Denied(Admin, "revoke", "sid", Admin);
            Denied(Admin, "grant", "account", @"LAB\admin", "role", "Reader");
            Denied(Admin, "grant", "account", @"LAB\reader", "role", "Owner");
            Ok(Admin, "grant", "account", @"LAB\reader", "role", "Reader");
            Ok(Admin, "grant", "account", @"LAB\editor", "role", "Editor");
            Check(store.Role(Reader, new[] { Editor }) == "Editor", "higher group role");
            Check(store.Role(Admin, new[] { Reader, Editor }) == "Administrator", "higher user role");
            Check(store.Role(Unknown, new[] { Reader }) == "Reader", "group-only assignment");
            Check(store.Role(Unknown, null) == null, "deny by default");
            Denied(Unknown, "read", "role", "Administrator", "sid", Admin);
            Denied(Unknown, "logs", "kind", "routing");
            Denied(Reader, "logs", "kind", "../roles.json");
            foreach (string user in new[] { Reader, Editor, Admin })
            {
                Check((string)Ok(user, "logs", "kind", "routing")["text"] == "маршрут", "routing logs " + user);
                Check(((string)Ok(user, "logs", "kind", "audit")["text"]).Contains("grant"), "audit logs " + user);
                Check((string)Ok(user, "test", "recipients", "a@x, b@y")["result"] == "a@x;b@y", "simulation");
            }

            string v1 = (string)Ok(Reader, "read")["version"];
            string edited = sample.Replace("CEO-to-VIP-Client", "new-name");
            string globals = edited.Replace("corp.example.com", "different.example");
            string logPath = sample.Replace("<logPath></logPath>", "<logPath>somewhere</logPath>");
            string dtd = "<!DOCTYPE configuration [<!ENTITY x SYSTEM 'file:///never'>]><configuration>&x;</configuration>";
            foreach (string bad in new[] { dtd, logPath, "<configuration><settings/><settings/></configuration>",
                "<configuration><routingRules><rule/></routingRules></configuration>",
                "<configuration><settings><routeByHeaderFrom>notBool</routeByHeaderFrom></settings></configuration>",
                "<configuration><routingRules><rule senderDomain='*'><settings/></rule></routingRules></configuration>" })
            {
                Denied(Admin, "save", "xml", bad, "version", v1, "revision", "");
                Denied(Reader, "test", "xml", bad, "recipients", "a@b");
            }
            foreach (string user in new[] { Reader, Editor })
            {
                Denied(user, "save", "xml", globals, "version", v1, "revision", "");
                Denied(user, "clear");
                Denied(user, "roles");
                Denied(user, "grant", "account", @"LAB\reader", "role", "Administrator");
                Denied(user, "revoke", "sid", Editor);
            }
            Denied(Reader, "draft");
            Denied(Reader, "history");
            Denied(Reader, "save", "xml", edited, "version", v1, "revision", "");

            string rev = Stage(Editor, v1, edited);
            Check((string)Ok(Admin, "draft")["revision"] == "", "private draft");
            Check((string)Ok(Editor, "draft")["revision"] == rev, "draft token");
            Denied(Editor, "save", "xml", sample, "version", v1, "revision", "");
            Denied(Editor, "publish", "version", v1, "revision", "");
            Denied(Reader, "publish", "version", v1, "revision", rev);
            engineOffline = true;
            Denied(Editor, "publish", "version", v1, "revision", rev);
            Check(File.ReadAllText(active) == sample, "failed preflight must not alter active config");
            engineOffline = false;
            string v2 = Publish(Editor, v1, rev);
            Check(v2 != v1 && File.ReadAllText(active).Contains("new-name"), "editor publish");
            Check((string)Ok(Editor, "draft")["revision"] == "", "consumed draft");

            string stale = Stage(Editor, v2, sample);
            string settings = Stage(Admin, v2, globals);
            string v3 = Publish(Admin, v2, settings);
            Denied(Editor, "publish", "version", v2, "revision", stale);
            Denied(Editor, "publish", "version", v3, "revision", stale);
            string[] versions = (string[])Ok(Editor, "history")["versions"];
            Check(versions.Length == 2, "two backups");
            string initial = versions.Single(id => File.ReadAllText(Path.Combine(root, "History", id + ".xml")) == sample);
            Denied(Editor, "rollback", "target", "../roles", "version", v3);
            Denied(Reader, "rollback", "target", initial, "version", v3);
            string v4 = (string)Ok(Editor, "rollback", "target", initial, "version", v3)["version"];
            Check(File.ReadAllText(active).Contains("different.example") && !File.ReadAllText(active).Contains("new-name"),
                "editor rollback restores rules only");
            var audit = (string)Ok(Reader, "logs", "kind", "audit")["text"];
            Check(audit.Contains("rollback") && audit.Contains(v4) && audit.Contains(initial), "rollback audit evidence");

            Ok(Admin, "grant", "account", @"LAB\editor", "role", "Administrator");
            string higher = Stage(Editor, v4, sample, stale);
            Ok(Admin, "grant", "account", @"LAB\editor", "role", "Editor");
            Denied(Editor, "publish", "version", v4, "revision", higher);
            Check(File.ReadAllText(active).Contains("different.example"), "admin downgrade protected");
            string ready = Stage(Editor, v4, globals, higher);
            var results = new bool[8];
            Parallel.For(0, results.Length, i =>
                results[i] = (bool)Request(Editor, "publish", "version", v4, "revision", ready)["ok"]);
            Check(results.Count(result => result) == 1, "concurrent publication");
            Ok(Admin, "revoke", "sid", Editor);
            Denied(Editor, "read");
            Ok(Admin, "clear");
            Check(!File.Exists(routing) && !File.Exists(backup), "only routing logs cleared");
            Check(((string)Ok(Reader, "logs", "kind", "audit")["text"]).Contains("clear"), "audit retained");
        }

        public static void Main()
        {
            string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            try { Run(root); }
            finally { Directory.Delete(root, true); }
            Console.WriteLine("Store checks passed ({0} assertions).", assertions);
        }
    }
}
