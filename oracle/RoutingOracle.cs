// Test-only, data-only extraction of SenderRoutingAgent and RoutingRule from 80c1c4d.
// Exchange owns the MailItem and connector API. Here we record their intended edits.
using System;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdvancedSenderRouting.Reference
{
    public static class RoutingOracle
    {
        public static string Evaluate(string payload)
        {
            Request? request;
            try
            {
                request = payload == null ? null : JsonSerializer.Deserialize<Request>(payload);
            }
            catch (Exception e) when (e is JsonException or ArgumentException)
            {
                throw new ArgumentException("Invalid routing payload");
            }
            if (request?.Recipients == null || request.Config?.RoutingRules == null ||
                request.Config.LocalDomains == null || request.Config.RoutingRules.Any(r => r == null))
                throw new ArgumentException("Invalid routing payload");

            var cfg = request.Config;
            string? sender = cfg.RouteByHeaderFrom && !string.IsNullOrEmpty(request.From)
                ? request.From : request.Envelope;
            int Find(string? recipient) => string.IsNullOrEmpty(sender) ? -1 :
                Array.FindIndex(cfg.RoutingRules, rule => rule.Enabled &&
                    Matches(sender, rule.SenderAddress, rule.SenderDomain, false) &&
                    Matches(recipient, rule.RecipientAddress, rule.RecipientDomain, true));

            // First matching recipient chooses the one message-wide alias. Each
            // recipient can still get a different connector, using the original sender.
            int first = -1;
            var routes = request.Recipients.Select(address =>
            {
                bool local = false;
                if (cfg.BypassLocalRecipients && !string.IsNullOrEmpty(address))
                {
                    int at = address.LastIndexOf('@');
                    local = at >= 0 && cfg.LocalDomains.Any(d =>
                        string.Equals(address.Substring(at + 1).ToLowerInvariant(), d, StringComparison.OrdinalIgnoreCase));
                }
                int index = local ? -1 : Find(address);
                if (first < 0 && index >= 0) first = index;
                if (!cfg.EnableSenderBasedRouting || string.IsNullOrEmpty(sender))
                {
                    index = -1;
                    local = false;
                }
                string? space = index < 0 ? null : cfg.RoutingRules[index].ConnectorAddressSpace;
                return new { Rule = index, AddressSpace = string.IsNullOrEmpty(space) ? null : space, Local = local };
            }).ToArray();
            if (first < 0) first = Find(null);

            string? from = null, envelope = null;
            var alias = first < 0 ? null : cfg.RoutingRules[first].SendAsAlias;
            if (!string.IsNullOrEmpty(alias))
            {
                from = envelope = RuleAlias(sender!, request.From, alias, cfg);
            }
            else if (cfg.EnableSendAsAlias && !string.IsNullOrEmpty(request.Envelope))
            {
                if (!string.IsNullOrEmpty(request.Sender) &&
                    !string.Equals(request.Sender, request.Envelope, StringComparison.OrdinalIgnoreCase))
                    from = request.Sender;
                else if (!string.IsNullOrEmpty(request.From) &&
                    !string.Equals(request.From, request.Envelope, StringComparison.OrdinalIgnoreCase))
                    from = request.From;
            }
            return JsonSerializer.Serialize(new { From = from, Envelope = envelope, Routes = routes },
                new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        private static string? RuleAlias(string sender, string? currentFrom, string alias, Settings cfg)
        {
            string? aliasDomain = null;
            if (alias.StartsWith("@"))
            {
                aliasDomain = alias.Substring(1).ToLowerInvariant();
                int at = sender.IndexOf('@');
                if (at <= 0) return null;
                alias = sender.Substring(0, at) + alias;
            }
            else if (alias.IndexOf('@') > 0)
                aliasDomain = alias.Substring(alias.IndexOf('@') + 1).ToLowerInvariant();

            if (cfg.ValidateProxyAddresses && !string.IsNullOrEmpty(aliasDomain))
            {
                int at = currentFrom?.LastIndexOf('@') ?? -1;
                if (at > 0 && string.Equals(currentFrom!.Substring(at + 1).ToLowerInvariant(),
                    aliasDomain, StringComparison.OrdinalIgnoreCase))
                    return currentFrom;
                // This flag never stopped message routing in the original agent.
                if (cfg.BlockIfNoAlias) return null;
            }
            return alias;
        }

        private static bool Matches(string? address, string? exact, string? domain, bool optional)
        {
            if (string.IsNullOrEmpty(exact) && string.IsNullOrEmpty(domain)) return optional;
            if (string.IsNullOrEmpty(address)) return false;
            address = address.ToLowerInvariant();
            if (!string.IsNullOrEmpty(exact)) return WildcardMatch(address, exact.ToLowerInvariant());

            var pattern = domain!.ToLowerInvariant();
            if (pattern.Contains("*") || pattern.Contains("?"))
            {
                if (!pattern.StartsWith("*")) pattern = "*@" + pattern.TrimStart('@');
                return WildcardMatch(address, pattern);
            }
            return address.EndsWith(pattern.StartsWith("@") ? pattern : "@" + pattern, StringComparison.OrdinalIgnoreCase);
        }

        private static bool WildcardMatch(string input, string pattern)
        {
            string regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return Regex.IsMatch(input, regex, RegexOptions.IgnoreCase);
        }

        private sealed class Request
        {
            public string? Envelope { get; set; }
            public string? From { get; set; }
            public string? Sender { get; set; }
            public string?[]? Recipients { get; set; }
            public Settings? Config { get; set; }
        }

        private sealed class Settings
        {
            public bool EnableSendAsAlias { get; set; } = true;
            public bool EnableSenderBasedRouting { get; set; } = true;
            public bool BypassLocalRecipients { get; set; } = true;
            public bool RouteByHeaderFrom { get; set; }
            public bool ValidateProxyAddresses { get; set; } = true;
            public bool BlockIfNoAlias { get; set; }
            public string?[] LocalDomains { get; set; } = [];
            public Rule[] RoutingRules { get; set; } = [];
        }

        private sealed class Rule
        {
            public bool Enabled { get; set; } = true;
            public string? SenderAddress { get; set; }
            public string? SenderDomain { get; set; }
            public string? RecipientAddress { get; set; }
            public string? RecipientDomain { get; set; }
            public string? ConnectorAddressSpace { get; set; }
            public string? SendAsAlias { get; set; }
        }
    }
}
