using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using AdvancedSenderRouting;
using AdvancedSenderRouting.Reference;

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception("Failed: " + description);
}

var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sample.xml"));
var config = RoutingConfiguration.Parse(xml);
Check(config.RoutingRules.Count == 32 && config.RoutingRules.Count(r => r.Enabled) == 29 &&
    config.LocalDomains.Count == 4, "sample data");

void Compare(string envelope, string from, string sender, string[] recipients, RoutingConfiguration cfg)
{
    var json = JsonSerializer.Serialize(new { Envelope = envelope, From = from,
        Sender = sender, Recipients = recipients, Config = cfg });
    var expect = JsonNode.Parse(RoutingOracle.Evaluate(json));
    var decision = RoutingEngine.Evaluate(cfg, envelope, from, sender, recipients);
    var actual = JsonSerializer.SerializeToNode(decision, new JsonSerializerOptions { IncludeFields = true });
    Check(JsonNode.DeepEquals(expect, actual), json + "\n" + expect + "\n" + actual);
}

static string Address(string exact, string domain)
{
    string raw = exact ?? ("test@" + (domain ?? "outside.invalid").TrimStart('@'));
    return raw.Replace("*", "team").Replace("?", "x");
}

foreach (var rule in config.RoutingRules)
{
    var from = Address(rule.SenderAddress, rule.SenderDomain);
    var to = Address(rule.RecipientAddress, rule.RecipientDomain);
    var recipients = new[] { to, "inside@contoso.com", "outside@unrelated.example" };
    Compare(from, from, null, recipients, config);
    var single = RoutingConfiguration.Parse(xml);
    single.RoutingRules = new() { rule };
    Compare(from, from, null, recipients, single);
    var first = RoutingEngine.Evaluate(single, from, null, null, recipients).Routes[0];
    Check(first.Rule == (rule.Enabled ? 0 : -1), rule.Name);
}
var mixed = new[] { "local@contoso.com", "ceo@bigclient.com", "a@gmail.com", "b@other.invalid" };
var output = RoutingEngine.Simulate(xml, "real@corp.local", "CEO@contoso.com", null, mixed);
var result = JsonNode.Parse(output);
Check((string)result["Envelope"] == "CEO@executive.contoso.com" &&
    (bool)result["Routes"][0]["Local"] && (int)result["Routes"][1]["Rule"] == 0 &&
    (int)result["Routes"][2]["Rule"] == 8 && (int)result["Routes"][3]["Rule"] == 30, "mixed delivery");
Parallel.For(0, 256, i => Compare("sender@example.com", i % 2 == 0 ? "CEO@contoso.com" : null,
    "sender@alias.com", mixed, config));

var file = Path.GetTempFileName();
try
{
    var errors = 0;
    File.WriteAllText(file, xml);
    var source = new ConfigurationSource(file, error => errors++);
    var good = source.Current;
    Check(good != null, "initial load");
    foreach (var bad in new[] { "<configuration>", "<!DOCTYPE x><configuration/>",
        "<configuration><routingRules><rule /></routingRules></configuration>" })
    {
        File.WriteAllText(file, bad);
        source.Refresh();
        Check(source.Current == good, "retain last good on invalid configuration");
    }
    Check(errors > 0, "report invalid file");
    File.WriteAllText(file, "<configuration><routingRules/></configuration>");
    source.Refresh();
    Check(source.Current.RoutingRules.Count == 0 && good.RoutingRules.Count == 32, "atomic publication");
}
finally { File.Delete(file); }
Console.WriteLine("PASS: 32 sample rules, mixed recipients, 256 concurrent evaluations, XML reload.");
