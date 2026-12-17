using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AdvancedSenderRouting
{
    internal sealed class Caller
    {
        internal readonly string Name;
        internal readonly string Sid;
        internal readonly string[] Groups;
        internal Caller(WindowsIdentity identity)
        {
            if (identity == null || !identity.IsAuthenticated || identity.User == null)
                throw new UnauthorizedAccessException();
            Name = identity.Name;
            Sid = identity.User.Value;
            var principal = new WindowsPrincipal(identity);
            // A filtered token can contain disabled and deny-only SIDs.
            Groups = identity.Groups.OfType<SecurityIdentifier>()
                .Where(group => principal.IsInRole(group)).Select(group => group.Value).ToArray();
        }
    }

    internal sealed class RoutingService : ServiceBase
    {
        internal const string NameOfService = "RoutingService";
        const string PipeName = "AdvancedSenderRouting.v1";
        internal const int MaximumBytes = 4 * 1024 * 1024;
        readonly ManualResetEvent stopping = new ManualResetEvent(false);
        readonly RoutingStore store;
        readonly WebServer web;
        Thread listener;
        int privilegedAction;

        static int Main(string[] args)
        {
            try
            {
                if (args.Length != 0) return WebBinding.Configure(args);
                using (var service = new RoutingService()) Run(service);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        internal static RoutingStore OpenStore()
        {
            return new RoutingStore(Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.CommonApplicationData), "AdvancedSenderRouting"),
                RoutingEngine.Simulate);
        }

        RoutingService()
        {
            ServiceName = NameOfService;
            store = OpenStore();
            web = new WebServer(this, store);
        }

        protected override void OnStart(string[] args)
        {
            stopping.Reset();
            var first = NewPipe();
            listener = new Thread(() => Listen(first)) { IsBackground = true };
            listener.Start();
            web.Start();
        }

        protected override void OnStop()
        {
            stopping.Set();
            web.Stop();
            listener.Join(TimeSpan.FromSeconds(5));
        }

        internal static void Report(string context, Exception ex)
        {
            // Never send request bodies, passwords or exception payloads to Event Log.
            try { EventLog.WriteEntry(NameOfService, context + " " + ex.GetType().Name +
                " (" + ex.HResult + ")", EventLogEntryType.Error); }
            catch (SystemException) { }
        }

        static NamedPipeServerStream NewPipe()
        {
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(
                WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            using (var me = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(
                WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
            return new NamedPipeServerStream(PipeName, PipeDirection.InOut, 16, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 16384, 16384, security);
        }

        void Listen(NamedPipeServerStream pending)
        {
            while (!stopping.WaitOne(0))
            {
                try
                {
                    if (pending == null) pending = NewPipe();
                    var wait = pending.WaitForConnectionAsync();
                    if (WaitHandle.WaitAny(new[] { stopping, ((IAsyncResult)wait).AsyncWaitHandle }) == 0) break;
                    wait.GetAwaiter().GetResult();
                    var connected = pending;
                    pending = null;
                    ThreadPool.QueueUserWorkItem(_ => HandlePipe(connected));
                }
                catch (Exception ex)
                {
                    if (pending != null) pending.Dispose();
                    pending = null;
                    if (!(ex is IOException)) Report("Local IPC", ex);
                    stopping.WaitOne(250);
                }
            }
            if (pending != null) pending.Dispose();
        }

        static string ReadLine(Stream stream)
        {
            using (var bytes = new MemoryStream())
            {
                var block = new byte[8192];
                for (;;)
                {
                    int count = stream.Read(block, 0, block.Length);
                    if (count == 0) throw new EndOfStreamException();
                    int end = Array.IndexOf(block, (byte)10, 0, count);
                    bytes.Write(block, 0, end < 0 ? count : end);
                    if (bytes.Length > MaximumBytes) throw new InvalidDataException();
                    if (end >= 0) return new UTF8Encoding(false, true).GetString(bytes.ToArray());
                }
            }
        }

        void HandlePipe(NamedPipeServerStream pipe)
        {
            using (pipe)
            using (var timeout = new Timer(_ => pipe.Dispose(), null, 15000, Timeout.Infinite))
            {
                try
                {
                    Dictionary<string, object> response;
                    try
                    {
                        var request = Parse(ReadLine(pipe));
                        timeout.Change(180000, Timeout.Infinite);
                        WindowsIdentity token = null;
                        pipe.RunAsClient(() => token = WindowsIdentity.GetCurrent(true));
                        using (token) response = Dispatch(new Caller(token), request, token);
                    }
                    catch (Exception ex)
                    {
                        Report("Local request", ex);
                        response = Error("Request failed.");
                    }
                    byte[] data = Encoding.UTF8.GetBytes(Json().Serialize(response) + "\n");
                    pipe.Write(data, 0, data.Length);
                    pipe.WaitForPipeDrain();
                }
                catch (Exception ex) { Report("Local response", ex); }
            }
        }

        internal static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaximumBytes * 2, RecursionLimit = 12 };
        }

        internal static Dictionary<string, string> Parse(string json)
        {
            var data = Json().DeserializeObject(json) as Dictionary<string, object>;
            if (data == null || data.Count > 20 || data.Any(p => !(p.Value is string)))
                throw new InvalidDataException();
            return data.ToDictionary(p => p.Key, p => (string)p.Value, StringComparer.Ordinal);
        }

        internal static string Field(Dictionary<string, string> request, string key)
        {
            string value;
            return request.TryGetValue(key, out value) ? value : "";
        }

        internal static Dictionary<string, object> Error(string text)
        {
            return new Dictionary<string, object> { { "ok", false }, { "error", text } };
        }

        internal Dictionary<string, object> Dispatch(Caller caller, Dictionary<string, string> request,
            WindowsIdentity local)
        {
            string action = Field(request, "action");
            string password = Field(request, "password");
            request.Remove("password");
            string role = store.Role(caller.Sid, caller.Groups);
            if (string.IsNullOrEmpty(role)) return Error("Access denied.");
            if (action == "status")
                return new Dictionary<string, object> { { "ok", true }, { "user", caller.Name },
                    { "role", role }, { "web", web.Address } };
            if (!HostPolicy.Privileged(action))
            {
                var result = store.Execute(caller.Sid, caller.Groups, request);
                if ((action == "grant" || action == "revoke") && true.Equals(result["ok"]))
                    web.ClearSessions();
                return result;
            }
            if (role != "Administrator")
            {
                store.Audit(caller.Sid, action, "access denied");
                return Error("Access denied.");
            }
            if (Interlocked.CompareExchange(ref privilegedAction, 1, 0) != 0)
                return Error("Wait for the current operation to finish.");
            try
            {
                using (var verified = local == null ? DomainLogin.Open(caller.Name, password) : null)
                {
                    var token = local ?? verified;
                    var current = new Caller(token);
                    if (!HostPolicy.SameAdministrator(caller.Sid, current.Sid, store.Role(current.Sid, current.Groups)))
                        throw new UnauthorizedAccessException();
                    store.Audit(caller.Sid, action, "starting");
                    if (action == "restart") ExchangeOperations.Restart(token);
                    else ExchangeOperations.CreateConnector(token, local == null ? password : null, request);
                    store.Audit(caller.Sid, action, "completed");
                    return new Dictionary<string, object> { { "ok", true } };
                }
            }
            catch (Exception ex)
            {
                Report(action, ex);
                store.Audit(caller.Sid, action, "failed");
                return Error(ex is OperationError ? ex.Message :
                    "Operation failed. Check credentials, permissions and server status.");
            }
            finally { Interlocked.Exchange(ref privilegedAction, 0); }
        }
    }
}
