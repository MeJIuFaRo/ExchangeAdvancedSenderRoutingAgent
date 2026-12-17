using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Exchange.Data.Transport;
using Microsoft.Exchange.Data.Transport.Email;
using Microsoft.Exchange.Data.Transport.Routing;

namespace AdvancedSenderRouting
{
    public sealed class AdvancedSenderRoutingAgent : RoutingAgent
    {
        private readonly ConfigurationSource configuration;

        internal AdvancedSenderRoutingAgent(ConfigurationSource configuration)
        {
            this.configuration = configuration;
            OnResolvedMessage += ResolvedMessageHandler;
        }

        private void ResolvedMessageHandler(ResolvedMessageEventSource source, QueuedMessageEventArgs args)
        {
            RoutingConfiguration config = null;
            try
            {
                config = configuration.Current;
                if (config == null) return; // On cold start leave Exchange's default routing intact.
                var item = args.MailItem;
                var message = item.Message;
                var from = message == null ? null : message.From;
                var sender = message == null ? null : message.Sender;
                var recipients = new List<EnvelopeRecipient>();
                var addresses = new List<string>();
                foreach (var recipient in item.Recipients)
                {
                    recipients.Add(recipient);
                    addresses.Add(recipient.Address.ToString());
                }
                var decision = RoutingEngine.Evaluate(config, item.FromAddress.ToString(),
                    from == null ? null : from.SmtpAddress, sender == null ? null : sender.SmtpAddress,
                    addresses.ToArray());

                // Header changes apply once to the message. Delivery overrides are per recipient.
                if (message != null && !string.IsNullOrEmpty(decision.From))
                {
                    try
                    {
                        message.From = new EmailRecipient(from == null ? null : from.DisplayName, decision.From);
                        if (!string.IsNullOrEmpty(decision.Envelope))
                            item.FromAddress = new RoutingAddress(decision.Envelope);
                        FileLogger.Write(config, LogLevel.Info, "Applied sender alias " + decision.From);
                    }
                    catch (Exception ex) { Error(config, "Cannot apply sender alias: " + ex.Message); }
                }

                for (int i = 0; i < recipients.Count; i++)
                {
                    var route = decision.Routes[i];
                    try
                    {
                        if (string.IsNullOrEmpty(route.AddressSpace))
                        {
                            FileLogger.Write(config, LogLevel.Debug, addresses[i] +
                                (route.Local ? " local recipient" : " default route"));
                            continue;
                        }
                        var routing = new RoutingOverride(new RoutingDomain(route.AddressSpace),
                            DeliveryQueueDomain.UseOverrideDomain);
                        source.SetRoutingOverride(recipients[i], routing);
                        FileLogger.Write(config, LogLevel.Info, string.Format("Rule {0}: {1} -> {2}",
                            config.RoutingRules[route.Rule].Name, addresses[i], route.AddressSpace));
                    }
                    catch (Exception ex) { Error(config, "Cannot set recipient route: " + ex.Message); }
                }
            }
            catch (Exception ex)
            {
                // Transport must still be able to deliver when the native module is unavailable.
                Error(config, "Routing failure: " + ex.GetBaseException().Message);
            }
        }

        private static void Error(RoutingConfiguration config, string text)
        {
            FileLogger.Write(config, LogLevel.Error, text);
            ReportError(text);
        }

        internal static void ReportError(string text)
        {
            try { EventLog.WriteEntry("MSExchangeTransport", "AdvancedSenderRouting: " + text,
                EventLogEntryType.Error, 1001); }
            catch { /* Logging must not interrupt delivery. */ }
        }
    }
}
