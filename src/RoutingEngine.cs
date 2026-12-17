using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;

namespace AdvancedSenderRouting
{
    // Same rust-anything call in transport, setup self-test and rule preview.
    // The generated SDK wrapper uses APIs missing in the Exchange .NET Framework CLR.
    public static class RoutingEngine
    {
        public sealed class Request
        {
            public RoutingConfiguration Config;
            public string Envelope, From, Sender;
            public string[] Recipients;
            public bool MatchDottedI;
        }

        public sealed class Decision
        {
            public string From, Envelope;
            public Route[] Routes;
        }

        public sealed class Route
        {
            public int Rule;
            public bool Local;
            public string AddressSpace;
        }

        public sealed class Reply
        {
            public string ok, error, panic;
        }

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static string Encode<T>(T value)
        {
            using (var output = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(output, value);
                return Utf8.GetString(output.GetBuffer(), 0, checked((int)output.Length));
            }
        }

        private static T Decode<T>(byte[] value)
        {
            using (var input = new MemoryStream(value))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(input);
        }

        private static class Native
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate IntPtr CallFunction(byte[] name, byte[] arguments);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate void FreeFunction(IntPtr pointer);

#if NETCOREAPP
            // Cross-platform contract tests load the same cdylib built for the host.
            private static IntPtr Open(string path) { return NativeLibrary.Load(path); }
            private static IntPtr Symbol(IntPtr module, string name) { return NativeLibrary.GetExport(module, name); }
#else
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
            [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", ExactSpelling = true, CharSet = CharSet.Ansi)]
            private static extern IntPtr Symbol(IntPtr module, string name);
            private static IntPtr Open(string path)
            {
                // Search only the protected application and system directories.
                IntPtr module = LoadLibraryEx(path, IntPtr.Zero, 0x100 | 0x800);
                if (module == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return module;
            }
#endif
            internal static readonly CallFunction Call;
            internal static readonly FreeFunction Free;
            static Native()
            {
                string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                IntPtr module = Open(Path.Combine(directory, "RoutingCore.dll"));
                Call = (CallFunction)Marshal.GetDelegateForFunctionPointer(
                    Symbol(module, "rust_anything_call"), typeof(CallFunction));
                Free = (FreeFunction)Marshal.GetDelegateForFunctionPointer(
                    Symbol(module, "rust_anything_free"), typeof(FreeFunction));
            }
        }

        public static Decision Evaluate(RoutingConfiguration config, string envelope,
            string from, string sender, string[] recipients)
        {
            var input = new Request { Config = config, Envelope = envelope, From = from,
                Sender = sender, Recipients = recipients,
                // The old RegexOptions.IgnoreCase depended on the host's current culture.
                MatchDottedI = System.Text.RegularExpressions.Regex.IsMatch("\u0130", "^i$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase) };
            byte[] arguments = Utf8.GetBytes(Encode(new[] { Encode(input) }) + "\0");
            IntPtr ptr = Native.Call(Utf8.GetBytes("Evaluate\0"), arguments);
            if (ptr == IntPtr.Zero) throw new InvalidDataException("No response from RoutingCore.");
            byte[] data;
            try
            {
                int count = 0;
                while (count < 16777216 && Marshal.ReadByte(ptr, count) != 0) ++count;
                if (count == 16777216) throw new InvalidDataException("Routing response exceeds limit.");
                data = new byte[count];
                Marshal.Copy(ptr, data, 0, count);
            }
            finally { Native.Free(ptr); }

            var reply = Decode<Reply>(data);
            if (reply == null || reply.ok == null) throw new InvalidDataException("RoutingCore rejected input.");
            var result = Decode<Decision>(Utf8.GetBytes(reply.ok));
            if (result == null || result.Routes == null || result.Routes.Length != recipients.Length)
                throw new InvalidDataException("Unexpected number of routing decisions.");
            foreach (var route in result.Routes)
            {
                if (route == null || route.Rule < -1 || route.Rule >= config.RoutingRules.Count ||
                    (route.AddressSpace != null && (route.Local || route.Rule < 0 ||
                    config.RoutingRules[route.Rule].ConnectorAddressSpace != route.AddressSpace)))
                    throw new InvalidDataException("Invalid route from RoutingCore.");
            }
            return result;
        }

        public static string Simulate(string xml, string envelope, string from, string sender, string[] recipients)
        {
            return Encode(Evaluate(RoutingConfiguration.Parse(xml), envelope, from, sender, recipients));
        }
    }
}
