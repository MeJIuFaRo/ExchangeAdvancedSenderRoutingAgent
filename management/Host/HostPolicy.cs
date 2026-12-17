using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AdvancedSenderRouting
{
    internal static class HostPolicy
    {
        internal static bool DnsName(string value)
        {
            return !string.IsNullOrEmpty(value) && value.Length <= 253 && value.Contains(".") &&
                Uri.CheckHostName(value) == UriHostNameType.Dns &&
                Regex.IsMatch(value, @"\A[A-Za-z0-9.-]+\z") && !value.EndsWith(".", StringComparison.Ordinal);
        }

        internal static bool AllowedOrigin(bool secure, string expected, Uri request, string origin)
        {
            if (!secure || request == null || !request.IsAbsoluteUri) return false;
            string authority = expected.TrimEnd('/');
            return authority.Equals(request.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
                && (origin == null || authority.Equals(origin, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool Privileged(string action)
        {
            return action == "restart" || action == "connector";
        }

        internal static bool SameAdministrator(string sid, string verifiedSid, string verifiedRole)
        {
            return !string.IsNullOrEmpty(sid) && sid == verifiedSid && verifiedRole == "Administrator";
        }
    }

    // Called only after SCM accepts STOP. Keep the same authorized handle until
    // service recovery finishes, even if the requesting client disconnects.
    internal static class TransportRecovery
    {
        internal const string Warning =
            "Restart incomplete. Check MSExchangeTransport on the server and start it manually if stopped.";

        internal static void Resume(Func<uint> state, Func<bool> start, Func<double> seconds, Action sleep)
        {
            const uint Stopped = 1, Running = 4;
            int attempts = 0;
            double retryAfter = 0;
            bool accepted = false;
            while (seconds() < 130)
            {
                uint status = state();
                if (accepted && status == Running) return;
                if (status == Stopped && seconds() >= retryAfter)
                {
                    if (attempts == 2) break;
                    attempts++;
                    accepted = start();
                    retryAfter = seconds() + 5;
                }
                sleep();
            }
            throw new OperationError(Warning);
        }
    }

    internal sealed class OperationError : Exception
    {
        internal OperationError(string message) : base(message) { }
    }

    internal sealed class ConnectorSettings
    {
        internal readonly string Host, Address, Name;
        internal readonly int Port;

        internal ConnectorSettings(string host, string port, string address)
        {
            if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out Port)
                || Port < 1 || Port > 65535 || !HostPolicy.DnsName(address))
                throw new OperationError("Invalid connector port or SMTP address space.");
            Address = address;
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip)) Host = ip.ToString();
            else if (HostPolicy.DnsName(host)) Host = host;
            else throw new OperationError("Invalid smart host.");
            Name = "SRA-Route-" + Regex.Replace(Host, "[^a-zA-Z0-9-]", "-");
            if (Name.Length > 64) throw new OperationError("The generated connector name exceeds 64 characters.");
        }
    }

    // Only the authenticated identity snapshot lives in memory. Role assignments
    // are always read from the protected store when a request is dispatched.
    internal sealed class WebSessions<T> where T : class
    {
        readonly object auth = new object();
        readonly Func<DateTime> clock;
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        readonly Dictionary<string, Queue<DateTime>> attempts =
            new Dictionary<string, Queue<DateTime>>(StringComparer.OrdinalIgnoreCase);

        internal WebSessions(Func<DateTime> clock = null)
        {
            this.clock = clock ?? (() => DateTime.UtcNow);
        }

        internal void Remove(string id) { lock (auth) sessions.Remove(id); }
        internal void Clear() { lock (auth) sessions.Clear(); }

        internal string Issue(T user, string old, out string csrf)
        {
            var started = clock();
            var session = new Session { User = user, Created = started, Last = started };
            string id = Secret();
            lock (auth)
            {
                sessions.Remove(old);
                foreach (var key in sessions.Where(p => p.Value.Expired(started)).Select(p => p.Key).ToList())
                    sessions.Remove(key);
                if (sessions.Count >= 512) throw new InvalidOperationException();
                sessions[id] = session;
            }
            csrf = session.Csrf;
            return id;
        }

        sealed class Session
        {
            internal T User;
            internal readonly string Csrf = Secret();
            internal DateTime Last;
            internal DateTime Created;
            internal bool Expired(DateTime now)
            {
                return Last.AddMinutes(15) <= now || Created.AddHours(1) <= now;
            }
        }

        static string Secret()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        internal T Lookup(string id, string csrf)
        {
            lock (auth)
            {
                Session session;
                if (!sessions.TryGetValue(id, out session)) return null;
                var now = clock();
                if (session.Expired(now)) { sessions.Remove(id); return null; }
                if (csrf == null || csrf.Length != session.Csrf.Length) return null;
                int diff = 0;
                for (int i = 0; i < csrf.Length; i++) diff |= csrf[i] ^ session.Csrf[i];
                if (diff != 0) return null;
                session.Last = now;
                return session.User;
            }
        }

        // Bound both per-source and per-account authentication attempts and the collection itself.
        internal bool Limited(string remote, string account)
        {
            var now = clock();
            lock (auth)
            {
                foreach (var key in attempts.Keys.ToArray())
                {
                    var q = attempts[key];
                    while (q.Count > 0 && q.Peek().AddMinutes(1) <= now) q.Dequeue();
                    if (q.Count == 0) attempts.Remove(key);
                }
                if (attempts.Count > 2048 || account.Length > 256) return true;
                foreach (string key in new[] { "ip:" + remote, "user:" + account.Trim() })
                {
                    Queue<DateTime> q;
                    if (!attempts.TryGetValue(key, out q)) attempts[key] = q = new Queue<DateTime>();
                    if (q.Count >= (key.StartsWith("ip:") ? 16 : 4)) return true;
                    q.Enqueue(now);
                }
                return false;
            }
        }
    }
}
