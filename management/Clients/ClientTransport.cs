using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using static AdvancedSenderRouting.Texts;

namespace AdvancedSenderRouting
{
    internal static class Client
    {
        private const int MaxFrame = 8 * 1024 * 1024;
        public static Reply Call(string action, params string[] pairs)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 12 };
            var req = new Dictionary<string, string> { { "action", action } };
            for (int i = 0; i < pairs.Length; i += 2)
                req.Add(pairs[i], pairs[i+1] ?? "");
            var encoding = new UTF8Encoding(false, true);
            byte[] data = encoding.GetBytes(json.Serialize(req) + "\n");
            using (var pipe = new NamedPipeClientStream(".", "AdvancedSenderRouting.v1",
                        PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, PipeOptions.Asynchronous,
                        TokenImpersonationLevel.Impersonation, HandleInheritability.None))
            {
                try { pipe.Connect(5000); }
                catch (TimeoutException)
                {
                    throw new IOException(T("Нет соединения с RoutingService. Проверьте состояние службы.",
                                            "Cannot connect to RoutingService. Check the service status."));
                }
                LocalService.Verify(pipe.SafePipeHandle);
                // Closing an unresponsive connection must never retry a write action.
                using (var expiry = new Timer(_ => pipe.Dispose(), null, 185000, Timeout.Infinite))
                using (var response = new MemoryStream())
                {
                    pipe.Write(data, 0, data.Length);
                    byte[] block = new byte[16384];
                    while (true)
                    {
                        int n = pipe.Read(block, 0, block.Length);
                        if (n == 0) throw new EndOfStreamException();
                        int end = Array.IndexOf(block, (byte)'\n', 0, n);
                        response.Write(block, 0, end < 0 ? n : end);
                        if (response.Length > MaxFrame) throw new InvalidDataException();
                        if (end >= 0) break;
                    }
                    var result = json.Deserialize<Reply>(encoding.GetString(response.ToArray()));
                    if (result == null) throw new InvalidDataException();
                    if (!result.ok) throw new InvalidOperationException(ServiceError(result.error));
                    return result;
                }
            }
        }
    }
}
