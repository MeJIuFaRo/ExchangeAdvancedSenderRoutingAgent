// Only the dictionary codec differs on the cross-platform test runner.
// A Windows .NET Framework build of these checks uses System.Web.Extensions.
#if NET10_0_OR_GREATER
namespace System.Web.Script.Serialization
{
    internal sealed class JavaScriptSerializer
    {
        public string Serialize(object value) { return System.Text.Json.JsonSerializer.Serialize(value); }
        public T Deserialize<T>(string text) { return System.Text.Json.JsonSerializer.Deserialize<T>(text); }
    }
}
#endif
