using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace AdvancedSenderRouting
{
    // This is the write boundary, shared by draft, publish and rollback. Never copy
    // an editor's entire file into the live configuration, even after validation.
    internal static class ConfigurationXml
    {
        private const int Limit = 512 * 1024;
        private static readonly string[] Sections = { "settings", "logging", "localDomains", "routingRules" };
        private static readonly string[] Settings = {
            "enableSendAsAlias", "enableSenderBasedRouting", "bypassLocalRecipients",
            "routeByHeaderFrom", "validateProxyAddresses", "blockIfNoAlias"
        };
        private static readonly string[] Logging = {
            "enableFileLogging", "logLevel", "logPath", "maxLogFileSizeMB", "maxLogFiles"
        };
        private static readonly string[] Levels = { "None", "Error", "Warning", "Info", "Debug", "Verbose" };
        private static readonly string[] RuleFields = {
            "name", "enabled", "senderDomain", "senderAddress", "recipientDomain",
            "recipientAddress", "addressSpace", "smartHost", "sendAsAlias"
        };

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidDataException(message);
        }

        private static void CheckContainer(XElement parent, string[] allowed, bool unique)
        {
            Require(!parent.HasAttributes && !parent.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)),
                "Invalid XML container.");
            var names = new HashSet<XName>();
            foreach (var child in parent.Elements())
                Require(allowed.Contains(child.Name.ToString()) && (!unique || names.Add(child.Name)),
                    "Unknown or duplicate XML element.");
        }

        private static void CheckOption(XElement option)
        {
            Require(!option.HasElements && !option.HasAttributes, "Invalid XML value.");
            string value = option.Value;
            int number;
            bool flag;
            switch (option.Name.LocalName)
            {
                case "logPath":
                    Require(value.Length == 0, "Use the managed log directory.");
                    break;
                case "logLevel":
                    Require(Levels.Contains(value, StringComparer.OrdinalIgnoreCase), "Invalid log level.");
                    break;
                case "maxLogFiles":
                case "maxLogFileSizeMB":
                    int limit = option.Name.LocalName == "maxLogFiles" ? 1000 : 10240;
                    Require(int.TryParse(value, out number) && number > 0 && number <= limit, "Invalid log rotation limit.");
                    break;
                case "domain":
                    Require(Uri.CheckHostName(value.TrimStart('@')) == UriHostNameType.Dns, "Invalid local domain.");
                    break;
                default:
                    Require(bool.TryParse(value, out flag), "Invalid boolean setting.");
                    break;
            }
        }

        private static void CheckRule(XElement rule)
        {
            Require(!rule.HasElements && string.IsNullOrWhiteSpace(rule.Value), "Unexpected rule content.");
            foreach (var attribute in rule.Attributes())
            {
                string field = attribute.Name.ToString();
                string value = attribute.Value;
                Require(RuleFields.Contains(field) && value.Length <= 1024 && !value.Any(char.IsControl),
                    "Invalid rule attribute.");
                if (field == "name") continue;
                Require(!value.Any(char.IsWhiteSpace), "Unexpected whitespace in routing pattern.");
                bool enabled;
                if (field == "enabled") Require(bool.TryParse(value, out enabled), "Invalid rule enabled flag.");
                if (value.Length == 0) continue;
                if (field == "addressSpace")
                    Require(Uri.CheckHostName(value) != UriHostNameType.Unknown, "Invalid connector address space.");
                if (field == "sendAsAlias")
                {
                    int at = value.IndexOf('@');
                    Require(at >= 0 && at == value.LastIndexOf('@') &&
                        Uri.CheckHostName(value.Substring(at + 1)) == UriHostNameType.Dns,
                        "Alias must be an address or @domain.");
                }
            }
            Require(!string.IsNullOrEmpty((string)rule.Attribute("senderAddress")) ||
                !string.IsNullOrEmpty((string)rule.Attribute("senderDomain")), "A rule requires a sender condition.");
        }

        public static XDocument Parse(string xml)
        {
            Require(xml != null && xml.Length <= Limit, "Configuration is missing or too large.");
            var settings = new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = Limit,
                IgnoreWhitespace = true
            };
            XDocument document;
            using (var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), settings))
                document = XDocument.Load(reader);
            var root = document.Root;
            Require(root != null && root.Name == "configuration" &&
                !document.DescendantNodes().OfType<XProcessingInstruction>().Any(), "Invalid configuration root.");
            CheckContainer(root, Sections, true);
            foreach (var section in root.Elements())
            {
                switch (section.Name.LocalName)
                {
                    case "routingRules":
                        CheckContainer(section, new[] { "rule" }, false);
                        foreach (var rule in section.Elements()) CheckRule(rule);
                        continue;
                    case "settings": CheckContainer(section, Settings, true); break;
                    case "logging": CheckContainer(section, Logging, true); break;
                    case "localDomains": CheckContainer(section, new[] { "domain" }, false); break;
                }
                foreach (var option in section.Elements()) CheckOption(option);
            }
            return document;
        }

        private static XElement Protected(XElement root)
        {
            // Compare values only: clients may prettify XML, reorder options or drop comments.
            return new XElement("protected", root.Elements().Where(e => e.Name != "routingRules")
                .OrderBy(e => e.Name.LocalName, StringComparer.Ordinal)
                .Select(s => new XElement(s.Name, s.Elements().OrderBy(e => e.Name.LocalName, StringComparer.Ordinal)
                    .Select(v => new XElement(v.Name, v.Value)))));
        }

        public static string Prepare(string active, string proposed, bool administrator, bool rollback)
        {
            XDocument incoming = Parse(proposed);
            if (!administrator)
            {
                XDocument current = Parse(active);
                if (!rollback && !XNode.DeepEquals(Protected(current.Root), Protected(incoming.Root)))
                    throw new UnauthorizedAccessException("Only administrators may change settings, logging and local domains.");
                XElement rules = incoming.Root.Element("routingRules");
                Require(rules != null || rollback, "Missing routingRules section.");
                current.Root.Elements("routingRules").Remove();
                current.Root.Add(rules ?? new XElement("routingRules"));
                incoming = current;
            }
            // Canonical output omits any caller-supplied encoding declaration.
            string output = incoming.ToString();
            Require(output.Length <= Limit, "Configuration is too large.");
            return output;
        }
    }
}
