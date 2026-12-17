# Advanced Sender Routing for Exchange

[Установка и управление на русском](docs/INSTALL.ru.md) · [Installation and operations](docs/INSTALL.md) · [Build and test](docs/BUILD.md)

Route mail by sender and recipient, apply an optional sender alias, and check a draft against sample messages before publication. Each Exchange Mailbox server has its own rules and access list. A Windows client, a Server Core console and an optional HTTPS panel share the same service and permissions.

![Web client showing routing rules for a sample organization](screenshots/web-routing.png)

## Install on a test server

Use the extracted **AdvancedSenderRouting-win-x64.zip** package. Target Exchange Server 2016, 2019 or Subscription Edition on a compatible Windows Server 2016 or later with .NET Framework 4.8+. Validate your exact Exchange build in a lab. The Microsoft [supportability matrix](https://learn.microsoft.com/en-us/exchange/plan-and-deploy/supportability-matrix) lists supported combinations and lifecycle information.

Open an elevated console under a domain account with local and Exchange administrative rights. Run the preflight first.

```powershell
.\Setup.exe /check /lang en
```

Setup discovers the local installation and builds the C# transport adapter with that server's Microsoft.Exchange.Data.Common and Microsoft.Exchange.Data.Transport assemblies. It tests the managed factory and the Rust library before changing services. The archive excludes Microsoft binaries. You do not need a developer toolchain on Exchange.

After a successful check, schedule the transport interruption and run `Setup.exe /install`. For a desktop wizard, launch `Setup.exe` without parameters. The elevated installing domain user becomes the first application administrator. New installations have no rules. Upgrades retain the prior XML and agent state. Follow the [operating guide](docs/INSTALL.md) for rollback, removal, certificates and post-CU repair.

## Manage a node

The application lives in `TransportRoles\agents\AdvancedSenderRouting` below the local Exchange root. Run `RoutingManager.exe` or `RoutingCLI.exe` with `--lang ru` or `--lang en`. The two former configuration scripts launch the installed clients. The service owns the active file in `%ProgramData%\AdvancedSenderRouting`. Selected actions are also accessible from scripts.

```powershell
.\RoutingCLI.exe --status
.\RoutingCLI.exe --test 'ops@contoso.com' 'one@outside.test,two@contoso.com'
.\RoutingCLI.exe --logs routing
.\RoutingCLI.exe --logs audit
```

| Role | Allowed operations |
|---|---|
| Reader | Read published rules, simulate messages, view both routing and audit logs |
| Editor | Reader operations plus edit, order, save, publish and roll back rules and aliases |
| Administrator | Editor operations plus global settings, local domains, log settings and routing log cleanup, permissions, HTTPS, connector creation and transport restart |

Assign domain users or security groups. The highest matching role wins. The service checks the caller on each operation. Membership in nested groups is evaluated from the Windows token. Sign in again after membership changes. Changes to role assignments invalidate web sessions.

Enable HTTPS locally under **Server → Configure HTTPS** with a trusted machine certificate, an FQDN and a dedicated port (default 8443). Restrict access to your management network. The form accepts `DOMAIN\user`. Session limits are 15 minutes idle and one hour total. Connector creation and transport restart require the operator's own Exchange or Windows privileges and a fresh password confirmation on the web. Creating a Send Connector changes an organization object with this server as source.

## Routing behavior

```xml
<rule name="Sales to partners"
      senderDomain="@sales.contoso.com"
      recipientDomain="@partner.example"
      addressSpace="route-partner.local"
      sendAsAlias="@sales.contoso.com" />
```

- Exchange calls the managed agent at `OnResolvedMessage`. The adapter passes the original sender, header addresses, ordered recipients and one configuration snapshot to the Rust library. The management service is outside the delivery path.
- The first enabled match wins per recipient. An address takes precedence over a domain. Patterns accept `*` and `?`. The selected address space must correspond to a configured Send Connector. With no address space, Exchange retains its normal route.
- The first matching recipient selects the message-wide rule alias, with a sender-only fallback. Explicit aliases can update P2 and P1. Automatic alias detection changes P2 only. The legacy `validateProxyAddresses` option compares the current From domain. It does not consult the user's AD proxy list. On mismatch, `blockIfNoAlias` skips the explicit rewrite and routing continues.
- Save your draft, preview the result and publish it. Editors can restore only rules and aliases. The service validates XML and records a version before replacement. The agent checks for changes on incoming messages about once a second. Invalid updates leave the last valid snapshot in memory. With no usable initial configuration or a failed native call, delivery proceeds with standard Exchange routing.
- [Example XML](routing-config.sample.xml) covers 32 rules, including disabled and overlapping cases. Only the installed management clients should publish changes.

See the [management protocol](management/PROTOCOL.md) and [Rust port](rust/routing-core/README.md) for development details.

## License and support

MIT. See [LICENSE](LICENSE). Report issues through the project's GitHub issue tracker. [Support the original project](https://www.buymeacoffee.com/igrbtnv).
