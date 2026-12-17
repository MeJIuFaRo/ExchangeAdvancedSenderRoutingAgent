using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Threading;
using static AdvancedSenderRouting.RoutingService;

namespace AdvancedSenderRouting
{
    internal static class ExchangeOperations
    {
        const uint Query = 4, Start = 16, Stop = 32;
        const uint Running = 4, Stopped = 1;
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenSCManager(string machine, string database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenService(IntPtr scm, string service, uint access);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool QueryServiceStatus(IntPtr service, [Out] uint[] status);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool ControlService(IntPtr service, uint control, [Out] uint[] status);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool StartService(IntPtr service, uint argc, IntPtr argv);
        [DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr handle);

        static uint State(IntPtr service)
        {
            var status = new uint[7]; // SERVICE_STATUS
            if (!QueryServiceStatus(service, status)) throw new Win32Exception();
            return status[1];
        }

        static void WaitFor(IntPtr service, uint desired)
        {
            var clock = Stopwatch.StartNew();
            while (State(service) != desired)
            {
                if (clock.Elapsed.TotalSeconds > 50)
                    throw new OperationError("Timeout. Check MSExchangeTransport on the server.");
                Thread.Sleep(500);
            }
        }

        internal static void Restart(WindowsIdentity user)
        {
            // Open the service with all three rights before stopping it. Do not cascade
            // to dependent services or fall back to an elevated service account.
            using (user.Impersonate())
            {
                var scm = OpenSCManager(null, null, 1);
                if (scm == IntPtr.Zero) throw new Win32Exception();
                IntPtr service = IntPtr.Zero;
                try
                {
                    service = OpenService(scm, "MSExchangeTransport", Query | Start | Stop);
                    if (service == IntPtr.Zero) throw new Win32Exception();
                    if (State(service) != Running) throw new OperationError("MSExchangeTransport is not running.");
                    if (!ControlService(service, 1, new uint[7])) throw new Win32Exception();
                    WaitFor(service, Stopped);
                    if (!StartService(service, 0, IntPtr.Zero))
                        throw new OperationError("Start failed. Check MSExchangeTransport on the server.");
                    WaitFor(service, Running);
                }
                finally
                {
                    if (service != IntPtr.Zero) CloseServiceHandle(service);
                    CloseServiceHandle(scm);
                }
            }
        }

        static object Property(object result, string name)
        {
            var members = result.GetType().GetProperty("Properties").GetValue(result);
            var property = members.GetType().GetProperty("Item", new[] { typeof(string) })
                .GetValue(members, new object[] { name });
            if (property == null) throw new OperationError("Exchange omitted required connector details.");
            object value = property.GetType().GetProperty("Value").GetValue(property);
            // PowerShell remoting wraps deserialized collections (including ArrayList)
            // in a PSObject. The wrapper itself does not implement IEnumerable.
            if (value != null && value.GetType().FullName == "System.Management.Automation.PSObject")
                return value.GetType().GetProperty("BaseObject").GetValue(value);
            return value;
        }

        static void CheckExisting(object connector, ConnectorSettings settings)
        {
            string name = Convert.ToString(Property(connector, "Name"));
            if (name.Equals(settings.Name, StringComparison.OrdinalIgnoreCase))
                throw new OperationError("A connector with this name exists. Verify its settings.");
            object spaces = Property(connector, "AddressSpaces");
            IEnumerable entries = spaces is string ? new[] { spaces } : spaces as IEnumerable;
            if (entries == null) throw new OperationError("Cannot verify connector address spaces.");
            foreach (object space in entries)
            {
                string value = space.ToString().Split(';')[0];
                if (value.Equals("SMTP:" + settings.Address, StringComparison.OrdinalIgnoreCase))
                    throw new OperationError("This SMTP address space is already in use.");
            }
        }

        internal static void CreateConnector(WindowsIdentity user, string password, Dictionary<string, string> request)
        {
            var settings = new ConnectorSettings(Field(request, "host"), Field(request, "port"),
                Field(request, "addressSpace"));

            var properties = IPGlobalProperties.GetIPGlobalProperties();
            string server = properties.HostName + "." + properties.DomainName;
            if (!HostPolicy.DnsName(server)) throw new OperationError("Cannot determine the local Exchange FQDN.");

            // Load the installed Windows PowerShell 5.1 assembly from the GAC. Use a
            // dedicated Exchange RBAC runspace and parameterized commands only. No
            // password, user content or script is passed through a process command line.
            var automation = Assembly.Load("System.Management.Automation, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35");
            const string ns = "System.Management.Automation.";
            Type credentialType = automation.GetType(ns + "PSCredential", true);
            Type connectionType = automation.GetType(ns + "Runspaces.WSManConnectionInfo", true);
            Type factory = automation.GetType(ns + "Runspaces.RunspaceFactory", true);
            Type powershell = automation.GetType(ns + "PowerShell", true);
            using (var secret = new SecureString())
            using (user.Impersonate())
            {
                object credential = null;
                if (password != null)
                {
                    foreach (char c in password) secret.AppendChar(c);
                    secret.MakeReadOnly();
                    credential = Activator.CreateInstance(credentialType, user.Name, secret);
                }
                dynamic info = connectionType.GetConstructor(new[] { typeof(Uri), typeof(string), credentialType })
                    .Invoke(new object[] { new Uri("http://" + server + "/PowerShell/"),
                        "http://schemas.microsoft.com/powershell/Microsoft.Exchange", credential });
                info.AuthenticationMechanism = (dynamic)Enum.Parse(automation.GetType(
                    ns + "Runspaces.AuthenticationMechanism", true), "Kerberos");
                info.MaximumConnectionRedirectionCount = 0;
                info.OpenTimeout = 15000;
                info.OperationTimeout = 30000;
                var create = factory.GetMethod("CreateRunspace",
                    new[] { automation.GetType(ns + "Runspaces.RunspaceConnectionInfo", true) });
                using (dynamic runspace = create.Invoke(null, new object[] { info }))
                using (dynamic shell = powershell.GetMethod("Create", Type.EmptyTypes).Invoke(null, null))
                {
                    runspace.Open();
                    shell.Runspace = runspace;
                    dynamic invocation = Activator.CreateInstance(automation.GetType(ns + "PSInvocationSettings", true));
                    invocation.FlowImpersonationPolicy = true;
                    shell.AddCommand("Get-SendConnector").AddParameter("ErrorAction", "Stop");
                    IList existing = shell.Invoke(null, invocation);
                    if (shell.HadErrors) throw new OperationError("Cannot enumerate Send Connectors.");
                    foreach (object connector in existing) CheckExisting(connector, settings);
                    shell.Commands.Clear();
                    shell.AddCommand("New-SendConnector").AddParameter("Name", settings.Name)
                        .AddParameter("AddressSpaces", "SMTP:" + settings.Address + ";1")
                        .AddParameter("SmartHosts", settings.Host).AddParameter("Port", settings.Port)
                        .AddParameter("SourceTransportServers", Environment.MachineName)
                        .AddParameter("Usage", "Custom").AddParameter("DNSRoutingEnabled", false)
                        .AddParameter("SmartHostAuthMechanism", "None").AddParameter("ErrorAction", "Stop");
                    shell.Invoke(null, invocation);
                    if (shell.HadErrors) throw new OperationError("Exchange rejected the Send Connector.");
                }
            }
        }
    }
}
