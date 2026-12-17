using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace AdvancedSenderRouting
{
    // One instance serves both transports. Authorization, version checks and writes
    // are serialized together, so revocations take effect on the next operation.
    public sealed class RoutingStore
    {
        private enum Access { None, Reader, Editor, Administrator }
        private readonly object sync = new object();
        private readonly string activePath, rolesPath, historyDir, draftsDir, auditPath, logsDir;
        private readonly Func<string, string, string, string, string[], string> simulate;
        private readonly Func<string, string> resolve;
        private const string Conflict = "The active configuration or draft has changed. Reload and review.";

        public RoutingStore(string directory, Func<string, string, string, string, string[], string> simulate)
            : this(directory, simulate, ResolveDomainAccount) { }

        internal RoutingStore(string directory, Func<string, string, string, string, string[], string> simulate,
                              Func<string, string> resolve)
        {
            this.simulate = simulate ?? throw new ArgumentNullException(nameof(simulate));
            this.resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
            activePath = Path.Combine(directory, "routing-config.xml");
            rolesPath = Path.Combine(directory, "roles.json");
            auditPath = Path.Combine(directory, "audit.jsonl");
            historyDir = Path.Combine(directory, "History");
            draftsDir = Path.Combine(directory, "Drafts");
            logsDir = Path.Combine(directory, "Logs");
        }

        private static string ResolveDomainAccount(string account)
        {
#if NETCOREAPP
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows domain required.");
#endif
            var parts = account.Split('\\');
            if (parts.Length != 2 || parts.Any(s => string.IsNullOrWhiteSpace(s)) || parts[0] == ".")
                throw new InvalidDataException(@"Use DOMAIN\account.");
            var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
            var canonical = (NTAccount)sid.Translate(typeof(NTAccount));
            if (!sid.IsAccountSid() || canonical.Value.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A domain account or group is required.");
            return sid.Value;
        }

        private Dictionary<string, string> Grants()
        {
            return new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(rolesPath));
        }

        private static Access Rank(string name)
        {
            switch (name)
            {
                case "Reader": return Access.Reader;
                case "Editor": return Access.Editor;
                case "Administrator": return Access.Administrator;
                default: return Access.None;
            }
        }

        private Access Effective(string user, string[] groups)
        {
            if (string.IsNullOrEmpty(user)) return Access.None;
            var grants = Grants();
            Access best = Access.None;
            foreach (string sid in new[] { user }.Concat(groups ?? new string[0]))
            {
                string role;
                if (grants.TryGetValue(sid, out role) && Rank(role) > best) best = Rank(role);
            }
            return best;
        }

        public string Role(string userSid, string[] groupSids)
        {
            lock (sync)
            {
                Access level = Effective(userSid, groupSids);
                return level == Access.None ? null : level.ToString();
            }
        }

        public void Audit(string userSid, string action, string detail)
        {
            lock (sync)
            {
                string record = new JavaScriptSerializer().Serialize(new Dictionary<string, string> {
                    { "utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                    { "sid", userSid }, { "action", action }, { "detail", detail }
                });
                File.AppendAllText(auditPath, record + Environment.NewLine, StoreFiles.Utf8);
            }
        }

        private static Access Minimum(string action)
        {
            switch (action)
            {
                case "read": case "test": case "logs": return Access.Reader;
                case "draft": case "save": case "publish": case "history": case "rollback": return Access.Editor;
                case "roles": case "grant": case "revoke": case "clear": return Access.Administrator;
                default: throw new InvalidDataException("Unknown action.");
            }
        }

        private static string Field(Dictionary<string, string> request, string key)
        {
            string value;
            if (!request.TryGetValue(key, out value) || value == null)
                throw new InvalidDataException("Missing request field: " + key);
            return value;
        }

        private static string Optional(Dictionary<string, string> request, string key)
        {
            string value;
            return request.TryGetValue(key, out value) ? value : null;
        }

        private static Dictionary<string, object> Failure(string error)
        {
            return new Dictionary<string, object> { { "ok", false }, { "error", error } };
        }

        public Dictionary<string, object> Execute(string userSid, string[] groupSids, Dictionary<string, string> request)
        {
            lock (sync)
            {
                string action = "invalid";
                try
                {
                    string name = Field(request, "action");
                    Access minimum = Minimum(name);
                    action = name;
                    Access granted = Effective(userSid, groupSids);
                    if (granted < minimum) throw new UnauthorizedAccessException();
                    var reply = new Dictionary<string, object> { { "ok", true } };
                    switch (action)
                    {
                        case "roles": reply["roles"] = Grants(); break;
                        case "grant": case "revoke": UpdateGrants(userSid, action, request); break;
                        case "logs":
                            switch (Field(request, "kind"))
                            {
                                case "routing": reply["text"] = StoreFiles.Tail(RoutingLog()); break;
                                case "audit": reply["text"] = StoreFiles.Tail(auditPath); break;
                                default: throw new InvalidDataException("Invalid log kind.");
                            }
                            break;
                        case "clear":
                            Audit(userSid, action, "started");
                            ClearRoutingLogs();
                            Audit(userSid, action, "ok");
                            break;
                        case "test":
                            string xml = Optional(request, "xml") ?? File.ReadAllText(activePath);
                            ConfigurationXml.Parse(xml);
                            string[] recipients = Field(request, "recipients").Split(',').Select(s => s.Trim()).ToArray();
                            if (recipients.Length > 1000 || recipients.Any(s => s.Length == 0 || s.Length > 1024))
                                throw new InvalidDataException("Invalid recipients.");
                            reply["result"] = simulate(xml, Optional(request, "envelope"), Optional(request, "from"),
                                Optional(request, "sender"), recipients);
                            break;
                        case "history": reply["versions"] = Versions(); break;
                        default:
                            ManageConfiguration(userSid, granted == Access.Administrator, action, request, reply);
                            break;
                    }
                    return reply;
                }
                catch (Exception ex)
                {
                    Audit(userSid, action, "failed: " + ex.GetType().Name);
                    // Never forward filesystem paths, account resolution internals or client XML.
                    if (ex is UnauthorizedAccessException) return Failure("Access denied.");
                    if (ex is XmlException) return Failure("Invalid or unsafe XML.");
                    if (ex is IdentityNotMappedException) return Failure("Unknown domain account or group.");
                    if (ex is InvalidDataException) return Failure(ex.Message);
                    return Failure("Management operation failed.");
                }
            }
        }

        private void UpdateGrants(string user, string action, Dictionary<string, string> request)
        {
            var grants = Grants();
            string target;
            string role = "removed";
            if (action == "grant")
            {
                role = Field(request, "role");
                if (Rank(role) == Access.None) throw new InvalidDataException("Invalid role.");
                target = resolve(Field(request, "account"));
                grants[target] = role;
            }
            else
            {
                target = Field(request, "sid");
                if (!grants.Remove(target)) throw new InvalidDataException("Unknown assignment.");
            }
            if (!grants.ContainsValue("Administrator"))
                throw new InvalidDataException("Cannot remove the last administrator.");
            string detail = target + " " + role;
            Audit(user, action, "started: " + detail);
            StoreFiles.Write(rolesPath, new JavaScriptSerializer().Serialize(grants));
            Audit(user, action, "ok: " + detail);
        }

        private string RoutingLog()
        {
            string path = Path.Combine(logsDir, "AdvancedSenderRouting.log");
            if ((Directory.Exists(logsDir) && (File.GetAttributes(logsDir) & FileAttributes.ReparsePoint) != 0) ||
                (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new UnauthorizedAccessException();
            return path;
        }

        private void ClearRoutingLogs()
        {
            string path = RoutingLog();
            if (File.Exists(path)) File.Delete(path);
            if (!Directory.Exists(logsDir)) return;
            foreach (string file in Directory.GetFiles(logsDir, "AdvancedSenderRouting.*.log"))
                if (Regex.IsMatch(Path.GetFileName(file), @"\AAdvancedSenderRouting\.[0-9]+\.log\z"))
                    File.Delete(file);
        }

        private string[] Versions()
        {
            if (!Directory.Exists(historyDir)) return new string[0];
            return Directory.EnumerateFiles(historyDir, "*.xml")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(id => Regex.IsMatch(id, @"\A[0-9]{8}-[0-9]{9}-[0-9a-f]{32}\z"))
                .OrderByDescending(id => id, StringComparer.Ordinal).ToArray();
        }

        private void ManageConfiguration(string user, bool admin, string action,
            Dictionary<string, string> request, Dictionary<string, object> reply)
        {
            string active = File.ReadAllText(activePath);
            string version = StoreFiles.Digest(active);
            if (action == "read")
            {
                reply["xml"] = active;
                reply["version"] = version;
                return;
            }
            string draftPath = Path.Combine(draftsDir, StoreFiles.Digest(user) + ".draft");
            // A draft is a single atomically replaced file. Its first line identifies
            // the active version the author started from, followed by the reviewed XML.
            string draft = File.Exists(draftPath) ? File.ReadAllText(draftPath) : null;
            int split = draft == null ? -1 : draft.IndexOf('\n');
            if (draft != null && split != 64) throw new InvalidDataException("Corrupted draft.");
            string baseline = draft == null ? version : draft.Substring(0, split);
            string staged = draft == null ? active : draft.Substring(split + 1);
            string revision = draft == null ? "" : StoreFiles.Digest(draft);

            if (action == "draft")
            {
                reply["xml"] = staged;
                reply["version"] = baseline;
                reply["revision"] = revision;
                return;
            }
            if (Field(request, "version") != version) throw new InvalidDataException(Conflict);
            bool rollback = action == "rollback";
            if (!rollback && Field(request, "revision") != revision) throw new InvalidDataException(Conflict);
            if (action == "save")
            {
                string candidate = ConfigurationXml.Prepare(active, Field(request, "xml"), admin, false);
                string updated = version + "\n" + candidate;
                Directory.CreateDirectory(draftsDir);
                Audit(user, action, "started: " + version);
                StoreFiles.Write(draftPath, updated);
                reply["revision"] = StoreFiles.Digest(updated);
                Audit(user, action, "ok: " + reply["revision"]);
                return;
            }

            string source;
            if (rollback)
            {
                source = Field(request, "target");
                if (!Versions().Contains(source, StringComparer.Ordinal))
                    throw new InvalidDataException("Unknown configuration version.");
                staged = File.ReadAllText(Path.Combine(historyDir, source + ".xml"));
            }
            else
            {
                if (action != "publish" || draft == null || baseline != version)
                    throw new InvalidDataException(Conflict);
                source = revision;
            }
            // Revalidate at commit time, including role downgrades between save and publish.
            string next = ConfigurationXml.Prepare(active, staged, admin, rollback);
            simulate(next, "check@example.invalid", null, null, new[] { "probe@example.invalid" });
            Directory.CreateDirectory(historyDir);
            string id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" +
                        Guid.NewGuid().ToString("N");
            string nextVersion = StoreFiles.Digest(next);
            string detail = "from=" + version + " to=" + nextVersion + " source=" + source + " backup=" + id;
            Audit(user, action, "started: " + detail);
            StoreFiles.Write(activePath, next, Path.Combine(historyDir, id + ".xml"));
            reply["version"] = nextVersion;
            Audit(user, action, "ok: " + detail);
            if (!rollback)
            {
                // Publication is already committed. A locked draft must not make
                // the client retry the operation as if publication had failed.
                try { File.Delete(draftPath); }
                catch (IOException) { Audit(user, action, "stale draft retained"); }
                catch (UnauthorizedAccessException) { Audit(user, action, "stale draft retained"); }
            }
        }
    }
}
