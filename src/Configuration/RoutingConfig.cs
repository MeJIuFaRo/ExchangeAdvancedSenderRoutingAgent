using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace AdvancedSenderRouting
{
    public enum LogLevel { None, Error, Warning, Info, Debug, Verbose }

    // Only the data fields needed by the Rust evaluator cross the process-local ABI.
    public sealed class RoutingRule
    {
        public string Name { get; set; }
        public string SenderDomain { get; set; }
        public string SenderAddress { get; set; }
        public string RecipientDomain { get; set; }
        public string RecipientAddress { get; set; }
        public string ConnectorAddressSpace { get; set; }
        public string SmartHost { get; set; }
        public string SendAsAlias { get; set; }
        public bool Enabled { get; set; }
    }

    public sealed class RoutingConfiguration
    {
        internal static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AdvancedSenderRouting");

        public bool EnableSendAsAlias { get; set; }
        public bool EnableSenderBasedRouting { get; set; }
        public bool BypassLocalRecipients { get; set; }
        public bool RouteByHeaderFrom { get; set; }
        public bool ValidateProxyAddresses { get; set; }
        public bool BlockIfNoAlias { get; set; }
        public List<string> LocalDomains { get; set; }
        public List<RoutingRule> RoutingRules { get; set; }
        internal LogLevel FileLogLevel;
        internal int MaxLogFileSizeMB;
        internal int MaxLogFiles;

        public static RoutingConfiguration Parse(string xml)
        {
            XElement root = ConfigurationXml.Parse(xml).Root;
            var settings = root.Element("settings") ?? new XElement("settings");
            var log = root.Element("logging") ?? new XElement("logging");
            var result = new RoutingConfiguration {
                EnableSendAsAlias = Flag(settings.Element("enableSendAsAlias"), true),
                EnableSenderBasedRouting = Flag(settings.Element("enableSenderBasedRouting"), true),
                BypassLocalRecipients = Flag(settings.Element("bypassLocalRecipients"), true),
                RouteByHeaderFrom = Flag(settings.Element("routeByHeaderFrom"), false),
                ValidateProxyAddresses = Flag(settings.Element("validateProxyAddresses"), true),
                BlockIfNoAlias = Flag(settings.Element("blockIfNoAlias"), false),
                FileLogLevel = Flag(log.Element("enableFileLogging"), false)
                    ? (LogLevel)Enum.Parse(typeof(LogLevel), (string)log.Element("logLevel") ?? "Info", true)
                    : LogLevel.None,
                MaxLogFileSizeMB = (int?)log.Element("maxLogFileSizeMB") ?? 10,
                MaxLogFiles = (int?)log.Element("maxLogFiles") ?? 5,
                LocalDomains = root.Elements("localDomains").Elements("domain")
                    .Select(x => x.Value.ToLowerInvariant().TrimStart('@')).ToList(),
                RoutingRules = root.Elements("routingRules").Elements("rule").Select(x => new RoutingRule {
                    Name = (string)x.Attribute("name"),
                    Enabled = bool.Parse((string)x.Attribute("enabled") ?? "true"),
                    SenderAddress = (string)x.Attribute("senderAddress"),
                    SenderDomain = (string)x.Attribute("senderDomain"),
                    RecipientAddress = (string)x.Attribute("recipientAddress"),
                    RecipientDomain = (string)x.Attribute("recipientDomain"),
                    ConnectorAddressSpace = (string)x.Attribute("addressSpace"),
                    SmartHost = (string)x.Attribute("smartHost"),
                    SendAsAlias = (string)x.Attribute("sendAsAlias")
                }).ToList()
            };
            return result;
        }

        private static bool Flag(XElement value, bool fallback)
        {
            return value == null ? fallback : bool.Parse(value.Value);
        }
    }

    // A factory shares one snapshot among all of its agents. A message takes a
    // single reference, so a concurrent publication cannot split its recipients.
    internal sealed class ConfigurationSource
    {
        private readonly string path;
        private readonly Action<string> report;
        private readonly object sync = new object();
        private long nextRead;
        private string activeXml;
        private string lastError;
        private volatile RoutingConfiguration current;

        internal ConfigurationSource(string path, Action<string> report)
        {
            this.path = path;
            this.report = report;
            Refresh();
        }

        internal RoutingConfiguration Current
        {
            get
            {
                if (Stopwatch.GetTimestamp() >= Interlocked.Read(ref nextRead)) Refresh();
                return current;
            }
        }

        internal void Refresh()
        {
            lock (sync)
            {
                Interlocked.Exchange(ref nextRead, Stopwatch.GetTimestamp() + Stopwatch.Frequency);
                try
                {
                    string xml;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                    {
                        if (stream.Length > 2097152) throw new InvalidDataException("Configuration exceeds limit.");
                        xml = reader.ReadToEnd();
                    }
                    if (xml != activeXml)
                    {
                        current = RoutingConfiguration.Parse(xml);
                        activeXml = xml;
                    }
                    lastError = null;
                }
                catch (Exception ex)
                {
                    // Avoid flooding the event log while an invalid file persists.
                    if (lastError != ex.Message) report("Cannot reload routing-config.xml: " + ex.Message);
                    lastError = ex.Message;
                }
            }
        }
    }

    internal static class FileLogger
    {
        private static readonly object Sync = new object();
        internal static void Write(RoutingConfiguration config, LogLevel level, string message)
        {
            if (config == null || level > config.FileLogLevel) return;
            lock (Sync)
            {
                try
                {
                    var path = Path.Combine(RoutingConfiguration.DirectoryPath, "Logs", "AdvancedSenderRouting.log");
                    if (File.Exists(path) && new FileInfo(path).Length >= config.MaxLogFileSizeMB * 1048576L)
                    {
                        for (int i = config.MaxLogFiles; i > 0; --i)
                        {
                            string previous = i == 1 ? path : Path.ChangeExtension(path, (i - 1) + ".log");
                            if (!File.Exists(previous)) continue;
                            string destination = Path.ChangeExtension(path, i + ".log");
                            File.Delete(destination);
                            File.Move(previous, destination);
                        }
                    }
                    File.AppendAllText(path, string.Format("[{0:O}] [{1}] {2}\r\n",
                        DateTime.UtcNow, level, message.Replace('\r', ' ').Replace('\n', ' ')));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
