using System.IO;
using Microsoft.Exchange.Data.Transport;
using Microsoft.Exchange.Data.Transport.Routing;

namespace AdvancedSenderRouting
{
    public sealed class AdvancedSenderRoutingAgentFactory : RoutingAgentFactory
    {
        private readonly ConfigurationSource configuration = new ConfigurationSource(
            Path.Combine(RoutingConfiguration.DirectoryPath, "routing-config.xml"),
            AdvancedSenderRoutingAgent.ReportError);

        public override RoutingAgent CreateAgent(SmtpServer server)
        {
            return new AdvancedSenderRoutingAgent(configuration);
        }
    }
}
