# Routing management protocol v1

The local Windows named pipe `AdvancedSenderRouting.v1` uses one UTF-8 request and reply per connection. Each is one line of JSON, no BOM. The server authenticates the pipe token. The optional HTTPS API uses the same JSON via POST /api with session cookie and X-CSRF-Token on all authenticated requests. Login uses {"action":"login","user":"DOMAIN\\user","password":"..."} and returns csrf, role, user. Logout uses {"action":"logout"}. Never persist the password.

Requests are flat string dictionaries. Each includes action. Responses use {"ok":true,...} or {"ok":false,"error":"..."}. Fields below are case-sensitive. Server checks the effective role on every call. Operations and minimum roles follow.

|Action|Minimum role|Request fields|Successful response (additional fields)|
|---|---|---|---|
|status|Reader| |user, role (Reader/Editor/Administrator), web (HTTPS URL or empty)|
|read|Reader| |xml (active configuration), version (opaque string)|
|test|Reader|envelope, from, sender, recipients (comma separated), optional xml for simulation|result (JSON **string** with From, Envelope, Routes array of Rule zero-based index or -1, Local boolean and AddressSpace)|
|logs|Reader|kind (routing/audit)|text (latest entries)|
|draft|Editor| |xml, version (base active version), revision (draft token, empty if none)|
|save|Editor|xml, version, revision|revision|
|publish|Editor|version, revision|version|
|history|Editor| |versions (array of strings, most recent first)|
|rollback|Editor|version, target (one of versions)|version|
|roles|Administrator| |roles (object keyed by SID, value role)|
|grant|Administrator|account (DOMAIN\name), role| |
|revoke|Administrator|sid| |
|clear|Administrator| | |
|connector|Administrator|host, port, addressSpace, password (web only)| |
|restart|Administrator|password (web only)| |

Save stages XML, publish activates that exact draft. On incompatible version or revision refresh and review. Editor writes and rollback only affect routingRules. Administrators may also change settings, logging and localDomains. Never expose a filesystem path or a free-form command via the API. Confirm publication, rollback, clearing routing logs, connector creation and transport restart in clients. HTTPS binding is administered locally via elevated RoutingService.exe --web <fqdn> <port> <thumbprint> or --web-off (Administrator role and Windows privileges required).

## Internal contract

All types are in namespace AdvancedSenderRouting. Host owns status, login/logout, restart, connector, HTTP, local pipe, user resolution and web binding. Store owns everything else including grant SID resolution via NTAccount. Both use the following interface, implemented by Store.

```cs
public sealed class RoutingStore {
    public RoutingStore(string directory, Func<string,string,string,string,string[],string> simulate);
    // simulate(xml, envelope, from, sender, recipients) returns result JSON
    public string Role(string userSid, string[] groupSids); // null if no access
    public Dictionary<string,object> Execute(string userSid, string[] groupSids, Dictionary<string,string> request);
    public void Audit(string userSid, string action, string detail);
}
```

Execute returns the full reply including ok, with failures returned or thrown for the host to sanitize. Host passes enabled group SIDs only. Host constructs store with `RoutingEngine.Simulate`. Data directory is %ProgramData%\AdvancedSenderRouting. Active file is routing-config.xml. App directory contains RoutingCore.dll and web/ static files.
