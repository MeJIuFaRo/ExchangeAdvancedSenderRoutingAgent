using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using static AdvancedSenderRouting.RoutingService;

namespace AdvancedSenderRouting
{
    internal static class DomainLogin
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool LogonUserW(string user, string domain, string password, int type,
            int provider, out IntPtr token);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        internal static WindowsIdentity Open(string account, string password)
        {
            string[] name = account.Split('\\');
            if (name.Length != 2 || name[0].Length == 0 || name[1].Length == 0 || account.Length > 256
                || account.Any(char.IsControl) || name[0] == "." || name[0].Equals(
                Environment.MachineName, StringComparison.OrdinalIgnoreCase) || password.Length == 0
                || password.Length > 1024 || password.Contains("\0"))
                throw new UnauthorizedAccessException();

            IntPtr token;
            // LOGON32_LOGON_NETWORK verifies the password without caching credentials.
            if (!LogonUserW(name[1], name[0], password, 3, 0, out token))
                throw new UnauthorizedAccessException();
            try
            {
                var identity = new WindowsIdentity(token);
                if (identity.User.IsAccountSid() && !identity.Name.StartsWith(
                    Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase)) return identity;
                identity.Dispose();
                throw new UnauthorizedAccessException();
            }
            finally { CloseHandle(token); }
        }
    }

    internal sealed class WebServer
    {
        const string Cookie = "__Host-RoutingSession";
        const string CookiePolicy = "; Path=/; Secure; HttpOnly; SameSite=Strict";
        readonly RoutingService host;
        readonly RoutingStore store;
        readonly object lifecycle = new object();
        readonly WebSessions<Caller> auth = new WebSessions<Caller>();
        readonly SemaphoreSlim capacity = new SemaphoreSlim(24);
        volatile string address = "";
        Timer watch;
        HttpListener listener;

        internal string Address { get { return address; } }
        internal WebServer(RoutingService host, RoutingStore store)
        {
            this.host = host;
            this.store = store;
        }

        internal void Start()
        {
            lock (lifecycle) watch = new Timer(CheckBinding, null, 0, 3000);
        }

        internal void Stop()
        {
            lock (lifecycle)
            {
                watch.Dispose();
                watch = null;
                CloseListener();
            }
        }

        internal void ClearSessions()
        {
            auth.Clear();
        }

        void CloseListener()
        {
            address = "";
            if (listener != null) listener.Close();
            listener = null;
            ClearSessions();
        }

        void CheckBinding(object state)
        {
            lock (lifecycle)
            {
                if (watch == null) return;
                try
                {
                    var desired = WebBinding.ReadAddress();
                    if (desired == address && (desired.Length == 0 || listener.IsListening)) return;
                    CloseListener();
                    if (desired.Length == 0) return;
                    listener = new HttpListener { IgnoreWriteExceptions = true };
                    listener.Prefixes.Add(desired);
                    listener.Start();
                    address = desired;
                    Listen(listener, desired);
                }
                catch (Exception ex) { CloseListener(); Report("HTTPS binding", ex); }
            }
        }

        async void Listen(HttpListener server, string url)
        {
            try
            {
                while (server.IsListening)
                {
                    var context = await server.GetContextAsync().ConfigureAwait(false);
                    if (!capacity.Wait(0))
                    {
                        context.Response.StatusCode = 503;
                        context.Response.Close();
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { Handle(context, url); }
                        catch (Exception ex)
                        {
                            Report("HTTPS request", ex);
                            try { Reply(context, 500, Error("Request processing failed.")); }
                            catch (Exception) { }
                        }
                        finally
                        {
                            try { context.Response.Close(); }
                            catch (Exception) { }
                            capacity.Release();
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                lock (lifecycle)
                {
                    if (server != listener) return;
                    Report("HTTPS listener", ex);
                    CloseListener();
                }
            }
        }

        void Handle(HttpListenerContext context, string url)
        {
            var request = context.Request;
            var response = context.Response;
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Content-Security-Policy"] =
                "default-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'none'; object-src 'none'";
            if (address != url || !HostPolicy.AllowedOrigin(request.IsSecureConnection,
                url, request.Url, request.Headers["Origin"]))
            {
                Reply(context, 403, Error("Access denied."));
                return;
            }
            string path = request.Url.AbsolutePath;
            if (request.HttpMethod == "GET")
            {
                if (path == "/") path = "/index.html";
                switch (path)
                {
                    case "/index.html": response.ContentType = "text/html; charset=utf-8"; break;
                    case "/style.css": response.ContentType = "text/css; charset=utf-8"; break;
                    case "/app.js": response.ContentType = "application/javascript; charset=utf-8"; break;
                    default: response.StatusCode = 404; return;
                }
                var content = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "web", path.Substring(1)));
                response.ContentLength64 = content.Length;
                response.OutputStream.Write(content, 0, content.Length);
                return;
            }
            if (path != "/api" || request.HttpMethod != "POST")
            {
                response.StatusCode = 404;
                return;
            }
            if (request.ContentLength64 <= 0 || request.ContentLength64 > MaximumBytes ||
                !string.Equals((request.ContentType ?? "").Split(';')[0].Trim(), "application/json",
                    StringComparison.OrdinalIgnoreCase))
            {
                Reply(context, 400, Error("Expected JSON with Content-Length of up to 4 MiB."));
                return;
            }
            Dictionary<string, string> data;
            try
            {
                var bytes = new byte[(int)request.ContentLength64];
                for (int read = 0; read < bytes.Length;)
                {
                    int count = request.InputStream.Read(bytes, read, bytes.Length - read);
                    if (count == 0) throw new EndOfStreamException();
                    read += count;
                }
                data = Parse(new UTF8Encoding(false, true).GetString(bytes));
                Array.Clear(bytes, 0, bytes.Length);
            }
            catch (Exception)
            {
                Reply(context, 400, Error("Malformed request."));
                return;
            }
            string action = Field(data, "action");
            string id = request.Cookies[Cookie]?.Value ?? "";
            string remote = request.RemoteEndPoint.Address.ToString();
            if (action == "login")
            {
                Login(context, data, remote, id);
                return;
            }
            var user = auth.Lookup(id, request.Headers["X-CSRF-Token"]);
            if (user == null)
            {
                Reply(context, 401, Error("Sign in again."));
                return;
            }
            if (action == "logout")
            {
                auth.Remove(id);
                response.Headers.Add("Set-Cookie", Cookie + "=; Max-Age=0" + CookiePolicy);
                Reply(context, 200, new Dictionary<string, object> { { "ok", true } });
                return;
            }
            if (HostPolicy.Privileged(action) && auth.Limited(remote, user.Name))
            {
                Reply(context, 429, Error("Too many attempts. Try again later."));
                return;
            }
            var result = host.Dispatch(user, data, null);
            Reply(context, 200, result);
        }

        static void Reply(HttpListenerContext context, int status, Dictionary<string, object> result)
        {
            var body = Encoding.UTF8.GetBytes(Json().Serialize(result));
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = body.Length;
            context.Response.OutputStream.Write(body, 0, body.Length);
        }

        void Login(HttpListenerContext context, Dictionary<string, string> data, string remote, string old)
        {
            string account = Field(data, "user");
            if (auth.Limited(remote, account))
            {
                Reply(context, 429, Error("Too many attempts. Try again later."));
                return;
            }
            Caller user;
            string role;
            try
            {
                using (var identity = DomainLogin.Open(account, Field(data, "password")))
                    user = new Caller(identity);
                role = store.Role(user.Sid, user.Groups);
                if (string.IsNullOrEmpty(role)) throw new UnauthorizedAccessException();
            }
            catch (UnauthorizedAccessException)
            {
                store.Audit("unknown", "login", "denied " + remote);
                Reply(context, 401, Error("Invalid credentials or access denied."));
                return;
            }
            finally { data.Remove("password"); }

            string csrf;
            string id = auth.Issue(user, old, out csrf);
            store.Audit(user.Sid, "login", remote);
            context.Response.Headers.Add("Set-Cookie", Cookie + "=" + id + CookiePolicy);
            Reply(context, 200, new Dictionary<string, object> { { "ok", true }, { "user", user.Name },
                { "role", role }, { "csrf", csrf } });
        }
    }
}
