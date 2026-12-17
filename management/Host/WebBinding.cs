using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using static AdvancedSenderRouting.RoutingService;

namespace AdvancedSenderRouting
{
    // HTTP.sys changes are available only in the elevated CLI, never to the listener.
    // Registry state is protected by HKLM permissions, separately from writable agent data.
    internal sealed class WebBinding
    {
        const string KeyName = @"SOFTWARE\AdvancedSenderRouting";
        const string ValueName = "WebBinding";
        const string ApplicationId = "{99a6ba08-0951-4764-a187-dbf32e339556}";
        readonly string host, port, hash;
        readonly string target, address;

        WebBinding(string name, string number, string thumbprint)
        {
            int n;
            if (!HostPolicy.DnsName(name) ||
                !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out n) ||
                n < 1024 || n > 65535 || !Regex.IsMatch(thumbprint, @"\A[0-9A-Fa-f]{40}\z"))
                throw new ArgumentException("Expected DNS FQDN, dedicated port 1024-65535 and SHA-1 certificate thumbprint.");
            host = name.ToLowerInvariant();
            port = n.ToString(CultureInfo.InvariantCulture);
            hash = thumbprint.ToUpperInvariant();
            target = host + ":" + port;
            address = "https://" + target + "/";
        }

        internal static string ReadAddress()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(KeyName))
            {
                var values = key?.GetValue(ValueName) as string[];
                if (values == null || values.Length != 4 || values[3] != "enabled") return "";
                return new WebBinding(values[0], values[1], values[2]).address;
            }
        }

        internal static int Configure(string[] args)
        {
            bool enable = args.Length == 4 && args[0] == "--web";
            bool uninstall = args.Length == 2 && args[0] == "--web-off" && args[1] == "--uninstall";
            if (!enable && !uninstall && !(args.Length == 1 && args[0] == "--web-off"))
                throw new ArgumentException("RoutingService.exe --web FQDN PORT THUMBPRINT | --web-off");
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException("Run as a Windows administrator.");
                var caller = new Caller(identity);
                var store = OpenStore();
                if (uninstall)
                {
                    using (var service = new ServiceController(NameOfService))
                        if (service.Status != ServiceControllerStatus.Stopped)
                            throw new InvalidOperationException("Stop RoutingService before uninstalling.");
                }
                else if (store.Role(caller.Sid, caller.Groups) != "Administrator")
                    throw new UnauthorizedAccessException("Routing administrator permission required.");

                using (var mutex = new Mutex(false, @"Global\AdvancedSenderRouting.WebBinding"))
                {
                    try { if (!mutex.WaitOne(0)) throw new InvalidOperationException("HTTPS configuration is busy."); }
                    catch (AbandonedMutexException) { }
                    try
                    {
                        using (var key = Registry.LocalMachine.CreateSubKey(KeyName))
                        {
                            var current = key.GetValue(ValueName) as string[];
                            if (current != null && current.Length != 4)
                                throw new InvalidDataException("Invalid WebBinding state.");
                            if (!enable && current == null) return 0;
                            if (!uninstall) store.Audit(caller.Sid, "web", enable ? "enabling" : "disabling");
                            if (enable)
                            {
                                if (current != null) throw new InvalidOperationException("Disable the old binding first.");
                                new WebBinding(args[1], args[2], args[3]).Enable(key);
                            }
                            else new WebBinding(current[0], current[1], current[2]).Disable(key);
                            if (!uninstall) store.Audit(caller.Sid, "web", enable ? "enabled" : "disabled");
                        }
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            return 0;
        }

        void SetState(RegistryKey key, string state)
        {
            key.SetValue(ValueName, new[] { host, port, hash, state }, RegistryValueKind.MultiString);
        }

        static string ServiceSid()
        {
            return new NTAccount(@"NT SERVICE\" + NameOfService).Translate(typeof(SecurityIdentifier)).Value;
        }

        void Enable(RegistryKey key)
        {
            ValidateCertificate();
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port.ToString(CultureInfo.InvariantCulture) == port))
                throw new InvalidOperationException("The selected TCP port is already in use.");
            string sid = ServiceSid();
            SetState(key, "pending");
            try
            {
                Netsh("add sslcert hostnameport=" + target + " certhash=" + hash +
                    " appid=" + ApplicationId + " certstorename=MY");
                Netsh("add urlacl url=" + address + " sddl=D:(A;;GX;;;" + sid + ")");
                SetState(key, "enabled");
            }
            catch
            {
                Disable(key);
                throw;
            }
            Console.WriteLine(address);
        }

        void Disable(RegistryKey key)
        {
            SetState(key, "disabling");
            // Never remove a reservation that has subsequently changed ownership.
            string ssl = Netsh("show sslcert hostnameport=" + target, true);
            if (ssl.IndexOf(ApplicationId, StringComparison.OrdinalIgnoreCase) >= 0 &&
                ssl.IndexOf(hash, StringComparison.OrdinalIgnoreCase) >= 0)
                Netsh("delete sslcert hostnameport=" + target);
            string acl = Netsh("show urlacl url=" + address, true);
            if (acl.IndexOf(ServiceSid(), StringComparison.OrdinalIgnoreCase) >= 0)
                Netsh("delete urlacl url=" + address);
            key.DeleteValue(ValueName, false);
        }

        static string Netsh(string command, bool query = false)
        {
            // All interpolated fields are validated DNS names, numbers, hashes or SIDs.
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                "http " + command) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using (var process = Process.Start(info))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(30000)) throw new System.TimeoutException("HTTP.sys configuration timed out.");
                var text = output.GetAwaiter().GetResult();
                if (!query && process.ExitCode != 0) throw new InvalidOperationException("HTTP.sys: " + text.Trim());
                return text;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SslPolicy { internal int Size, AuthType, Checks; internal string Name; }
        [StructLayout(LayoutKind.Sequential)]
        struct ChainPolicy { internal int Size, Flags; internal IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct ChainStatus { internal int Size, Error, Chain, Element; internal IntPtr Extra; }
        [DllImport("crypt32.dll", SetLastError = true)]
        static extern bool CertVerifyCertificateChainPolicy(IntPtr policy, IntPtr chain,
            ref ChainPolicy parameters, ref ChainStatus status);

        void ValidateCertificate()
        {
            using (var certificates = new X509Store(StoreName.My, StoreLocation.LocalMachine))
            using (var chain = new X509Chain(true))
            {
                certificates.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                var matches = certificates.Certificates.Find(X509FindType.FindByThumbprint, hash, false);
                if (matches.Count != 1 || !matches[0].HasPrivateKey)
                    throw new InvalidOperationException("Expected a server certificate and private key in LocalMachine\\My.");
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(10);
                if (!chain.Build(matches[0])) throw new InvalidOperationException("Server certificate is not trusted.");
                // Ask the Windows TLS policy to match the FQDN including wildcard and SAN entries.
                var ssl = new SslPolicy { Size = Marshal.SizeOf(typeof(SslPolicy)), AuthType = 2, Name = host };
                var input = new ChainPolicy { Size = Marshal.SizeOf(typeof(ChainPolicy)) };
                var status = new ChainStatus { Size = Marshal.SizeOf(typeof(ChainStatus)) };
                input.Extra = Marshal.AllocHGlobal(ssl.Size);
                try
                {
                    Marshal.StructureToPtr(ssl, input.Extra, false);
                    if (!CertVerifyCertificateChainPolicy(new IntPtr(4), chain.ChainContext, ref input, ref status)
                        || status.Error != 0)
                        throw new InvalidOperationException("Server certificate does not match the hostname.");
                }
                finally
                {
                    Marshal.DestroyStructure(input.Extra, typeof(SslPolicy));
                    Marshal.FreeHGlobal(input.Extra);
                }
            }
        }
    }
}
