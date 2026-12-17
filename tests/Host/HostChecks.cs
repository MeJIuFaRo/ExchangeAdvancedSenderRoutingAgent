using System;
using AdvancedSenderRouting;

// Pure policy checks. No Windows credentials, Exchange session or network listener.
internal static class HostChecks
{
    static int checks;

    static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception(scenario);
        checks++;
    }

    static void Reject(string host, string port, string address)
    {
        try { new ConnectorSettings(host, port, address); }
        catch (OperationError) { checks++; return; }
        throw new Exception("Unexpected connector settings accepted.");
    }

    static void Main()
    {
        DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var sessions = new WebSessions<string>(() => now);
        string token, second;
        var id = sessions.Issue("reader", "", out token);
        Check(id.Length == 43 && token.Length == 43 && id != token, "independent secrets");
        Check(sessions.Lookup(id, token) == "reader", "authenticated request");
        Check(sessions.Lookup(id, null) == null, "missing CSRF token");
        Check(sessions.Lookup(id, id) == null, "wrong CSRF token");
        Check(sessions.Lookup(token, token) == null, "unknown session ID");
        var next = sessions.Issue("editor", id, out second);
        Check(id != next && second != token && sessions.Lookup(id, token) == null, "session rotation");
        Check(sessions.Lookup(next, token) == null, "cross-session token");
        sessions.Remove(next);
        Check(sessions.Lookup(next, second) == null, "logout");
        id = sessions.Issue("admin", "", out token);
        sessions.Clear();
        Check(sessions.Lookup(id, token) == null, "invalidation after role changes");
        id = sessions.Issue("admin", "", out token);
        now = now.AddMinutes(14);
        Check(sessions.Lookup(id, null) == null, "invalid request cannot extend session");
        now = now.AddMinutes(1);
        Check(sessions.Lookup(id, token) == null, "idle timeout");
        id = sessions.Issue("editor", "", out token);
        for (int i = 0; i < 5; i++)
        {
            now = now.AddMinutes(10);
            Check(sessions.Lookup(id, token) == "editor", "sliding expiration");
        }
        now = now.AddMinutes(10);
        Check(sessions.Lookup(id, token) == null, "absolute timeout");
        for (int i = 0; i < 4; i++) Check(!sessions.Limited("source" + i, @"AD\Joe"), "normal login rate");
        Check(sessions.Limited("another", @"ad\joe"), "account rate cap across sources");
        for (int i = 0; i < 16; i++) Check(!sessions.Limited("ip", @"AD\user" + i), "shared IP");
        Check(sessions.Limited("ip", @"AD\new"), "per-IP cap across accounts");
        now = now.AddMinutes(1);
        Check(!sessions.Limited("ip", @"AD\Joe"), "expired rate limits");

        const string url = "https://mail.example.test:8443/";
        var uri = new Uri(url + "api");
        string origin = url.TrimEnd('/');
        Check(HostPolicy.AllowedOrigin(true, url, uri, origin), "same origin");
        Check(!HostPolicy.AllowedOrigin(false, url, uri, origin), "plaintext denied");
        Check(!HostPolicy.AllowedOrigin(true, url, uri, "https://mail.example.test"), "port mismatch");
        Check(!HostPolicy.AllowedOrigin(true, url, new Uri("https://other.example.test/"), null), "host mismatch");
        Check(!HostPolicy.AllowedOrigin(true, url, uri, "null"), "opaque origin");
        Check(HostPolicy.Privileged("connector") && HostPolicy.Privileged("restart"), "privileged actions");
        Check(HostPolicy.SameAdministrator("a", "a", "Administrator"), "verified administrator");
        Check(!HostPolicy.SameAdministrator("a", "b", "Administrator"), "identity substitution");
        Check(!HostPolicy.SameAdministrator("a", "a", "Editor"), "demoted user");
        Check(!HostPolicy.SameAdministrator("a", "a", null), "revoked access");

        double seconds = 0;
        int starts = 0;
        TransportRecovery.Resume(() => seconds < 75 ? 3u : starts == 0 ? 1u : 4u,
            () => ++starts > 0, () => seconds, () => seconds += 0.5);
        Check(starts == 1 && seconds > 75, "complete a slow transport stop before starting");
        seconds = starts = 0;
        TransportRecovery.Resume(() => starts < 2 ? 1u : 4u, () => ++starts == 2,
            () => seconds, () => seconds += 0.5);
        Check(starts == 2 && seconds > 5, "retry a failed start once");
        seconds = starts = 0;
        try
        {
            TransportRecovery.Resume(() => 3u, () => ++starts > 0, () => seconds, () => seconds += 0.5);
            throw new Exception("Stuck stop was accepted.");
        }
        catch (OperationError ex)
        {
            Check(starts == 0 && seconds == 130 && ex.Message.Contains("manually"), "bounded manual recovery warning");
        }

        const string route = "route.example.test";
        var connector = new ConnectorSettings("192.0.2.1", "25", route);
        Check(connector.Name == "SRA-Route-192-0-2-1" && connector.Port == 25, "smart host IP");
        Check(new ConnectorSettings("relay.example.test", "2525", route).Address == route, "smart host FQDN");
        Reject("192.0.2.1", "25", "*");
        Reject("192.0.2.1", "25", "SMTP:bad.example;1");
        Reject("relay.example.test", "65536", route);
        Reject("relay.example.test", "0", route);
        Reject("relay.example.test extra", "25", route);
        Reject("relay.example.test:25", "25", route);
        Check(!HostPolicy.DnsName("mail.example.test/") && !HostPolicy.DnsName("*.example.test"), "binding host");
        Console.WriteLine("Passed {0} host policy checks.", checks);
    }
}
